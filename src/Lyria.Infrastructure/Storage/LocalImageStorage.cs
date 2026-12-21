using System.Globalization;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Media;
using Microsoft.Extensions.Options;

namespace Lyria.Infrastructure.Storage;

/// <summary>
/// Almacenamiento en el disco local. Cada archivo se escribe primero en una carpeta temporal que
/// nunca se publica y se mueve a su ubicación definitiva en una sola operación, sin reemplazar nada:
/// un archivo incompleto no es visible jamás.
/// </summary>
/// <remarks>
/// El nombre del archivo lo decide el servidor (identificador + extensión canónica). La clave es una
/// ruta relativa de segmentos simples y la ruta física resultante se comprueba contra el directorio
/// autorizado, de modo que ninguna entrada puede escapar de él.
/// </remarks>
internal sealed class LocalImageStorage(IOptions<ImageStorageOptions> options) : IImageStorage
{
    private static readonly string[] AllowedExtensions = [".jpg", ".png", ".webp"];

    public async Task<StoredImage> SaveAsync(
        string folder,
        Guid fileId,
        string extension,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        ImageStorageSettings settings = ResolveSettings();

        if (!AllowedExtensions.Contains(extension, StringComparer.Ordinal))
        {
            throw new ImageStorageException("Extensión de almacenamiento no permitida.");
        }

        if (fileId == Guid.Empty || content.IsEmpty)
        {
            throw new ImageStorageException("Datos de almacenamiento inválidos.");
        }

        string key = $"{folder}/{fileId.ToString("N", CultureInfo.InvariantCulture)}{extension}";
        string destination = ResolveInside(settings.PublicDirectory, key);
        string temporary = Path.Combine(
            settings.TemporaryDirectory,
            Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".part");

        try
        {
            Directory.CreateDirectory(settings.TemporaryDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            // Sin sobrescritura: si el destino existiera, falla en lugar de reemplazarlo.
            File.Move(temporary, destination, overwrite: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ImageStorageException("No se pudo escribir el archivo en el almacenamiento.", exception);
        }
        finally
        {
            DeleteQuietly(temporary);
        }

        return new StoredImage(key, $"{settings.PublicBaseUrl}/{key}");
    }

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        ImageStorageSettings settings = ResolveSettings();
        string path = ResolveInside(settings.PublicDirectory, storageKey);

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ImageStorageException("No se pudo eliminar el archivo del almacenamiento.", exception);
        }

        return Task.CompletedTask;
    }

    private ImageStorageSettings ResolveSettings()
    {
        if (!ImageStorageSettings.TryResolve(options.Value, out ImageStorageSettings? settings, out string? problem))
        {
            throw new ImageStorageException(problem);
        }

        return settings;
    }

    /// <summary>
    /// Convierte una clave relativa en una ruta física dentro de <paramref name="root"/>. Rechaza
    /// segmentos vacíos, ocultos o con caracteres fuera de <c>[A-Za-z0-9._-]</c> y, por último,
    /// comprueba que la ruta normalizada siga dentro del directorio autorizado.
    /// </summary>
    internal static string ResolveInside(string root, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 300)
        {
            throw new ImageStorageException("Clave de almacenamiento inválida.");
        }

        foreach (string segment in key.Split('/'))
        {
            bool valid = segment.Length > 0
                && segment[0] != '.'
                && !segment.Contains("..", StringComparison.Ordinal)
                && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

            if (!valid)
            {
                throw new ImageStorageException("Clave de almacenamiento inválida.");
            }
        }

        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.GetFullPath(Path.Combine(normalizedRoot, key.Replace('/', Path.DirectorySeparatorChar)));

        if (!full.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ImageStorageException("Clave de almacenamiento fuera del directorio autorizado.");
        }

        return full;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // El archivo temporal nunca se publica; si no se pudo borrar queda sin referencias.
        }
    }
}
