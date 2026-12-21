using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchSpecialSchedules.UpdateTimeZone;

public sealed record UpdateBranchTimeZoneCommand(
    Guid BranchId,
    string TimeZoneId) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesUpdate, BranchId);
}
