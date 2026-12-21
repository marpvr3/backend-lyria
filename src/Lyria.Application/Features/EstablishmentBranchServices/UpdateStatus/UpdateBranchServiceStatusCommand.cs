using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.EstablishmentBranchServices.UpdateStatus;

public sealed record UpdateBranchServiceStatusCommand(
    Guid BranchId,
    Guid ServiceId,
    bool IsActive) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageServices, BranchId);
}
