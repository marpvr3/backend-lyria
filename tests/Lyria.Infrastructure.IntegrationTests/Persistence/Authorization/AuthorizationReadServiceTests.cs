using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.ReadServices;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Authorization;

public sealed class AuthorizationReadServiceTests : IDisposable
{
    private static readonly DateTime AssignedAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // --- Datos ---

    private async Task<UserId> SeedUserAsync(UserStatus status = UserStatus.Active)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", "hash", null, null, null);

        if (status != UserStatus.Unverified)
        {
            user.MarkEmailAsVerified();
            user.ChangeStatus(UserStatus.Active);
        }

        if (status is UserStatus.Suspended or UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Suspended);
        }

        if (status == UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Deleted);
        }

        await using var context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(Token);

        return user.Id;
    }

    private async Task<RoleId> SeedRoleAsync(bool isActive = true, params string[] permissionCodes)
    {
        var role = Role.Create(RoleId.New(), $"Rol {Guid.NewGuid():N}", null);

        if (!isActive)
        {
            role.Deactivate();
        }

        await using var context = _fixture.CreateContext();
        context.Set<Role>().Add(role);

        foreach (string code in permissionCodes)
        {
            context.Set<RolePermission>().Add(RolePermission.Create(
                role.Id, PermissionCatalog.Find(code)!.Id!.Value, AssignedAtUtc));
        }

        await context.SaveChangesAsync(Token);

        return role.Id;
    }

    private async Task<UserRoleId> AssignAsync(
        UserId userId,
        RoleId roleId,
        ScopeType scope = ScopeType.Global,
        EstablishmentId? establishmentId = null,
        EstablishmentBranchId? branchId = null)
    {
        var userRole = UserRole.Assign(
            UserRoleId.New(), userId, roleId, scope, establishmentId, branchId, AssignedAtUtc);

        await using var context = _fixture.CreateContext();

        // Las claves foráneas a establecimientos y sedes se desactivan: aquí solo se comprueba la
        // consulta de permisos, no la existencia de esos recursos.
        await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;", Token);
        context.Set<UserRole>().Add(userRole);
        await context.SaveChangesAsync(Token);

        return userRole.Id;
    }

    private async Task UpdateAssignmentAsync(UserRoleId id, Action<UserRole> change)
    {
        await using var context = _fixture.CreateContext();
        UserRole userRole = await context.Set<UserRole>().SingleAsync(ur => ur.Id == id, Token);
        change(userRole);
        await context.SaveChangesAsync(Token);
    }

    private async Task<UserPermissionGrants> ReadAsync(UserId userId)
    {
        await using var context = _fixture.CreateContext();
        var service = new AuthorizationReadService(context);

        return await service.GetUserGrantsAsync(userId, Token);
    }

    // --- Cuenta ---

    [Fact]
    public async Task AnActiveUser_WithAnActiveAssignment_ReturnsThePermissionsOfTheRole()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers, PermissionCodes.AdminAssignRoles);
        await AssignAsync(userId, roleId);

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.True(result.IsActive);
        Assert.Equal(
            [PermissionCodes.AdminAssignRoles, PermissionCodes.AdminManageUsers],
            result.Grants.Select(g => g.PermissionCode).Order(StringComparer.Ordinal));
        Assert.All(result.Grants, g => Assert.Equal(ScopeType.Global, g.ScopeType));
    }

    [Theory]
    [InlineData(UserStatus.Unverified)]
    [InlineData(UserStatus.Suspended)]
    [InlineData(UserStatus.Deleted)]
    public async Task ANonActiveUser_IsInactive_AndHasNoGrants_EvenWithAnActiveAssignment(UserStatus status)
    {
        UserId userId = await SeedUserAsync(status);
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);
        await AssignAsync(userId, roleId);

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.False(result.IsActive);
        Assert.Empty(result.Grants);
    }

    [Fact]
    public async Task AnUnknownUser_IsInactive_AndHasNoGrants()
    {
        UserPermissionGrants result = await ReadAsync(UserId.New());

        Assert.False(result.IsActive);
        Assert.Empty(result.Grants);
    }

    [Fact]
    public async Task AnActiveUserWithoutAssignments_IsActive_WithNoGrants()
    {
        UserId userId = await SeedUserAsync();

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.True(result.IsActive);
        Assert.Empty(result.Grants);
    }

    // --- Roles y asignaciones vigentes ---

    [Fact]
    public async Task AnInactiveRole_GrantsNothing()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(false, PermissionCodes.AdminManageUsers);
        await AssignAsync(userId, roleId);

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.True(result.IsActive);
        Assert.Empty(result.Grants);
    }

    [Fact]
    public async Task ADeactivatedAssignment_GrantsNothing()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);
        UserRoleId assignment = await AssignAsync(userId, roleId);
        await UpdateAssignmentAsync(assignment, ur => ur.Deactivate());

        Assert.Empty((await ReadAsync(userId)).Grants);
    }

    [Fact]
    public async Task AFinalizedAssignment_GrantsNothing()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);
        UserRoleId assignment = await AssignAsync(userId, roleId);
        await UpdateAssignmentAsync(assignment, ur => ur.Finalize(AssignedAtUtc.AddDays(1)));

        Assert.Empty((await ReadAsync(userId)).Grants);
    }

    [Fact]
    public async Task AnAssignmentThatIsActiveAndFinalizedAtTheSameTime_GrantsNothing()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);
        UserRoleId assignment = await AssignAsync(userId, roleId);

        // Estado incoherente que el dominio ya no permite crear, pero que puede existir en datos
        // históricos: Activo = 1 con FechaFinalizacion informada.
        await using (var context = _fixture.CreateContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE UsuarioRoles SET FechaFinalizacion = {AssignedAtUtc.AddDays(1)} WHERE UsuarioRolId = {assignment.Value}",
                Token);
        }

        await using (var context = _fixture.CreateContext())
        {
            UserRole stored = await context.Set<UserRole>().AsNoTracking()
                .SingleAsync(ur => ur.Id == assignment, Token);
            Assert.True(stored.IsActive);
            Assert.NotNull(stored.EndedAtUtc);
        }

        Assert.Empty((await ReadAsync(userId)).Grants);
    }

    // --- Varios roles, alcances y duplicados ---

    [Fact]
    public async Task PermissionsFromSeveralRoles_AreCombined()
    {
        UserId userId = await SeedUserAsync();
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageRoles));

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.Equal(
            [PermissionCodes.AdminManageRoles, PermissionCodes.AdminManageUsers],
            result.Grants.Select(g => g.PermissionCode).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task APermissionReachedThroughTwoRolesInTheSameScope_IsReturnedOnce()
    {
        UserId userId = await SeedUserAsync();
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.Single(result.Grants);
    }

    [Fact]
    public async Task ThePermissionOfAnAssignment_KeepsTheScopeOfThatAssignment()
    {
        UserId userId = await SeedUserAsync();
        var establishmentA = EstablishmentId.New();
        var establishmentB = EstablishmentId.New();
        var branch = EstablishmentBranchId.New();
        RoleId roleA = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);
        RoleId roleB = await SeedRoleAsync(true, PermissionCodes.BranchesManageHours);
        RoleId roleC = await SeedRoleAsync(true, PermissionCodes.BranchesManageImages);

        await AssignAsync(userId, roleA, ScopeType.Establishment, establishmentA);
        await AssignAsync(userId, roleB, ScopeType.Establishment, establishmentB);
        await AssignAsync(userId, roleC, ScopeType.Branch, establishmentA, branch);

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.Equal(3, result.Grants.Count);
        Assert.Contains(result.Grants, g =>
            g is { PermissionCode: PermissionCodes.BranchesUpdate, ScopeType: ScopeType.Establishment }
            && g.EstablishmentId == establishmentA && g.BranchId is null);
        Assert.Contains(result.Grants, g =>
            g is { PermissionCode: PermissionCodes.BranchesManageHours, ScopeType: ScopeType.Establishment }
            && g.EstablishmentId == establishmentB);
        Assert.Contains(result.Grants, g =>
            g is { PermissionCode: PermissionCodes.BranchesManageImages, ScopeType: ScopeType.Branch }
            && g.BranchId == branch && g.EstablishmentId == establishmentA);
    }

    [Fact]
    public async Task APermissionInTwoDifferentScopes_IsReturnedForEachScope()
    {
        UserId userId = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);
        await AssignAsync(userId, role, ScopeType.Establishment, EstablishmentId.New());
        await AssignAsync(userId, role, ScopeType.Establishment, EstablishmentId.New());

        Assert.Equal(2, (await ReadAsync(userId)).Grants.Count);
    }

    [Fact]
    public async Task ARoleWithoutPermissions_GrantsNothing()
    {
        UserId userId = await SeedUserAsync();
        await AssignAsync(userId, await SeedRoleAsync(true));

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.True(result.IsActive);
        Assert.Empty(result.Grants);
    }

    [Fact]
    public async Task BasePermissions_AreNeverReturned_BecauseTheyAreNotStored()
    {
        UserId userId = await SeedUserAsync();
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));

        UserPermissionGrants result = await ReadAsync(userId);

        Assert.DoesNotContain(result.Grants, g => g.PermissionCode.StartsWith("profiles:", StringComparison.Ordinal));
    }

    // --- Aislamiento y revocación ---

    [Fact]
    public async Task TheGrantsOfOtherUsers_AreNeverReturned()
    {
        UserId first = await SeedUserAsync();
        UserId second = await SeedUserAsync();
        await AssignAsync(first, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));

        Assert.Single((await ReadAsync(first)).Grants);
        Assert.Empty((await ReadAsync(second)).Grants);
    }

    [Fact]
    public async Task ANewRead_ReflectsARevocation_BecauseNothingIsCachedBetweenRequests()
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);
        UserRoleId assignment = await AssignAsync(userId, roleId);

        Assert.Single((await ReadAsync(userId)).Grants);

        await UpdateAssignmentAsync(assignment, ur => ur.Deactivate());

        Assert.Empty((await ReadAsync(userId)).Grants);
    }

    [Fact]
    public async Task ANewRead_ReflectsTheSuspensionOfTheAccount()
    {
        UserId userId = await SeedUserAsync();
        await AssignAsync(userId, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));
        Assert.True((await ReadAsync(userId)).IsActive);

        await using (var context = _fixture.CreateContext())
        {
            User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
            user.ChangeStatus(UserStatus.Suspended);
            await context.SaveChangesAsync(Token);
        }

        UserPermissionGrants after = await ReadAsync(userId);

        Assert.False(after.IsActive);
        Assert.Empty(after.Grants);
    }

    // --- Sede y establecimiento ---

    [Fact]
    public async Task TheEstablishmentOfABranch_IsResolved_AndAMissingBranchReturnsNull()
    {
        var categoryId = EstablishmentCategoryId.New();
        var establishmentId = EstablishmentId.New();
        var branch = EstablishmentBranch.Create(
            EstablishmentBranchId.New(), establishmentId, "Palermo", "Costa Rica",
            "5865", null, "Palermo", "Buenos Aires", "Buenos Aires", "C1414", "Argentina",
            -34.586m, -58.432m, null, null, null, "America/Argentina/Buenos_Aires");

        await using (var context = _fixture.CreateContext())
        {
            context.Set<EstablishmentCategory>().Add(
                EstablishmentCategory.Create(categoryId, "Restaurante", null, null, 1));
            context.Set<Establishment>().Add(Establishment.Create(
                establishmentId, categoryId, "Let It V", "let-it-v",
                "Vegano", "https://letitv.com", "@letitv", null, null, null));
            context.Set<EstablishmentBranch>().Add(branch);
            await context.SaveChangesAsync(Token);
        }

        await using var read = _fixture.CreateContext();
        var service = new AuthorizationReadService(read);

        Assert.Equal(establishmentId, await service.FindBranchEstablishmentIdAsync(branch.Id, Token));
        Assert.Null(await service.FindBranchEstablishmentIdAsync(EstablishmentBranchId.New(), Token));
    }

    // --- Traducción a SQL Server (sin abrir conexiones) ---

    [Fact]
    public async Task TheQuery_TranslatesToSqlServer_WithEveryEffectivenessFilter_AndNoRoleNames()
    {
        // ToQueryString genera el SQL sin abrir ninguna conexión.
        DbContextOptions<LyriaDbContext> options = new DbContextOptionsBuilder<LyriaDbContext>()
            .UseSqlServer("Server=sin-base-de-datos.invalid;Database=Aislada")
            .Options;

        await using var context = new LyriaDbContext(options, TimeProvider.System);
        var service = new AuthorizationReadService(context);

        string sql = service.EffectiveGrantsQuery(UserId.New()).ToQueryString();

        Assert.Contains("SELECT DISTINCT", sql, StringComparison.Ordinal);
        Assert.Contains("[Usuarios]", sql, StringComparison.Ordinal);
        Assert.Contains("[UsuarioRoles]", sql, StringComparison.Ordinal);
        Assert.Contains("[Roles]", sql, StringComparison.Ordinal);
        Assert.Contains("[RolPermisos]", sql, StringComparison.Ordinal);
        Assert.Contains("[Permisos]", sql, StringComparison.Ordinal);
        Assert.Contains("[Estado] = 'Active'", sql, StringComparison.Ordinal);
        Assert.Contains("[FechaFinalizacion] IS NULL", sql, StringComparison.Ordinal);
        Assert.Contains("[UsuarioId] = @", sql, StringComparison.Ordinal);

        // La autorización no usa nombres de roles.
        Assert.DoesNotContain("[Nombre]", sql, StringComparison.Ordinal);

        TestContext.Current.SendDiagnosticMessage(sql);
    }
}
