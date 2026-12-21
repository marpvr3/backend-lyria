using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.Media;

/// <summary>Imagen recibida que ya superó todas las validaciones y puede almacenarse.</summary>
/// <param name="Content">Contenido completo del archivo.</param>
/// <param name="Format">Formato detectado a partir del contenido.</param>
/// <param name="FileName">Nombre de presentación saneado, con la extensión canónica del formato.</param>
/// <param name="Width">Ancho en píxeles.</param>
/// <param name="Height">Alto en píxeles.</param>
public sealed record ValidatedImage(
    byte[] Content,
    ImageFormat Format,
    string FileName,
    int Width,
    int Height)
{
    public string MimeType => Format.MimeType();

    public string Extension => Format.Extension();
}

/// <summary>
/// Validación común de toda carga de imagen (logo y galería). Ni el nombre ni el tipo de contenido
/// declarados por el cliente deciden nada: manda la firma y la estructura del archivo.
/// </summary>
public sealed class ImageUploadValidator(IImageUploadPolicy policy, IImageInspector inspector)
{
    private const int MaxFileNameLength = 255;

    private static readonly char[] ForbiddenFileNameCharacters = ['<', '>', ':', '"', '|', '?', '*'];

    public async Task<Result<ValidatedImage>> ValidateAsync(
        Stream? content,
        string? originalFileName,
        CancellationToken cancellationToken)
    {
        if (content is null)
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.FileRequired());
        }

        // Se lee un byte más que el máximo para distinguir "justo en el límite" de "excede": nunca se
        // confía en la longitud que declara el cliente.
        byte[] buffer = await ReadBoundedAsync(content, policy.MaxFileSizeBytes, cancellationToken);

        if (buffer.Length == 0)
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.FileRequired());
        }

        if (buffer.Length > policy.MaxFileSizeBytes)
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.TooLarge(policy.MaxFileSizeBytes));
        }

        string extension = Path.GetExtension(originalFileName ?? string.Empty).ToLowerInvariant();

        if (!policy.AllowedFormats.Any(format => format.MatchesExtension(extension)))
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.UnsupportedFormat());
        }

        ImageInspection inspection = inspector.Inspect(buffer, policy.MaxImagePixels);

        switch (inspection.Status)
        {
            case ImageInspectionStatus.Unrecognized:
                return Result.Failure<ValidatedImage>(ImageUploadErrors.UnsupportedFormat());

            case ImageInspectionStatus.Corrupted:
                return Result.Failure<ValidatedImage>(ImageUploadErrors.Corrupted());

            case ImageInspectionStatus.TooManyPixels:
                return Result.Failure<ValidatedImage>(ImageUploadErrors.DimensionsNotAllowed());
        }

        if (!policy.AllowedFormats.Contains(inspection.Format))
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.UnsupportedFormat());
        }

        if (!inspection.Format.MatchesExtension(extension))
        {
            return Result.Failure<ValidatedImage>(ImageUploadErrors.ExtensionMismatch());
        }

        return Result.Success(new ValidatedImage(
            buffer,
            inspection.Format,
            BuildDisplayName(originalFileName, inspection.Format),
            inspection.Width,
            inspection.Height));
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Stream content,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        long limit = maxBytes + 1;
        using var memory = new MemoryStream();
        byte[] chunk = new byte[81920];

        while (memory.Length < limit)
        {
            int toRead = (int)Math.Min(chunk.Length, limit - memory.Length);
            int read = await content.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken);

            if (read == 0)
            {
                break;
            }

            memory.Write(chunk, 0, read);
        }

        return memory.ToArray();
    }

    /// <summary>
    /// Nombre solo para mostrar: se descarta cualquier ruta y carácter de control, y la extensión es la
    /// canónica del formato detectado. El archivo se almacena siempre con un nombre generado.
    /// </summary>
    internal static string BuildDisplayName(string? originalFileName, ImageFormat format)
    {
        string extension = format.Extension();
        string name = originalFileName ?? string.Empty;

        int separator = name.LastIndexOfAny(['/', '\\']);
        if (separator >= 0)
        {
            name = name[(separator + 1)..];
        }

        string stem = Path.GetFileNameWithoutExtension(name);

        stem = new string([.. stem.Where(c =>
            !char.IsControl(c) && !ForbiddenFileNameCharacters.Contains(c))]).Trim().Trim('.');

        if (stem.Length == 0)
        {
            stem = "imagen";
        }

        int maxStem = MaxFileNameLength - extension.Length;
        if (stem.Length > maxStem)
        {
            stem = stem[..maxStem];
        }

        return stem + extension;
    }
}
