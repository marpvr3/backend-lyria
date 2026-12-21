using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Restrictions;

namespace Lyria.Application.Features.Restrictions.Create;

public sealed record CreateRestrictionCommand(
    string Name,
    string? Description) : ICommand<RestrictionId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageCatalogs;
}
