using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.UserRestrictions.GetById;

public sealed record GetUserRestrictionByIdQuery(
    Guid UserId,
    Guid RestrictionId)
    : IQuery<Result<UserRestrictionResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ReadOwnRestrictions(UserId);
}
