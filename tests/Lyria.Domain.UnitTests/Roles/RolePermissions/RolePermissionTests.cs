using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Xunit;

namespace Lyria.Domain.UnitTests.Roles.RolePermissions;

public sealed class RolePermissionTests
{
    private static readonly DateTime CreatedAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_WithValidIds_AssociatesRoleAndPermission()
    {
        var roleId = RoleId.New();
        var permissionId = PermissionId.New();

        var rolePermission = RolePermission.Create(roleId, permissionId, CreatedAtUtc);

        Assert.Equal(roleId, rolePermission.RoleId);
        Assert.Equal(permissionId, rolePermission.PermissionId);
        Assert.Equal(CreatedAtUtc, rolePermission.CreatedAtUtc);
    }

    [Fact]
    public void Create_WithEmptyRole_Throws()
    {
        Assert.Throws<RolePermissionException>(() =>
            RolePermission.Create(new RoleId(Guid.Empty), PermissionId.New(), CreatedAtUtc));
    }

    [Fact]
    public void Create_WithEmptyPermission_Throws()
    {
        Assert.Throws<RolePermissionException>(() =>
            RolePermission.Create(RoleId.New(), new PermissionId(Guid.Empty), CreatedAtUtc));
    }
}
