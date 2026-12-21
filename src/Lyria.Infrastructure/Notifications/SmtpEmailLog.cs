using Microsoft.Extensions.Logging;

namespace Lyria.Infrastructure.Notifications;

/// <summary>
/// Mensajes de registro del adaptador SMTP, generados con <see cref="LoggerMessageAttribute"/>.
/// </summary>
/// <remarks>
/// Cada fase del envío tiene su propio evento para que un fallo pueda diagnosticarse sin
/// volver a ejecutarlo: conexión rechazada o con timeout, TLS fallido, autenticación
/// rechazada y mensaje rechazado son distinguibles por su <c>EventId</c>.
///
/// Solo se registran el servidor, el puerto y la fase. Nunca la contraseña, el usuario, el
/// código, el cuerpo del mensaje ni la dirección del destinatario. La excepción original
/// se adjunta para conservar el tipo y el código de respuesta del servidor.
/// </remarks>
internal static partial class SmtpEmailLog
{
    [LoggerMessage(
        EventId = 1200,
        Level = LogLevel.Error,
        Message =
            "SMTP: no se pudo establecer la conexión con {SmtpHost}:{SmtpPort} " +
            "(modo {SocketMode}). Revise host, puerto, firewall y TLS.")]
    public static partial void ConnectionFailed(
        ILogger logger, string smtpHost, int smtpPort, string socketMode, Exception exception);

    [LoggerMessage(
        EventId = 1201,
        Level = LogLevel.Error,
        Message =
            "SMTP: el servidor {SmtpHost}:{SmtpPort} rechazó las credenciales configuradas " +
            "en Email:Username y Email:Password. Con Gmail se requiere una contraseña de " +
            "aplicación.")]
    public static partial void AuthenticationFailed(
        ILogger logger, string smtpHost, int smtpPort, Exception exception);

    [LoggerMessage(
        EventId = 1202,
        Level = LogLevel.Error,
        Message =
            "SMTP: el servidor {SmtpHost}:{SmtpPort} rechazó o no pudo entregar el mensaje " +
            "(código de estado {StatusCode}).")]
    public static partial void SendRejected(
        ILogger logger, string smtpHost, int smtpPort, string statusCode, Exception exception);

    [LoggerMessage(
        EventId = 1203,
        Level = LogLevel.Information,
        Message = "SMTP: mensaje de verificación entregado al servidor {SmtpHost}:{SmtpPort}.")]
    public static partial void Sent(ILogger logger, string smtpHost, int smtpPort);

    [LoggerMessage(
        EventId = 1204,
        Level = LogLevel.Error,
        Message =
            "SMTP: configuración incompleta. Falta definir {MissingSettings}. En IIS se " +
            "suministran como variables de entorno con doble guion bajo (por ejemplo " +
            "Email__SmtpHost). Los correos de verificación no se enviarán hasta corregirlo.")]
    public static partial void ConfigurationIncomplete(ILogger logger, string missingSettings);
}
