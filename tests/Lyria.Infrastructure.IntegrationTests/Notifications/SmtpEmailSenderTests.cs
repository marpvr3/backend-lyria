using Lyria.Infrastructure.Notifications;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Notifications;

/// <summary>
/// Comprueba que el adaptador SMTP toma su configuración de las opciones y que un
/// problema de configuración produce un error controlado que no revela secretos.
/// </summary>
/// <remarks>
/// No se abre ninguna conexión real: las pruebas se detienen en la validación previa,
/// que es donde se decide si el envío puede intentarse.
/// </remarks>
public sealed class SmtpEmailSenderTests
{
    private const string Password = "contraseña-smtp-de-pruebas";

    private static SmtpEmailSender CreateSender(
        Action<EmailOptions>? configure = null,
        RecordingLogger? logger = null)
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

        return new SmtpEmailSender(
            Options.Create(options),
            new TypedLogger(logger ?? new RecordingLogger()));
    }

    private static Task SendAsync(SmtpEmailSender sender) =>
        sender.SendEmailVerificationCodeAsync(
            "andres@email.com",
            "Andres",
            "482731",
            DateTime.UtcNow.AddMinutes(15),
            TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Send_WithoutSmtpHost_FailsWithAControlledError(string host)
    {
        SmtpEmailSender sender = CreateSender(options => options.SmtpHost = host);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SendAsync(sender));

        Assert.Contains("Email__SmtpHost", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_WithoutFromAddress_FailsWithAControlledError()
    {
        SmtpEmailSender sender = CreateSender(options => options.FromAddress = "");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SendAsync(sender));

        Assert.Contains("Email__FromAddress", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public async Task Send_WithAnInvalidPort_FailsWithAControlledError(int port)
    {
        SmtpEmailSender sender = CreateSender(options => options.SmtpPort = port);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SendAsync(sender));

        Assert.Contains("Email:SmtpPort", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ningún error de configuración puede filtrar la contraseña SMTP ni el usuario.
    /// </summary>
    [Fact]
    public async Task Send_ConfigurationErrors_NeverExposeTheCredentials()
    {
        SmtpEmailSender sender = CreateSender(options => options.SmtpHost = "");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SendAsync(sender));

        Assert.DoesNotContain(Password, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("usuario", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("482731", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Las opciones no traen ningún valor real por omisión: los datos del proveedor
    /// llegan siempre de la configuración del servidor.
    /// </summary>
    [Fact]
    public async Task Send_WhenTheServerIsUnreachable_LogsTheConnectionPhaseAndRethrows()
    {
        // Un puerto recién liberado rechaza la conexión.
        int closedPort;
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }

        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = closedPort;
                options.UseTls = false;
                options.Username = "";
                options.Password = "";
            },
            logger);

        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(sender));

        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1200, entry.EventId.Id);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.NotNull(entry.Exception);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task Send_WhenTheServerAcceptsTheMessage_LogsSuccessAndSecrets_NeverAppear()
    {
        await using var server = new FakeSmtpServer();
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = server.Port;
                options.UseTls = false;
                options.Username = "";
                options.Password = "";
            },
            logger);

        await SendAsync(sender);

        Assert.True(server.MessageAccepted);
        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1203, entry.EventId.Id);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task Send_WhenTheServerRejectsTheRecipient_LogsTheSendPhaseWithTheStatusCode()
    {
        await using var server = new FakeSmtpServer(rejectRecipient: true);
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = server.Port;
                options.UseTls = false;
                options.Username = "";
                options.Password = "";
            },
            logger);

        await Assert.ThrowsAsync<SmtpCommandException>(() => SendAsync(sender));

        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1202, entry.EventId.Id);
        Assert.Contains("MailboxUnavailable", entry.Message, StringComparison.Ordinal);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task Send_WithoutAnyHost_LogsWhichSettingsAreMissing_WithoutTheirValues()
    {
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "";
                options.FromAddress = "";
            },
            logger);

        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(sender));

        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1204, entry.EventId.Id);
        Assert.Contains("Email:SmtpHost", entry.Message, StringComparison.Ordinal);
        Assert.Contains("Email:FromAddress", entry.Message, StringComparison.Ordinal);
        AssertNothingSensitiveWasLogged(logger);
    }

    [Fact]
    public async Task Send_WithCredentials_AuthenticatesBeforeSending()
    {
        await using var server = new FakeSmtpServer(username: "usuario-smtp", password: Password);
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = server.Port;
                options.UseTls = false;
                options.Username = "usuario-smtp";
            },
            logger);

        await SendAsync(sender);

        Assert.True(server.Authenticated);
        Assert.True(server.MessageAccepted);
        Assert.Equal(1203, Assert.Single(logger.Entries).EventId.Id);
        AssertNothingSensitiveWasLogged(logger);
        Assert.DoesNotContain("usuario-smtp", logger.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_WithRejectedCredentials_LogsTheAuthenticationPhase_WithoutThem()
    {
        await using var server = new FakeSmtpServer(username: "usuario-smtp", password: "otra-clave");
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = server.Port;
                options.UseTls = false;
                options.Username = "usuario-smtp";
            },
            logger);

        await Assert.ThrowsAsync<MailKit.Security.AuthenticationException>(() => SendAsync(sender));

        Assert.False(server.MessageAccepted);
        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1201, entry.EventId.Id);
        AssertNothingSensitiveWasLogged(logger);
        Assert.DoesNotContain("usuario-smtp", logger.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("otra-clave", logger.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("usuario", "", "Email:Password")]
    [InlineData("", "clave-smtp", "Email:Username")]
    public async Task Send_WithOnlyOneCredential_FailsWithoutConnectingOrSkippingAuth(
        string username, string password, string expectedMissingKey)
    {
        await using var server = new FakeSmtpServer();
        var logger = new RecordingLogger();
        SmtpEmailSender sender = CreateSender(
            options =>
            {
                options.SmtpHost = "127.0.0.1";
                options.SmtpPort = server.Port;
                options.UseTls = false;
                options.Username = username;
                options.Password = password;
            },
            logger);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(sender));

        Assert.Contains(expectedMissingKey, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(password.Length > 0 ? password : "§", exception.Message, StringComparison.Ordinal);
        Assert.False(server.MessageAccepted);
        RecordedLog entry = Assert.Single(logger.Entries);
        Assert.Equal(1204, entry.EventId.Id);
    }

    [Theory]
    [InlineData(587, true, MailKit.Security.SecureSocketOptions.StartTls)]
    [InlineData(25, true, MailKit.Security.SecureSocketOptions.StartTls)]
    [InlineData(465, true, MailKit.Security.SecureSocketOptions.SslOnConnect)]
    [InlineData(587, false, MailKit.Security.SecureSocketOptions.Auto)]
    [InlineData(465, false, MailKit.Security.SecureSocketOptions.Auto)]
    public void ResolveSocketOptions_KeepsStartTlsAndImplicitTlsSeparate(
        int port, bool useTls, MailKit.Security.SecureSocketOptions expected)
    {
        var options = new EmailOptions { SmtpPort = port, UseTls = useTls };

        Assert.Equal(expected, SmtpEmailSender.ResolveSocketOptions(options));
    }

    [Theory]
    [InlineData("", "", "", "", 2)]
    [InlineData("smtp.gmail.com", "no-reply@ejemplo.com", "usuario", "clave", 0)]
    [InlineData("smtp.gmail.com", "no-reply@ejemplo.com", "usuario", "", 1)]
    [InlineData("smtp.gmail.com", "no-reply@ejemplo.com", "", "clave", 1)]
    [InlineData("", "no-reply@ejemplo.com", "usuario", "clave", 1)]
    public void GetMissingSettings_ReportsOnlyKeys_NeverValues(
        string host, string from, string username, string password, int expectedMissing)
    {
        var options = new EmailOptions
        {
            SmtpHost = host,
            FromAddress = from,
            Username = username,
            Password = password
        };

        IReadOnlyList<string> missing = options.GetMissingSettings();

        Assert.Equal(expectedMissing, missing.Count);

        Assert.All(missing, key => Assert.StartsWith("Email:", key, StringComparison.Ordinal));
        Assert.DoesNotContain(missing, key => key.Contains("clave", StringComparison.Ordinal));
    }

    private static void AssertNothingSensitiveWasLogged(RecordingLogger logger)
    {
        string everything = logger + string.Concat(
            logger.Entries.Select(entry => entry.Exception?.ToString()));

        Assert.DoesNotContain(Password, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("482731", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("andres@email.com", everything, StringComparison.Ordinal);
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

    [Fact]
    public void Options_ShipNoRealCredentials()
    {
        var options = new EmailOptions();

        Assert.Equal(string.Empty, options.SmtpHost);
        Assert.Equal(string.Empty, options.Username);
        Assert.Equal(string.Empty, options.Password);
        Assert.Equal(string.Empty, options.FromAddress);
        Assert.Equal(587, options.SmtpPort);
        Assert.True(options.UseTls);
        Assert.Equal("Lyria", options.FromName);
    }

    [Fact]
    public void SectionName_IsEmail()
    {
        Assert.Equal("Email", EmailOptions.SectionName);
    }
}
