using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchImages.Create;

public sealed record CreateBranchImageCommand(
    Guid BranchId,
    string Url,
    string FileName,
    string? AlternativeText,
    bool IsPrimary,
    int SortOrder) : ICommand<BranchImageId>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageImages, BranchId);
}
