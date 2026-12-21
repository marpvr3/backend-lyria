using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Datos y utilidades comunes de las pruebas relacionales (SQLite) de las operaciones
/// administrativas. SQLite no prueba el bloqueo real ni la concurrencia: ver los dobles.
/// </summary>
public abstract class AdministrativeTestBase : IDisposable
{
    protected static readonly DateTime SeededAtUtc = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixtureValue = new();

    protected AdministrativeTestBase()
    {
        // Las claves foráneas a establecimientos y sedes se desactivan: estas pruebas no ejercitan
        // su existencia. La conexión es única, por lo que la configuración aplica a todos los contextos.
        using LyriaDbContext context = Fixture.CreateContext();
        context.Database.ExecuteSqlRaw("PRAGMA foreign_keys = OFF;");
    }

    internal SqliteFixture Fixture => _fixtureValue;

    internal RecordingAdministrativeLock Lock { get; } = new();

    internal RecordingLogger SecurityLog { get; } = new();

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _fixtureValue.Dispose();
        GC.SuppressFinalize(this);
    }

    // --- Construcción del escritor ---

    internal AdministrativeWriter CreateWriter(
        LyriaDbContext context,
        string mobileDefaultRoleId = "",
        Application.Abstractions.Security.ISecurityEventRecorder? recorder = null)
    {
        var runner = new AdministrativeOperationRunner(
            context,
            Lock,
            recorder ?? new SecurityEventRecorder(
                Fixture.Options, TimeProvider.System, new ForwardingLogger<SecurityEventRecorder>(SecurityLog)),
            TimeProvider.System);

        return new AdministrativeWriter(
            context,
            runner,
            new UserSessionInvalidator(context, TimeProvider.System),
            new TestMobileDefaults(mobileDefaultRoleId),
            TimeProvider.System);
    }

    // --- Datos ---

    internal async Task<UserId> SeedUserAsync(UserStatus status = UserStatus.Active)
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

        await using LyriaDbContext context = Fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(Token);

        return user.Id;
    }

    internal async Task<RoleId> SeedRoleAsync(bool isActive = true, params string[] permissionCodes)
    {
        var role = Role.Create(RoleId.New(), $"Rol {Guid.NewGuid():N}", null);

        if (!isActive)
        {
            role.Deactivate();
        }

        await using LyriaDbContext context = Fixture.CreateContext();
        context.Set<Role>().Add(role);

        foreach (string code in permissionCodes)
        {
            context.Set<RolePermission>().Add(RolePermission.Create(
                role.Id, PermissionCatalog.Find(code)!.Id!.Value, SeededAtUtc));
        }

        await context.SaveChangesAsync(Token);

        return role.Id;
    }

    internal async Task<UserRoleId> AssignAsync(
        UserId userId,
        RoleId roleId,
        ScopeType scope = ScopeType.Global,
        EstablishmentId? establishmentId = null,
        EstablishmentBranchId? branchId = null,
        bool isActive = true)
    {
        var userRole = UserRole.Assign(
            UserRoleId.New(), userId, roleId, scope, establishmentId, branchId, SeededAtUtc);

        if (!isActive)
        {
            userRole.Deactivate();
        }

        await using LyriaDbContext context = Fixture.CreateContext();
        context.Set<UserRole>().Add(userRole);
        await context.SaveChangesAsync(Token);

        return userRole.Id;
    }

    internal async Task<(UserId UserId, RoleId RoleId, UserRoleId AssignmentId)> SeedAdministratorAsync(
        params string[] additionalPermissions)
    {
        UserId userId = await SeedUserAsync();
        RoleId roleId = await SeedRoleAsync(
            true,
            [.. AdministratorCapacityRulesCodes, .. additionalPermissions]);
        UserRoleId assignmentId = await AssignAsync(userId, roleId);

        return (userId, roleId, assignmentId);
    }

    protected static IReadOnlyList<string> AdministratorCapacityRulesCodes =>
        AdministratorCapacityRules.RequiredPermissionCodes;

    // --- Lecturas de comprobación ---

    internal async Task<List<SecurityEvent>> ReadEventsAsync()
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await context.Set<SecurityEvent>().AsNoTracking().ToListAsync(Token);
    }

    internal async Task<UserRole> ReadAssignmentAsync(UserRoleId id)
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await context.Set<UserRole>().AsNoTracking().SingleAsync(ur => ur.Id == id, Token);
    }

    internal async Task<int> CountAssignmentsAsync()
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await context.Set<UserRole>().CountAsync(Token);
    }

    internal async Task<int> CountAdministratorsAsync()
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await AdministratorCapacityQuery.CountAsync(context, Token);
    }

    // --- Dobles ---

    private sealed class TestMobileDefaults(string defaultRoleId) : IMobileRegistrationDefaults
    {
        public string DefaultRoleId { get; } = defaultRoleId;

        public string DefaultRestrictionImportanceLevel => "Medium";
    }

    private sealed class ForwardingLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
