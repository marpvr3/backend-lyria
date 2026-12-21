using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>
/// Doble del escritor de eventos de seguridad: conserva los borradores recibidos.
/// </summary>
internal sealed class RecordingSecurityEventRecorder : ISecurityEventRecorder
{
    public List<SecurityEventDraft> Drafts { get; } = [];

    public Task RecordAsync(SecurityEventDraft draft, CancellationToken cancellationToken)
    {
        Drafts.Add(draft);
        return Task.CompletedTask;
    }

    /// <summary>Crea la auditoría de acceso con un limitador real y este registrador.</summary>
    public AccessAudit CreateAudit(ICurrentUser currentUser, TimeProvider? timeProvider = null) =>
        new(
            currentUser,
            this,
            new SecurityEventThrottle(timeProvider ?? TimeProvider.System),
            NullLogger<AccessAudit>.Instance);
}
