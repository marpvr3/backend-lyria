using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.UnitTests.Fakes;

internal sealed class FakeBranchImageRepository : IBranchImageRepository
{
    private readonly List<BranchImage> _images = [];
    public IReadOnlyList<BranchImage> Added => _images;
    public int SaveChangesCallCount { get; private set; }

    /// <summary>Si es <c>true</c>, el bloqueo de galería no se obtiene (otra operación lo retiene).</summary>
    public bool GalleryBusy { get; set; }

    /// <summary>Si se define, el guardado falla con esta excepción (simula una caída de persistencia).</summary>
    public Exception? SaveFailure { get; set; }

    public int GalleryLocksTaken { get; private set; }

    public int GalleryLocksHeld { get; private set; }

    /// <summary>Se invoca al iniciar cada guardado, antes de que pueda fallar.</summary>
    public Action? OnSave { get; set; }

    public void Seed(BranchImage image) => _images.Add(image);

    public Task<BranchImage?> GetByIdAsync(
        BranchImageId id,
        CancellationToken cancellationToken)
    {
        BranchImage? found = _images.FirstOrDefault(i => i.Id == id);
        return Task.FromResult(found);
    }

    public Task<List<BranchImage>> GetActiveByBranchIdAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken)
    {
        var result = _images
            .Where(i => i.BranchId == branchId && i.IsActive)
            .OrderBy(i => i.SortOrder)
            .ThenBy(i => i.CreatedAtUtc)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<IAsyncDisposable?> TryLockGalleryAsync(
        EstablishmentBranchId branchId,
        CancellationToken cancellationToken)
    {
        if (GalleryBusy)
        {
            return Task.FromResult<IAsyncDisposable?>(null);
        }

        GalleryLocksTaken++;
        GalleryLocksHeld++;

        return Task.FromResult<IAsyncDisposable?>(new Release(this));
    }

    public void Add(BranchImage image)
    {
        _images.Add(image);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        OnSave?.Invoke();

        if (SaveFailure is not null)
        {
            // La imagen ya se agregó en memoria: una persistencia real la descartaría al fallar.
            _images.RemoveAll(i => i.Id.Value != Guid.Empty && !_persisted.Contains(i));
            throw SaveFailure;
        }

        SaveChangesCallCount++;

        foreach (BranchImage image in _images)
        {
            _persisted.Add(image);
        }

        return Task.CompletedTask;
    }

    private readonly HashSet<BranchImage> _persisted = [];

    private sealed class Release(FakeBranchImageRepository owner) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            owner.GalleryLocksHeld--;
            return ValueTask.CompletedTask;
        }
    }
}
