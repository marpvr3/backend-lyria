using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Mensajes de registro del restablecimiento de contraseña. Ninguno admite datos sensibles: no se registran contraseñas,
/// códigos, hashes, tokens, secretos ni correos. El identificador del usuario sí (dato interno), y solo cuando la cuenta
/// existe y ya se actuó sobre ella; las solicitudes para correos sin cuenta elegible no dejan ningún identificador.
/// </summary>
public static partial class PasswordResetLog
{
    [LoggerMessage(
        EventId = 1400,
        Level = LogLevel.Information,
        Message = "Se emitió un código de restablecimiento de contraseña para el usuario {UserId}.")]
    public static partial void CodeIssued(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 1401,
        Level = LogLevel.Error,
        Message = "No se pudo enviar el código de restablecimiento del usuario {UserId}. La solicitud queda registrada y vence sola.")]
    public static partial void CodeDeliveryFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(
        EventId = 1402,
        Level = LogLevel.Information,
        Message = "Solicitud de restablecimiento sin efecto (cuenta no elegible o límite alcanzado).")]
    public static partial void RequestIgnored(ILogger logger);

    [LoggerMessage(
        EventId = 1403,
        Level = LogLevel.Information,
        Message = "El usuario {UserId} restableció su contraseña.")]
    public static partial void Confirmed(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 1404,
        Level = LogLevel.Warning,
        Message = "Intento de restablecimiento de contraseña no válido.")]
    public static partial void ConfirmationRejected(ILogger logger);

    [LoggerMessage(
        EventId = 1405,
        Level = LogLevel.Warning,
        Message = "No se pudo enviar el aviso de restablecimiento al usuario {UserId}. El cambio ya está confirmado.")]
    public static partial void NoticeDeliveryFailed(ILogger logger, Guid userId, Exception exception);
}
