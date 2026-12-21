using Lyria.Domain.Exceptions;

namespace Lyria.Domain.Permissions;

public sealed class PermissionException : DomainException
{
    public PermissionException(string message)
        : base(message)
    {
    }

    public PermissionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
