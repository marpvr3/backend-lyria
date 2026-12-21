using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Escrituras transaccionales del cambio de correo propio. Ninguna envía correo: el envío ocurre después, sin transacción
/// abierta.
/// </summary>
/// <remarks>
/// ORDEN DE BLOQUEO (el mismo que el resto de caminos de la cuenta): (1) <see cref="AccountSecurityGuard"/> sobre la fila
/// del usuario, condicionada a cuenta activa y a la versión que acredita el token; (2) filas de <c>CambiosCorreo</c>;
/// (3) <see cref="UserSessionInvalidator"/> (versión y refresh tokens). La guarda es la PRIMERA escritura, así que dos
/// confirmaciones o solicitudes de la misma cuenta se serializan en ella y la segunda ve otra versión y no confirma; dos
/// cuentas que compiten por el mismo correo se resuelven en el índice único de <c>Usuarios.Email</c> (la perdedora se
/// reporta como <see cref="EmailChangeConfirmationOutcome.EmailTaken"/>). El consumo de la solicitud es una sola
/// sentencia condicionada (no usada, no revocada, no vencida, con intentos y emitida bajo la versión esperada), así que el
/// código no puede consumirse dos veces. No usa <c>Lyria.AdminCapacity</c>. SQLite no demuestra la concurrencia real de
/// SQL Server: esas garantías siguen sin validar en un servidor real.
/// </remarks>
internal sealed class EmailChangeWriter(
    LyriaDbContext dbContext,
    UserSessionInvalidator sessionInvalidator,
    IEmailChangeDefaults defaults,
    TimeProvider timeProvider)
    : IEmailChangeWriter
{
    public async Task<EmailChangeRequestOutcome> RequestAsync(
        User user,
        EmailChangeRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);

        UserId userId = user.Id;
        EmailChangeRequestOutcome outcome = EmailChangeRequestOutcome.Superseded;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (!await AccountSecurityGuard.TouchAsync(dbContext, userId, expectedSecurityVersion, null, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                    outcome = EmailChangeRequestOutcome.Superseded;

                    return;
                }

                DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                // Límites persistidos DENTRO de la transacción y tras la guarda: la guarda tomó el bloqueo de la fila del
                // usuario, así que dos solicitudes de la misma cuenta no evalúan el conteo a la vez y el tope no se supera.
                if (await LimitReachedAsync(userId, now, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                    outcome = EmailChangeRequestOutcome.RateLimited;

                    return;
                }

                // Una nueva solicitud invalida las anteriores aún vigentes: no quedan solicitudes incompatibles.
                int revoked = await dbContext.Set<EmailChangeRequest>()
                    .Where(r => r.UserId == userId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);

                dbContext.Set<EmailChangeRequest>().Add(created);

                dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                    SecurityEventDraft.Create(
                        SecurityEventTypes.EmailChangeRequested,
                        SecurityEventOutcome.Succeeded,
                        userId,
                        "User",
                        userId.Value,
                        detail: $"previousRequestsRevoked={revoked}"),
                    timeProvider));

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                outcome = EmailChangeRequestOutcome.Created;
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

    public async Task<EmailChangeConfirmationOutcome> ConfirmAsync(
        User user,
        EmailChangeRequest request,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFailedAttempts);

        UserId userId = user.Id;
        string newEmail = request.NewEmail;
        EmailChangeRequestId requestId = request.Id;
        EmailChangeConfirmationOutcome outcome = EmailChangeConfirmationOutcome.Superseded;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // 1. Guarda de seguridad: cuenta activa y versión que acredita el token (y con la que se emitió la solicitud).
                if (!await AccountSecurityGuard.TouchAsync(dbContext, userId, expectedSecurityVersion, null, cancellationToken))
                {
                    await Abort(transaction, EmailChangeConfirmationOutcome.Superseded);

                    return;
                }

                // 2. Unicidad del nuevo correo en el momento de confirmar.
                if (await EmailInUseByAnotherAsync(userId, newEmail, cancellationToken))
                {
                    await Abort(transaction, EmailChangeConfirmationOutcome.EmailTaken);

                    return;
                }

                // 3. Cambio de correo mediante una operación explícita del dominio: el nuevo correo queda verificado.
                user.ConfirmEmailChange(newEmail);

                DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                // 4. Consumo de la solicitud: una sola sentencia condicionada. Si no afecta una fila, el código ya se
                //    consumió, se revocó, venció o agotó sus intentos: no se confirma nada.
                int consumed = await dbContext.Set<EmailChangeRequest>()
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
                    await Abort(transaction, EmailChangeConfirmationOutcome.RequestNoLongerValid);

                    return;
                }

                // 5. Invalidación de todas las sesiones (reutiliza el mecanismo común).
                SessionInvalidation invalidation =
                    await sessionInvalidator.InvalidateAsync(userId, userId, cancellationToken);

                // 6. Evento obligatorio en la misma transacción (sin correos, códigos ni hashes).
                dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                    SecurityEventDraft.Create(
                        SecurityEventTypes.EmailChanged,
                        SecurityEventOutcome.Succeeded,
                        userId,
                        "User",
                        userId.Value,
                        detail: $"sessionsRevoked={invalidation.RevokedRefreshTokens}"),
                    timeProvider));

                await dbContext.SaveChangesAsync(cancellationToken);

                // 7. Commit.
                await transaction.CommitAsync(cancellationToken);

                outcome = EmailChangeConfirmationOutcome.Changed;
            }
            catch (DbUpdateException) when (outcome != EmailChangeConfirmationOutcome.Changed)
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();

                // Posible carrera por el mismo correo: el índice único de Usuarios.Email dio la razón a la otra cuenta.
                if (await EmailInUseByAnotherAsync(userId, newEmail, cancellationToken))
                {
                    outcome = EmailChangeConfirmationOutcome.EmailTaken;

                    return;
                }

                throw;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                throw;
            }
        });

        return outcome;

        async Task Abort(IDbContextTransaction transaction, EmailChangeConfirmationOutcome reason)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            outcome = reason;
        }
    }

    public async Task RegisterFailedAttemptAsync(
        EmailChangeRequestId requestId,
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
                int incremented = await dbContext.Set<EmailChangeRequest>()
                    .Where(r => r.Id == requestId && r.UsedAtUtc == null && r.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(r => r.FailedAttempts, r => r.FailedAttempts + 1),
                        cancellationToken);

                if (incremented == 1)
                {
                    DateTime now = timeProvider.GetUtcNow().UtcDateTime;

                    // Al agotar los intentos la solicitud se revoca: pedir otra pasa a ser la única salida (y está limitada).
                    await dbContext.Set<EmailChangeRequest>()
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
        List<DateTime> latest = await dbContext.Set<EmailChangeRequest>()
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
        int recent = await dbContext.Set<EmailChangeRequest>()
            .AsNoTracking()
            .CountAsync(r => r.UserId == userId && r.CreatedAtUtc >= since, cancellationToken);

        return recent >= defaults.MaximumRequestsPerWindow;
    }

    private Task<bool> EmailInUseByAnotherAsync(UserId userId, string normalizedEmail, CancellationToken cancellationToken) =>
        dbContext.Set<User>()
            .AsNoTracking()
            .AnyAsync(u => u.Email == normalizedEmail && u.Id != userId, cancellationToken);
}
