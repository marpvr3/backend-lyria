using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Lyria.Api.Authorization;

/// <summary>
/// Traduce el resultado de la autorización a la respuesta HTTP. Conserva el comportamiento
/// predeterminado, salvo cuando la identidad del token ya no es válida (cuenta no activa): en ese
/// caso responde 401, como cualquier otra identidad no válida, en lugar de 403.
/// </summary>
internal sealed class LyriaAuthorizationMiddlewareResultHandler
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure is { } failure
            && failure.FailureReasons.Any(
                reason => reason.Message == AuthorizationFailureReasons.AccountNotActive))
        {
            return context.ChallengeAsync();
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
