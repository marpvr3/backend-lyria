using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users.UserRoles;
using Xunit;

namespace Lyria.Domain.UnitTests.Permissions;

public sealed class AdministrativeGuardRulesTests
{
    private static readonly EstablishmentId EstablishmentA = EstablishmentId.New();
    private static readonly EstablishmentId EstablishmentB = EstablishmentId.New();
    private static readonly EstablishmentBranchId BranchOfA = EstablishmentBranchId.New();

    private static PermissionGrant Global(string code) => new(code, ScopeType.Global, null, null);

    private static PermissionGrant InEstablishment(string code, EstablishmentId id) =>
        new(code, ScopeType.Establishment, id, null);

    private static PermissionId IdOf(string code) => PermissionCatalog.Find(code)!.Id!.Value;

    // --- Administrador efectivo ---

    private static PermissionGrant[] AllAdminGrants() =>
    [
        Global(PermissionCodes.AdminManageUsers),
        Global(PermissionCodes.AdminManageRoles),
        Global(PermissionCodes.AdminAssignRoles)
    ];

    [Fact]
    public void TheThreeGlobalPermissions_MakeAnEffectiveAdministrator()
    {
        Assert.True(AdministratorCapacityRules.IsEffectiveAdministrator(true, AllAdminGrants()));
    }

    [Fact]
    public void ThePermissionsMayComeFromDifferentRoles_TheUnionCounts()
    {
        PermissionGrant[] union =
        [
            Global(PermissionCodes.AdminManageUsers),
            Global(PermissionCodes.AdminManageRoles),
            Global(PermissionCodes.AdminAssignRoles),
            Global(PermissionCodes.AdminManageUsers)
        ];

        Assert.True(AdministratorCapacityRules.IsEffectiveAdministrator(true, union));
    }

    [Theory]
    [InlineData(PermissionCodes.AdminManageUsers)]
    [InlineData(PermissionCodes.AdminManageRoles)]
    [InlineData(PermissionCodes.AdminAssignRoles)]
    public void AMissingPermission_DoesNotMakeAnAdministrator(string missing)
    {
        PermissionGrant[] grants = [.. AllAdminGrants().Where(g => g.PermissionCode != missing)];

        Assert.False(AdministratorCapacityRules.IsEffectiveAdministrator(true, grants));
    }

    [Fact]
    public void AnInactiveAccount_IsNeverAnAdministrator()
    {
        Assert.False(AdministratorCapacityRules.IsEffectiveAdministrator(false, AllAdminGrants()));
    }

    [Fact]
    public void ScopedGrants_DoNotMakeAnAdministrator()
    {
        PermissionGrant[] scoped =
        [
            InEstablishment(PermissionCodes.AdminManageUsers, EstablishmentA),
            InEstablishment(PermissionCodes.AdminManageRoles, EstablishmentA),
            InEstablishment(PermissionCodes.AdminAssignRoles, EstablishmentA)
        ];

        Assert.False(AdministratorCapacityRules.IsEffectiveAdministrator(true, scoped));
    }

    [Fact]
    public void AdministrativeCodesAreExactlyTheThreeApprovedOnes()
    {
        Assert.Equal(
            [PermissionCodes.AdminManageUsers, PermissionCodes.AdminManageRoles, PermissionCodes.AdminAssignRoles],
            AdministratorCapacityRules.RequiredPermissionCodes);
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(2, 1, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, false)]
    public void TheGuard_OnlyRejectsLeavingTheSystemWithNoAdministrator_WhenOneExisted(
        int before, int after, bool expected)
    {
        Assert.Equal(expected, AdministratorCapacityRules.LeavesNoAdministrator(before, after));
    }

    // --- Subconjunto ---

    [Fact]
    public void AnActorHoldingEveryPermission_MayGrant()
    {
        PermissionGrant[] actor = [Global(PermissionCodes.BranchesUpdate), Global(PermissionCodes.BranchesCreate)];

        Assert.Equal(
            EscalationVerdict.Allowed,
            PrivilegeEscalationRules.CanGrant(
                actor, [IdOf(PermissionCodes.BranchesUpdate), IdOf(PermissionCodes.BranchesCreate)], ResourceScope.Global));
    }

    [Fact]
    public void AMissingPermission_DeniesTheWholeGrant()
    {
        PermissionGrant[] actor = [Global(PermissionCodes.BranchesUpdate)];

        Assert.Equal(
            EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(
                actor, [IdOf(PermissionCodes.BranchesUpdate), IdOf(PermissionCodes.AdminManageCatalogs)], ResourceScope.Global));
    }

    [Fact]
    public void AnEmptyRole_RequiresNothing()
    {
        Assert.Equal(
            EscalationVerdict.Allowed,
            PrivilegeEscalationRules.CanGrant([], [], ResourceScope.Global));
    }

    [Fact]
    public void AnUnknownPermissionId_IsDenied_EvenWhenTheRestIsHeld()
    {
        PermissionGrant[] actor = [Global(PermissionCodes.BranchesUpdate)];

        Assert.Equal(
            EscalationVerdict.UnknownPermission,
            PrivilegeEscalationRules.CanGrant(
                actor, [IdOf(PermissionCodes.BranchesUpdate), PermissionId.New()], ResourceScope.Global));
    }

    [Fact]
    public void AnEstablishmentGrant_DoesNotCoverAGlobalTarget_NorAnotherEstablishment()
    {
        PermissionGrant[] actor = [InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA)];
        PermissionId[] ids = [IdOf(PermissionCodes.BranchesUpdate)];

        Assert.Equal(EscalationVerdict.Allowed,
            PrivilegeEscalationRules.CanGrant(actor, ids, ResourceScope.ForEstablishment(EstablishmentA)));
        Assert.Equal(EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(actor, ids, ResourceScope.ForEstablishment(EstablishmentB)));
        Assert.Equal(EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(actor, ids, ResourceScope.Global));
    }

    [Fact]
    public void AnEstablishmentGrant_CoversABranchOfThatEstablishment_OnlyWhenItWasResolved()
    {
        PermissionGrant[] actor = [InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA)];
        PermissionId[] ids = [IdOf(PermissionCodes.BranchesUpdate)];

        Assert.Equal(EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(actor, ids, ResourceScope.ForBranch(BranchOfA, null)));
    }

    [Fact]
    public void GlobalOnlyPermissions_RequireAGlobalGrant()
    {
        PermissionGrant[] scopedOnly = [InEstablishment(PermissionCodes.AdminManageUsers, EstablishmentA)];
        PermissionId[] ids = [IdOf(PermissionCodes.AdminManageUsers)];

        Assert.Equal(EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(scopedOnly, ids, ResourceScope.ForEstablishment(EstablishmentA)));
        Assert.Equal(EscalationVerdict.Allowed,
            PrivilegeEscalationRules.CanGrant([Global(PermissionCodes.AdminManageUsers)], ids, ResourceScope.Global));
    }

    [Fact]
    public void ThePermissionOfOneGrant_IsNeverCombinedWithTheScopeOfAnother()
    {
        PermissionGrant[] actor =
        [
            InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA),
            InEstablishment(PermissionCodes.BranchesCreate, EstablishmentB)
        ];

        Assert.Equal(
            EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(
                actor,
                [IdOf(PermissionCodes.BranchesUpdate), IdOf(PermissionCodes.BranchesCreate)],
                ResourceScope.ForEstablishment(EstablishmentA)));
    }

    [Fact]
    public void AStructurallyInvalidGrant_GrantsNothing()
    {
        PermissionGrant[] invalid = [new(PermissionCodes.BranchesUpdate, ScopeType.Establishment, null, null)];

        Assert.Equal(
            EscalationVerdict.NotHeld,
            PrivilegeEscalationRules.CanGrant(
                invalid, [IdOf(PermissionCodes.BranchesUpdate)], ResourceScope.ForEstablishment(EstablishmentA)));
    }

    [Theory]
    [InlineData("unknown:code")]
    [InlineData(PermissionCodes.ProfilesReadOwn)]
    [InlineData("")]
    public void CanGrantCode_UnknownOrBaseCodes_AreDenied(string code)
    {
        Assert.Equal(
            EscalationVerdict.UnknownPermission,
            PrivilegeEscalationRules.CanGrantCode([Global(PermissionCodes.BranchesUpdate)], code, ResourceScope.Global));
    }

    [Fact]
    public void HoldsCode_RequiresAnEffectiveGrant_InAnyValidScope()
    {
        Assert.True(PrivilegeEscalationRules.HoldsCode(
            [InEstablishment(PermissionCodes.BranchesUpdate, EstablishmentA)], PermissionCodes.BranchesUpdate));
        Assert.False(PrivilegeEscalationRules.HoldsCode([], PermissionCodes.BranchesUpdate));
        Assert.False(PrivilegeEscalationRules.HoldsCode(
            [Global(PermissionCodes.BranchesUpdate)], PermissionCodes.ProfilesReadOwn));
    }
}
