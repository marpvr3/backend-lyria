using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>Resultado de registrar una solicitud de cambio de correo.</summary>
public enum EmailChangeRequestOutcome
{
    /// <summary>La solicitud quedó registrada y las anteriores, revocadas.</summary>
    Created = 0,

    /// <summary>La cuenta dejó de estar activa o su versión de seguridad avanzó: no se registró nada.</summary>
    Superseded = 1,

    /// <summary>
    /// El intervalo mínimo o el tope de solicitudes por ventana de la cuenta ya se alcanzó (evaluado DENTRO de la
    /// transacción, tras la guarda de cuenta): no se registró nada.
    /// </summary>
    RateLimited = 2
}

/// <summary>Resultado de confirmar un cambio de correo.</summary>
public enum EmailChangeConfirmationOutcome
{
    /// <summary>El correo cambió, quedó verificado y las sesiones anteriores se invalidaron.</summary>
    Changed = 0,

    /// <summary>La cuenta dejó de estar activa o su versión de seguridad avanzó: no se confirmó nada.</summary>
    Superseded = 1,

    /// <summary>Otra cuenta ya usa el nuevo correo: no se confirmó nada y la solicitud sigue sin consumirse.</summary>
    EmailTaken = 2,

    /// <summary>La solicitud ya se consumió, se revocó, venció o agotó sus intentos entre la lectura y la escritura.</summary>
    RequestNoLongerValid = 3
}

/// <summary>
/// Escrituras transaccionales del cambio de correo propio. Ninguna envía correo: el envío ocurre después, sin
/// transacción abierta. Toda escritura comienza con la guarda de seguridad de la cuenta (fila del usuario) y nunca usa
/// <c>Lyria.AdminCapacity</c>.
/// </summary>
public interface IEmailChangeWriter
{
    /// <summary>
    /// Registra la solicitud: guarda de cuenta (activa y versión esperada), comprobación de los límites persistidos
    /// (intervalo mínimo y tope por ventana, ya serializados por la guarda), revocación de las solicitudes vigentes
    /// anteriores, inserción de la nueva y evento <c>EmailChangeRequested</c>, todo o nada.
    /// </summary>
    Task<EmailChangeRequestOutcome> RequestAsync(
        User user,
        EmailChangeRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirma el cambio: guarda de cuenta, unicidad del nuevo correo, cambio de correo verificado en el dominio,
    /// consumo de la solicitud, invalidación de sesiones y eventos obligatorios, todo o nada.
    /// </summary>
    Task<EmailChangeConfirmationOutcome> ConfirmAsync(
        User user,
        EmailChangeRequest request,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken);

    /// <summary>
    /// Contabiliza un intento fallido de forma atómica y PERSISTENTE (independiente de la denegación) y revoca la
    /// solicitud al agotar los intentos.
    /// </summary>
    Task RegisterFailedAttemptAsync(
        EmailChangeRequestId requestId,
        int maximumFailedAttempts,
        CancellationToken cancellationToken);
}
