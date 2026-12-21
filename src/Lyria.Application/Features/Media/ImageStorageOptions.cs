namespace Lyria.Application.Features.Media;

/// <summary>
/// Opciones de la sección <c>ImageStorage</c>: dónde se guardan las imágenes cargadas, cómo se
/// publican y qué límites se aplican.
/// </summary>
/// <remarks>
/// No se validan al arrancar: un ambiente que no habilita la carga de imágenes no debe impedir el
/// inicio de la API. Si falta <see cref="Directory"/> o <see cref="PublicBaseUrl"/>, los endpoints de
/// carga responden 503 y el resto de la API no se ve afectado.
/// </remarks>
public sealed class ImageStorageOptions
{
    public const string SectionName = "ImageStorage";

    /// <summary>5 MB: una fotografía de teléfono (12 MP) en JPEG suele pesar entre 2 y 4 MB.</summary>
    public const long DefaultMaxFileSizeBytes = 5L * 1024 * 1024;

    /// <summary>Tope absoluto: el archivo se mantiene en memoria mientras se analiza.</summary>
    public const long MaxAllowedFileSizeBytes = 20L * 1024 * 1024;

    public const int DefaultMaxActiveImagesPerBranch = 10;

    public const int MaxAllowedImagesPerBranch = 50;

    /// <summary>40 MP (por ejemplo 8000 x 5000): protege a clientes y procesos de bombas de descompresión.</summary>
    public const long DefaultMaxImagePixels = 40_000_000;

    /// <summary>
    /// Directorio persistente de almacenamiento (ruta absoluta). Debe estar fuera del directorio de
    /// publicación de la aplicación para que un despliegue no lo sobrescriba ni lo borre.
    /// </summary>
    public string? Directory { get; set; }

    /// <summary>
    /// URL pública base absoluta con la que se construyen las URL de los archivos, por ejemplo
    /// <c>https://api.lyria.example/media</c>. Su ruta es la que la API publica.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    public long MaxFileSizeBytes { get; set; } = DefaultMaxFileSizeBytes;

    /// <summary>Formatos permitidos: <c>jpeg</c>, <c>png</c>, <c>webp</c>. Si se omite, los tres.</summary>
    public string[]? AllowedFormats { get; set; }

    public int MaxActiveImagesPerBranch { get; set; } = DefaultMaxActiveImagesPerBranch;

    public long MaxImagePixels { get; set; } = DefaultMaxImagePixels;
}
