using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.EstablishmentCategories.Update;

public sealed record UpdateEstablishmentCategoryCommand(
    Guid Id,
    string Name,
    string? Description,
    string? IconUrl,
    int SortOrder) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageCatalogs;
}
