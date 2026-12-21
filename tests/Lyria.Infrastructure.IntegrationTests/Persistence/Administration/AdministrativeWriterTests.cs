using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Results;
using Lyria.Domain.Establishments;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Pruebas relacionales (SQLite) de las guardas del escritor administrativo. No demuestran el
/// bloqueo real ni la concurrencia: el bloqueo es un doble y la corrección de las condiciones
/// de carrera sigue pendiente de una ejecución concurrente contra SQL Server.
/// </summary>
public sealed class AdministrativeWriterTests : AdministrativeTestBase
{
    private async Task<T> WithWriterAsync<T>(Func<AdministrativeWriter, Task<T>> action, string mobileRoleId = "")
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await action(CreateWriter(context, mobileRoleId));
    }

    private Task<Result<UserRoleId>> AssignRoleAsync(
        UserId actor,
        UserId target,
        RoleId role,
        ScopeType scope = ScopeType.Global,
        EstablishmentId? establishmentId = null,
        string mobileRoleId = "") =>
        WithWriterAsync(
            writer => writer.AssignRoleAsync(
                new AssignRoleRequest(actor, target, role, scope, establishmentId, null), Token),
            mobileRoleId);

    private static void AssertFailure(Result result, string code)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
    }

    // --- Asignación: autoasignación y subconjunto ---

    [Fact]
    public async Task AssignRole_WithinTheActorsSubset_Succeeds_RecordsTheGranterAndTheEventInTheSameTransaction()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);

        Result<UserRoleId> result = await AssignRoleAsync(admin.UserId, target, role);

        Assert.True(result.IsSuccess);
        UserRole saved = await ReadAssignmentAsync(result.Value);
        Assert.Equal(UserRoleOrigin.Administrative, saved.Origin);
        Assert.Equal(admin.UserId, saved.GrantedByUserId);
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventTypes.RoleAssigned, securityEvent.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, securityEvent.Outcome);
        Assert.Equal(admin.UserId, securityEvent.ActorUserId);
        Assert.Equal(result.Value.Value, securityEvent.ResourceId);
        Assert.Contains($"targetUser={target.Value}", securityEvent.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssignRole_ToOneself_IsDenied_AndTheDenialSurvivesTheRollback()
    {
        var admin = await SeedAdministratorAsync();
        RoleId role = await SeedRoleAsync();

        Result<UserRoleId> result = await AssignRoleAsync(admin.UserId, admin.UserId, role);

        AssertFailure(result, "Authorization.SelfAssignment");
        Assert.Equal(1, await CountAssignmentsAsync());
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventOutcome.Denied, securityEvent.Outcome);
        Assert.Equal("Authorization.SelfAssignment", securityEvent.Code);
        Assert.Equal(SecurityEventTypes.RoleAssigned, securityEvent.EventType);
    }

    [Fact]
    public async Task AssignRole_WithAPermissionTheActorDoesNotHold_IsDenied_AndNothingIsAssigned()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.AdminManageCatalogs);

        Result<UserRoleId> result = await AssignRoleAsync(admin.UserId, target, role);

        AssertFailure(result, "Authorization.PrivilegeEscalation");
        Assert.Equal(1, await CountAssignmentsAsync());
        Assert.Equal(SecurityEventOutcome.Denied, Assert.Single(await ReadEventsAsync()).Outcome);
    }

    [Fact]
    public async Task AssignRole_ValidatesEveryPermissionOfTheRole_NotJustOne()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate, PermissionCodes.AdminManageCatalogs);

        AssertFailure(await AssignRoleAsync(admin.UserId, target, role), "Authorization.PrivilegeEscalation");
    }

    [Fact]
    public async Task AssignRole_OfAnEmptyRole_OnlyRequiresAssignRoles()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();

        Assert.True((await AssignRoleAsync(admin.UserId, target, role)).IsSuccess);
    }

    [Fact]
    public async Task AssignRole_ASufficientScopeIsRequired_ForTheTargetScope()
    {
        EstablishmentId establishmentA = EstablishmentId.New();
        EstablishmentId establishmentB = EstablishmentId.New();
        var admin = await SeedAdministratorAsync();
        RoleId scopedRole = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);
        await AssignAsync(admin.UserId, scopedRole, ScopeType.Establishment, establishmentA);
        UserId target = await SeedUserAsync();
        RoleId toGrant = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);

        Result<UserRoleId> insufficient =
            await AssignRoleAsync(admin.UserId, target, toGrant, ScopeType.Establishment, establishmentB);
        Result<UserRoleId> global = await AssignRoleAsync(admin.UserId, target, toGrant, ScopeType.Global);
        Result<UserRoleId> sufficient =
            await AssignRoleAsync(admin.UserId, target, toGrant, ScopeType.Establishment, establishmentA);

        AssertFailure(insufficient, "Authorization.PrivilegeEscalation");
        AssertFailure(global, "Authorization.PrivilegeEscalation");
        Assert.True(sufficient.IsSuccess);
    }

    [Fact]
    public async Task AssignRole_DoesNotCombineThePermissionOfOneGrantWithTheScopeOfAnother()
    {
        EstablishmentId establishmentA = EstablishmentId.New();
        EstablishmentId establishmentB = EstablishmentId.New();
        var admin = await SeedAdministratorAsync();
        await AssignAsync(
            admin.UserId,
            await SeedRoleAsync(true, PermissionCodes.BranchesUpdate),
            ScopeType.Establishment,
            establishmentA);
        await AssignAsync(
            admin.UserId,
            await SeedRoleAsync(true, PermissionCodes.BranchesCreate),
            ScopeType.Establishment,
            establishmentB);
        UserId target = await SeedUserAsync();
        RoleId both = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate, PermissionCodes.BranchesCreate);

        Result<UserRoleId> result =
            await AssignRoleAsync(admin.UserId, target, both, ScopeType.Establishment, establishmentA);

        AssertFailure(result, "Authorization.PrivilegeEscalation");
    }

    [Fact]
    public async Task AssignRole_GlobalOnlyPermissions_RequireAGlobalGrant_AScopedGrantDoesNotCount()
    {
        EstablishmentId establishment = EstablishmentId.New();
        UserId actor = await SeedUserAsync();
        await AssignAsync(actor, await SeedRoleAsync(true, PermissionCodes.AdminAssignRoles));
        await AssignAsync(
            actor,
            await SeedRoleAsync(true, PermissionCodes.AdminManageUsers),
            ScopeType.Establishment,
            establishment);
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.AdminManageUsers);

        Result<UserRoleId> result = await AssignRoleAsync(actor, target, role);

        AssertFailure(result, "Authorization.PrivilegeEscalation");
    }

    [Fact]
    public async Task AssignRole_AnUnresolvedBranch_IsCoveredOnlyByAGlobalGrant()
    {
        UserId actor = await SeedUserAsync();
        await AssignAsync(actor, await SeedRoleAsync(true, PermissionCodes.AdminAssignRoles));
        await AssignAsync(
            actor,
            await SeedRoleAsync(true, PermissionCodes.BranchesUpdate),
            ScopeType.Establishment,
            EstablishmentId.New());
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);

        Result<UserRoleId> result = await WithWriterAsync(writer => writer.AssignRoleAsync(
            new AssignRoleRequest(
                actor, target, role, ScopeType.Branch, null, Domain.Establishments.Branches.EstablishmentBranchId.New()),
            Token));

        AssertFailure(result, "Authorization.PrivilegeEscalation");
    }

    [Fact]
    public async Task AssignRole_AnActorWithoutAssignRoles_IsDenied()
    {
        UserId actor = await SeedUserAsync();
        await AssignAsync(actor, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();

        Result<UserRoleId> result = await AssignRoleAsync(actor, target, role);

        AssertFailure(result, "Authorization.Forbidden");
        Assert.Equal(SecurityEventOutcome.Denied, Assert.Single(await ReadEventsAsync()).Outcome);
    }

    [Fact]
    public async Task AssignRole_ANonActiveActor_Answers401_AndRecordsNothing()
    {
        UserId actor = await SeedUserAsync(UserStatus.Suspended);
        await AssignAsync(actor, await SeedRoleAsync(true, PermissionCodes.AdminAssignRoles));
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();

        Result<UserRoleId> result = await AssignRoleAsync(actor, target, role);

        AssertFailure(result, "Authentication.NotAuthenticated");
        Assert.Empty(await ReadEventsAsync());
    }

    [Fact]
    public async Task AssignRole_TheGrantsAreReadInsideTheTransaction_NotFromTheInitialRequest()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();

        // Un cambio ya confirmado cuando se concede el bloqueo: se simula dentro de la transacción.
        Lock.AfterAcquired = context => context.Database.ExecuteSqlRawAsync(
            "UPDATE UsuarioRoles SET Activo = 0", Token);

        Result<UserRoleId> result = await AssignRoleAsync(admin.UserId, target, role);

        AssertFailure(result, "Authorization.Forbidden");
        Assert.Equal(1, await CountAssignmentsAsync());
    }

    // --- Rol predeterminado del registro móvil ---

    [Fact]
    public async Task AssignRole_AMobileDefaultRoleWithPermissions_IsDenied()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        UserId target = await SeedUserAsync();
        RoleId mobile = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);

        Result<UserRoleId> result =
            await AssignRoleAsync(admin.UserId, target, mobile, mobileRoleId: mobile.Value.ToString());

        AssertFailure(result, "Authorization.MobileRoleProtected");
    }

    [Fact]
    public async Task AssignRole_AMobileDefaultRoleWithoutPermissions_IsAllowed()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId mobile = await SeedRoleAsync();

        Result<UserRoleId> result =
            await AssignRoleAsync(admin.UserId, target, mobile, mobileRoleId: mobile.Value.ToString());

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task AddRolePermission_ToTheMobileDefaultRole_IsDenied_EvenForAGlobalAdministrator()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        RoleId mobile = await SeedRoleAsync();

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, mobile, PermissionCodes.BranchesUpdate, Token),
            mobile.Value.ToString());

        AssertFailure(result, "Authorization.MobileRoleProtected");
        await using LyriaDbContext context = Fixture.CreateContext();
        Assert.False(await context.Set<RolePermission>().AnyAsync(rp => rp.RoleId == mobile, Token));
    }

    [Fact]
    public async Task ActivateRole_TheMobileDefaultRoleWithPermissions_IsDenied()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        RoleId mobile = await SeedRoleAsync(false, PermissionCodes.BranchesUpdate);

        Result result = await WithWriterAsync(
            writer => writer.SetRoleActiveAsync(admin.UserId, mobile, true, Token),
            mobile.Value.ToString());

        AssertFailure(result, "Authorization.MobileRoleProtected");
    }

    // --- Reactivación ---

    [Fact]
    public async Task ActivateAssignment_OfTheActorHimself_IsDenied()
    {
        var admin = await SeedAdministratorAsync();
        RoleId other = await SeedRoleAsync();
        UserRoleId own = await AssignAsync(admin.UserId, other, isActive: false);

        Result result = await WithWriterAsync(
            writer => writer.SetAssignmentActiveAsync(admin.UserId, admin.UserId, own, true, Token));

        AssertFailure(result, "Authorization.SelfAssignment");
        Assert.False((await ReadAssignmentAsync(own)).IsActive);
    }

    [Fact]
    public async Task ActivateAssignment_AFinalizedOne_CannotBeReactivated()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        UserRoleId assignment = await AssignAsync(target, await SeedRoleAsync());

        Assert.True((await WithWriterAsync(
            writer => writer.FinalizeAssignmentAsync(admin.UserId, target, assignment, Token))).IsSuccess);

        Result result = await WithWriterAsync(
            writer => writer.SetAssignmentActiveAsync(admin.UserId, target, assignment, true, Token));

        Assert.True(result.IsFailure);
        Assert.Equal("UserRoles.InvalidStatusChange", result.Error.Code);
        UserRole saved = await ReadAssignmentAsync(assignment);
        Assert.False(saved.IsActive);
        Assert.NotNull(saved.EndedAtUtc);
        Assert.Equal(admin.UserId, saved.EndedByUserId);
    }

    [Fact]
    public async Task ActivateAssignment_RevalidatesEveryPermissionTheRoleNowGrants()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, PermissionCodes.AdminManageCatalogs);
        UserRoleId assignment = await AssignAsync(target, role, isActive: false);

        Result result = await WithWriterAsync(
            writer => writer.SetAssignmentActiveAsync(admin.UserId, target, assignment, true, Token));

        AssertFailure(result, "Authorization.PrivilegeEscalation");
        Assert.False((await ReadAssignmentAsync(assignment)).IsActive);
        Assert.Equal(SecurityEventOutcome.Denied, Assert.Single(await ReadEventsAsync()).Outcome);
    }

    [Fact]
    public async Task ActivateAssignment_WithinTheActorsSubset_Succeeds()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        UserId target = await SeedUserAsync();
        UserRoleId assignment = await AssignAsync(
            target, await SeedRoleAsync(true, PermissionCodes.BranchesUpdate), isActive: false);

        Result result = await WithWriterAsync(
            writer => writer.SetAssignmentActiveAsync(admin.UserId, target, assignment, true, Token));

        Assert.True(result.IsSuccess);
        Assert.True((await ReadAssignmentAsync(assignment)).IsActive);
    }

    [Fact]
    public async Task ActivateRole_RevalidatesThePermissionsOfEachOfItsAssignments()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(false, PermissionCodes.AdminManageCatalogs);
        await AssignAsync(target, role);

        Result result = await WithWriterAsync(writer => writer.SetRoleActiveAsync(admin.UserId, role, true, Token));

        AssertFailure(result, "Authorization.PrivilegeEscalation");
        await using LyriaDbContext context = Fixture.CreateContext();
        Assert.False((await context.Set<Role>().AsNoTracking().SingleAsync(r => r.Id == role, Token)).IsActive);
    }

    [Fact]
    public async Task ActivateRole_ARoleTheActorHolds_IsDenied()
    {
        var admin = await SeedAdministratorAsync();
        RoleId role = await SeedRoleAsync(false, PermissionCodes.BranchesUpdate);
        await AssignAsync(admin.UserId, role);

        Result result = await WithWriterAsync(writer => writer.SetRoleActiveAsync(admin.UserId, role, true, Token));

        AssertFailure(result, "Authorization.SelfRoleModification");
    }

    // --- Modificación de permisos de un rol ---

    [Fact]
    public async Task AddRolePermission_ToARoleTheActorHolds_IsDenied_IndirectEscalation()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, admin.RoleId, PermissionCodes.BranchesUpdate, Token));

        AssertFailure(result, "Authorization.SelfRoleModification");
    }

    [Fact]
    public async Task AddRolePermission_ThatTheActorDoesNotHold_IsDenied()
    {
        var admin = await SeedAdministratorAsync();
        RoleId role = await SeedRoleAsync();

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, role, PermissionCodes.AdminManageCatalogs, Token));

        AssertFailure(result, "Authorization.PrivilegeEscalation");
    }

    [Fact]
    public async Task AddRolePermission_ThatTheActorHolds_ToAnotherRole_Succeeds_AndRecordsTheEvent()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        RoleId role = await SeedRoleAsync();

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, role, PermissionCodes.BranchesUpdate, Token));

        Assert.True(result.IsSuccess);
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventTypes.RolePermissionAdded, securityEvent.EventType);
        Assert.Contains($"permission={PermissionCodes.BranchesUpdate}", securityEvent.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddRolePermission_RequiresCoverageOfEveryScopeOfTheRolesAssignments()
    {
        EstablishmentId establishmentA = EstablishmentId.New();
        var admin = await SeedAdministratorAsync();
        await AssignAsync(
            admin.UserId,
            await SeedRoleAsync(true, PermissionCodes.BranchesUpdate),
            ScopeType.Establishment,
            establishmentA);
        RoleId role = await SeedRoleAsync();
        await AssignAsync(await SeedUserAsync(), role, ScopeType.Establishment, establishmentA);
        await AssignAsync(await SeedUserAsync(), role, ScopeType.Establishment, EstablishmentId.New());

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, role, PermissionCodes.BranchesUpdate, Token));

        AssertFailure(result, "Authorization.PrivilegeEscalation");
    }

    [Theory]
    [InlineData("unknown:code")]
    [InlineData(PermissionCodes.ProfilesReadOwn)]
    [InlineData("")]
    public async Task AddRolePermission_UnknownOrBaseCodes_AreDenied(string code)
    {
        var admin = await SeedAdministratorAsync();
        RoleId role = await SeedRoleAsync();

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, role, code, Token));

        AssertFailure(result, "Authorization.UnknownPermission");
    }

    [Fact]
    public async Task AddRolePermission_ADuplicate_IsAConflict()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        RoleId role = await SeedRoleAsync(true, PermissionCodes.BranchesUpdate);

        Result result = await WithWriterAsync(
            writer => writer.AddRolePermissionAsync(admin.UserId, role, PermissionCodes.BranchesUpdate, Token));

        AssertFailure(result, "Roles.PermissionAlreadyAssigned");
    }

    // --- Último administrador ---

    [Fact]
    public async Task TheLastAdministrator_CannotLoseTheAssignment_ByDeactivationOrFinalization()
    {
        var first = await SeedAdministratorAsync();
        var last = await SeedAdministratorAsync();
        Assert.Equal(2, await CountAdministratorsAsync());

        // Con dos administradores, uno puede desactivar la asignacion del otro.
        Assert.True((await WithWriterAsync(writer => writer.SetAssignmentActiveAsync(
            last.UserId, first.UserId, first.AssignmentId, false, Token))).IsSuccess);
        Assert.Equal(1, await CountAdministratorsAsync());

        // El unico que queda no puede quitarse su propia capacidad.
        Result deactivate = await WithWriterAsync(writer => writer.SetAssignmentActiveAsync(
            last.UserId, last.UserId, last.AssignmentId, false, Token));
        Result finalize = await WithWriterAsync(writer => writer.FinalizeAssignmentAsync(
            last.UserId, last.UserId, last.AssignmentId, Token));

        AssertFailure(deactivate, "Authorization.LastAdministrator");
        AssertFailure(finalize, "Authorization.LastAdministrator");
        Assert.Equal(1, await CountAdministratorsAsync());
        UserRole saved = await ReadAssignmentAsync(last.AssignmentId);
        Assert.True(saved.IsActive);
        Assert.Null(saved.EndedAtUtc);
    }

    [Fact]
    public async Task ADeniedLastAdministratorOperation_IsRolledBack_AndTheDenialIsRecorded()
    {
        var onlyAdmin = await SeedAdministratorAsync();

        Result result = await WithWriterAsync(writer => writer.FinalizeAssignmentAsync(
            onlyAdmin.UserId, onlyAdmin.UserId, onlyAdmin.AssignmentId, Token));

        AssertFailure(result, "Authorization.LastAdministrator");
        Assert.Null((await ReadAssignmentAsync(onlyAdmin.AssignmentId)).EndedAtUtc);
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventOutcome.Denied, securityEvent.Outcome);
        Assert.Equal("Authorization.LastAdministrator", securityEvent.Code);
        Assert.DoesNotContain(await ReadEventsAsync(), e => e.Outcome == SecurityEventOutcome.Succeeded);
    }

    [Fact]
    public async Task WithSeveralAdministrators_OneCanBeRemoved()
    {
        var first = await SeedAdministratorAsync();
        var second = await SeedAdministratorAsync();

        Result result = await WithWriterAsync(writer => writer.FinalizeAssignmentAsync(
            first.UserId, second.UserId, second.AssignmentId, Token));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, await CountAdministratorsAsync());
    }

    [Fact]
    public async Task TheLastAdministrator_CannotBeSuspended_OrHaveTheRoleDeactivated_OrLoseAPermission()
    {
        var onlyAdmin = await SeedAdministratorAsync();

        Result suspend = await WithWriterAsync(
            writer => writer.SetUserStatusAsync(onlyAdmin.UserId, onlyAdmin.UserId, UserStatus.Suspended, Token));
        Result deactivateRole = await WithWriterAsync(
            writer => writer.SetRoleActiveAsync(onlyAdmin.UserId, onlyAdmin.RoleId, false, Token));
        Result removePermission = await WithWriterAsync(writer => writer.RemoveRolePermissionAsync(
            onlyAdmin.UserId, onlyAdmin.RoleId, PermissionCodes.AdminAssignRoles, Token));

        AssertFailure(suspend, "Authorization.LastAdministrator");
        AssertFailure(deactivateRole, "Authorization.LastAdministrator");
        AssertFailure(removePermission, "Authorization.LastAdministrator");
        Assert.Equal(1, await CountAdministratorsAsync());
        Assert.Equal(3, (await ReadEventsAsync()).Count(e => e.Outcome == SecurityEventOutcome.Denied));
    }

    [Fact]
    public async Task APermissionUnion_AcrossDifferentRoles_CountsAsOneAdministrator()
    {
        UserId user = await SeedUserAsync();
        await AssignAsync(user, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers, PermissionCodes.AdminManageRoles));
        UserRoleId second = await AssignAsync(user, await SeedRoleAsync(true, PermissionCodes.AdminAssignRoles));
        var other = await SeedAdministratorAsync();

        Assert.Equal(2, await CountAdministratorsAsync());

        // Quitar uno de los dos roles del usuario reparte la unión: deja de ser administrador.
        Assert.True((await WithWriterAsync(writer => writer.FinalizeAssignmentAsync(
            other.UserId, user, second, Token))).IsSuccess);
        Assert.Equal(1, await CountAdministratorsAsync());
    }

    [Fact]
    public async Task BeforeProvisioning_WithoutAdministrators_OperationsAreNotBlockedByTheGuard()
    {
        // Sin administradores efectivos no existe un "último" que proteger: el sistema debe poder
        // inicializarse. Un actor sin permisos sigue siendo rechazado por el permiso exigido.
        UserId manager = await SeedUserAsync();
        await AssignAsync(manager, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers));
        UserId target = await SeedUserAsync();

        Assert.Equal(0, await CountAdministratorsAsync());

        Result result = await WithWriterAsync(
            writer => writer.SetUserStatusAsync(manager, target, UserStatus.Suspended, Token));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task AnAdministratorWithoutOneOfTheThreePermissions_DoesNotCount()
    {
        UserId user = await SeedUserAsync();
        await AssignAsync(user, await SeedRoleAsync(true, PermissionCodes.AdminManageUsers, PermissionCodes.AdminManageRoles));

        Assert.Equal(0, await CountAdministratorsAsync());
    }

    [Fact]
    public async Task OnlyGlobalAssignments_OfActiveAccounts_AndActiveRoles_Count()
    {
        // Establishment, rol inactivo, cuenta suspendida y asignación inactiva no cuentan.
        UserId scoped = await SeedUserAsync();
        await AssignAsync(
            scoped,
            await SeedRoleAsync(true, [.. AdministratorCapacityRulesCodes]),
            ScopeType.Establishment,
            EstablishmentId.New());
        UserId inactiveRole = await SeedUserAsync();
        await AssignAsync(inactiveRole, await SeedRoleAsync(false, [.. AdministratorCapacityRulesCodes]));
        UserId suspended = await SeedUserAsync(UserStatus.Suspended);
        await AssignAsync(suspended, await SeedRoleAsync(true, [.. AdministratorCapacityRulesCodes]));
        UserId inactiveAssignment = await SeedUserAsync();
        await AssignAsync(
            inactiveAssignment, await SeedRoleAsync(true, [.. AdministratorCapacityRulesCodes]), isActive: false);

        Assert.Equal(0, await CountAdministratorsAsync());
    }

    // --- Coordinación, fallos y cancelación ---

    [Fact]
    public async Task EveryOperation_AcquiresTheExclusiveLock_InsideTheTransaction_BeforeAnythingElse()
    {
        var admin = await SeedAdministratorAsync(PermissionCodes.BranchesUpdate);
        var second = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        UserRoleId assignment = await AssignAsync(target, role);

        await AssignRoleAsync(admin.UserId, target, await SeedRoleAsync());
        await WithWriterAsync(w => w.SetAssignmentActiveAsync(admin.UserId, target, assignment, false, Token));
        await WithWriterAsync(w => w.SetAssignmentActiveAsync(admin.UserId, target, assignment, true, Token));
        await WithWriterAsync(w => w.FinalizeAssignmentAsync(admin.UserId, target, assignment, Token));
        await WithWriterAsync(w => w.SetRoleActiveAsync(admin.UserId, role, false, Token));
        await WithWriterAsync(w => w.SetRoleActiveAsync(admin.UserId, role, true, Token));
        await WithWriterAsync(w => w.SetUserStatusAsync(admin.UserId, second.UserId, UserStatus.Suspended, Token));
        await WithWriterAsync(w => w.AddRolePermissionAsync(admin.UserId, role, PermissionCodes.BranchesUpdate, Token));
        await WithWriterAsync(w => w.RemoveRolePermissionAsync(admin.UserId, role, PermissionCodes.BranchesUpdate, Token));

        Assert.Equal(9, Lock.Acquisitions.Count);
        Assert.All(Lock.Acquisitions, a =>
        {
            Assert.Equal(AdministrativeLockMode.Exclusive, a.Mode);
            Assert.True(a.InsideTransaction);
        });
    }

    [Fact]
    public async Task WhenTheLockIsBusy_TheOperationIsRejected_BeforeReadingAnything_AndTheFailureIsRecorded()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        Lock.Failure = new AdministrativeLockException(isBusy: true, returnCode: -1);

        // El actor no tiene permisos, pero el bloqueo se pide primero: la respuesta es "ocupado".
        Result<UserRoleId> result = await AssignRoleAsync(target, target, role);
        Result<UserRoleId> valid = await AssignRoleAsync(admin.UserId, target, role);

        AssertFailure(result, "Authorization.OperationBusy");
        AssertFailure(valid, "Authorization.OperationBusy");
        Assert.Equal(1, await CountAssignmentsAsync());
        Assert.All(await ReadEventsAsync(), e => Assert.Equal(SecurityEventOutcome.Failed, e.Outcome));
    }

    [Fact]
    public async Task WhenTheLockFailsForInfrastructure_TheExceptionPropagates_NothingChanges_AndAFailureIsRecorded()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        Lock.Failure = new AdministrativeLockException(isBusy: false, returnCode: -999);

        await Assert.ThrowsAsync<AdministrativeLockException>(
            () => AssignRoleAsync(admin.UserId, target, role));

        Assert.Equal(1, await CountAssignmentsAsync());
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventOutcome.Failed, securityEvent.Outcome);
        Assert.Equal("Authorization.OperationFailed", securityEvent.Code);
    }

    [Fact]
    public async Task AFailureAfterTheChange_RollsEverythingBack_IncludingTheSuccessEvent()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        Lock.AfterAcquired = _ => throw new InvalidOperationException("fallo simulado");

        await Assert.ThrowsAsync<InvalidOperationException>(() => AssignRoleAsync(admin.UserId, target, role));

        Assert.Equal(1, await CountAssignmentsAsync());
        Assert.DoesNotContain(await ReadEventsAsync(), e => e.Outcome == SecurityEventOutcome.Succeeded);
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_AndChangesNothing()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithWriterAsync(writer =>
            writer.AssignRoleAsync(
                new AssignRoleRequest(admin.UserId, target, role, ScopeType.Global, null, null),
                cancelled.Token)));

        Assert.Equal(1, await CountAssignmentsAsync());
        Assert.Empty(await ReadEventsAsync());
    }

    [Fact]
    public async Task AFailingAuditWriter_DoesNotChangeTheOutcome_NorGrantAnything()
    {
        var admin = await SeedAdministratorAsync();
        RoleId role = await SeedRoleAsync();
        await using var broken = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        var options = new DbContextOptionsBuilder<LyriaDbContext>().UseSqlite(broken).Options;
        var recorder = new SecurityEventRecorder(
            options, TimeProvider.System, new NullLoggerFor<SecurityEventRecorder>(SecurityLog));

        await using LyriaDbContext context = Fixture.CreateContext();
        AdministrativeWriter writer = CreateWriter(context, recorder: recorder);

        Result<UserRoleId> result = await writer.AssignRoleAsync(
            new AssignRoleRequest(admin.UserId, admin.UserId, role, ScopeType.Global, null, null), Token);

        AssertFailure(result, "Authorization.SelfAssignment");
        Assert.Equal(1, await CountAssignmentsAsync());
        Assert.True(SecurityLog.ContainsMessage("No se pudo registrar el evento de seguridad"));
    }

    private sealed class NullLoggerFor<T>(Microsoft.Extensions.Logging.ILogger inner)
        : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
