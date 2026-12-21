using Lyria.Application.Abstractions.Storage;

namespace Lyria.Application.Abstractions.Services;

/// <summary>
/// Límites vigentes de la carga de imágenes, ya normalizados y acotados. Los valores
/// provienen de la configuración <c>ImageStorage</c>.
/// </summary>
public interface IImageUploadPolicy
{
    /// <summary>Tamaño máximo en bytes de un archivo.</summary>
    long MaxFileSizeBytes { get; }

    /// <summary>Formatos aceptados (subconjunto de JPEG, PNG y WebP).</summary>
    IReadOnlySet<ImageFormat> AllowedFormats { get; }

    /// <summary>Máximo de imágenes activas por sede que admite la carga.</summary>
    int MaxActiveImagesPerBranch { get; }

    /// <summary>Máximo de píxeles (ancho por alto) de una imagen.</summary>
    long MaxImagePixels { get; }
}
