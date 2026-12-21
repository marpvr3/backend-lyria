using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Authorization;

public sealed class UserRoleAuditPersistenceTests : IDisposable
{
    private static readonly DateTime AssignedAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private async Task<User> SeedUserAsync()
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", "hash", null, null, null);

        await using var context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user;
    }

    private async Task<Role> SeedRoleAsync()
    {
        var role = Role.Create(RoleId.New(), "Rol de prueba", null);

        await using var context = _fixture.CreateContext();
        context.Set<Role>().Add(role);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return role;
    }

    private async Task<UserRole> SaveAsync(UserRole userRole)
    {
        await using var context = _fixture.CreateContext();
        context.Set<UserRole>().Add(userRole);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return userRole;
    }

    // El índice único cubre usuario, rol, alcance, establecimiento y sede. Solo una asignación de
    // sede con establecimiento informado tiene las cinco columnas no nulas; las claves foráneas
    // hacia establecimientos y sedes se desactivan porque aquí solo se comprueba el índice.
    private async Task<UserRole> SaveBranchAssignmentAsync(
        UserId userId,
        RoleId roleId,
        EstablishmentId establishmentId,
        EstablishmentBranchId branchId)
    {
        await using var context = _fixture.CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            "PRAGMA foreign_keys = OFF;", TestContext.Current.CancellationToken);

        var userRole = UserRole.Assign(
            UserRoleId.New(), userId, roleId, ScopeType.Branch,
            establishmentId, branchId, AssignedAtUtc);

        context.Set<UserRole>().Add(userRole);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return userRole;
    }

    [Fact]
    public void AuditColumns_AreNullableAndNamedAfterTheConvention()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(UserRole))!;

        IProperty grantedBy = entityType.FindProperty(nameof(UserRole.GrantedByUserId))!;
        IProperty endedBy = entityType.FindProperty(nameof(UserRole.EndedByUserId))!;
        IProperty origin = entityType.FindProperty(nameof(UserRole.Origin))!;

        Assert.Equal("OtorgadoPorUsuarioId", grantedBy.GetColumnName());
        Assert.Equal("FinalizadoPorUsuarioId", endedBy.GetColumnName());
        Assert.Equal("OrigenAsignacion", origin.GetColumnName());
        Assert.True(grantedBy.IsNullable);
        Assert.True(endedBy.IsNullable);
        Assert.True(origin.IsNullable);
        Assert.Equal(20, origin.GetMaxLength());
        Assert.False(origin.IsUnicode());
    }

    [Fact]
    public void AuditForeignKeys_PointToUsers_AreOptionalAndRestrictive()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(UserRole))!;
        IForeignKey[] foreignKeys = [.. entityType.GetForeignKeys()];

        foreach (string name in new[]
        {
            "FK_UsuarioRoles_Usuarios_OtorgadoPorUsuarioId",
            "FK_UsuarioRoles_Usuarios_FinalizadoPorUsuarioId"
        })
        {
            IForeignKey foreignKey = Assert.Single(
                foreignKeys, fk => fk.GetConstraintName() == name);

            Assert.False(foreignKey.IsRequired);
            Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
        }
    }

    [Fact]
    public void CurrentAssignmentIndex_IsUniqueAndFilteredToActiveNonFinalizedRows()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(UserRole))!;

        IIndex index = Assert.Single(
            entityType.GetIndexes(), i => i.GetDatabaseName() == "UX_UsuarioRoles_Vigente");

        Assert.True(index.IsUnique);
        Assert.Equal(
            ["UsuarioId", "RolId", "AlcanceTipo", "EstablecimientoId", "SedeId"],
            index.Properties.Select(p => p.GetColumnName()));
        Assert.Equal(
            "[Activo] = 1 AND [FechaFinalizacion] IS NULL",
            index.GetFilter());
    }

    [Fact]
    public async Task HistoricalRows_ThatPredateTheAuditColumns_KeepUnknownValues()
    {
        User user = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        var userRoleId = Guid.NewGuid();

        // Fila con el esquema anterior: no menciona las columnas de auditoría.
        await using (var context = _fixture.CreateContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO UsuarioRoles
                    (UsuarioRolId, UsuarioId, RolId, AlcanceTipo, Activo, FechaAsignacion)
                VALUES
                    ({userRoleId}, {user.Id.Value}, {role.Id.Value}, 'Global', 1, {AssignedAtUtc})
                """,
                TestContext.Current.CancellationToken);
        }

        await using (var context = _fixture.CreateContext())
        {
            UserRole historical = await context.Set<UserRole>()
                .AsNoTracking()
                .SingleAsync(ur => ur.Id == new UserRoleId(userRoleId), TestContext.Current.CancellationToken);

            Assert.Null(historical.Origin);
            Assert.Null(historical.GrantedByUserId);
            Assert.Null(historical.EndedByUserId);
            Assert.True(historical.IsActive);
        }
    }

    [Fact]
    public async Task NewAssignments_RoundTripTheirAuditValues()
    {
        User administrator = await SeedUserAsync();
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();

        var administrative = UserRole.Assign(
            UserRoleId.New(), member.Id, role.Id, ScopeType.Global, null, null,
            AssignedAtUtc, UserRoleOrigin.Administrative, administrator.Id);
        await SaveAsync(administrative);

        await using var context = _fixture.CreateContext();
        UserRole stored = await context.Set<UserRole>()
            .AsNoTracking()
            .SingleAsync(ur => ur.Id == administrative.Id, TestContext.Current.CancellationToken);

        Assert.Equal(UserRoleOrigin.Administrative, stored.Origin);
        Assert.Equal(administrator.Id, stored.GrantedByUserId);
        Assert.Null(stored.EndedByUserId);

        string raw = await context.Database
            .SqlQuery<string>($"SELECT OrigenAsignacion AS Value FROM UsuarioRoles")
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Administrative", raw);
    }

    [Fact]
    public async Task RegistrationAssignment_StoresTheOriginWithoutAnAuthor()
    {
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();

        UserRole registration = await SaveAsync(UserRole.Assign(
            UserRoleId.New(), member.Id, role.Id, ScopeType.Global, null, null,
            AssignedAtUtc, UserRoleOrigin.Registration));

        await using var context = _fixture.CreateContext();
        UserRole stored = await context.Set<UserRole>()
            .AsNoTracking()
            .SingleAsync(ur => ur.Id == registration.Id, TestContext.Current.CancellationToken);

        Assert.Equal(UserRoleOrigin.Registration, stored.Origin);
        Assert.Null(stored.GrantedByUserId);
    }

    [Fact]
    public async Task FinalizedAssignment_StoresWhoEndedIt()
    {
        User administrator = await SeedUserAsync();
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        UserRole userRole = await SaveAsync(UserRole.Assign(
            UserRoleId.New(), member.Id, role.Id, ScopeType.Global, null, null, AssignedAtUtc));

        await using (var context = _fixture.CreateContext())
        {
            UserRole tracked = await context.Set<UserRole>()
                .SingleAsync(ur => ur.Id == userRole.Id, TestContext.Current.CancellationToken);
            tracked.Finalize(AssignedAtUtc.AddDays(1), administrator.Id);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var context = _fixture.CreateContext())
        {
            UserRole stored = await context.Set<UserRole>()
                .AsNoTracking()
                .SingleAsync(ur => ur.Id == userRole.Id, TestContext.Current.CancellationToken);

            Assert.Equal(administrator.Id, stored.EndedByUserId);
            Assert.Equal(AssignedAtUtc.AddDays(1), stored.EndedAtUtc);
            Assert.Null(stored.GrantedByUserId);
        }
    }

    [Fact]
    public async Task AuditColumns_RejectAnUnknownUser()
    {
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(UserRole.Assign(
            UserRoleId.New(), member.Id, role.Id, ScopeType.Global, null, null,
            AssignedAtUtc, UserRoleOrigin.Administrative, UserId.New())));
    }

    [Fact]
    public async Task CurrentAssignmentIndex_RejectsASecondCurrentAssignmentForTheSameScope()
    {
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();
        await SaveBranchAssignmentAsync(member.Id, role.Id, establishmentId, branchId);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            SaveBranchAssignmentAsync(member.Id, role.Id, establishmentId, branchId));
    }

    [Fact]
    public async Task CurrentAssignmentIndex_AllowsANewAssignment_AfterTheOldOneIsFinalized()
    {
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();
        UserRole first = await SaveBranchAssignmentAsync(
            member.Id, role.Id, establishmentId, branchId);

        await using (var context = _fixture.CreateContext())
        {
            UserRole tracked = await context.Set<UserRole>()
                .SingleAsync(ur => ur.Id == first.Id, TestContext.Current.CancellationToken);
            tracked.Finalize(AssignedAtUtc.AddDays(1));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await SaveBranchAssignmentAsync(member.Id, role.Id, establishmentId, branchId);

        await using var verify = _fixture.CreateContext();
        Assert.Equal(2, await verify.Set<UserRole>()
            .CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CurrentAssignmentIndex_AllowsANewAssignment_WhileTheOldOneIsDeactivated()
    {
        User member = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();
        UserRole first = await SaveBranchAssignmentAsync(
            member.Id, role.Id, establishmentId, branchId);

        await using (var context = _fixture.CreateContext())
        {
            UserRole tracked = await context.Set<UserRole>()
                .SingleAsync(ur => ur.Id == first.Id, TestContext.Current.CancellationToken);
            tracked.Deactivate();
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await SaveBranchAssignmentAsync(member.Id, role.Id, establishmentId, branchId);

        await using var verify = _fixture.CreateContext();
        Assert.Equal(2, await verify.Set<UserRole>()
            .CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CurrentAssignmentIndex_AllowsTheSameRoleInAnotherBranchOrForAnotherUser()
    {
        User member = await SeedUserAsync();
        User other = await SeedUserAsync();
        Role role = await SeedRoleAsync();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();

        await SaveBranchAssignmentAsync(member.Id, role.Id, establishmentId, branchId);
        await SaveBranchAssignmentAsync(
            member.Id, role.Id, establishmentId, EstablishmentBranchId.New());
        await SaveBranchAssignmentAsync(other.Id, role.Id, establishmentId, branchId);

        await using var verify = _fixture.CreateContext();
        Assert.Equal(3, await verify.Set<UserRole>()
            .CountAsync(TestContext.Current.CancellationToken));
    }
}
