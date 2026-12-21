using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Authorization;

public sealed class RolePermissionConfigurationTests : IDisposable
{
    private static readonly DateTime CreatedAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static PermissionId SeededId(string code) =>
        PermissionCatalog.Find(code)!.Id!.Value;

    private async Task<RoleId> SeedRoleAsync()
    {
        var role = Role.Create(RoleId.New(), "Rol de prueba", null);

        await using var context = _fixture.CreateContext();
        context.Set<Role>().Add(role);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return role.Id;
    }

    private async Task AssociateAsync(RoleId roleId, PermissionId permissionId)
    {
        await using var context = _fixture.CreateContext();
        context.Set<RolePermission>().Add(
            RolePermission.Create(roleId, permissionId, CreatedAtUtc));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Table_ShouldBeNamedRolPermisos_WithACompositePrimaryKey()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(RolePermission))!;
        IKey key = entityType.FindPrimaryKey()!;

        Assert.Equal("RolPermisos", entityType.GetTableName());
        Assert.Equal("PK_RolPermisos", key.GetName());
        Assert.Equal(
            ["RolId", "PermisoId"],
            key.Properties.Select(p => p.GetColumnName()));
    }

    [Fact]
    public void ForeignKeys_AreRestrictiveAndNamedAfterTheConvention()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(RolePermission))!;
        IForeignKey[] foreignKeys = [.. entityType.GetForeignKeys()];

        IForeignKey roleFk = Assert.Single(
            foreignKeys, fk => fk.GetConstraintName() == "FK_RolPermisos_Roles_RolId");
        IForeignKey permissionFk = Assert.Single(
            foreignKeys, fk => fk.GetConstraintName() == "FK_RolPermisos_Permisos_PermisoId");

        Assert.Equal(DeleteBehavior.Restrict, roleFk.DeleteBehavior);
        Assert.Equal(DeleteBehavior.Restrict, permissionFk.DeleteBehavior);
        Assert.Contains(
            entityType.GetIndexes(),
            i => i.GetDatabaseName() == "IX_RolPermisos_PermisoId");
    }

    [Fact]
    public async Task Association_RoundTrips()
    {
        RoleId roleId = await SeedRoleAsync();
        PermissionId permissionId = SeededId(PermissionCodes.BranchesUpdate);

        await AssociateAsync(roleId, permissionId);

        await using var context = _fixture.CreateContext();
        RolePermission stored = await context.Set<RolePermission>()
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(roleId, stored.RoleId);
        Assert.Equal(permissionId, stored.PermissionId);
        Assert.Equal(CreatedAtUtc, stored.CreatedAtUtc);
    }

    [Fact]
    public async Task SameRole_CanHoldSeveralPermissions_AndAPermissionSeveralRoles()
    {
        RoleId first = await SeedRoleAsync();
        RoleId second = await SeedRoleAsync();

        await AssociateAsync(first, SeededId(PermissionCodes.BranchesUpdate));
        await AssociateAsync(first, SeededId(PermissionCodes.BranchesManageHours));
        await AssociateAsync(second, SeededId(PermissionCodes.BranchesUpdate));

        await using var context = _fixture.CreateContext();
        Assert.Equal(3, await context.Set<RolePermission>()
            .CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DuplicatePair_IsRejected()
    {
        RoleId roleId = await SeedRoleAsync();
        PermissionId permissionId = SeededId(PermissionCodes.BranchesUpdate);
        await AssociateAsync(roleId, permissionId);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => AssociateAsync(roleId, permissionId));
    }

    [Fact]
    public async Task Association_WithAnUnknownPermission_IsRejected()
    {
        RoleId roleId = await SeedRoleAsync();

        await Assert.ThrowsAsync<DbUpdateException>(
            () => AssociateAsync(roleId, PermissionId.New()));
    }

    [Fact]
    public async Task Association_WithAnUnknownRole_IsRejected()
    {
        await Assert.ThrowsAsync<DbUpdateException>(
            () => AssociateAsync(RoleId.New(), SeededId(PermissionCodes.BranchesUpdate)));
    }

    [Fact]
    public async Task DeletingARoleWithPermissions_IsRestricted()
    {
        RoleId roleId = await SeedRoleAsync();
        await AssociateAsync(roleId, SeededId(PermissionCodes.BranchesUpdate));

        await using var context = _fixture.CreateContext();
        Role role = await context.Set<Role>()
            .SingleAsync(r => r.Id == roleId, TestContext.Current.CancellationToken);
        context.Set<Role>().Remove(role);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeletingAPermissionAssignedToARole_IsRestricted()
    {
        RoleId roleId = await SeedRoleAsync();
        PermissionId permissionId = SeededId(PermissionCodes.BranchesUpdate);
        await AssociateAsync(roleId, permissionId);

        await using var context = _fixture.CreateContext();
        Permission permission = await context.Set<Permission>()
            .SingleAsync(p => p.Id == permissionId, TestContext.Current.CancellationToken);
        context.Set<Permission>().Remove(permission);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NewRoles_DoNotHavePermissions_AndExistingRolesAreNotAltered()
    {
        await SeedRoleAsync();

        await using var context = _fixture.CreateContext();

        Assert.Empty(await context.Set<RolePermission>()
            .ToListAsync(TestContext.Current.CancellationToken));
    }
}
