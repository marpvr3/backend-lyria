using Lyria.Domain.Exceptions;

namespace Lyria.Domain.SecurityEvents;

public sealed class SecurityEventException : DomainException
{
    public SecurityEventException(string message)
        : base(message)
    {
    }

    public SecurityEventException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
