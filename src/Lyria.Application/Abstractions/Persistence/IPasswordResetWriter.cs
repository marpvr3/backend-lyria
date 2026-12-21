using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>Resultado de registrar una solicitud de restablecimiento.</summary>
public enum PasswordResetRequestOutcome
{
    /// <summary>La solicitud quedó registrada y las anteriores, revocadas.</summary>
    Created = 0,

    /// <summary>La cuenta dejó de estar activa o su versión de seguridad avanzó: no se registró nada.</summary>
    Superseded = 1,

    /// <summary>El intervalo mínimo o el tope por ventana ya se alcanzó (evaluado dentro de la transacción): no se registró nada.</summary>
    RateLimited = 2
}

/// <summary>Resultado de confirmar un restablecimiento.</summary>
public enum PasswordResetConfirmationOutcome
{
    /// <summary>La contraseña cambió y las sesiones anteriores se invalidaron.</summary>
    Reset = 0,

    /// <summary>La cuenta dejó de estar activa o su versión de seguridad avanzó: no se confirmó nada.</summary>
    Superseded = 1,

    /// <summary>La solicitud ya se consumió, se revocó, venció o agotó sus intentos entre la lectura y la escritura.</summary>
    RequestNoLongerValid = 2
}

/// <summary>
/// Escrituras transaccionales del restablecimiento de contraseña. Ninguna envía correo: el envío ocurre después, sin
/// transacción abierta. Toda escritura comienza con la guarda de seguridad de la cuenta (fila del usuario) y nunca usa
/// <c>Lyria.AdminCapacity</c>.
/// </summary>
public interface IPasswordResetWriter
{
    /// <summary>
    /// Registra la solicitud: guarda de cuenta (activa y versión esperada), límites persistidos (serializados por la
    /// guarda), revocación de las solicitudes vigentes anteriores, inserción de la nueva y evento
    /// <c>PasswordResetRequested</c>, todo o nada.
    /// </summary>
    Task<PasswordResetRequestOutcome> RequestAsync(
        User user,
        PasswordResetRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirma el restablecimiento: guarda de cuenta, nuevo hash mediante el dominio, consumo de la solicitud, revocación
    /// de las demás, invalidación de sesiones y eventos obligatorios, todo o nada.
    /// </summary>
    Task<PasswordResetConfirmationOutcome> ConfirmAsync(
        User user,
        PasswordResetRequest request,
        string newPasswordHash,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken);

    /// <summary>
    /// Contabiliza un intento fallido de forma atómica y PERSISTENTE (independiente de la denegación) y revoca la
    /// solicitud al agotar los intentos.
    /// </summary>
    Task RegisterFailedAttemptAsync(
        PasswordResetRequestId requestId,
        int maximumFailedAttempts,
        CancellationToken cancellationToken);
}
