using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Results;
using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.Features.BranchImages;

/// <summary>
/// Única implementación de "agregar una imagen a la galería de una sede" y de la regla de la imagen
/// principal. La usan el registro por URL (JSON) y la carga de archivos, de modo que ambas rutas
/// aplican exactamente las mismas reglas.
/// </summary>
internal static class BranchImageRegistration
{
    /// <summary>
    /// Registra la imagen. <paramref name="maxActiveImages"/> limita las imágenes activas de la sede
    /// (<c>null</c> no limita) y <paramref name="promoteWhenNoPrimary"/> convierte la nueva en principal
    /// si la sede aún no tiene una activa, aunque no se haya pedido.
    /// </summary>
    public static async Task<Result<BranchImage>> RegisterAsync(
        IBranchImageRepository imageRepository,
        BranchImageId imageId,
        EstablishmentBranchId branchId,
        string url,
        string fileName,
        string? alternativeText,
        bool isPrimary,
        int? sortOrder,
        string? storageKey,
        string? mimeType,
        int? maxActiveImages,
        bool promoteWhenNoPrimary,
        Action<BranchImage>? beforeSave,
        CancellationToken cancellationToken)
    {
        // El bloqueo cubre desde la lectura de la galería hasta la confirmación: dos cargas simultáneas
        // no pueden dejar dos imágenes principales ni superar el máximo.
        await using IAsyncDisposable? gallery =
            await imageRepository.TryLockGalleryAsync(branchId, cancellationToken);

        if (gallery is null)
        {
            return Result.Failure<BranchImage>(BranchImageErrors.GalleryBusy());
        }

        List<BranchImage> activeImages =
            await imageRepository.GetActiveByBranchIdAsync(branchId, cancellationToken);

        if (maxActiveImages is not null && activeImages.Count >= maxActiveImages)
        {
            return Result.Failure<BranchImage>(
                BranchImageErrors.GalleryLimitReached(maxActiveImages.Value));
        }

        int order = sortOrder
            ?? (activeImages.Count == 0 ? 0 : activeImages.Max(i => i.SortOrder) + 1);

        bool primary = isPrimary
            || (promoteWhenNoPrimary && !activeImages.Any(i => i.IsPrimary));

        var image = BranchImage.Create(
            imageId,
            branchId,
            url,
            fileName,
            alternativeText,
            primary,
            order,
            storageKey,
            mimeType);

        if (primary)
        {
            foreach (BranchImage existing in activeImages.Where(i => i.IsPrimary))
            {
                existing.UnsetPrimary();
            }
        }

        // Permite al llamador preparar datos que deben guardarse junto con la imagen (por ejemplo, la auditoría).
        beforeSave?.Invoke(image);

        imageRepository.Add(image);
        await imageRepository.SaveChangesAsync(cancellationToken);

        return Result.Success(image);
    }
}
