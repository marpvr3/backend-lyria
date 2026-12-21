using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.EstablishmentBranches.Update;

public sealed record UpdateEstablishmentBranchCommand(
    Guid Id,
    string Name,
    string Street,
    string? Number,
    string? AddressComplement,
    string? Neighborhood,
    string? City,
    string? Province,
    string? PostalCode,
    string? Country,
    decimal? Latitude,
    decimal? Longitude,
    string? Phone,
    string? WhatsApp,
    string? Email) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesUpdate, Id);
}
