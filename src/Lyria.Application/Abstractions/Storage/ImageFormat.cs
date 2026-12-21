namespace Lyria.Application.Abstractions.Storage;

/// <summary>
/// Formatos de imagen que el sistema acepta cargar. No hay otros: ampliar la lista exige un
/// analizador que sepa validarlos.
/// </summary>
public enum ImageFormat
{
    Jpeg,
    Png,
    WebP
}

/// <summary>
/// Datos canónicos de cada formato. El servidor decide el tipo MIME y la extensión a partir del
/// contenido analizado, nunca a partir de lo que declare el cliente.
/// </summary>
public static class ImageFormats
{
    public static string MimeType(this ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "image/jpeg",
        ImageFormat.Png => "image/png",
        ImageFormat.WebP => "image/webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Extensión canónica en minúsculas, con punto.</summary>
    public static string Extension(this ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => ".jpg",
        ImageFormat.Png => ".png",
        ImageFormat.WebP => ".webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Indica si la extensión declarada por el cliente corresponde al formato detectado.</summary>
    public static bool MatchesExtension(this ImageFormat format, string extension) => format switch
    {
        ImageFormat.Jpeg => extension is ".jpg" or ".jpeg",
        ImageFormat.Png => extension is ".png",
        ImageFormat.WebP => extension is ".webp",
        _ => false
    };

    /// <summary>Resuelve un nombre de formato de configuración (<c>jpeg</c>, <c>png</c>, <c>webp</c>).</summary>
    public static bool TryParse(string? name, out ImageFormat format)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "jpeg" or "jpg":
                format = ImageFormat.Jpeg;
                return true;
            case "png":
                format = ImageFormat.Png;
                return true;
            case "webp":
                format = ImageFormat.WebP;
                return true;
            default:
                format = default;
                return false;
        }
    }
}
