using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Media;
using Microsoft.Extensions.Options;

namespace Lyria.Infrastructure.Services;

/// <summary>
/// Límites de carga normalizados desde <see cref="ImageStorageOptions"/>. Un valor ausente o
/// fuera de rango no abre la puerta: se sustituye por el predeterminado o por el tope absoluto.
/// </summary>
internal sealed class ImageUploadPolicy(IOptions<ImageStorageOptions> options) : IImageUploadPolicy
{
    private const long MaxAllowedPixels = 100_000_000;

    public long MaxFileSizeBytes
    {
        get
        {
            long configured = options.Value.MaxFileSizeBytes;

            return configured <= 0
                ? ImageStorageOptions.DefaultMaxFileSizeBytes
                : Math.Min(configured, ImageStorageOptions.MaxAllowedFileSizeBytes);
        }
    }

    public IReadOnlySet<ImageFormat> AllowedFormats
    {
        get
        {
            string[]? configured = options.Value.AllowedFormats;

            if (configured is null || configured.Length == 0)
            {
                return new HashSet<ImageFormat> { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.WebP };
            }

            // Un nombre desconocido se ignora: la lista solo puede restringir, nunca ampliar.
            var formats = new HashSet<ImageFormat>();

            foreach (string name in configured)
            {
                if (ImageFormats.TryParse(name, out ImageFormat format))
                {
                    formats.Add(format);
                }
            }

            return formats;
        }
    }

    public int MaxActiveImagesPerBranch
    {
        get
        {
            int configured = options.Value.MaxActiveImagesPerBranch;

            return configured <= 0
                ? ImageStorageOptions.DefaultMaxActiveImagesPerBranch
                : Math.Min(configured, ImageStorageOptions.MaxAllowedImagesPerBranch);
        }
    }

    public long MaxImagePixels
    {
        get
        {
            long configured = options.Value.MaxImagePixels;

            return configured <= 0
                ? ImageStorageOptions.DefaultMaxImagePixels
                : Math.Min(configured, MaxAllowedPixels);
        }
    }
}
