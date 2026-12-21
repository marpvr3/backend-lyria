using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Users.EmailChanges;

public readonly record struct EmailChangeRequestId(Guid Value) : IStronglyTypedId<Guid>
{
    public static EmailChangeRequestId New() => new(Guid.NewGuid());
}
