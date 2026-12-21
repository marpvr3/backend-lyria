using Lyria.Domain.Exceptions;

namespace Lyria.Domain.Users.EmailChanges;

public sealed class EmailChangeRequestException : DomainException
{
    public EmailChangeRequestException(string message)
        : base(message)
    {
    }

    public EmailChangeRequestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
