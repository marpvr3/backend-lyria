using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Media;

/// <summary>
/// Mensajes de registro de la carga de imágenes, generados con <see cref="LoggerMessageAttribute"/>.
/// </summary>
/// <remarks>
/// No se registra el contenido ni el nombre original del archivo, solo la clave de almacenamiento
/// generada por el servidor.
/// </remarks>
internal static partial class ImageUploadLog
{
    [LoggerMessage(
        EventId = 1400,
        Level = LogLevel.Error,
        Message = "No se pudo almacenar la imagen cargada.")]
    public static partial void StorageFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1401,
        Level = LogLevel.Error,
        Message = "No se pudo retirar el archivo {StorageKey} tras una carga fallida; queda huérfano.")]
    public static partial void DiscardFailed(ILogger logger, Exception exception, string storageKey);

    [LoggerMessage(
        EventId = 1402,
        Level = LogLevel.Information,
        Message = "La persona usuaria {UserId} cargó la imagen {ImageId} en la sede {BranchId}.")]
    public static partial void ImageUploaded(ILogger logger, Guid userId, Guid imageId, Guid branchId);

    [LoggerMessage(
        EventId = 1403,
        Level = LogLevel.Information,
        Message = "La persona usuaria {UserId} reemplazó el logotipo del establecimiento {EstablishmentId}.")]
    public static partial void LogoUploaded(ILogger logger, Guid userId, Guid establishmentId);
}
