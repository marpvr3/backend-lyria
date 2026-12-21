using System.Diagnostics.CodeAnalysis;

namespace Lyria.Application.Features.Media;

/// <summary>
/// Configuración de almacenamiento ya validada y resuelta. La comparten el almacenamiento local y
/// la publicación de archivos estáticos para que ambos coincidan siempre.
/// </summary>
/// <param name="PublicDirectory">Carpeta que se publica: es lo único servido por HTTP.</param>
/// <param name="TemporaryDirectory">Carpeta de escritura temporal. Nunca se publica.</param>
/// <param name="PublicBaseUrl">URL base absoluta, sin barra final.</param>
/// <param name="RequestPath">Ruta HTTP que publica la API (por ejemplo <c>/media</c>).</param>
public sealed record ImageStorageSettings(
    string PublicDirectory,
    string TemporaryDirectory,
    string PublicBaseUrl,
    string RequestPath)
{
    public const string PublicFolderName = "public";
    public const string TemporaryFolderName = "tmp";

    private static readonly string[] ReservedRequestPaths = ["/api", "/swagger"];

    public static bool TryResolve(
        ImageStorageOptions options,
        [NotNullWhen(true)] out ImageStorageSettings? settings,
        [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(options);

        settings = null;

        if (string.IsNullOrWhiteSpace(options.Directory))
        {
            problem = "No se configuró 'ImageStorage:Directory'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
        {
            problem = "No se configuró 'ImageStorage:PublicBaseUrl'.";
            return false;
        }

        if (!Path.IsPathFullyQualified(options.Directory))
        {
            problem = "'ImageStorage:Directory' debe ser una ruta absoluta.";
            return false;
        }

        string root = Path.GetFullPath(options.Directory);

        if (Path.GetPathRoot(root)!.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            problem = "'ImageStorage:Directory' no puede ser la raíz de una unidad.";
            return false;
        }

        // El directorio de publicación de la aplicación se reemplaza en cada despliegue.
        if (IsInside(AppContext.BaseDirectory, root))
        {
            problem = "'ImageStorage:Directory' no puede estar dentro del directorio de publicación de la aplicación.";
            return false;
        }

        if (!Uri.TryCreate(options.PublicBaseUrl.Trim(), UriKind.Absolute, out Uri? baseUri)
            || baseUri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(baseUri.Query)
            || !string.IsNullOrEmpty(baseUri.Fragment)
            || !string.IsNullOrEmpty(baseUri.UserInfo))
        {
            problem = "'ImageStorage:PublicBaseUrl' debe ser una URL absoluta http o https sin parámetros.";
            return false;
        }

        string requestPath = baseUri.AbsolutePath.TrimEnd('/');

        if (ReservedRequestPaths.Any(reserved =>
                requestPath.Equals(reserved, StringComparison.OrdinalIgnoreCase)
                || requestPath.StartsWith(reserved + "/", StringComparison.OrdinalIgnoreCase)))
        {
            problem = "La ruta de 'ImageStorage:PublicBaseUrl' coincide con una ruta reservada de la API.";
            return false;
        }

        settings = new ImageStorageSettings(
            Path.Combine(root, PublicFolderName),
            Path.Combine(root, TemporaryFolderName),
            baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            requestPath);
        problem = null;
        return true;
    }

    /// <summary>Indica si la API publica ella misma los archivos (la URL base tiene una ruta propia).</summary>
    public bool IsServedByApi => RequestPath.Length > 0;

    private static bool IsInside(string container, string candidate)
    {
        string normalizedContainer = Path.TrimEndingDirectorySeparator(Path.GetFullPath(container))
            + Path.DirectorySeparatorChar;
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(candidate)
            + Path.DirectorySeparatorChar;

        return normalizedCandidate.StartsWith(normalizedContainer, StringComparison.OrdinalIgnoreCase);
    }
}
