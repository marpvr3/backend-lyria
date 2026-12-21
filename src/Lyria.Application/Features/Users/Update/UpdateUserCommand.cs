using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.Users.Update;

public sealed record UpdateUserCommand(
    Guid UserId,
    string Name,
    string LastName,
    string? Phone,
    DateOnly? BirthDate,
    string? PhotoUrl) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.UpdateOwnProfile(UserId);
}
