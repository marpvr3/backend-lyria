using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Authorization;

namespace Lyria.Api.Authorization;

/// <summary>
/// Comprobación previa (Gate): el usuario posee el permiso en algún alcance válido para él. No
/// verifica el recurso concreto; los permisos con alcance también se verifican en Application.
/// </summary>
/// <remarks>
/// Falla cerrada: un código desconocido nunca concede acceso, y una excepción del evaluador no se
/// traga aquí: tras anotar el fallo (mejor esfuerzo) se propaga al manejador global de
/// excepciones, que responde 500 genérico sin ejecutar el endpoint. Las denegaciones de un actor
/// autenticado se anotan en <c>EventosSeguridad</c> con límite de tasa; el registro nunca altera
/// la decisión.
/// </remarks>
internal sealed class PermissionAuthorizationHandler(
    IPermissionEvaluator evaluator,
    AccessAudit audit,
    IHttpContextAccessor httpContextAccessor)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (!PermissionCatalog.Contains(requirement.PermissionCode))
        {
            context.Fail();
            return;
        }

        CancellationToken cancellationToken =
            (context.Resource as HttpContext ?? httpContextAccessor.HttpContext)?.RequestAborted
            ?? CancellationToken.None;

        AuthorizationOutcome outcome;

        try
        {
            outcome = await evaluator.EvaluateAccessAsync(requirement.PermissionCode, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await audit.EvaluationFailedAsync(cancellationToken);
            throw;
        }

        switch (outcome)
        {
            case AuthorizationOutcome.Allowed:
                context.Succeed(requirement);
                break;

            case AuthorizationOutcome.Unauthenticated:
                context.Fail(new AuthorizationFailureReason(
                    this, AuthorizationFailureReasons.AccountNotActive));
                break;

            default:
                await audit.DeniedAsync(requirement.PermissionCode, cancellationToken);
                context.Fail();
                break;
        }
    }
}
