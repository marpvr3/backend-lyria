using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;

namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// Lectura de las solicitudes de restablecimiento de contraseña de un usuario. Las consultas son siempre por usuario (nunca
/// por hash del código) y devuelven entidades SIN seguimiento: toda escritura pasa por <see cref="IPasswordResetWriter"/>.
/// </summary>
public interface IPasswordResetRequestRepository
{
    /// <summary>La solicitud ni usada ni revocada del usuario (como máximo una); puede estar vencida o agotada.</summary>
    Task<PasswordResetRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken);
}
