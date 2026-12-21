using Lyria.Domain.Permissions;
using Lyria.Domain.Users.UserRoles;
using Xunit;

namespace Lyria.Domain.UnitTests.Permissions;

public sealed class PermissionCatalogTests
{
    private static readonly string[] GlobalOnlyCodes =
    [
        "admin:manage-users",
        "admin:manage-roles",
        "admin:assign-roles",
        "admin:manage-catalogs",
        "establishments:create",
        "establishments:change-status",
        "branches:change-status"
    ];

    private static readonly string[] ScopedCodes =
    [
        "establishments:update",
        "branches:create",
        "branches:update",
        "branches:manage-hours",
        "branches:manage-services",
        "branches:manage-images",
        "branches:manage-dietary"
    ];

    private static readonly string[] BaseCodes =
    [
        "profiles:read-own",
        "profiles:update-own",
        "profiles:manage-dietary-needs",
        "media:upload-images"
    ];

    [Fact]
    public void TheUploadPermission_IsABasePermission_ThatNoRoleCanStoreOrAssign()
    {
        PermissionDefinition upload = Assert.IsType<PermissionDefinition>(PermissionCatalog.Find("media:upload-images"));

        Assert.Equal(PermissionKind.Base, upload.Kind);
        Assert.False(upload.IsPrivileged);
        Assert.False(upload.IsStored);
        Assert.Null(upload.Id);
        Assert.Empty(upload.AllowedScopes);
        Assert.DoesNotContain(PermissionCatalog.Stored, d => d.Code == "media:upload-images");
    }

    [Fact]
    public void Catalog_ContainsExactlyTheApprovedCodes()
    {
        string[] expected = [.. GlobalOnlyCodes, .. ScopedCodes, .. BaseCodes];

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            PermissionCatalog.All.Select(d => d.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Catalog_CodesAreUnique()
    {
        string[] codes = [.. PermissionCatalog.All.Select(d => d.Code)];

        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Catalog_CodesFollowTheAreaActionFormat()
    {
        foreach (PermissionDefinition definition in PermissionCatalog.All)
        {
            var permission = Permission.Create(PermissionId.New(), definition.Code);

            Assert.Equal(definition.Code, permission.Code);
        }
    }

    [Fact]
    public void Catalog_IdentifiersAreStableUniqueAndNonEmpty()
    {
        PermissionId[] ids = [.. PermissionCatalog.Stored.Select(d => d.Id!.Value)];

        Assert.All(ids, id => Assert.NotEqual(Guid.Empty, id.Value));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void GlobalOnlyPermissions_AdmitOnlyTheGlobalScope()
    {
        foreach (string code in GlobalOnlyCodes)
        {
            PermissionDefinition definition = PermissionCatalog.Find(code)!;

            Assert.Equal(PermissionKind.GlobalOnly, definition.Kind);
            Assert.True(definition.IsPrivileged);
            Assert.Equal([ScopeType.Global], definition.AllowedScopes);
            Assert.True(definition.AllowsScope(ScopeType.Global));
            Assert.False(definition.AllowsScope(ScopeType.Establishment));
            Assert.False(definition.AllowsScope(ScopeType.Branch));
        }
    }

    [Fact]
    public void ScopedPermissions_AdmitTheirDeclaredScopes()
    {
        foreach (string code in ScopedCodes)
        {
            PermissionDefinition definition = PermissionCatalog.Find(code)!;

            Assert.Equal(PermissionKind.Scoped, definition.Kind);
            Assert.True(definition.IsPrivileged);
            Assert.True(definition.AllowsScope(ScopeType.Global));
            Assert.True(definition.AllowsScope(ScopeType.Establishment));
        }
    }

    [Theory]
    [InlineData("establishments:update")]
    [InlineData("branches:create")]
    public void EstablishmentLevelPermissions_DoNotAdmitTheBranchScope(string code)
    {
        Assert.False(PermissionCatalog.Find(code)!.AllowsScope(ScopeType.Branch));
    }

    [Theory]
    [InlineData("branches:update")]
    [InlineData("branches:manage-hours")]
    [InlineData("branches:manage-services")]
    [InlineData("branches:manage-images")]
    [InlineData("branches:manage-dietary")]
    public void BranchLevelPermissions_AdmitTheBranchScope(string code)
    {
        Assert.True(PermissionCatalog.Find(code)!.AllowsScope(ScopeType.Branch));
    }

    [Fact]
    public void BasePermissions_AreNotPrivilegedNotStoredAndHaveNoScopes()
    {
        foreach (string code in BaseCodes)
        {
            PermissionDefinition definition = PermissionCatalog.Find(code)!;

            Assert.Equal(PermissionKind.Base, definition.Kind);
            Assert.False(definition.IsPrivileged);
            Assert.False(definition.IsStored);
            Assert.Null(definition.Id);
            Assert.Empty(definition.AllowedScopes);
        }
    }

    [Fact]
    public void StoredPermissions_AreExactlyThePrivilegedOnes()
    {
        Assert.Equal(
            GlobalOnlyCodes.Length + ScopedCodes.Length,
            PermissionCatalog.Stored.Count);
        Assert.All(PermissionCatalog.Stored, d => Assert.True(d.IsPrivileged));
        Assert.DoesNotContain(PermissionCatalog.Stored, d => d.Kind == PermissionKind.Base);
    }

    [Theory]
    [InlineData("admin:view-audit")]
    [InlineData("establishments:read")]
    [InlineData("branches:read")]
    [InlineData("establishments:suspend")]
    [InlineData("admin:change-user-status")]
    [InlineData("admin:read-user-roles")]
    [InlineData("admin:read-user-restrictions")]
    [InlineData("admin:manage-user-restrictions")]
    public void Catalog_DoesNotContainPermissionsOutsideTheApprovedSet(string code)
    {
        Assert.False(PermissionCatalog.Contains(code));
    }

    [Fact]
    public void Find_WithUnknownOrNullCode_ReturnsNull()
    {
        Assert.Null(PermissionCatalog.Find("unknown:code"));
        Assert.Null(PermissionCatalog.Find(null));
    }

    [Fact]
    public void PermissionCodes_MatchTheCatalogDefinitions()
    {
        string[] constants = [.. typeof(PermissionCodes)
            .GetFields()
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)];

        Assert.Equal(
            PermissionCatalog.All.Select(d => d.Code).Order(StringComparer.Ordinal),
            constants.Order(StringComparer.Ordinal));
    }
}
