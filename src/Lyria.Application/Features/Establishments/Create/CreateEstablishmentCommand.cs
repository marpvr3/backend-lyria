using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Establishments;

namespace Lyria.Application.Features.Establishments.Create;

public sealed record CreateEstablishmentCommand(
    Guid CategoryId,
    string Name,
    string Slug,
    string? Description,
    string? Website,
    string? Instagram,
    string? LogoUrl,
    string? ContactEmail,
    string? ContactPhone) : ICommand<EstablishmentId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.CreateEstablishment;
}
