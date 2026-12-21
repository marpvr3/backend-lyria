using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Escrituras transaccionales del restablecimiento de contraseña. Ninguna envía correo: el envío ocurre después, sin
/// transacción abierta.
/// </summary>
/// <remarks>
/// ORDEN DE BLOQUEO (el mismo que el resto de caminos de la cuenta): (1) <see cref="AccountSecurityGuard"/> sobre la fila
/// del usuario, condicionada a cuenta activa y a la versión de seguridad leída; (2) filas de <c>RestablecimientosContrasena</c>;
/// (3) <see cref="UserSessionInvalidator"/> (versión y refresh tokens). La guarda es la PRIMERA escritura, así que dos
/// confirmaciones o solicitudes de la misma cuenta se serializan en ella y la segunda ve otra versión (o, en la solicitud,
/// los límites ya contabilizados) y no escribe. Un cambio de contraseña, de correo, una suspensión u otro restablecimiento
/// simultáneos suben la versión y la guarda de este camino no afecta ninguna fila. El consumo de la solicitud es una sola
/// sentencia condicionada (no usada, no revocada, no vencida, con intentos y emitida bajo la versión esperada), así que el
/// código no puede consumirse dos veces. No usa <c>Lyria.AdminCapacity</c>. SQLite no demuestra la concurrencia real de SQL
/// Server: esas garantías siguen sin validar en un servidor real.
/// </remarks>
internal sealed class PasswordResetWriter(
    LyriaDbContext dbContext,
    UserSessionInvalidator sessionInvalidator,
    IPasswordResetDefaults defaults,
    TimeProvider timeProvider)
    : IPasswordResetWriter
{
    public async Task<PasswordResetRequestOutcome> RequestAsync(
        User user,
        PasswordResetRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);

        UserId userId = user.Id;
        PasswordResetRequestOutcome outcome = PasswordResetRequestOutcome.Superseded;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (!await AccountSecurityGuard.TouchAsync(dbContext, userId, expectedSecurityVersion, null, cancellationToken))
                {
                    await Abort(transaction, PasswordResetRequestOutcome.Superseded);

                    return;
                }

                DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                // Límites persistidos DENTRO de la transacción y tras la guarda: la guarda tomó el bloqueo de la fila del
                // usuario, así que dos solicitudes de la misma cuenta no evalúan el conteo a la vez y el tope no se supera.
                if (await LimitReachedAsync(userId, now, cancellationToken))
                {
                    await Abort(transaction, PasswordResetRequestOutcome.RateLimited);

                    return;
                }

                // Una nueva solicitud invalida las anteriores aún vigentes.
                int revoked = await dbContext.Set<PasswordResetRequest>()
                    .Where(r => r.UserId == userId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);

                dbContext.Set<PasswordResetRequest>().Add(created);

                dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                    SecurityEventDraft.Create(
                        SecurityEventTypes.PasswordResetRequested,
                        SecurityEventOutcome.Succeeded,
                        userId,
                        "User",
                        userId.Value,
                        detail: $"previousRequestsRevoked={revoked}"),
                    timeProvider));

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                outcome = PasswordResetRequestOutcome.Created;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                throw;
            }
        });

        return outcome;

        async Task Abort(IDbContextTransaction transaction, PasswordResetRequestOutcome reason)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            outcome = reason;
        }
    }

    public async Task<PasswordResetConfirmationOutcome> ConfirmAsync(
        User user,
        PasswordResetRequest request,
        string newPasswordHash,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(newPasswordHash);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFailedAttempts);

        UserId userId = user.Id;
        PasswordResetRequestId requestId = request.Id;
        PasswordResetConfirmationOutcome outcome = PasswordResetConfirmationOutcome.Superseded;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // 1. Guarda de seguridad: cuenta activa y versión con la que se emitió la solicitud.
                if (!await AccountSecurityGuard.TouchAsync(dbContext, userId, expectedSecurityVersion, null, cancellationToken))
                {
                    await Abort(transaction, PasswordResetConfirmationOutcome.Superseded);

                    return;
                }

                DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                // 2. Consumo de la solicitud: una sola sentencia condicionada. Si no afecta una fila, el código ya se
                //    consumió, se revocó, venció o agotó sus intentos: no se cambia nada.
                int consumed = await dbContext.Set<PasswordResetRequest>()
                    .Where(r => r.Id == requestId
                                && r.UserId == userId
                                && r.UsedAtUtc == null
                                && r.RevokedAtUtc == null
                                && r.ExpiresAtUtc > now
                                && r.FailedAttempts < maximumFailedAttempts
                                && r.SecurityVersion == expectedSecurityVersion)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.UsedAtUtc, now), cancellationToken);

                if (consumed != 1)
                {
                    await Abort(transaction, PasswordResetConfirmationOutcome.RequestNoLongerValid);

                    return;
                }

                // 3. Las demás solicitudes de recuperación pendientes dejan de servir (el índice único filtrado ya
                //    garantiza que no hay otra vigente; esto es defensa explícita y no depende de ese índice).
                await dbContext.Set<PasswordResetRequest>()
                    .Where(r => r.UserId == userId && r.Id != requestId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);

                // 4. Nuevo hash mediante una operación explícita del dominio.
                user.ChangePasswordHash(newPasswordHash);

                // 5. Invalidación de todas las sesiones (sube la versión y revoca todos los refresh tokens). Es el ÚNICO
                //    camino que modifica la versión; no se actualiza el hash sin pasar por él.
                SessionInvalidation invalidation =
                    await sessionInvalidator.InvalidateAsync(userId, userId, cancellationToken);

                // 6. Evento obligatorio en la misma transacción (sin correos, códigos, hashes ni contraseñas).
                dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                    SecurityEventDraft.Create(
                        SecurityEventTypes.PasswordReset,
                        SecurityEventOutcome.Succeeded,
                        userId,
                        "User",
                        userId.Value,
                        detail: $"sessionsRevoked={invalidation.RevokedRefreshTokens}"),
                    timeProvider));

                await dbContext.SaveChangesAsync(cancellationToken);

                // 7. Commit.
                await transaction.CommitAsync(cancellationToken);

                outcome = PasswordResetConfirmationOutcome.Reset;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                throw;
            }
        });

        return outcome;

        async Task Abort(IDbContextTransaction transaction, PasswordResetConfirmationOutcome reason)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            outcome = reason;
        }
    }

    public async Task RegisterFailedAttemptAsync(
        PasswordResetRequestId requestId,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFailedAttempts);

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // Incremento atómico en la base de datos: ningún intento concurrente se pierde.
                int incremented = await dbContext.Set<PasswordResetRequest>()
                    .Where(r => r.Id == requestId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(r => r.FailedAttempts, r => r.FailedAttempts + 1),
                        cancellationToken);

                if (incremented == 1)
                {
                    DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                    // Al agotar los intentos la solicitud se revoca: pedir otra pasa a ser la única salida (y está limitada).
                    await dbContext.Set<PasswordResetRequest>()
                        .Where(r => r.Id == requestId
                                    && r.UsedAtUtc == null
                                    && r.RevokedAtUtc == null
                                    && r.FailedAttempts >= maximumFailedAttempts)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private async Task<bool> LimitReachedAsync(UserId userId, DateTime now, CancellationToken cancellationToken)
    {
        List<DateTime> latest = await dbContext.Set<PasswordResetRequest>()
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => r.CreatedAtUtc)
            .Take(1)
            .ToListAsync(cancellationToken);

        if (latest.Count == 1 && now < latest[0].AddSeconds(defaults.RequestCooldownSeconds))
        {
            return true;
        }

        DateTime since = now.AddHours(-defaults.RequestWindowHours);
        int recent = await dbContext.Set<PasswordResetRequest>()
            .AsNoTracking()
            .CountAsync(r => r.UserId == userId && r.CreatedAtUtc >= since, cancellationToken);

        return recent >= defaults.MaximumRequestsPerWindow;
    }
}
