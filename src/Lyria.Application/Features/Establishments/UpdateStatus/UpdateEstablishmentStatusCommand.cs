using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.Establishments.UpdateStatus;

public sealed record UpdateEstablishmentStatusCommand(
    Guid Id,
    bool IsActive) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ChangeEstablishmentStatus;
}
