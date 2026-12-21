using Lyria.Domain.Restrictions;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailVerifications;
using Lyria.Domain.Users.UserRestrictions;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.IntegrationTests.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.MobileRegistrations;

/// <summary>
/// Verifica la atomicidad real del registro móvil sobre el proveedor relacional
/// utilizado en pruebas (SQLite). No se usa EF Core InMemory: no soporta
/// transacciones ni claves foráneas.
/// </summary>
public sealed class MobileRegistrationWriterTests : IDisposable
{
    private static readonly DateTime UtcNow =
        new(2026, 8, 3, 10, 30, 0, DateTimeKind.Utc);

    private const string PasswordHash = "AQAAAAIAAYagAAAAEHashSimuladoDePruebas==";

    private readonly SqliteFixture _fixture = new();

    private RoleId SeedRole()
    {
        var role = Role.Create(RoleId.New(), "Usuario", null);

        using var context = _fixture.CreateContext();
        context.Set<Role>().Add(role);
        context.SaveChanges();

        return role.Id;
    }

    private RestrictionId SeedRestriction()
    {
        var restriction = Restriction.Create(
            RestrictionId.New(), $"R-{Guid.NewGuid():N}", null);

        using var context = _fixture.CreateContext();
        context.Set<Restriction>().Add(restriction);
        context.SaveChanges();

        return restriction.Id;
    }

    private static User NewUser(UserId userId) =>
        User.Create(
            userId, "Andres", "Perez", $"{Guid.NewGuid():N}@email.com",
            PasswordHash, "3001234567", new DateOnly(1978, 12, 25), null);

    private static UserRole NewUserRole(UserId userId, RoleId roleId) =>
        UserRole.Assign(
            UserRoleId.New(), userId, roleId, ScopeType.Global, null, null, UtcNow);

    private static UserRestriction NewUserRestriction(
        UserId userId, RestrictionId restrictionId, string level) =>
        UserRestriction.Create(userId, restrictionId, level, UtcNow);

    /// <summary>
    /// Verificación de correo inicial. Solo lleva el hash del código: los seis dígitos
    /// nunca llegan a la base de datos.
    /// </summary>
    private static UserEmailVerification NewEmailVerification(UserId userId) =>
        UserEmailVerification.Create(
            UserEmailVerificationId.New(),
            userId,
            new string('a', UserEmailVerification.CodeHashLength),
            UtcNow,
            UtcNow.AddMinutes(15));

    // --- Confirmación conjunta ---

    [Fact]
    public async Task RegisterAsync_PersistsUserRoleAndRestrictions_Together()
    {
        RoleId roleId = SeedRole();
        RestrictionId first = SeedRestriction();
        RestrictionId second = SeedRestriction();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [
                    NewUserRestriction(userId, first, UserRestrictionImportanceLevels.High),
                    NewUserRestriction(userId, second, UserRestrictionImportanceLevels.High)
                ],
                NewEmailVerification(userId),
                CancellationToken.None);
        }

        await using var verification = _fixture.CreateContext();

        Assert.NotNull(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));

        Assert.Single(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));

        Assert.Equal(2, await verification.Set<UserRestriction>()
            .CountAsync(ur => ur.UserId == userId, CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_WithoutRestrictions_PersistsUserAndUserRole()
    {
        RoleId roleId = SeedRole();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [],
                NewEmailVerification(userId),
                CancellationToken.None);
        }

        await using var verification = _fixture.CreateContext();

        Assert.NotNull(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Single(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
        Assert.Empty(await verification.Set<UserRestriction>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
    }

    /// <summary>
    /// La verificación de correo inicial se confirma en la misma transacción que el
    /// usuario, su rol y sus restricciones.
    /// </summary>
    [Fact]
    public async Task RegisterAsync_PersistsTheInitialEmailVerification_WithTheUser()
    {
        RoleId roleId = SeedRole();
        var userId = UserId.New();
        UserEmailVerification verification = NewEmailVerification(userId);

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [],
                verification,
                CancellationToken.None);
        }

        await using var confirmation = _fixture.CreateContext();

        UserEmailVerification persisted = await confirmation.Set<UserEmailVerification>()
            .SingleAsync(v => v.UserId == userId, CancellationToken.None);

        Assert.Equal(verification.CodeHash, persisted.CodeHash);
        Assert.Equal(UtcNow, persisted.CreatedAtUtc);
        Assert.False(persisted.IsUsed);
        Assert.False(persisted.IsRevoked);
        Assert.Equal(0, persisted.FailedAttempts);

        // El usuario queda pendiente de verificar.
        User user = await confirmation.Set<User>()
            .SingleAsync(u => u.Id == userId, CancellationToken.None);

        Assert.Equal(UserStatus.Unverified, user.Status);
        Assert.False(user.IsEmailVerified);
    }

    // --- Rollback ---

    /// <summary>
    /// Si la verificación no puede crearse, no queda un usuario incompleto.
    /// </summary>
    [Fact]
    public async Task RegisterAsync_WhenTheEmailVerificationFails_RollsBackEverything()
    {
        RoleId roleId = SeedRole();
        RestrictionId restrictionId = SeedRestriction();
        var userId = UserId.New();

        // La FK de la verificación apunta a un usuario que no es el que se está creando.
        UserEmailVerification orphan = NewEmailVerification(UserId.New());

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                writer.RegisterAsync(
                    NewUser(userId),
                    NewUserRole(userId, roleId),
                    [NewUserRestriction(
                        userId, restrictionId, UserRestrictionImportanceLevels.High)],
                    orphan,
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.Null(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Empty(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
        Assert.Empty(await verification.Set<UserRestriction>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
        Assert.Empty(await verification.Set<UserEmailVerification>()
            .Where(v => v.UserId == userId).ToListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_WhenUserRoleFails_RollsBackUser()
    {
        // La FK de Roles se viola: el rol no existe en la base.
        var missingRoleId = RoleId.New();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                writer.RegisterAsync(
                    NewUser(userId),
                    NewUserRole(userId, missingRoleId),
                    [],
                    NewEmailVerification(userId),
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.Null(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Empty(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_WhenUserRestrictionFails_RollsBackUserAndUserRole()
    {
        RoleId roleId = SeedRole();
        RestrictionId existing = SeedRestriction();
        var missingRestrictionId = RestrictionId.New();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                writer.RegisterAsync(
                    NewUser(userId),
                    NewUserRole(userId, roleId),
                    [
                        NewUserRestriction(userId, existing, UserRestrictionImportanceLevels.High),
                        NewUserRestriction(
                            userId, missingRestrictionId, UserRestrictionImportanceLevels.High)
                    ],
                    NewEmailVerification(userId),
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.Null(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Empty(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
        Assert.Empty(await verification.Set<UserRestriction>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_WhenRestrictionIsDuplicated_RollsBackEverything()
    {
        // La PK compuesta (UsuarioId, RestriccionId) impide duplicados.
        RoleId roleId = SeedRole();
        RestrictionId restrictionId = SeedRestriction();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<Exception>(() =>
                writer.RegisterAsync(
                    NewUser(userId),
                    NewUserRole(userId, roleId),
                    [
                        NewUserRestriction(
                            userId, restrictionId, UserRestrictionImportanceLevels.High),
                        NewUserRestriction(
                            userId, restrictionId, UserRestrictionImportanceLevels.Low)
                    ],
                    NewEmailVerification(userId),
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.Null(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Empty(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_WhenEmailIsDuplicated_RollsBackEverything()
    {
        RoleId roleId = SeedRole();
        var existingUserId = UserId.New();
        User existingUser = NewUser(existingUserId);

        await using (var seedContext = _fixture.CreateContext())
        {
            seedContext.Set<User>().Add(existingUser);
            await seedContext.SaveChangesAsync(CancellationToken.None);
        }

        var userId = UserId.New();
        var duplicate = User.Create(
            userId, "Otro", "Usuario", existingUser.Email, PasswordHash, null, null, null);

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                writer.RegisterAsync(
                    duplicate,
                    NewUserRole(userId, roleId),
                    [],
                    NewEmailVerification(userId),
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.Null(await verification.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, CancellationToken.None));
        Assert.Empty(await verification.Set<UserRole>()
            .Where(ur => ur.UserId == userId).ToListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RegisterAsync_DoesNotConfirmData_BeforeCompleting()
    {
        // Una conexión distinta no debe ver nada mientras la transacción está abierta.
        // Se comprueba de forma indirecta: tras un fallo no queda ningún rastro,
        // ni siquiera del primer INSERT que sí se ejecutó con éxito.
        var missingRoleId = RoleId.New();
        var userId = UserId.New();
        User user = NewUser(userId);

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());

            await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
                writer.RegisterAsync(
                    user,
                    NewUserRole(userId, missingRoleId),
                    [],
                    NewEmailVerification(userId),
                    CancellationToken.None));
        }

        await using var verification = _fixture.CreateContext();

        Assert.False(await verification.Set<User>()
            .AnyAsync(u => u.Email == user.Email, CancellationToken.None));
    }

    // --- Datos persistidos ---

    [Fact]
    public async Task RegisterAsync_PreservesGlobalScopeAndConfiguredRole()
    {
        RoleId roleId = SeedRole();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());
            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [],
                NewEmailVerification(userId),
                CancellationToken.None);
        }

        await using var verification = _fixture.CreateContext();

        UserRole persisted = await verification.Set<UserRole>()
            .SingleAsync(ur => ur.UserId == userId, CancellationToken.None);

        Assert.Equal(roleId, persisted.RoleId);
        Assert.Equal(ScopeType.Global, persisted.ScopeType);
        Assert.Null(persisted.EstablishmentId);
        Assert.Null(persisted.BranchId);
        Assert.True(persisted.IsActive);
        Assert.Equal(UtcNow, persisted.AssignedAtUtc);
        Assert.Null(persisted.EndedAtUtc);
    }

    [Fact]
    public async Task RegisterAsync_PersistsConfiguredImportanceLevel()
    {
        RoleId roleId = SeedRole();
        RestrictionId restrictionId = SeedRestriction();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());
            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [NewUserRestriction(
                    userId, restrictionId, UserRestrictionImportanceLevels.High)],
                NewEmailVerification(userId),
                CancellationToken.None);
        }

        await using var verification = _fixture.CreateContext();

        UserRestriction persisted = await verification.Set<UserRestriction>()
            .SingleAsync(ur => ur.UserId == userId, CancellationToken.None);

        Assert.Equal(UserRestrictionImportanceLevels.High, persisted.ImportanceLevel);
        Assert.Equal(UtcNow, persisted.CreatedAtUtc);
    }

    [Fact]
    public async Task RegisterAsync_NeverStoresPlainTextPassword()
    {
        RoleId roleId = SeedRole();
        var userId = UserId.New();

        await using (var context = _fixture.CreateContext())
        {
            var writer = new MobileRegistrationWriter(context, new RecordingAdministrativeLock());
            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [],
                NewEmailVerification(userId),
                CancellationToken.None);
        }

        await using var verification = _fixture.CreateContext();

        User persisted = await verification.Set<User>()
            .SingleAsync(u => u.Id == userId, CancellationToken.None);

        Assert.Equal(PasswordHash, persisted.PasswordHash);
        Assert.DoesNotContain(
            "Password123", persisted.PasswordHash, StringComparison.OrdinalIgnoreCase);
    }


    // --- Protección del rol predeterminado (comprobada en el punto de escritura) ---
    // Con SQLite solo se prueba la lógica y el orden; el bloqueo es un doble y la concurrencia real
    // contra una operación administrativa sigue pendiente de SQL Server.

    private async Task<(bool Registered, Exception? Failure)> TryRegisterAsync(
        RoleId roleId,
        RecordingAdministrativeLock administrativeLock,
        UserId userId)
    {
        await using var context = _fixture.CreateContext();
        var writer = new MobileRegistrationWriter(context, administrativeLock);

        try
        {
            await writer.RegisterAsync(
                NewUser(userId),
                NewUserRole(userId, roleId),
                [],
                NewEmailVerification(userId),
                CancellationToken.None);

            return (true, null);
        }
        catch (Domain.Users.UserException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (false, exception);
        }
    }

    private async Task<bool> UserExistsAsync(UserId userId)
    {
        await using var context = _fixture.CreateContext();

        return await context.Set<User>().AnyAsync(u => u.Id == userId, CancellationToken.None);
    }

    [Fact]
    public async Task RegisterAsync_AcquiresASharedLock_InsideTheTransaction()
    {
        var administrativeLock = new RecordingAdministrativeLock();
        var userId = UserId.New();

        (bool registered, _) = await TryRegisterAsync(SeedRole(), administrativeLock, userId);

        Assert.True(registered);
        (AdministrativeLockMode mode, bool inTransaction) = Assert.Single(administrativeLock.Acquisitions);
        Assert.Equal(AdministrativeLockMode.Shared, mode);
        Assert.True(inTransaction);
    }

    [Fact]
    public async Task RegisterAsync_WithARoleThatHasPrivilegedPermissions_IsRejected_AndNothingIsCreated()
    {
        RoleId roleId = SeedRole();
        await using (var context = _fixture.CreateContext())
        {
            context.Set<Domain.Roles.RolePermissions.RolePermission>().Add(
                Domain.Roles.RolePermissions.RolePermission.Create(
                    roleId, Domain.Permissions.PermissionCatalog.Find(
                        Domain.Permissions.PermissionCodes.AdminManageUsers)!.Id!.Value, UtcNow));
            await context.SaveChangesAsync(CancellationToken.None);
        }

        var userId = UserId.New();

        (bool registered, Exception? failure) =
            await TryRegisterAsync(roleId, new RecordingAdministrativeLock(), userId);

        Assert.False(registered);
        Assert.IsType<Lyria.Application.Abstractions.Persistence.MobileRegistrationUnavailableException>(failure);
        Assert.False(await UserExistsAsync(userId));
    }

    [Fact]
    public async Task RegisterAsync_WhenAnAdministrativeOperationHoldsTheLock_IsRejected_AndNothingIsCreated()
    {
        var administrativeLock = new RecordingAdministrativeLock
        {
            Failure = new AdministrativeLockException(isBusy: true, returnCode: -1)
        };
        var userId = UserId.New();

        (bool registered, Exception? failure) = await TryRegisterAsync(SeedRole(), administrativeLock, userId);

        Assert.False(registered);
        Assert.IsType<Lyria.Application.Abstractions.Persistence.MobileRegistrationUnavailableException>(failure);
        Assert.False(await UserExistsAsync(userId));
    }

    [Fact]
    public async Task RegisterAsync_WhenTheLockFailsForInfrastructure_TheFailurePropagates_AndNothingIsCreated()
    {
        var administrativeLock = new RecordingAdministrativeLock
        {
            Failure = new AdministrativeLockException(isBusy: false, returnCode: -999)
        };
        var userId = UserId.New();

        (bool registered, Exception? failure) = await TryRegisterAsync(SeedRole(), administrativeLock, userId);

        Assert.False(registered);
        Assert.IsType<AdministrativeLockException>(failure);
        Assert.False(await UserExistsAsync(userId));
    }

    public void Dispose() => _fixture.Dispose();
}
