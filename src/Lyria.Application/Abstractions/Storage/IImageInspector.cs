namespace Lyria.Application.Abstractions.Storage;

public enum ImageInspectionStatus
{
    /// <summary>El contenido es una imagen íntegra de un formato permitido.</summary>
    Valid,

    /// <summary>La firma no corresponde a ningún formato permitido (o el formato no es soportado).</summary>
    Unrecognized,

    /// <summary>La firma es válida, pero el contenido está incompleto, alterado o es inconsistente.</summary>
    Corrupted,

    /// <summary>La imagen es válida, pero supera el máximo de píxeles permitido.</summary>
    TooManyPixels
}

/// <summary>Resultado del análisis de un archivo de imagen.</summary>
public sealed record ImageInspection(
    ImageInspectionStatus Status,
    ImageFormat Format,
    int Width,
    int Height)
{
    public static ImageInspection Unrecognized { get; } = new(ImageInspectionStatus.Unrecognized, default, 0, 0);

    public static ImageInspection Corrupted(ImageFormat format) => new(ImageInspectionStatus.Corrupted, format, 0, 0);
}

/// <summary>
/// Analiza el contenido real de un archivo: firma, estructura e integridad. No confía en el
/// nombre, la extensión ni el tipo de contenido declarados por el cliente.
/// </summary>
public interface IImageInspector
{
    /// <param name="content">Bytes completos del archivo.</param>
    /// <param name="maxPixels">Máximo de píxeles (ancho por alto) que se acepta.</param>
    ImageInspection Inspect(ReadOnlySpan<byte> content, long maxPixels);
}
