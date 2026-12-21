using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailVerifications;
using Lyria.Domain.Users.UserRestrictions;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Repositories;

/// <summary>
/// Persiste el registro móvil (usuario, rol, restricciones alimenticias y verificación
/// de correo inicial) dentro de una única transacción explícita.
/// </summary>
/// <remarks>
/// La secuencia es BEGIN TRANSACTION → INSERT Usuarios → INSERT UsuarioRoles →
/// INSERT UsuarioRestricciones → INSERT UsuarioVerificacionesCorreo → COMMIT. Ante
/// cualquier fallo se ejecuta ROLLBACK y la excepción se propaga sin enmascararse: si la
/// verificación no puede crearse, tampoco quedan el usuario, su rol ni sus restricciones.
///
/// El correo con el código se envía fuera de esta operación, ya confirmada la
/// transacción: la conexión con el proveedor SMTP nunca se establece con una transacción
/// SQL abierta.
///
/// La operación se envuelve en la execution strategy del proveedor: hoy la estrategia
/// predeterminada de SQL Server no reintenta (no hay EnableRetryOnFailure configurado),
/// pero usarla es el patrón correcto para combinar reintentos con transacciones
/// manuales si algún día se habilitan.
/// </remarks>
internal sealed class MobileRegistrationWriter(
    LyriaDbContext dbContext,
    IAdministrativeLock administrativeLock)
    : IMobileRegistrationWriter
{
    public async Task RegisterAsync(
        User user,
        UserRole userRole,
        IReadOnlyCollection<UserRestriction> userRestrictions,
        UserEmailVerification emailVerification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userRestrictions);
        ArgumentNullException.ThrowIfNull(emailVerification);

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // Bloqueo compartido: los registros no se serializan entre sí, pero esperan a una
                // operación administrativa en curso (que lo toma en modo exclusivo) y viceversa.
                await AcquireSharedLockAsync(cancellationToken);

                // El rol que se asigna no puede contener permisos privilegiados. Se comprueba aquí,
                // en el punto de escritura y bajo el bloqueo, no solo al arrancar: todo permiso
                // almacenado es privilegiado, así que cualquier fila de RolPermisos lo descalifica.
                bool roleHasPrivileges = await dbContext.Set<RolePermission>()
                    .AnyAsync(rp => rp.RoleId == userRole.RoleId, cancellationToken);

                if (roleHasPrivileges)
                {
                    throw new MobileRegistrationUnavailableException();
                }

                await dbContext.Set<User>().AddAsync(user, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                await dbContext.Set<UserRole>().AddAsync(userRole, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                if (userRestrictions.Count > 0)
                {
                    await dbContext.Set<UserRestriction>()
                        .AddRangeAsync(userRestrictions, cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                await dbContext.Set<UserEmailVerification>()
                    .AddAsync(emailVerification, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private async Task AcquireSharedLockAsync(CancellationToken cancellationToken)
    {
        try
        {
            await administrativeLock.AcquireAsync(
                dbContext, AdministrativeLockMode.Shared, cancellationToken);
        }
        catch (AdministrativeLockException exception) when (exception.IsBusy)
        {
            // Una operación administrativa está en curso: el registro se rechaza sin crear nada.
            throw new MobileRegistrationUnavailableException(
                "El registro móvil no está disponible.", exception);
        }
    }
}
