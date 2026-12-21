using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Ligadura del código al contexto del restablecimiento. Se calcula el HMAC (con el hasher y el secreto existentes de la
/// verificación de correo, sin secretos nuevos) sobre una cadena con separación de dominio que incluye el propósito, el
/// usuario, la solicitud concreta y el correo verificado de la cuenta: el mismo código de seis dígitos no es canjeable para
/// otro usuario, otra solicitud, otro correo, ni se confunde con un código de verificación de registro o de cambio de correo
/// (cuyos dominios son <c>email-change|…</c> y el código sin prefijo).
/// </summary>
public static class PasswordResetBinding
{
    public static string Bind(UserId userId, PasswordResetRequestId requestId, string normalizedEmail, string code) =>
        $"password-reset|{userId.Value:N}|{requestId.Value:N}|{normalizedEmail}|{code}";
}
