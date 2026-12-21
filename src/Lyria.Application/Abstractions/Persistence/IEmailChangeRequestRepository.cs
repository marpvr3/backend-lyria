using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Lectura de las solicitudes de cambio de correo de un usuario. Las consultas son siempre por usuario (nunca por hash del
/// código) y devuelven entidades SIN seguimiento: toda escritura pasa por <see cref="IEmailChangeWriter"/>.
/// </summary>
public interface IEmailChangeRequestRepository
{
    /// <summary>La solicitud ni usada ni revocada del usuario (como máximo una); puede estar vencida o agotada.</summary>
    Task<EmailChangeRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken);

    /// <summary>Fecha de creación de la última solicitud del usuario, de cualquier estado.</summary>
    Task<DateTime?> GetLastCreatedAtUtcAsync(UserId userId, CancellationToken cancellationToken);

    /// <summary>Solicitudes creadas por el usuario desde el instante indicado, de cualquier estado.</summary>
    Task<int> CountCreatedSinceAsync(UserId userId, DateTime sinceUtc, CancellationToken cancellationToken);
}
