using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.UserRestrictions.GetByUserId;

public sealed record GetUserRestrictionsQuery(Guid UserId)
    : IQuery<Result<IReadOnlyList<UserRestrictionResponse>>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ReadOwnRestrictions(UserId);
}
