using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchImages.UpdateMetadata;

public sealed record UpdateBranchImageMetadataCommand(
    Guid BranchId,
    Guid ImageId,
    string Url,
    string FileName,
    string? AlternativeText,
    int SortOrder) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageImages, BranchId);
}
