using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchSchedules.Replace;

public sealed record ReplaceBranchSchedulesCommand(
    Guid BranchId,
    IReadOnlyList<BranchScheduleItem> Schedules) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageHours, BranchId);
}

public sealed record BranchScheduleItem(
    int DayOfWeek,
    string? OpeningTime,
    string? ClosingTime,
    bool CrossesMidnight,
    bool IsClosed);
