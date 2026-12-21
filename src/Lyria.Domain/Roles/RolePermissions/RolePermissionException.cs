using Lyria.Domain.Exceptions;

namespace Lyria.Domain.Roles.RolePermissions;

public sealed class RolePermissionException : DomainException
{
    public RolePermissionException(string message)
        : base(message)
    {
    }

    public RolePermissionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
