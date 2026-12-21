using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.UserRoles.SetActiveStatus;

public sealed record SetUserRoleActiveStatusCommand(
    Guid UserId,
    Guid UserRoleId,
    bool IsActive) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.AssignRoles;
}
