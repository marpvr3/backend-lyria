using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Users.PasswordResets;

public readonly record struct PasswordResetRequestId(Guid Value) : IStronglyTypedId<Guid>
{
    public static PasswordResetRequestId New() => new(Guid.NewGuid());
}
