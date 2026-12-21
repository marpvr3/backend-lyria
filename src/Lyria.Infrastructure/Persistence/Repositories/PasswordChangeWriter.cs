using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Confirma el cambio de contraseña propio dentro de una transacción explícita: nuevo hash, nueva versión de
/// seguridad, revocación de todos los refresh tokens y eventos de seguridad, todo o nada.
/// </summary>
/// <remarks>
/// Orden (el mismo que el resto de caminos de la cuenta): (1) <see cref="AccountSecurityGuard"/> sobre la fila del
/// usuario, condicionada a cuenta activa, versión del token y hash leído al verificar la contraseña actual; (2) nuevo
/// hash mediante el dominio; (3) <see cref="UserSessionInvalidator"/> (sube la versión, revoca todos los refresh
/// tokens y registra <c>SessionsRevoked</c>); (4) evento <c>PasswordChanged</c> en la misma transacción; (5)
/// <c>SaveChanges</c> y commit. Si cualquier paso falla (incluida la auditoría obligatoria) se revierte todo. Dos
/// cambios simultáneos verificados contra la misma contraseña anterior se serializan en la guarda: el segundo ve otro
/// hash y otra versión y no confirma. No usa <c>Lyria.AdminCapacity</c>. SQLite no demuestra la concurrencia real.
/// </remarks>
internal sealed class PasswordChangeWriter(
    LyriaDbContext dbContext,
    UserSessionInvalidator sessionInvalidator,
    TimeProvider timeProvider)
    : IPasswordChangeWriter
{
    public async Task<PasswordChangeOutcome> ChangeAsync(
        User user,
        string newPasswordHash,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrEmpty(newPasswordHash);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);

        // El hash que se verificó: la escritura efectiva solo procede si la fila sigue teniéndolo.
        string expectedPasswordHash = user.PasswordHash;
        UserId userId = user.Id;
        PasswordChangeOutcome outcome = PasswordChangeOutcome.Superseded;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (!await AccountSecurityGuard.TouchAsync(
                        dbContext, userId, expectedSecurityVersion, expectedPasswordHash, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                    outcome = PasswordChangeOutcome.Superseded;

                    return;
                }

                user.ChangePasswordHash(newPasswordHash);

                SessionInvalidation invalidation =
                    await sessionInvalidator.InvalidateAsync(userId, userId, cancellationToken);

                dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                    SecurityEventDraft.Create(
                        SecurityEventTypes.PasswordChanged,
                        SecurityEventOutcome.Succeeded,
                        userId,
                        "User",
                        userId.Value,
                        detail: $"sessionsRevoked={invalidation.RevokedRefreshTokens}"),
                    timeProvider));

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                outcome = PasswordChangeOutcome.Changed;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                throw;
            }
        });

        return outcome;
    }
}
