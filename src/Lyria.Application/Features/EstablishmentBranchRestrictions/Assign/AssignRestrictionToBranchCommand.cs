using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.EstablishmentBranchRestrictions.Assign;

public sealed record AssignRestrictionToBranchCommand(
    Guid BranchId,
    Guid RestrictionId,
    RestrictionComplianceLevel ComplianceLevel,
    bool IsCertified,
    string? Observation) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageDietary, BranchId);
}
