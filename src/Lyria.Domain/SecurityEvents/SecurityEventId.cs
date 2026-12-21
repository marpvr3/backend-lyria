using Lyria.Domain.Abstractions;

namespace Lyria.Domain.SecurityEvents;

public readonly record struct SecurityEventId(Guid Value) : IStronglyTypedId<Guid>
{
    public static SecurityEventId New() => new(Guid.NewGuid());
}
