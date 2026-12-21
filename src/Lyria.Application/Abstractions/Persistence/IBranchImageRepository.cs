using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.Abstractions.Persistence;

public interface IBranchImageRepository
{
    Task<BranchImage?> GetByIdAsync(
        BranchImageId id,
        CancellationToken cancellationToken);

    Task<List<BranchImage>> GetActiveByBranchIdAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Serializa las escrituras que cambian la imagen principal o el tamaño de la galería de una
    /// sede. El bloqueo se mantiene hasta liberar el objeto devuelto. Devuelve <c>null</c> si otra
    /// operación lo retuvo más allá del tiempo de espera (el llamador responde "ocupado").
    /// </summary>
    Task<IAsyncDisposable?> TryLockGalleryAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken);

    void Add(BranchImage image);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
