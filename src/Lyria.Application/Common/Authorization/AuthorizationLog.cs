using Microsoft.Extensions.Logging;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Mensajes de registro del motor de autorización, generados con
/// <see cref="LoggerMessageAttribute"/>.
/// </summary>
/// <remarks>
/// No se registran tokens, contraseñas, secretos ni datos de la solicitud, y tampoco el objeto
/// <see cref="Exception"/> ni su mensaje (podrían contener cadenas de conexión o credenciales):
/// solo el tipo del mensaje, los tipos de la cadena de excepciones y el código de base de datos.
/// </remarks>
internal static partial class AuthorizationLog
{
    [LoggerMessage(
        EventId = 1300,
        Level = LogLevel.Error,
        Message = "No fue posible evaluar la autorización del mensaje {MessageType}. " +
                  "Excepción {ExceptionTypes}. Código de base de datos {DatabaseCode}.")]
    public static partial void EvaluationFailed(
        ILogger logger,
        string messageType,
        string exceptionTypes,
        int? databaseCode);
}
