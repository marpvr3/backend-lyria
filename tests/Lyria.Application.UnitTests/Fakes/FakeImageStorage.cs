using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>Almacenamiento en memoria con inyección de fallos.</summary>
internal sealed class FakeImageStorage : IImageStorage
{
    public const string BaseUrl = "https://files.test/media";

    private readonly Dictionary<string, byte[]> _files = [];

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public List<string> Deleted { get; } = [];

    public int SaveCalls { get; private set; }

    /// <summary>Si se define, el guardado falla con ella.</summary>
    public ImageStorageException? SaveFailure { get; set; }

    /// <summary>Si se define, el borrado falla con ella.</summary>
    public ImageStorageException? DeleteFailure { get; set; }

    public Task<StoredImage> SaveAsync(
        string folder,
        Guid fileId,
        string extension,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        SaveCalls++;

        if (SaveFailure is not null)
        {
            throw SaveFailure;
        }

        string key = $"{folder}/{fileId:N}{extension}";
        _files[key] = content.ToArray();

        return Task.FromResult(new StoredImage(key, $"{BaseUrl}/{key}"));
    }

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        if (DeleteFailure is not null)
        {
            throw DeleteFailure;
        }

        Deleted.Add(storageKey);
        _files.Remove(storageKey);

        return Task.CompletedTask;
    }
}

/// <summary>Analizador cuyo veredicto se fija desde la prueba.</summary>
internal sealed class FakeImageInspector : IImageInspector
{
    public ImageInspection Result { get; set; } = new(ImageInspectionStatus.Valid, ImageFormat.Png, 10, 10);

    public int Calls { get; private set; }

    public long? LastMaxPixels { get; private set; }

    public ImageInspection Inspect(ReadOnlySpan<byte> content, long maxPixels)
    {
        Calls++;
        LastMaxPixels = maxPixels;

        return Result;
    }
}

internal sealed class FakeImageUploadPolicy : IImageUploadPolicy
{
    public long MaxFileSizeBytes { get; set; } = 1024;

    public IReadOnlySet<ImageFormat> AllowedFormats { get; set; } =
        new HashSet<ImageFormat> { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.WebP };

    public int MaxActiveImagesPerBranch { get; set; } = 3;

    public long MaxImagePixels { get; set; } = 1_000_000;
}

/// <summary>
/// Evaluador que responde por separado a la comprobación del permiso base de carga (<c>EvaluateAccessAsync</c>) y a
/// la de administración de la sede (<c>EvaluateAsync</c> con un requisito de gestión de imágenes).
/// </summary>
internal sealed class ScriptedPermissionEvaluator(
    Lyria.Application.Abstractions.Security.AuthorizationOutcome access,
    Lyria.Application.Abstractions.Security.AuthorizationOutcome manage)
    : Lyria.Application.Abstractions.Security.IPermissionEvaluator
{
    public List<string> AccessChecks { get; } = [];

    public List<Lyria.Application.Abstractions.Security.AccessRequirement> Requirements { get; } = [];

    public ValueTask<Lyria.Application.Abstractions.Security.AuthorizationOutcome> EvaluateAccessAsync(
        string permissionCode, CancellationToken cancellationToken)
    {
        AccessChecks.Add(permissionCode);

        return new ValueTask<Lyria.Application.Abstractions.Security.AuthorizationOutcome>(access);
    }

    public ValueTask<Lyria.Application.Abstractions.Security.AuthorizationOutcome> EvaluateAsync(
        Lyria.Application.Abstractions.Security.AccessRequirement required, CancellationToken cancellationToken)
    {
        Requirements.Add(required);

        return new ValueTask<Lyria.Application.Abstractions.Security.AuthorizationOutcome>(manage);
    }
}

/// <summary>
/// Doble del registro de eventos de operaciones exitosas. Conserva lo preparado y, si se le da un diario, el orden
/// respecto a otros pasos (por ejemplo, el guardado).
/// </summary>
internal sealed class FakeSecurityEventStager : Lyria.Application.Abstractions.Security.ISecurityEventStager
{
    public List<Lyria.Application.Common.Authorization.SecurityEventDraft> Staged { get; } = [];

    public List<string>? Journal { get; set; }

    public void Stage(Lyria.Application.Common.Authorization.SecurityEventDraft draft)
    {
        Staged.Add(draft);
        Journal?.Add("stage");
    }
}
