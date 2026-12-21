using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchSpecialSchedules.Replace;

public sealed record ReplaceBranchSpecialSchedulesCommand(
    Guid BranchId,
    DateOnly Date,
    bool IsClosed,
    string? Reason,
    IReadOnlyList<SpecialScheduleTimeSlotItem> TimeSlots) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageHours, BranchId);
}

public sealed record SpecialScheduleTimeSlotItem(
    string? OpeningTime,
    string? ClosingTime,
    bool CrossesMidnight);
