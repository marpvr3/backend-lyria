using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Permissions;

public readonly record struct PermissionId(Guid Value) : IStronglyTypedId<Guid>
{
    public static PermissionId New() => new(Guid.NewGuid());
}
