using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users.UserRoles;
using Xunit;

namespace Lyria.Domain.UnitTests.Permissions;

public sealed class PermissionGrantRulesTests
{
    private static readonly EstablishmentId EstablishmentA = EstablishmentId.New();
    private static readonly EstablishmentId EstablishmentB = EstablishmentId.New();
    private static readonly EstablishmentBranchId BranchOfA = EstablishmentBranchId.New();
    private static readonly EstablishmentBranchId OtherBranchOfA = EstablishmentBranchId.New();
    private static readonly EstablishmentBranchId BranchOfB = EstablishmentBranchId.New();

    private static PermissionDefinition Definition(string code) => PermissionCatalog.Find(code)!;

    private static PermissionGrant Global(string code) =>
        new(code, ScopeType.Global, null, null);

    private static PermissionGrant Establishment(string code, EstablishmentId id) =>
        new(code, ScopeType.Establishment, id, null);

    private static PermissionGrant Branch(
        string code,
        EstablishmentBranchId branchId,
        EstablishmentId? establishmentId = null) =>
        new(code, ScopeType.Branch, establishmentId, branchId);

    // --- Permisos solo Global ---

    [Fact]
    public void GlobalOnly_WithAGlobalGrant_CoversEveryResource()
    {
        PermissionGrant[] grants = [Global(PermissionCodes.AdminManageUsers)];
        PermissionDefinition definition = Definition(PermissionCodes.AdminManageUsers);

        Assert.True(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.True(PermissionGrantRules.Covers(grants, definition, ResourceScope.Global));
        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentA)));
        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
    }

    [Fact]
    public void GlobalOnly_WithAnEstablishmentGrant_IsDenied()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.AdminManageUsers, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.AdminManageUsers);

        Assert.False(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(grants, definition, ResourceScope.Global));
    }

    [Fact]
    public void GlobalOnly_WithABranchGrant_IsDenied()
    {
        PermissionGrant[] grants =
            [Branch(PermissionCodes.AdminManageUsers, BranchOfA, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.AdminManageUsers);

        Assert.False(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
    }

    [Theory]
    [InlineData(PermissionCodes.AdminManageUsers)]
    [InlineData(PermissionCodes.AdminManageRoles)]
    [InlineData(PermissionCodes.AdminAssignRoles)]
    [InlineData(PermissionCodes.AdminManageCatalogs)]
    [InlineData(PermissionCodes.EstablishmentsCreate)]
    [InlineData(PermissionCodes.EstablishmentsChangeStatus)]
    [InlineData(PermissionCodes.BranchesChangeStatus)]
    public void EveryGlobalOnlyPermission_RequiresAGlobalGrant(string code)
    {
        PermissionDefinition definition = Definition(code);

        Assert.True(PermissionGrantRules.HasEffectiveGrant([Global(code)], definition));
        Assert.False(PermissionGrantRules.HasEffectiveGrant(
            [Establishment(code, EstablishmentA)], definition));
        Assert.False(PermissionGrantRules.HasEffectiveGrant(
            [Branch(code, BranchOfA, EstablishmentA)], definition));
    }

    // --- Permisos con alcance: establecimiento ---

    [Fact]
    public void Scoped_EstablishmentGrant_CoversItsEstablishment()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.EstablishmentsUpdate, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.EstablishmentsUpdate);

        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentA)));
    }

    [Fact]
    public void Scoped_EstablishmentGrant_DoesNotCoverAnotherEstablishment()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.EstablishmentsUpdate, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.EstablishmentsUpdate);

        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentB)));
    }

    [Fact]
    public void Scoped_EstablishmentGrant_DoesNotCoverAGlobalResource()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.EstablishmentsUpdate, EstablishmentA)];

        Assert.False(PermissionGrantRules.Covers(
            grants, Definition(PermissionCodes.EstablishmentsUpdate), ResourceScope.Global));
    }

    // --- Permisos con alcance: sedes ---

    [Fact]
    public void Scoped_EstablishmentGrant_CoversTheBranchesOfThatEstablishment()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.BranchesUpdate, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);

        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(OtherBranchOfA, EstablishmentA)));
    }

    [Fact]
    public void Scoped_EstablishmentGrant_DoesNotCoverABranchOfAnotherEstablishment()
    {
        PermissionGrant[] grants = [Establishment(PermissionCodes.BranchesUpdate, EstablishmentA)];

        Assert.False(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesUpdate),
            ResourceScope.ForBranch(BranchOfB, EstablishmentB)));
    }

    [Fact]
    public void Scoped_BranchGrant_CoversOnlyItsOwnBranch()
    {
        PermissionGrant[] grants =
            [Branch(PermissionCodes.BranchesManageHours, BranchOfA, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.BranchesManageHours);

        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(OtherBranchOfA, EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfB, EstablishmentB)));
    }

    [Fact]
    public void Scoped_BranchGrant_DoesNotCoverTheEstablishmentOrGlobalResources()
    {
        PermissionGrant[] grants =
            [Branch(PermissionCodes.BranchesUpdate, BranchOfA, EstablishmentA)];
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);

        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(grants, definition, ResourceScope.Global));
    }

    [Fact]
    public void Scoped_BranchGrant_WithoutEstablishment_CoversItsBranchOnceTheEstablishmentIsResolved()
    {
        PermissionGrant[] grants = [Branch(PermissionCodes.BranchesUpdate, BranchOfA)];
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);

        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
    }

    [Fact]
    public void Scoped_BranchGrant_WithAnInconsistentEstablishment_IsDenied()
    {
        // La asignación dice que la sede pertenece a B, pero el recurso indica que es de A.
        PermissionGrant[] grants =
            [Branch(PermissionCodes.BranchesUpdate, BranchOfA, EstablishmentB)];

        Assert.False(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesUpdate),
            ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
    }

    [Fact]
    public void Scoped_UnresolvedBranch_IsCoveredOnlyByAGlobalGrant()
    {
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);
        ResourceScope unresolved = ResourceScope.ForBranch(BranchOfA, null);

        Assert.True(PermissionGrantRules.Covers(
            [Global(PermissionCodes.BranchesUpdate)], definition, unresolved));
        Assert.False(PermissionGrantRules.Covers(
            [Establishment(PermissionCodes.BranchesUpdate, EstablishmentA)], definition, unresolved));
        Assert.False(PermissionGrantRules.Covers(
            [Branch(PermissionCodes.BranchesUpdate, BranchOfA, EstablishmentA)], definition, unresolved));
        Assert.False(PermissionGrantRules.Covers(
            [Branch(PermissionCodes.BranchesUpdate, BranchOfA)], definition, unresolved));
    }

    // --- Alcances que el permiso no admite ---

    [Theory]
    [InlineData(PermissionCodes.EstablishmentsUpdate)]
    [InlineData(PermissionCodes.BranchesCreate)]
    public void EstablishmentLevelPermissions_GrantedOnABranch_AreIgnored(string code)
    {
        PermissionGrant[] grants = [Branch(code, BranchOfA, EstablishmentA)];
        PermissionDefinition definition = Definition(code);

        Assert.False(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForEstablishment(EstablishmentA)));
    }

    // --- Concesiones de varias asignaciones ---

    [Fact]
    public void AGrantIsEvaluatedWithItsOwnScope_NeverWithTheScopeOfAnotherAssignment()
    {
        // Rol 1 concede branches:update en el establecimiento A; rol 2 concede
        // branches:manage-hours en el establecimiento B. Ninguno otorga el permiso del otro.
        PermissionGrant[] grants =
        [
            Establishment(PermissionCodes.BranchesUpdate, EstablishmentA),
            Establishment(PermissionCodes.BranchesManageHours, EstablishmentB)
        ];

        Assert.True(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesUpdate),
            ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.False(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesUpdate),
            ResourceScope.ForBranch(BranchOfB, EstablishmentB)));
        Assert.False(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesManageHours),
            ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.True(PermissionGrantRules.Covers(
            grants,
            Definition(PermissionCodes.BranchesManageHours),
            ResourceScope.ForBranch(BranchOfB, EstablishmentB)));
    }

    [Fact]
    public void PermissionsFromSeveralRoles_AreCombined_WhenTheyShareThePermission()
    {
        PermissionGrant[] grants =
        [
            Establishment(PermissionCodes.BranchesUpdate, EstablishmentA),
            Establishment(PermissionCodes.BranchesUpdate, EstablishmentB)
        ];
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);

        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
        Assert.True(PermissionGrantRules.Covers(
            grants, definition, ResourceScope.ForBranch(BranchOfB, EstablishmentB)));
    }

    // --- Falla cerrada ante información desconocida o incoherente ---

    [Fact]
    public void WithoutGrants_NothingIsGranted()
    {
        PermissionDefinition definition = Definition(PermissionCodes.AdminManageUsers);

        Assert.False(PermissionGrantRules.HasEffectiveGrant([], definition));
        Assert.False(PermissionGrantRules.Covers([], definition, ResourceScope.Global));
    }

    [Fact]
    public void AnUnknownPermission_IsNeverGranted_EvenWithAGlobalGrantOfThatCode()
    {
        PermissionGrant[] grants = [Global("unknown:code")];
        PermissionDefinition? definition = PermissionCatalog.Find("unknown:code");

        Assert.Null(definition);
        Assert.False(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.False(PermissionGrantRules.Covers(grants, definition, ResourceScope.Global));
    }

    [Fact]
    public void ABasePermission_IsNeverGrantedByAGrant()
    {
        PermissionGrant[] grants = [Global(PermissionCodes.ProfilesReadOwn)];
        PermissionDefinition definition = Definition(PermissionCodes.ProfilesReadOwn);

        Assert.False(PermissionGrantRules.HasEffectiveGrant(grants, definition));
        Assert.False(PermissionGrantRules.Covers(grants, definition, ResourceScope.Global));
    }

    [Fact]
    public void AGrantOfAnotherCode_DoesNotGrantTheRequestedOne()
    {
        PermissionGrant[] grants = [Global(PermissionCodes.AdminManageRoles)];

        Assert.False(PermissionGrantRules.HasEffectiveGrant(
            grants, Definition(PermissionCodes.AdminManageUsers)));
    }

    [Theory]
    [InlineData(ScopeType.Global, true, false)]
    [InlineData(ScopeType.Global, false, true)]
    [InlineData(ScopeType.Establishment, false, false)]
    [InlineData(ScopeType.Establishment, true, true)]
    [InlineData(ScopeType.Branch, false, false)]
    public void StructurallyInvalidGrants_GrantNothing(
        ScopeType scope,
        bool withEstablishment,
        bool withBranch)
    {
        var grant = new PermissionGrant(
            PermissionCodes.BranchesUpdate,
            scope,
            withEstablishment ? EstablishmentA : null,
            withBranch ? BranchOfA : null);
        PermissionDefinition definition = Definition(PermissionCodes.BranchesUpdate);

        Assert.False(PermissionGrantRules.HasEffectiveGrant([grant], definition));
        Assert.False(PermissionGrantRules.Covers(
            [grant], definition, ResourceScope.ForBranch(BranchOfA, EstablishmentA)));
    }

    [Fact]
    public void AnUndefinedScope_GrantsNothing()
    {
        var grant = new PermissionGrant(PermissionCodes.BranchesUpdate, (ScopeType)99, null, null);

        Assert.False(PermissionGrantRules.HasEffectiveGrant(
            [grant], Definition(PermissionCodes.BranchesUpdate)));
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            PermissionGrantRules.HasEffectiveGrant(null!, Definition(PermissionCodes.AdminManageUsers)));
        Assert.Throws<ArgumentNullException>(() =>
            PermissionGrantRules.Covers([], Definition(PermissionCodes.AdminManageUsers), null!));
    }
}
