using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.ReadServices;

internal sealed class AuthorizationReadService(LyriaDbContext dbContext)
    : IAuthorizationReadService
{
    public async Task<UserPermissionGrants> GetUserGrantsAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        List<GrantRow> rows =
            await EffectiveGrantsQuery(userId).ToListAsync(cancellationToken);

        // La consulta solo devuelve filas de usuarios activos: si hay concesiones, la cuenta está
        // activa y no hace falta otra lectura.
        if (rows.Count > 0)
        {
            // La versión de seguridad viaja en la misma consulta: no hay lectura adicional.
            return new UserPermissionGrants(
                true,
                [.. rows.Select(row => row.Grant)],
                rows[0].SecurityVersion);
        }

        int? version = await dbContext.Set<User>()
            .AsNoTracking()
            .Where(user => user.Id == userId && user.Status == UserStatus.Active)
            .Select(user => (int?)user.SecurityVersion)
            .FirstOrDefaultAsync(cancellationToken);

        return version is { } current ? new UserPermissionGrants(true, [], current) : UserPermissionGrants.None;
    }

    public async Task<EstablishmentId?> FindBranchEstablishmentIdAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken)
    {
        var row = await dbContext.Set<EstablishmentBranch>()
            .AsNoTracking()
            .Where(branch => branch.Id == branchId)
            .Select(branch => new { branch.EstablishmentId })
            .FirstOrDefaultAsync(cancellationToken);

        return row?.EstablishmentId;
    }

    /// <summary>
    /// Permisos efectivos del usuario: cuenta activa, asignaciones activas y no finalizadas,
    /// roles activos y los permisos de esos roles, cada uno con el alcance de la asignación que
    /// lo concede. Es interno para poder comprobar el SQL que genera cada proveedor sin ejecutarlo.
    /// </summary>
    internal IQueryable<GrantRow> EffectiveGrantsQuery(UserId userId) =>
        (from user in dbContext.Set<User>().AsNoTracking()
         join assignment in dbContext.Set<UserRole>().AsNoTracking()
             on user.Id equals assignment.UserId
         join role in dbContext.Set<Role>().AsNoTracking()
             on assignment.RoleId equals role.Id
         join rolePermission in dbContext.Set<RolePermission>().AsNoTracking()
             on role.Id equals rolePermission.RoleId
         join permission in dbContext.Set<Permission>().AsNoTracking()
             on rolePermission.PermissionId equals permission.Id
         where user.Id == userId
               && user.Status == UserStatus.Active
               && assignment.IsActive
               && assignment.EndedAtUtc == null
               && role.IsActive
         select new GrantRow(
             permission.Code,
             assignment.ScopeType,
             assignment.EstablishmentId,
             assignment.BranchId,
             user.SecurityVersion))
        .Distinct();
}

/// <summary>Una concesion efectiva y la version de seguridad de la cuenta (la misma en todas las filas).</summary>
internal sealed record GrantRow(
    string PermissionCode,
    ScopeType ScopeType,
    EstablishmentId? EstablishmentId,
    EstablishmentBranchId? BranchId,
    int SecurityVersion)
{
    public PermissionGrant Grant => new(PermissionCode, ScopeType, EstablishmentId, BranchId);
}
