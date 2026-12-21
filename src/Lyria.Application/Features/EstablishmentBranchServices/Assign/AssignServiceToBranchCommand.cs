using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.EstablishmentBranchServices.Assign;

public sealed record AssignServiceToBranchCommand(
    Guid BranchId,
    Guid ServiceId,
    bool IsAvailable,
    string? Observation) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageServices, BranchId);
}
