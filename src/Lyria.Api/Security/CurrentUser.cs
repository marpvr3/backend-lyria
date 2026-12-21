using System.Security.Claims;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Users;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Lyria.Api.Security;

internal sealed class CurrentUser(IHttpContextAccessor httpContextAccessor, TimeProvider timeProvider) : ICurrentUser
{
    public UserId? UserId
    {
        get
        {
            ClaimsPrincipal? principal = httpContextAccessor.HttpContext?.User;

            if (principal?.Identity is not { IsAuthenticated: true })
            {
                return null;
            }

            string? subject = principal.FindFirstValue(JwtRegisteredClaimNames.Sub);

            if (string.IsNullOrWhiteSpace(subject))
            {
                return null;
            }

            if (!Guid.TryParse(subject, out Guid userId) || userId == Guid.Empty)
            {
                return null;
            }

            return new UserId(userId);
        }
    }

    /// <summary>
    /// Interpreta el claim <c>sv</c> del token de la solicitud con la política de la aplicación: exactamente uno y
    /// entero no negativo; ausente solo dentro de la ventana de compatibilidad con tokens anteriores. Sin identidad
    /// autenticada no hay versión que acreditar.
    /// </summary>
    public SecurityVersionClaim SecurityVersion
    {
        get
        {
            ClaimsPrincipal? principal = httpContextAccessor.HttpContext?.User;

            if (principal?.Identity is not { IsAuthenticated: true })
            {
                return SecurityVersionClaim.Rejected;
            }

            string[] values = [.. principal.FindAll(SecurityVersionPolicy.ClaimName).Select(claim => claim.Value)];

            return SecurityVersionPolicy.Interpret(values, timeProvider.GetUtcNow().UtcDateTime);
        }
    }
}
