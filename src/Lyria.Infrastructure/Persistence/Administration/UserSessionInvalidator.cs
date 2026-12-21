using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Resultado de invalidar las sesiones de una cuenta.
/// </summary>
internal sealed record SessionInvalidation(int NewSecurityVersion, int RevokedRefreshTokens);

/// <summary>
/// Mecanismo ÚNICO que invalida las sesiones de una cuenta: sube su versión de seguridad (los access tokens
/// anteriores dejan de coincidir) y revoca todos sus refresh tokens vigentes. Es el único código que escribe
/// <c>User.SecurityVersion</c> (una prueba de arquitectura lo exige).
/// </summary>
/// <remarks>
/// Debe ejecutarse DENTRO de una transacción abierta por el llamador, de modo que el cambio de seguridad de la
/// cuenta (por ejemplo, la suspensión), la nueva versión, la revocación y el evento <c>SessionsRevoked</c> se
/// confirmen juntos o ninguno. El evento se agrega al contexto y se persiste con el siguiente <c>SaveChanges</c> del
/// llamador, de modo que si no puede escribirse la operación completa se revierte.
///
/// CONCURRENCIA. (1) El incremento es una sola sentencia atómica (<c>SET v = v + 1</c>): dos incrementos
/// concurrentes se serializan por el bloqueo de la fila y ninguno se pierde. (2) La versión se sube ANTES de
/// revocar los tokens, ambas sobre filas bloqueadas hasta el commit: un inicio de sesión o una rotación
/// concurrentes, cuya guarda también bloquea la fila del usuario, no pueden dejar un refresh token vigente
/// después de la invalidación (ver <c>AuthenticationSessionWriter</c>). (3) No usa <c>Lyria.AdminCapacity</c>:
/// la contención se limita a la fila del usuario afectado. Nada de esto se ha validado contra SQL Server real.
///
/// El límite del tipo: en <see cref="int.MaxValue"/> la sentencia no incrementa y se lanza una excepción (falla
/// cerrada: la operación se revierte); no hay desbordamiento ni vuelta a negativo.
/// </remarks>
internal sealed class UserSessionInvalidator(LyriaDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<SessionInvalidation> InvalidateAsync(
        UserId userId,
        UserId? actor,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "La invalidación de sesiones debe ejecutarse dentro de una transacción.");
        }

        // 1. Versión: incremento atómico y acotado.
        int incremented = await dbContext.Set<User>()
            .Where(user => user.Id == userId && user.SecurityVersion < int.MaxValue)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(user => user.SecurityVersion, user => user.SecurityVersion + 1),
                cancellationToken);

        if (incremented != 1)
        {
            throw new InvalidOperationException(
                "No se pudo incrementar la versión de seguridad: la cuenta no existe o alcanzó el límite.");
        }

        int newVersion = await dbContext.Set<User>()
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.SecurityVersion)
            .SingleAsync(cancellationToken);

        // 2. Refresh tokens: todos los vigentes. Usa el índice existente por UsuarioId.
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;

        int revoked = await dbContext.Set<UserRefreshToken>()
            .Where(token => token.UserId == userId && token.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.RevokedAtUtc, now),
                cancellationToken);

        // 3. Evento en la misma transacción (plantilla controlada: sin tokens, hashes ni credenciales).
        dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
            SecurityEventDraft.Create(
                SecurityEventTypes.SessionsRevoked,
                SecurityEventOutcome.Succeeded,
                actor,
                "User",
                userId.Value,
                detail: $"targetUser={userId.Value};version={newVersion};revoked={revoked}"),
            timeProvider));

        return new SessionInvalidation(newVersion, revoked);
    }
}
