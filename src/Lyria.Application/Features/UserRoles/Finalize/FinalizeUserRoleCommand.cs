using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.UserRoles.Finalize;

public sealed record FinalizeUserRoleCommand(
    Guid UserId,
    Guid UserRoleId) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.AssignRoles;
}
