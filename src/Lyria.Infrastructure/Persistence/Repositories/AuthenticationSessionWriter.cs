using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Confirma las escrituras de la autenticación móvil dentro de una transacción explícita.
/// </summary>
/// <remarks>
/// Sigue el mismo patrón que <see cref="MobileRegistrationWriter"/>: la operación se
/// envuelve en la execution strategy del proveedor, que es la forma correcta de
/// combinar transacciones manuales con reintentos si algún día se habilita
/// <c>EnableRetryOnFailure</c>. Hoy la estrategia predeterminada de SQL Server no
/// reintenta.
///
/// La transacción vive completamente en Infrastructure: ningún repositorio abre la
/// suya y Application nunca controla el commit.
///
/// COORDINACIÓN CON LA INVALIDACIÓN DE SESIONES (entrega 8.2.1). Un inicio de sesión o una rotación
/// empiezan por una escritura de «guarda» sobre la fila del usuario
/// (<see cref="TouchCurrentAccountAsync"/>): un <c>UPDATE</c> condicionado a que la cuenta siga activa con la
/// versión de seguridad leída. Un <c>UPDATE</c> toma el bloqueo de la fila y evalúa la condición sobre el valor
/// confirmado más reciente con cualquier nivel de aislamiento (a diferencia de un <c>SELECT</c>, que con
/// aislamiento por instantáneas leería la versión antigua). Como <see cref="UserSessionInvalidator"/> sube la
/// versión PRIMERO y revoca los refresh tokens DESPUÉS, sobre la misma fila de usuario:
/// <list type="bullet">
/// <item>si la invalidación se confirmó antes, la guarda no afecta ninguna fila y no se crea la sesión;</item>
/// <item>si la guarda se adelantó, la invalidación espera a que esta transacción confirme y luego revoca también
/// el token nuevo.</item>
/// </list>
/// No usa el bloqueo global <c>Lyria.AdminCapacity</c>: la contención se limita a la fila del propio usuario.
/// SQLite no demuestra estas garantías de concurrencia; falta validarlas contra SQL Server real.
/// </remarks>
internal sealed class AuthenticationSessionWriter(LyriaDbContext dbContext)
    : IAuthenticationSessionWriter
{
    public Task<SessionWriteOutcome> CompleteLoginAsync(
        User user,
        UserRefreshToken session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(session);

        // El usuario ya está bajo seguimiento con la última conexión —y, si procedía, el
        // hash regenerado— aplicados. Ambas escrituras se confirman con la sesión o
        // ninguna queda confirmada.
        return ExecuteInTransactionAsync(
            async () =>
            {
                if (!await TouchCurrentAccountAsync(user.Id, user.SecurityVersion, cancellationToken))
                {
                    return SessionWriteOutcome.Superseded;
                }

                await dbContext.Set<UserRefreshToken>()
                    .AddAsync(session, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                return SessionWriteOutcome.Committed;
            },
            cancellationToken);
    }

    public Task<SessionWriteOutcome> RotateAsync(
        UserRefreshToken revokedSession,
        UserRefreshToken createdSession,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revokedSession);
        ArgumentNullException.ThrowIfNull(createdSession);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSecurityVersion);

        return ExecuteInTransactionAsync(
            async () =>
            {
                if (!await TouchCurrentAccountAsync(createdSession.UserId, expectedSecurityVersion, cancellationToken))
                {
                    return SessionWriteOutcome.Superseded;
                }

                // Revocación CONDICIONAL del token presentado: solo si seguía vigente. Si una revocación masiva o
                // una rotación concurrente se adelantó, no se afecta ninguna fila y no se crea el token nuevo.
                DateTime revokedAtUtc = revokedSession.RevokedAtUtc
                    ?? throw new InvalidOperationException("La sesión que se rota debe estar revocada.");

                int revoked = await dbContext.Set<UserRefreshToken>()
                    .Where(token => token.Id == revokedSession.Id && token.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(token => token.RevokedAtUtc, revokedAtUtc),
                        cancellationToken);

                if (revoked != 1)
                {
                    return SessionWriteOutcome.Superseded;
                }

                // La revocación ya se escribió: el seguimiento no debe volver a escribirla.
                dbContext.Entry(revokedSession).State = EntityState.Unchanged;

                await dbContext.Set<UserRefreshToken>()
                    .AddAsync(createdSession, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                return SessionWriteOutcome.Committed;
            },
            cancellationToken);
    }

    public async Task RevokeAsync(
        UserRefreshToken revokedSession,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revokedSession);

        // Revocación lógica: la fila se conserva y solo se establece FechaRevocacion.
        await ExecuteInTransactionAsync(
            async () =>
            {
                await dbContext.SaveChangesAsync(cancellationToken);

                return SessionWriteOutcome.Committed;
            },
            cancellationToken);
    }

    /// <summary>
    /// Escritura de guarda sobre la fila del usuario: no cambia ningún valor, pero toma el bloqueo de la fila y
    /// solo afecta una fila si la cuenta sigue activa con la versión de seguridad esperada.
    /// </summary>
    private async Task<bool> TouchCurrentAccountAsync(
        UserId userId,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        return await AccountSecurityGuard.TouchAsync(
            dbContext, userId, expectedSecurityVersion, expectedPasswordHash: null, cancellationToken);
    }

    private async Task<SessionWriteOutcome> ExecuteInTransactionAsync(
        Func<Task<SessionWriteOutcome>> operation,
        CancellationToken cancellationToken)
    {
        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();
        SessionWriteOutcome outcome = SessionWriteOutcome.Committed;

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                outcome = await operation();

                if (outcome == SessionWriteOutcome.Committed)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    await transaction.RollbackAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });

        return outcome;
    }
}
