using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Services;

namespace Lyria.Application.Features.Services.Create;

public sealed record CreateServiceCommand(
    string Name,
    string? Description,
    string? IconUrl) : ICommand<ServiceId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ManageCatalogs;
}
