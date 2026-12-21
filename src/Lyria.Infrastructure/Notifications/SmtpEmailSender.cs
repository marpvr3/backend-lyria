using Lyria.Application.Abstractions.Notifications;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Lyria.Infrastructure.Notifications;

/// <summary>
/// Adaptador SMTP del envío de correo, construido sobre MailKit.
/// </summary>
/// <remarks>
/// Es el único punto del sistema que conoce el proveedor: ni Application ni Api ven tipos
/// SMTP. El mensaje se compone con la plantilla centralizada, en texto plano y HTML.
///
/// Cada fase —conexión y TLS, autenticación, envío— registra su propio fallo con
/// <see cref="SmtpEmailLog"/> y vuelve a lanzar la excepción original, de modo que el
/// registro técnico permite distinguir una conexión rechazada, un timeout, un TLS fallido,
/// una autenticación rechazada y un mensaje rechazado. El caso de uso decide qué hacer con
/// el fallo: nunca llega al cliente.
///
/// Nada de lo que pasa por aquí se registra: ni la contraseña SMTP, ni el usuario, ni el
/// código, ni el cuerpo del mensaje, ni la dirección del destinatario.
/// </remarks>
internal sealed class SmtpEmailSender(
    IOptions<EmailOptions> options,
    ILogger<SmtpEmailSender> logger) : IEmailSender
{
    /// <summary>
    /// Puerto estándar de SMTP con TLS implícito (SMTPS). STARTTLS no funciona sobre él.
    /// </summary>
    private const int ImplicitTlsPort = 465;

    private readonly EmailOptions _options = options.Value;

    public async Task SendEmailVerificationCodeAsync(
        string recipientEmail,
        string recipientName,
        string verificationCode,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, recipientEmail));
        message.Subject = EmailVerificationMessageTemplate.Subject;

        var body = new BodyBuilder
        {
            TextBody = EmailVerificationMessageTemplate.BuildTextBody(
                recipientName, verificationCode, expiresAtUtc),
            HtmlBody = EmailVerificationMessageTemplate.BuildHtmlBody(
                recipientName, verificationCode, expiresAtUtc)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    public async Task SendEmailChangeCodeAsync(
        string newEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, newEmail));
        message.Subject = EmailChangeMessageTemplate.CodeSubject;

        var body = new BodyBuilder
        {
            TextBody = EmailChangeMessageTemplate.BuildCodeTextBody(recipientName, code, expiresAtUtc),
            HtmlBody = EmailChangeMessageTemplate.BuildCodeHtmlBody(recipientName, code, expiresAtUtc)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    public async Task SendEmailChangedNoticeAsync(
        string previousEmail,
        string recipientName,
        string maskedNewEmail,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, previousEmail));
        message.Subject = EmailChangeMessageTemplate.NoticeSubject;

        var body = new BodyBuilder
        {
            TextBody = EmailChangeMessageTemplate.BuildNoticeTextBody(recipientName, maskedNewEmail),
            HtmlBody = EmailChangeMessageTemplate.BuildNoticeHtmlBody(recipientName, maskedNewEmail)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    public async Task SendEmailChangeRequestedNoticeAsync(
        string currentEmail,
        string recipientName,
        string maskedNewEmail,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, currentEmail));
        message.Subject = EmailChangeMessageTemplate.RequestedNoticeSubject;

        var body = new BodyBuilder
        {
            TextBody = EmailChangeMessageTemplate.BuildRequestedNoticeTextBody(recipientName, maskedNewEmail, expiresAtUtc),
            HtmlBody = EmailChangeMessageTemplate.BuildRequestedNoticeHtmlBody(recipientName, maskedNewEmail, expiresAtUtc)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    public async Task SendPasswordResetCodeAsync(
        string recipientEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, recipientEmail));
        message.Subject = PasswordResetMessageTemplate.CodeSubject;

        var body = new BodyBuilder
        {
            TextBody = PasswordResetMessageTemplate.BuildCodeTextBody(recipientName, code, expiresAtUtc),
            HtmlBody = PasswordResetMessageTemplate.BuildCodeHtmlBody(recipientName, code, expiresAtUtc)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    public async Task SendPasswordResetNoticeAsync(
        string recipientEmail,
        string recipientName,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var message = new MimeMessage();

        message.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        message.To.Add(new MailboxAddress(recipientName, recipientEmail));
        message.Subject = PasswordResetMessageTemplate.NoticeSubject;

        var body = new BodyBuilder
        {
            TextBody = PasswordResetMessageTemplate.BuildNoticeTextBody(recipientName),
            HtmlBody = PasswordResetMessageTemplate.BuildNoticeHtmlBody(recipientName)
        };

        message.Body = body.ToMessageBody();

        await DeliverAsync(message, cancellationToken);
    }

    /// <summary>
    /// Conexión, autenticación y envío del mensaje ya compuesto. Común a todos los correos: el comportamiento de cada
    /// fase (TLS, timeout, registro de fallos sin datos sensibles) es el mismo.
    /// </summary>
    private async Task DeliverAsync(MimeMessage message, CancellationToken cancellationToken)
    {
        SecureSocketOptions socketOptions = ResolveSocketOptions(_options);

        using var client = new SmtpClient
        {
            // Sin timeout, un servidor que no responde mantendría abierta la solicitud de
            // registro durante los 100 segundos que MailKit usa por defecto.
            Timeout = _options.TimeoutSeconds * 1000
        };

        try
        {
            await client.ConnectAsync(
                _options.SmtpHost, _options.SmtpPort, socketOptions, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            SmtpEmailLog.ConnectionFailed(
                logger, _options.SmtpHost, _options.SmtpPort, socketOptions.ToString(), exception);

            throw;
        }

        if (!string.IsNullOrWhiteSpace(_options.Username))
        {
            try
            {
                await client.AuthenticateAsync(
                    _options.Username, _options.Password, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                SmtpEmailLog.AuthenticationFailed(
                    logger, _options.SmtpHost, _options.SmtpPort, exception);

                throw;
            }
        }

        try
        {
            await client.SendAsync(message, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            string statusCode = exception is SmtpCommandException command
                ? command.StatusCode.ToString()
                : "n/a";

            SmtpEmailLog.SendRejected(
                logger, _options.SmtpHost, _options.SmtpPort, statusCode, exception);

            throw;
        }

        // El mensaje ya fue aceptado por el servidor: un error al cerrar la sesión no debe
        // convertir un envío exitoso en un fallo.
        try
        {
            await client.DisconnectAsync(quit: true, cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException or ServiceNotConnectedException or SmtpProtocolException)
        {
            // Se ignora de forma deliberada: el correo ya salió.
        }

        SmtpEmailLog.Sent(logger, _options.SmtpHost, _options.SmtpPort);
    }

    /// <summary>
    /// Elige el modo de seguridad del socket según la configuración y el puerto.
    /// </summary>
    /// <remarks>
    /// El puerto 465 usa TLS implícito: intentar STARTTLS sobre él deja la conexión
    /// esperando un saludo SMTP que nunca llega y termina en timeout. El resto de puertos
    /// con <see cref="EmailOptions.UseTls"/> activo elevan la conexión con STARTTLS, y sin
    /// él se deja al servidor decidir. Sin TLS las credenciales viajarían en claro, por lo
    /// que <c>UseTls</c> debe permanecer activo fuera de desarrollo local.
    /// </remarks>
    internal static SecureSocketOptions ResolveSocketOptions(EmailOptions options)
    {
        if (!options.UseTls)
        {
            return SecureSocketOptions.Auto;
        }

        return options.SmtpPort == ImplicitTlsPort
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTls;
    }

    /// <summary>
    /// Comprueba la configuración mínima sin revelar sus valores.
    /// </summary>
    private void EnsureConfigured()
    {
        IReadOnlyList<string> missing = _options.GetMissingSettings();

        if (missing.Count > 0)
        {
            SmtpEmailLog.ConfigurationIncomplete(logger, string.Join(", ", missing));
        }

        if (string.IsNullOrWhiteSpace(_options.SmtpHost))
        {
            throw new InvalidOperationException(
                "No se configuró 'Email:SmtpHost'. Defina la variable de entorno Email__SmtpHost.");
        }

        if (string.IsNullOrWhiteSpace(_options.FromAddress))
        {
            throw new InvalidOperationException(
                "No se configuró 'Email:FromAddress'. Defina la variable de entorno Email__FromAddress.");
        }

        if (_options.SmtpPort is <= 0 or > 65535)
        {
            throw new InvalidOperationException(
                "El puerto configurado en 'Email:SmtpPort' no es válido.");
        }

        // Usuario y contraseña van juntos. Con solo uno, la autenticación se omitiría o se
        // intentaría con una credencial vacía, y proveedores como Gmail rechazarían el envío
        // con un error SMTP que despista. Es un problema de configuración y se informa como tal.
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "La configuración SMTP está incompleta: falta " +
                string.Join(", ", missing) +
                ". Las credenciales 'Email:Username' y 'Email:Password' se definen juntas.");
        }

        if (_options.TimeoutSeconds <= 0)
        {
            throw new InvalidOperationException(
                "El tiempo de espera configurado en 'Email:TimeoutSeconds' no es válido.");
        }
    }
}
