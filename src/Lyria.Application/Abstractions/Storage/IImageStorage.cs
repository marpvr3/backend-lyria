namespace Lyria.Application.Abstractions.Storage;

/// <summary>Archivo ya almacenado: su clave relativa y la URL pública derivada de ella.</summary>
/// <param name="StorageKey">Clave relativa e inmutable (identidad del archivo). Nunca una ruta física.</param>
/// <param name="PublicUrl">URL pública absoluta, construida con la URL base configurada.</param>
public sealed record StoredImage(string StorageKey, string PublicUrl);

/// <summary>
/// El almacenamiento no pudo completar la operación (configuración ausente o inválida, disco no
/// disponible, sin permisos). El mensaje es técnico y no debe mostrarse al cliente.
/// </summary>
public sealed class ImageStorageException : Exception
{
    public ImageStorageException()
        : base("El almacenamiento de imágenes no está disponible.")
    {
    }

    public ImageStorageException(string message)
        : base(message)
    {
    }

    public ImageStorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Puerto de almacenamiento de imágenes. El proveedor inicial es el disco local; puede
/// sustituirse por un almacenamiento de objetos sin tocar los casos de uso.
/// </summary>
public interface IImageStorage
{
    /// <summary>
    /// Guarda el contenido de forma atómica: el archivo nunca es visible a medio escribir y nunca
    /// reemplaza a otro. El nombre lo decide el servidor a partir de <paramref name="fileId"/> y de
    /// la extensión canónica.
    /// </summary>
    /// <param name="folder">Carpeta lógica relativa decidida por el servidor (por ejemplo <c>branches/{id}</c>).</param>
    /// <param name="fileId">Identificador único del archivo.</param>
    /// <param name="extension">Extensión canónica con punto (<c>.jpg</c>, <c>.png</c>, <c>.webp</c>).</param>
    /// <param name="content">Bytes completos del archivo, ya validados.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <exception cref="ImageStorageException">No se pudo almacenar el archivo.</exception>
    Task<StoredImage> SaveAsync(
        string folder,
        Guid fileId,
        string extension,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken);

    /// <summary>
    /// Elimina un archivo propio. Solo se usa para compensar una operación que falló después de
    /// guardar; si el archivo no existe no hace nada.
    /// </summary>
    /// <exception cref="ImageStorageException">No se pudo eliminar el archivo.</exception>
    Task DeleteAsync(string storageKey, CancellationToken cancellationToken);
}
