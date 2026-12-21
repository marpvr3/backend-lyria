using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Common;

public sealed class PermissionEvaluatorTests
{
    private static readonly EstablishmentId EstablishmentA = EstablishmentId.New();
    private static readonly EstablishmentId EstablishmentB = EstablishmentId.New();
    private static readonly EstablishmentBranchId BranchOfA = EstablishmentBranchId.New();
    private static readonly EstablishmentBranchId OtherBranchOfA = EstablishmentBranchId.New();
    private static readonly EstablishmentBranchId BranchOfB = EstablishmentBranchId.New();

    private readonly FakeAuthorizationReadService _reader = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly UserId _userId = UserId.New();

    public PermissionEvaluatorTests()
    {
        _currentUser.UserId = _userId;
        _reader.AddBranch(BranchOfA, EstablishmentA);
        _reader.AddBranch(OtherBranchOfA, EstablishmentA);
        _reader.AddBranch(BranchOfB, EstablishmentB);
    }

    private PermissionEvaluator CreateEvaluator() => new(_currentUser, _reader);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AccessRequirement Require(string code, AuthorizationTarget target) =>
        new(code, target);

    private static PermissionGrant Global(string code) =>
        FakeAuthorizationReadService.GlobalGrant(code);

    private static PermissionGrant InEstablishment(string code, EstablishmentId id) =>
        FakeAuthorizationReadService.EstablishmentGrant(code, id);

    private static PermissionGrant InBranch(
        string code, EstablishmentBranchId branchId, EstablishmentId? establishmentId = null) =>
        FakeAuthorizationReadService.BranchGrant(code, branchId, establishmentId);

    // --- Identidad y cuenta ---

    [Fact]
    public async Task WithoutAnAuthenticatedUser_IsUnauthenticated_AndDoesNotQuery()
    {
        _currentUser.UserId = null;
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global), Token));
        Assert.Equal(0, _reader.GrantReads);
    }

    [Fact]
    public async Task WithAnInactiveAccount_IsUnauthenticated_ForEveryKindOfPermission()
    {
        _reader.SetUser(_userId, isActive: false);
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAccessAsync(PermissionCodes.ProfilesReadOwn, Token));
        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(_userId)),
                Token));
    }

    [Fact]
    public async Task AnUnknownUser_IsUnauthenticated()
    {
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
    }

    // --- Permisos solo Global ---

    [Fact]
    public async Task GlobalOnly_WithAGlobalGrant_IsAllowed()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global), Token));
    }

    [Fact]
    public async Task GlobalOnly_WithAnEstablishmentGrant_IsDenied()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.AdminManageUsers, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global), Token));
    }

    [Fact]
    public async Task GlobalOnly_WithABranchGrant_IsDenied()
    {
        _reader.SetUser(
            _userId, true, InBranch(PermissionCodes.AdminManageUsers, BranchOfA, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
    }

    // --- Permisos con alcance ---

    [Fact]
    public async Task Scoped_OnTheAuthorizedEstablishment_IsAllowed()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.EstablishmentsUpdate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.EstablishmentsUpdate,
                    AuthorizationTarget.ForEstablishment(EstablishmentA)),
                Token));
    }

    [Fact]
    public async Task Scoped_OnAnotherEstablishment_IsDenied()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.EstablishmentsUpdate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.EstablishmentsUpdate,
                    AuthorizationTarget.ForEstablishment(EstablishmentB)),
                Token));
    }

    [Fact]
    public async Task Scoped_OnABranchOfTheAuthorizedEstablishment_IsAllowed()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)),
                Token));
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(OtherBranchOfA)),
                Token));
    }

    [Fact]
    public async Task Scoped_OnAForeignBranch_IsDenied()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfB)),
                Token));
    }

    [Fact]
    public async Task Scoped_BranchLimitedGrant_CoversOnlyThatBranch()
    {
        _reader.SetUser(
            _userId, true, InBranch(PermissionCodes.BranchesManageHours, BranchOfA, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesManageHours, AuthorizationTarget.ForBranch(BranchOfA)),
                Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesManageHours, AuthorizationTarget.ForBranch(OtherBranchOfA)),
                Token));
    }

    [Fact]
    public async Task Scoped_AnEstablishmentGrant_DoesNotAuthorizeAGlobalOperation()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesCreate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesCreate, AuthorizationTarget.Global), Token));
    }

    [Fact]
    public async Task Scoped_ANonexistentBranch_IsDeniedToScopedUsers_AndAllowedToGlobalOnes()
    {
        var missing = EstablishmentBranchId.New();
        var scopedUser = UserId.New();
        _reader.SetUser(
            scopedUser, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        _reader.SetUser(_userId, true, Global(PermissionCodes.BranchesUpdate));

        _currentUser.UserId = scopedUser;
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await CreateEvaluator().EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(missing)),
                Token));

        _currentUser.UserId = _userId;
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await CreateEvaluator().EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(missing)),
                Token));
    }

    [Fact]
    public async Task PermissionsFromSeveralRoles_AreCombined_EachWithItsOwnScope()
    {
        _reader.SetUser(
            _userId,
            true,
            InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA),
            InEstablishment(PermissionCodes.BranchesManageHours, EstablishmentB));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)), Token));
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesManageHours, AuthorizationTarget.ForBranch(BranchOfB)),
                Token));

        // El alcance de una asignación no se aplica al permiso de otra.
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfB)), Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesManageHours, AuthorizationTarget.ForBranch(BranchOfA)),
                Token));
    }

    [Fact]
    public async Task AUserWithoutPermissions_IsDenied()
    {
        _reader.SetUser(_userId, true);
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync(PermissionCodes.BranchesUpdate, Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)), Token));
    }

    [Fact]
    public async Task AnUnknownPermission_IsDenied_EvenForAUserWithGlobalGrants()
    {
        _reader.SetUser(_userId, true, Global("unknown:code"), Global(PermissionCodes.AdminManageUsers));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync("unknown:code", Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require("unknown:code", AuthorizationTarget.Global), Token));
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync(string.Empty, Token));
    }

    // --- Permisos base: identidad, cuenta activa y propiedad ---

    [Fact]
    public async Task Base_OnTheOwnResource_IsAllowed_WithoutAnyGrant()
    {
        _reader.SetUser(_userId, true);
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAccessAsync(PermissionCodes.ProfilesReadOwn, Token));
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(_userId)), Token));
    }

    [Fact]
    public async Task Base_OnAnotherUsersResource_IsDenied()
    {
        _reader.SetUser(_userId, true);
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.ProfilesManageDietaryNeeds,
                    AuthorizationTarget.ForOwner(UserId.New())),
                Token));
    }

    [Fact]
    public async Task Base_WithANonOwnerTarget_IsDenied()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.Global), Token));
    }

    [Fact]
    public async Task Privileged_WithAnOwnerTarget_IsDenied()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        PermissionEvaluator evaluator = CreateEvaluator();

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.AdminManageUsers, AuthorizationTarget.ForOwner(_userId)),
                Token));
    }

    // --- Reutilización por solicitud y aislamiento ---

    [Fact]
    public async Task WithinARequest_GrantsAndBranchesAreReadOnce()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        PermissionEvaluator evaluator = CreateEvaluator();

        // El Gate y el Behavior comparten la misma evaluación.
        await evaluator.EvaluateAccessAsync(PermissionCodes.BranchesUpdate, Token);
        await evaluator.EvaluateAsync(
            Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)), Token);
        await evaluator.EvaluateAsync(
            Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)), Token);
        await evaluator.EvaluateAsync(
            Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfB)), Token);

        Assert.Equal(1, _reader.GrantReads);
        Assert.Equal(2, _reader.BranchReads);
    }

    [Fact]
    public async Task ANewRequest_QueriesTheCurrentGrantsAgain_SoARevocationIsReflected()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));

        PermissionEvaluator firstRequest = CreateEvaluator();
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await firstRequest.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));

        // Se revoca el permiso y se suspende la cuenta entre solicitudes.
        _reader.SetUser(_userId, true);
        PermissionEvaluator secondRequest = CreateEvaluator();
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await secondRequest.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));

        _reader.SetUser(_userId, false);
        PermissionEvaluator thirdRequest = CreateEvaluator();
        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await thirdRequest.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));

        Assert.Equal(3, _reader.GrantReads);
    }

    [Fact]
    public async Task GrantsOfOneUser_AreNeverUsedForAnother()
    {
        var other = UserId.New();
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        _reader.SetUser(other, true);

        PermissionEvaluator forAdmin = CreateEvaluator();
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await forAdmin.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));

        _currentUser.UserId = other;
        PermissionEvaluator forOther = CreateEvaluator();
        Assert.Equal(
            AuthorizationOutcome.Denied,
            await forOther.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
    }

    [Fact]
    public async Task IfTheIdentityChangesWithinTheSameInstance_TheGrantsAreReloaded()
    {
        var other = UserId.New();
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        _reader.SetUser(other, true);
        PermissionEvaluator evaluator = CreateEvaluator();

        await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token);
        _currentUser.UserId = other;

        Assert.Equal(
            AuthorizationOutcome.Denied,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(2, _reader.GrantReads);
    }

    // --- Fallos y cancelación ---

    [Fact]
    public async Task AReaderFailure_Propagates_AndIsNotCached()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        _reader.GrantFailure = new InvalidOperationException("fallo de infraestructura");
        PermissionEvaluator evaluator = CreateEvaluator();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));

        // Un fallo nunca se convierte en una autorización: la siguiente evaluación consulta de nuevo.
        _reader.GrantFailure = null;
        Assert.Equal(
            AuthorizationOutcome.Allowed,
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(2, _reader.GrantReads);
    }

    [Fact]
    public async Task ABranchLookupFailure_Propagates()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        _reader.BranchFailure = new InvalidOperationException("fallo");
        PermissionEvaluator evaluator = CreateEvaluator();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await evaluator.EvaluateAsync(
                Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)),
                Token));
    }

    [Fact]
    public async Task TheCancellationToken_IsPropagatedToTheReads()
    {
        _reader.SetUser(_userId, true, InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA));
        using var source = new CancellationTokenSource();
        PermissionEvaluator evaluator = CreateEvaluator();

        await evaluator.EvaluateAsync(
            Require(PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA)),
            source.Token);

        Assert.Equal(source.Token, Assert.Single(_reader.GrantTokens));
        Assert.Equal(source.Token, Assert.Single(_reader.BranchTokens));
    }

    [Fact]
    public async Task ACanceledEvaluation_Throws_AndIsNotAuthorized()
    {
        _reader.SetUser(_userId, true, Global(PermissionCodes.AdminManageUsers));
        _reader.GrantFailure = new OperationCanceledException();
        PermissionEvaluator evaluator = CreateEvaluator();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
    }

    [Fact]
    public async Task NullRequirement_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await CreateEvaluator().EvaluateAsync(null!, Token));
    }
}
