using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchImages.Reorder;

public sealed record ReorderBranchImagesCommand(
    Guid BranchId,
    IReadOnlyList<ImageOrderItem> Images) : ICommand,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageImages, BranchId);
}

public sealed record ImageOrderItem(
    Guid ImageId,
    int SortOrder);
