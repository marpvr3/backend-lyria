using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Cuenta los administradores efectivos: usuarios activos con asignaciones Global vigentes de
/// roles activos cuya unión de permisos incluye los tres permisos administrativos. La unión se
/// hace por usuario, de modo que los permisos pueden provenir de roles distintos.
/// </summary>
internal static class AdministratorCapacityQuery
{
    internal static IQueryable<AdministratorPermissionRow> Rows(LyriaDbContext dbContext)
    {
        string[] codes = [.. AdministratorCapacityRules.RequiredPermissionCodes];

        return (from user in dbContext.Set<User>().AsNoTracking()
                join assignment in dbContext.Set<UserRole>().AsNoTracking()
                    on user.Id equals assignment.UserId
                join role in dbContext.Set<Role>().AsNoTracking()
                    on assignment.RoleId equals role.Id
                join rolePermission in dbContext.Set<RolePermission>().AsNoTracking()
                    on role.Id equals rolePermission.RoleId
                join permission in dbContext.Set<Permission>().AsNoTracking()
                    on rolePermission.PermissionId equals permission.Id
                where user.Status == UserStatus.Active
                      && assignment.IsActive
                      && assignment.EndedAtUtc == null
                      && assignment.ScopeType == ScopeType.Global
                      && role.IsActive
                      && codes.Contains(permission.Code)
                select new AdministratorPermissionRow(user.Id, permission.Code))
            .Distinct();
    }

    public static async Task<int> CountAsync(LyriaDbContext dbContext, CancellationToken cancellationToken)
    {
        List<AdministratorPermissionRow> rows = await Rows(dbContext).ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.UserId)
            .Count(group => AdministratorCapacityRules.IsEffectiveAdministrator(
                isAccountActive: true,
                [.. group.Select(row => new PermissionGrant(row.Code, ScopeType.Global, null, null))]));
    }
}

/// <summary>Fila de la consulta de capacidad: un permiso administrativo Global de un usuario activo.</summary>
internal sealed record AdministratorPermissionRow(UserId UserId, string Code);
