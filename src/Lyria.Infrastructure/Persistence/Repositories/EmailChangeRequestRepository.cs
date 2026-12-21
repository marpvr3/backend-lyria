using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lectura de las solicitudes de cambio de correo. Devuelve entidades SIN seguimiento: las escrituras son condicionales y
/// pasan por <see cref="EmailChangeWriter"/>, de modo que una lectura obsoleta nunca puede sobrescribir su estado.
/// </summary>
internal sealed class EmailChangeRequestRepository(LyriaDbContext dbContext) : IEmailChangeRequestRepository
{
    public Task<EmailChangeRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
        dbContext.Set<EmailChangeRequest>()
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<DateTime?> GetLastCreatedAtUtcAsync(UserId userId, CancellationToken cancellationToken)
    {
        List<DateTime> latest = await dbContext.Set<EmailChangeRequest>()
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => r.CreatedAtUtc)
            .Take(1)
            .ToListAsync(cancellationToken);

        return latest.Count == 0 ? null : latest[0];
    }

    public Task<int> CountCreatedSinceAsync(UserId userId, DateTime sinceUtc, CancellationToken cancellationToken) =>
        dbContext.Set<EmailChangeRequest>()
            .AsNoTracking()
            .CountAsync(r => r.UserId == userId && r.CreatedAtUtc >= sinceUtc, cancellationToken);
}
