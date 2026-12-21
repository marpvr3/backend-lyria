using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.Roles.Update;

public sealed record UpdateRoleCommand(
    Guid Id,
    string Name,
    string? Description) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageRoles;
}
