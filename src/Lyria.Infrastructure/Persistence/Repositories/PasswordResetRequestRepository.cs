using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lectura de las solicitudes de restablecimiento. Devuelve entidades SIN seguimiento: las escrituras son condicionales y
/// pasan por <see cref="PasswordResetWriter"/>, de modo que una lectura obsoleta nunca puede sobrescribir su estado.
/// </summary>
internal sealed class PasswordResetRequestRepository(LyriaDbContext dbContext) : IPasswordResetRequestRepository
{
    public Task<PasswordResetRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
        dbContext.Set<PasswordResetRequest>()
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
}
