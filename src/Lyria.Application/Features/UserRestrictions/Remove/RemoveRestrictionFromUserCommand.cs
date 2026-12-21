using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.UserRestrictions.Remove;

public sealed record RemoveRestrictionFromUserCommand(
    Guid UserId,
    Guid RestrictionId) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageOwnRestrictions(UserId);
}
