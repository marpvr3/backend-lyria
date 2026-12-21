using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Domain.Permissions;

namespace Lyria.Application.Features.BranchImages.GetByBranch;

/// <remarks>
/// La consulta administrativa de la galería exige <c>branches:manage-images</c> con cobertura de la
/// sede: quien puede administrar las imágenes de una sede puede verlas. No existe un permiso de
/// lectura de sedes en el catálogo y la galería pública ya es anónima, por lo que no se crea uno.
/// </remarks>
public sealed record GetBranchImagesQuery(Guid BranchId)
    : IQuery<Result<BranchImagesResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.ForBranch(PermissionCodes.BranchesManageImages, BranchId);
}
