using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

/// <summary>
/// Mensajes de registro del cambio de correo propio. Ninguno admite datos sensibles: no se registran contraseñas, códigos,
/// hashes, tokens, secretos, ni el correo anterior o el nuevo. El identificador del usuario sí (dato interno).
/// </summary>
public static partial class EmailChangeLog
{
    [LoggerMessage(
        EventId = 1200,
        Level = LogLevel.Error,
        Message = "No se pudo enviar el código de cambio de correo del usuario {UserId}. La solicitud queda registrada y vence sola.")]
    public static partial void CodeDeliveryFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(
        EventId = 1201,
        Level = LogLevel.Warning,
        Message = "No se pudo enviar el aviso de cambio de correo al correo anterior del usuario {UserId}. El cambio ya está confirmado.")]
    public static partial void NoticeDeliveryFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(
        EventId = 1202,
        Level = LogLevel.Information,
        Message = "El usuario {UserId} solicitó un cambio de correo.")]
    public static partial void Requested(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 1203,
        Level = LogLevel.Information,
        Message = "El usuario {UserId} confirmó el cambio de correo.")]
    public static partial void Confirmed(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 1204,
        Level = LogLevel.Warning,
        Message = "Intento de confirmación de cambio de correo no válido.")]
    public static partial void ConfirmationRejected(ILogger logger);

    [LoggerMessage(
        EventId = 1205,
        Level = LogLevel.Warning,
        Message = "No se pudo enviar el aviso preventivo de solicitud de cambio de correo del usuario {UserId}. La solicitud sigue registrada.")]
    public static partial void RequestNoticeDeliveryFailed(ILogger logger, Guid userId, Exception exception);
}
