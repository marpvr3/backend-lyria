using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.BranchSchedules.GetWeekly;

public sealed record GetBranchWeeklyScheduleQuery(Guid BranchId)
    : IQuery<Result<BranchWeeklyScheduleResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.Contained;
}
