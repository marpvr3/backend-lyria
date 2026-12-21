using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.Users.GetById;

public sealed record GetUserByIdQuery(Guid Id)
    : IQuery<Result<UserResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ReadUserOwnOrAdmin(Id);
}
