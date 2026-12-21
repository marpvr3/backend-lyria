using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Roles;

namespace Lyria.Application.Features.Roles.Create;

public sealed record CreateRoleCommand(
    string Name,
    string? Description) : ICommand<RoleId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageRoles;
}
