using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.EstablishmentBranchServices.GetByIds;

public sealed record GetBranchServiceByIdsQuery(
    Guid BranchId,
    Guid ServiceId)
    : IQuery<Result<EstablishmentBranchServiceResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.Contained;
}
