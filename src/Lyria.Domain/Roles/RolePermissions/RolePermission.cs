using System.Diagnostics.CodeAnalysis;
using Lyria.Domain.Permissions;

namespace Lyria.Domain.Roles.RolePermissions;

/// <summary>
/// Asociación entre un rol y un permiso del catálogo. La identidad está formada por el rol
/// y el permiso, por lo que no puede repetirse la misma pareja.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "RolePermission is the name of the role-to-permission association in the authorization model, not a code-access permission")]
public sealed class RolePermission
{
    public RoleId RoleId { get; private set; }
    public PermissionId PermissionId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private RolePermission()
    {
    }

    private RolePermission(RoleId roleId, PermissionId permissionId, DateTime createdAtUtc)
    {
        RoleId = roleId;
        PermissionId = permissionId;
        CreatedAtUtc = createdAtUtc;
    }

    public static RolePermission Create(
        RoleId roleId,
        PermissionId permissionId,
        DateTime createdAtUtc)
    {
        if (roleId.Value == Guid.Empty)
        {
            throw new RolePermissionException("El rol es obligatorio.");
        }

        if (permissionId.Value == Guid.Empty)
        {
            throw new RolePermissionException("El permiso es obligatorio.");
        }

        return new RolePermission(roleId, permissionId, createdAtUtc);
    }
}
