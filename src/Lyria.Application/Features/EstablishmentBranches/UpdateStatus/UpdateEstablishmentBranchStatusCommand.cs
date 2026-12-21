using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.EstablishmentBranches.UpdateStatus;

public sealed record UpdateEstablishmentBranchStatusCommand(
    Guid Id,
    bool IsActive) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ChangeBranchStatus;
}
