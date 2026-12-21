using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Coordinador de persistencia de la autenticación móvil. Confirma en una única
/// transacción las escrituras que deben quedar consistentes entre sí.
/// </summary>
/// <remarks>
/// No es un Unit of Work genérico: expone exactamente las tres operaciones de este
/// flujo y no cede control transaccional al resto de la aplicación. La transacción
/// vive completamente en Infrastructure, siguiendo el mismo patrón que
/// <see cref="IMobileRegistrationWriter"/>.
/// </remarks>
/// <summary>
/// Resultado de confirmar un inicio de sesión o una rotación.
/// </summary>
public enum SessionWriteOutcome
{
    /// <summary>La sesión se confirmó.</summary>
    Committed = 0,

    /// <summary>
    /// Entre la lectura y la confirmación la cuenta dejó de estar activa, su versión de seguridad avanzó o el refresh
    /// token presentado ya no estaba vigente (revocación masiva o rotación concurrente): no se confirmó nada.
    /// </summary>
    Superseded = 1
}

public interface IAuthenticationSessionWriter
{
    /// <summary>
    /// Confirma un inicio de sesión: la última conexión del usuario, el posible
    /// rehash de su contraseña y la creación de la sesión.
    /// </summary>
    /// <remarks>
    /// Si la creación de la sesión falla, la actualización del usuario tampoco queda
    /// confirmada.
    ///
    /// Dentro de la misma transacción se comprueba que la cuenta siga activa con la versión de seguridad que leyó el
    /// manejador (<c>user.SecurityVersion</c>): si una suspensión o invalidación concurrente se confirmó antes, no se
    /// crea la sesión y el resultado es <see cref="SessionWriteOutcome.Superseded"/>.
    /// </remarks>
    Task<SessionWriteOutcome> CompleteLoginAsync(
        User user,
        UserRefreshToken session,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirma la rotación de un refresh token: revocación de la sesión anterior y
    /// creación de la nueva.
    /// </summary>
    /// <remarks>
    /// Si la creación de la sesión nueva falla, la revocación de la anterior se
    /// revierte y el token previo conserva su estado original.
    ///
    /// La revocación del token presentado es condicional (solo si seguía vigente) y, tras insertar el nuevo, se
    /// comprueba que la cuenta siga activa con <paramref name="expectedSecurityVersion"/>: una revocación masiva o
    /// una suspensión concurrente nunca dejan un refresh token vigente. En esos casos no se confirma nada y el
    /// resultado es <see cref="SessionWriteOutcome.Superseded"/>.
    /// </remarks>
    Task<SessionWriteOutcome> RotateAsync(
        UserRefreshToken revokedSession,
        UserRefreshToken createdSession,
        int expectedSecurityVersion,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirma la revocación lógica de una sesión durante el cierre de sesión.
    /// </summary>
    /// <remarks>
    /// La fila se conserva como historial: solo se establece su fecha de revocación.
    /// </remarks>
    Task RevokeAsync(
        UserRefreshToken revokedSession,
        CancellationToken cancellationToken);
}
