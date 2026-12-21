using Lyria.Infrastructure.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Notifications;

/// <summary>
/// Los dos correos del cambio de correo (código al NUEVO correo y aviso al ANTERIOR) sobre el adaptador SMTP existente. Solo
/// se usa el servidor SMTP falso en localhost de la suite: ninguna prueba envía correo real ni toca credenciales reales.
/// </summary>
public sealed class EmailChangeSenderTests
{
    private const string Password = "contraseña-smtp-de-pruebas";
    private const string Code = "482731";
    private const string NewEmail = "nueva@email.com";
    private const string OldEmail = "anterior@email.com";

    private static SmtpEmailSender CreateSender(Action<EmailOptions>? configure = null, RecordingLogger? logger = null)
    {
        var options = new EmailOptions
        {
            SmtpHost = "smtp.ejemplo.com",
            SmtpPort = 587,
            UseTls = true,
            Username = "usuario",
            Password = Password,
            FromAddress = "no-reply@ejemplo.com",
            FromName = "Lyria"
        };

        configure?.Invoke(options);

        return new SmtpEmailSender(Options.Create(options), new TypedLogger(logger ?? new RecordingLogger()));
    }

    private static void UseLocalServer(EmailOptions options, FakeSmtpServer server)
    {
        options.SmtpHost = "127.0.0.1";
        options.SmtpPort = server.Port;
        options.UseTls = false;
        options.Username = "";
        options.Password = "";
    }

    private static Task SendCodeAsync(SmtpEmailSender sender) =>
        sender.SendEmailChangeCodeAsync(NewEmail, "Ana", Code, DateTime.UtcNow.AddMinutes(15), TestContext.Current.CancellationToken);

    private static Task SendNoticeAsync(SmtpEmailSender sender) =>
        sender.SendEmailChangedNoticeAsync(OldEmail, "Ana", "n***@email.com", TestContext.Current.CancellationToken);

    private static void AssertNothingSensitiveWasLogged(RecordingLogger logger)
    {
        string everything = logger + string.Concat(logger.Entries.Select(entry => entry.Exception?.ToString()));

        Assert.DoesNotContain(Password, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(OldEmail, everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCodeMessage_IsAcceptedByTheServer_AndOnlyTheSuccessIsLogged_WithoutCodeOrAddresses()
    {
        await using var server = new FakeSmtpServer();
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(options => UseLocalServer(options, server), logger);

        await SendCodeAsync(sender);

        Assert.True(server.MessageAccepted);
        Assert.Equal(1203, Assert.Single(logger.Entries).EventId.Id);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task TheNoticeMessage_IsAcceptedByTheServer_AndOnlyTheSuccessIsLogged_WithoutAddresses()
    {
        await using var server = new FakeSmtpServer();
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(options => UseLocalServer(options, server), logger);

        await SendNoticeAsync(sender);

        Assert.True(server.MessageAccepted);
        Assert.Equal(1203, Assert.Single(logger.Entries).EventId.Id);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task IfTheServerRejectsTheRecipient_BothMessagesRethrow_AndTheLogsStaySecretFree()
    {
        await using var codeServer = new FakeSmtpServer(rejectRecipient: true);
        var codeLogger = new RecordingLogger();

        await Assert.ThrowsAnyAsync<Exception>(
            () => SendCodeAsync(CreateSender(options => UseLocalServer(options, codeServer), codeLogger)));
        AssertNothingSensitiveWasLogged(codeLogger);

        await using var noticeServer = new FakeSmtpServer(rejectRecipient: true);
        var noticeLogger = new RecordingLogger();

        await Assert.ThrowsAnyAsync<Exception>(
            () => SendNoticeAsync(CreateSender(options => UseLocalServer(options, noticeServer), noticeLogger)));
        AssertNothingSensitiveWasLogged(noticeLogger);
    }

    [Fact]
    public async Task WithAnIncompleteConfiguration_BothMessagesFailWithAControlledError_WithoutExposingCredentialsOrTheCode()
    {
        SmtpEmailSender sender = CreateSender(options => options.SmtpHost = "");

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => SendCodeAsync(sender));
        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => SendNoticeAsync(sender));

        foreach (string message in new[] { first.Message, second.Message })
        {
            Assert.Contains("Email__SmtpHost", message, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, message, StringComparison.Ordinal);
            Assert.DoesNotContain("usuario", message, StringComparison.Ordinal);
            Assert.DoesNotContain(Code, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheCodeTemplate_ContainsTheCodeAndTheExpiry_AndEscapesTheName()
    {
        DateTime expires = new(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc);

        string text = EmailChangeMessageTemplate.BuildCodeTextBody("Ana", Code, expires);
        string html = EmailChangeMessageTemplate.BuildCodeHtmlBody("<script>alert(1)</script>", Code, expires);

        Assert.Contains(Code, text, StringComparison.Ordinal);
        Assert.Contains("16/12/2026 10:30 UTC", text, StringComparison.Ordinal);
        Assert.Contains(Code, html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNoticeTemplate_ShowsOnlyTheMaskedNewAddress_NeverACodeOrTheFullAddress_AndEscapesTheName()
    {
        string text = EmailChangeMessageTemplate.BuildNoticeTextBody("Ana", "n***@email.com");
        string html = EmailChangeMessageTemplate.BuildNoticeHtmlBody("<b>Ana</b>", "n***@email.com");

        Assert.Contains("n***@email.com", text, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, text + html, StringComparison.Ordinal);
        Assert.DoesNotContain(Code, text + html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Ana</b>", html, StringComparison.Ordinal);
        Assert.NotEqual(EmailChangeMessageTemplate.CodeSubject, EmailChangeMessageTemplate.NoticeSubject);
    }

    private sealed class TypedLogger(RecordingLogger inner) : ILogger<SmtpEmailSender>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
