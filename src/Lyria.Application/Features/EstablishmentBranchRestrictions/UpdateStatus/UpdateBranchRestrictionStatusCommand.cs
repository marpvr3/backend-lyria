using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.EstablishmentBranchRestrictions.UpdateStatus;

public sealed record UpdateBranchRestrictionStatusCommand(
    Guid BranchId,
    Guid RestrictionId,
    bool IsActive) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageDietary, BranchId);
}
