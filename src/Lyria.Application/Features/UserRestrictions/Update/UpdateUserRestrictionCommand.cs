using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.UserRestrictions.Update;

public sealed record UpdateUserRestrictionCommand(
    Guid UserId,
    Guid RestrictionId,
    string ImportanceLevel) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageOwnRestrictions(UserId);
}
