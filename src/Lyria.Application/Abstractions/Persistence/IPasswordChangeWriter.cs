using Lyria.Domain.Users;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Resultado de confirmar un cambio de contraseña propio.
/// </summary>
public enum PasswordChangeOutcome
{
    /// <summary>La contraseña cambió y las sesiones anteriores quedaron invalidadas.</summary>
    Changed = 0,

    /// <summary>
    /// Entre la verificación de la contraseña actual y la confirmación la cuenta dejó de estar activa, su versión
    /// de seguridad avanzó o su hash cambió (otro cambio de contraseña o un rehash): no se confirmó nada.
    /// </summary>
    Superseded = 1
}

/// <summary>
/// Confirma el cambio de contraseña propio como una sola unidad atómica: nuevo hash, nueva versión de seguridad,
/// revocación de todos los refresh tokens y eventos de seguridad obligatorios.
/// </summary>
/// <remarks>
/// El hash esperado es el que tenía <c>user</c> cuando se verificó la contraseña actual; la versión esperada es la
/// que acredita el access token de la solicitud. Ambos condicionan la escritura efectiva, de modo que una
/// verificación basada en una lectura obsoleta no puede autorizar el cambio. La invalidación de sesiones reutiliza
/// el mecanismo común de la entrega 8.2.1: ningún otro camino modifica la versión.
/// </remarks>
public interface IPasswordChangeWriter
{
    Task<PasswordChangeOutcome> ChangeAsync(
        User user,
        string newPasswordHash,
        int expectedSecurityVersion,
        CancellationToken cancellationToken);
}
