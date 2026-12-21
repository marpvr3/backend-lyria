using Lyria.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Escritura de «guarda» sobre la fila del usuario, común al inicio de sesión, la rotación y el cambio de contraseña.
/// </summary>
/// <remarks>
/// No cambia ningún valor, pero toma el bloqueo de la fila y solo afecta una fila si la cuenta sigue activa con la
/// versión de seguridad esperada (y, cuando se indica, con el hash de contraseña esperado). Un <c>UPDATE</c> evalúa la
/// condición sobre el valor confirmado más reciente con cualquier nivel de aislamiento. Es la PRIMERA escritura de
/// cada transacción: todos los caminos toman primero la fila del usuario y después las de sus refresh tokens, así que
/// no hay ciclo de bloqueos. No usa <c>Lyria.AdminCapacity</c>. SQLite no demuestra estas garantías.
/// </remarks>
internal static class AccountSecurityGuard
{
    public static async Task<bool> TouchAsync(
        LyriaDbContext dbContext,
        UserId userId,
        int expectedSecurityVersion,
        string? expectedPasswordHash,
        CancellationToken cancellationToken)
    {
        IQueryable<User> account = dbContext.Set<User>()
            .Where(user => user.Id == userId
                           && user.Status == UserStatus.Active
                           && user.SecurityVersion == expectedSecurityVersion);

        if (expectedPasswordHash is not null)
        {
            account = account.Where(user => user.PasswordHash == expectedPasswordHash);
        }

        int touched = await account.ExecuteUpdateAsync(
            setters => setters.SetProperty(user => user.SecurityVersion, user => user.SecurityVersion),
            cancellationToken);

        return touched == 1;
    }
}
