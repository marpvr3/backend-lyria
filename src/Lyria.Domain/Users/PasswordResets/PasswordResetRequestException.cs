using Lyria.Domain.Exceptions;

namespace Lyria.Domain.Users.PasswordResets;

public sealed class PasswordResetRequestException : DomainException
{
    public PasswordResetRequestException(string message)
        : base(message)
    {
    }

    public PasswordResetRequestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
