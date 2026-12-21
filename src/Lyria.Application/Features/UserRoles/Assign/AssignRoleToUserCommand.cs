using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Application.Features.UserRoles.Assign;

public sealed record AssignRoleToUserCommand(
    Guid UserId,
    Guid RoleId,
    string ScopeType,
    Guid? EstablishmentId,
    Guid? BranchId) : ICommand<UserRoleId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.AssignRoles;
}
