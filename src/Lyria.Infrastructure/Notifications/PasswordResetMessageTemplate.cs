using System.Globalization;
using System.Net;

namespace Lyria.Infrastructure.Notifications;

/// <summary>
/// Plantillas del restablecimiento de contraseña, en texto plano y HTML: el código para el correo verificado de la cuenta y el
/// aviso posterior al restablecimiento. El nombre y el código se escapan en el HTML. Ningún mensaje contiene contraseñas.
/// </summary>
internal static class PasswordResetMessageTemplate
{
    public const string CodeSubject = "Restablece tu contraseña de Lyria";

    public const string NoticeSubject = "Tu contraseña de Lyria fue restablecida";

    public static string BuildCodeTextBody(string recipientName, string code, DateTime expiresAtUtc) =>
        $"""
         Hola {recipientName},

         Recibimos una solicitud para restablecer la contraseña de tu cuenta de Lyria.

         Tu código es:

         {code}

         Este código vence el {FormatExpiration(expiresAtUtc)} y solo puede utilizarse una vez.

         Si no solicitaste este cambio, ignora este mensaje: tu contraseña no cambiará.

         Equipo Lyria
         """;

    public static string BuildCodeHtmlBody(string recipientName, string code, DateTime expiresAtUtc)
    {
        string safeName = WebUtility.HtmlEncode(recipientName);
        string safeCode = WebUtility.HtmlEncode(code);
        string safeExpiration = WebUtility.HtmlEncode(FormatExpiration(expiresAtUtc));

        return $"""
                <html lang="es">
                  <body style="font-family: Arial, Helvetica, sans-serif; color: #1f2933;">
                    <p>Hola {safeName},</p>
                    <p>Recibimos una solicitud para restablecer la contraseña de tu cuenta de Lyria.</p>
                    <p>Tu código es:</p>
                    <p style="font-size: 28px; font-weight: bold; letter-spacing: 6px;">{safeCode}</p>
                    <p>Este código vence el {safeExpiration} y solo puede utilizarse una vez.</p>
                    <p>Si no solicitaste este cambio, ignora este mensaje: tu contraseña no cambiará.</p>
                    <p>Equipo Lyria</p>
                  </body>
                </html>
                """;
    }

    public static string BuildNoticeTextBody(string recipientName) =>
        $"""
         Hola {recipientName},

         La contraseña de tu cuenta de Lyria fue restablecida.

         Por seguridad, se cerraron todas tus sesiones y deberás iniciar sesión de nuevo con la nueva contraseña.

         Si no fuiste tú, contacta al soporte de Lyria de inmediato.

         Equipo Lyria
         """;

    public static string BuildNoticeHtmlBody(string recipientName)
    {
        string safeName = WebUtility.HtmlEncode(recipientName);

        return $"""
                <html lang="es">
                  <body style="font-family: Arial, Helvetica, sans-serif; color: #1f2933;">
                    <p>Hola {safeName},</p>
                    <p>La contraseña de tu cuenta de Lyria fue restablecida.</p>
                    <p>Por seguridad, se cerraron todas tus sesiones y deberás iniciar sesión de nuevo con la nueva contraseña.</p>
                    <p>Si no fuiste tú, contacta al soporte de Lyria de inmediato.</p>
                    <p>Equipo Lyria</p>
                  </body>
                </html>
                """;
    }

    private static string FormatExpiration(DateTime expiresAtUtc) =>
        expiresAtUtc.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC";
}
