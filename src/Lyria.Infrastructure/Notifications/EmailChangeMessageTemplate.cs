using System.Globalization;
using System.Net;

namespace Lyria.Infrastructure.Notifications;

/// <summary>
/// Plantillas del cambio de correo, en texto plano y HTML: el código para el NUEVO correo y el aviso al correo ANTERIOR.
/// El nombre y el correo enmascarado se escapan en el HTML. El aviso nunca incluye códigos ni el nuevo correo completo.
/// </summary>
internal static class EmailChangeMessageTemplate
{
    public const string CodeSubject = "Confirma tu nuevo correo electrónico en Lyria";

    public const string NoticeSubject = "El correo de tu cuenta de Lyria fue cambiado";

    public const string RequestedNoticeSubject = "Se solicitó cambiar el correo de tu cuenta de Lyria";

    public static string BuildRequestedNoticeTextBody(string recipientName, string maskedNewEmail, DateTime expiresAtUtc) =>
        $"""
         Hola {recipientName},

         Se solicitó cambiar el correo de tu cuenta de Lyria a {maskedNewEmail}.

         El cambio solo se hará efectivo si quien lo solicitó confirma el código enviado a esa dirección antes del {FormatExpiration(expiresAtUtc)}. Tu correo actual no cambia hasta entonces.

         Si no fuiste tú, cambia tu contraseña y contacta al soporte de Lyria.

         Equipo Lyria
         """;

    public static string BuildRequestedNoticeHtmlBody(string recipientName, string maskedNewEmail, DateTime expiresAtUtc)
    {
        string safeName = WebUtility.HtmlEncode(recipientName);
        string safeMasked = WebUtility.HtmlEncode(maskedNewEmail);
        string safeExpiration = WebUtility.HtmlEncode(FormatExpiration(expiresAtUtc));

        return $"""
                <html lang="es">
                  <body style="font-family: Arial, Helvetica, sans-serif; color: #1f2933;">
                    <p>Hola {safeName},</p>
                    <p>Se solicitó cambiar el correo de tu cuenta de Lyria a <strong>{safeMasked}</strong>.</p>
                    <p>El cambio solo se hará efectivo si quien lo solicitó confirma el código enviado a esa dirección antes del {safeExpiration}. Tu correo actual no cambia hasta entonces.</p>
                    <p>Si no fuiste tú, cambia tu contraseña y contacta al soporte de Lyria.</p>
                    <p>Equipo Lyria</p>
                  </body>
                </html>
                """;
    }

    public static string BuildCodeTextBody(string recipientName, string code, DateTime expiresAtUtc) =>
        $"""
         Hola {recipientName},

         Solicitaste usar esta dirección como el correo de tu cuenta de Lyria.

         Tu código de confirmación es:

         {code}

         Este código vence el {FormatExpiration(expiresAtUtc)} y solo puede utilizarse una vez.

         Si no solicitaste este cambio, ignora este mensaje: el correo de tu cuenta no cambiará.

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
                    <p>Solicitaste usar esta dirección como el correo de tu cuenta de Lyria.</p>
                    <p>Tu código de confirmación es:</p>
                    <p style="font-size: 28px; font-weight: bold; letter-spacing: 6px;">{safeCode}</p>
                    <p>Este código vence el {safeExpiration} y solo puede utilizarse una vez.</p>
                    <p>Si no solicitaste este cambio, ignora este mensaje: el correo de tu cuenta no cambiará.</p>
                    <p>Equipo Lyria</p>
                  </body>
                </html>
                """;
    }

    public static string BuildNoticeTextBody(string recipientName, string maskedNewEmail) =>
        $"""
         Hola {recipientName},

         El correo de tu cuenta de Lyria fue cambiado a {maskedNewEmail}.

         Por seguridad, se cerraron todas tus sesiones y deberás iniciar sesión de nuevo.

         Si no fuiste tú, contacta al soporte de Lyria de inmediato.

         Equipo Lyria
         """;

    public static string BuildNoticeHtmlBody(string recipientName, string maskedNewEmail)
    {
        string safeName = WebUtility.HtmlEncode(recipientName);
        string safeMasked = WebUtility.HtmlEncode(maskedNewEmail);

        return $"""
                <html lang="es">
                  <body style="font-family: Arial, Helvetica, sans-serif; color: #1f2933;">
                    <p>Hola {safeName},</p>
                    <p>El correo de tu cuenta de Lyria fue cambiado a <strong>{safeMasked}</strong>.</p>
                    <p>Por seguridad, se cerraron todas tus sesiones y deberás iniciar sesión de nuevo.</p>
                    <p>Si no fuiste tú, contacta al soporte de Lyria de inmediato.</p>
                    <p>Equipo Lyria</p>
                  </body>
                </html>
                """;
    }

    private static string FormatExpiration(DateTime expiresAtUtc) =>
        expiresAtUtc.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC";
}
