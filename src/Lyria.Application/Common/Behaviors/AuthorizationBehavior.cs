using System.Linq.Expressions;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Common.Behaviors;

/// <summary>
/// Verifica la autorización de los mensajes que implementan <see cref="IAuthorizedRequest"/>
/// antes de ejecutar su manejador (y antes que la validación, para no revelar reglas de
/// validación a quien no está autorizado).
/// </summary>
/// <remarks>
/// Falla cerrada: si la evaluación lanza una excepción, el manejador no se ejecuta y se devuelve
/// un error genérico que se traduce a 500. Los mensajes que no implementan la interfaz no se
/// ven afectados.
/// </remarks>
public sealed class AuthorizationBehavior<TMessage, TResponse>(
    IPermissionEvaluator evaluator,
    AccessAudit audit,
    ILogger<AuthorizationBehavior<TMessage, TResponse>> logger)
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : IMessage
{
    public async ValueTask<TResponse> Handle(
        TMessage message,
        MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken)
    {
        if (message is not IAuthorizedRequest authorized)
        {
            return await next(message, cancellationToken);
        }

        AuthorizationOutcome outcome;

        try
        {
            outcome = await EvaluateAsync(authorized, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AuthorizationLog.EvaluationFailed(
                logger,
                typeof(TMessage).Name,
                ExceptionSummary.Types(exception),
                ExceptionSummary.DatabaseCode(exception));

            // El registro del fallo es de mejor esfuerzo y nunca altera la respuesta.
            await audit.EvaluationFailedAsync(cancellationToken);

            return FailureFactory.Create(AuthorizationErrors.EvaluationFailed());
        }

        switch (outcome)
        {
            case AuthorizationOutcome.Allowed:
                return await next(message, cancellationToken);

            case AuthorizationOutcome.Unauthenticated:
                return FailureFactory.Create(AuthenticationErrors.NotAuthenticated());

            default:
                await audit.DeniedAsync(
                    authorized.AccessRequirements.Count > 0 ? authorized.AccessRequirements[0].PermissionCode : null,
                    cancellationToken);

                return FailureFactory.Create(AuthorizationErrors.Forbidden());
        }
    }

    private async ValueTask<AuthorizationOutcome> EvaluateAsync(
        IAuthorizedRequest authorized,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AccessRequirement> required = authorized.AccessRequirements;

        // Sin permisos declarados no hay nada que otorgue acceso.
        AuthorizationOutcome result = AuthorizationOutcome.Denied;

        foreach (AccessRequirement permission in required)
        {
            AuthorizationOutcome outcome =
                await evaluator.EvaluateAsync(permission, cancellationToken);

            if (outcome == AuthorizationOutcome.Allowed)
            {
                return AuthorizationOutcome.Allowed;
            }

            if (outcome == AuthorizationOutcome.Unauthenticated)
            {
                result = AuthorizationOutcome.Unauthenticated;
            }
        }

        return result;
    }

    private static class FailureFactory
    {
        private static readonly Func<Error, TResponse> Factory = CompileFactory();

        public static TResponse Create(Error error) => Factory(error);

        private static Func<Error, TResponse> CompileFactory()
        {
            if (typeof(TResponse) == typeof(Result))
            {
                return error => (TResponse)(object)Result.Failure(error);
            }

            if (typeof(TResponse).IsGenericType &&
                typeof(TResponse).GetGenericTypeDefinition() == typeof(Result<>))
            {
                ParameterExpression errorParam = Expression.Parameter(typeof(Error), "error");

                MethodCallExpression call = Expression.Call(
                    typeof(Result),
                    nameof(Result.Failure),
                    typeof(TResponse).GetGenericArguments(),
                    errorParam);

                return Expression.Lambda<Func<Error, TResponse>>(call, errorParam).Compile();
            }

            // Falla cerrada: un mensaje protegido que no devuelve Result no puede denegarse con
            // un error tipado, por lo que no se ejecuta.
            return _ => throw new InvalidOperationException(
                "La autorización solo es compatible con mensajes que retornan Result o Result<T>.");
        }
    }
}
