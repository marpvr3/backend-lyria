using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

/// <summary>
/// Ligadura del código al contexto del cambio. Se calcula el HMAC (con el hasher y el secreto existentes de la verificación
/// de correo, sin secretos nuevos) sobre una cadena con separación de dominio que incluye el usuario y el NUEVO correo:
/// el mismo código de seis dígitos no es canjeable para otro usuario ni para otro correo, ni se confunde con un código de
/// verificación de registro. Incluye además el identificador de la solicitud: el código solo es canjeable contra la solicitud
/// concreta para la que se emitió, no contra otra solicitud del mismo usuario y correo (el hash almacenado ya difería por
/// estar en otra fila, pero ahora tampoco coincidiría si se copiara).
/// </summary>
public static class EmailChangeBinding
{
    public static string Bind(UserId userId, EmailChangeRequestId requestId, string normalizedNewEmail, string code) =>
        $"email-change|{userId.Value:N}|{requestId.Value:N}|{normalizedNewEmail}|{code}";

    /// <summary>Enmascara el correo para el aviso al correo anterior: conserva la inicial y el dominio.</summary>
    public static string Mask(string email)
    {
        int at = email.IndexOf('@', StringComparison.Ordinal);

        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }
}
