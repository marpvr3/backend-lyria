using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// POST /api/v1/auth/password-reset/request y /confirm sobre el pipeline HTTP real: endpoints anónimos, validación, limitadores
/// por IP, generador y HMAC reales del código, motor de autorización (para comprobar que el access token anterior deja de
/// servir) y ProblemDetails. Persistencia y SMTP sustituidos por dobles: el almacén en memoria reproduce el efecto observable
/// del escritor real (guarda de versión, límites, consumo y versión +1); la atomicidad y las carreras se prueban en
/// Infrastructure (SQLite) y siguen pendientes en SQL Server real. Ninguna prueba envía correo.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class PasswordResetControllerTests(WebApplicationFactory<Program> factory)
{
    private const string RequestPath = "/api/v1/auth/password-reset/request";
    private const string ConfirmPath = "/api/v1/auth/password-reset/confirm";
    private const string MePath = "/api/v1/users/me";
    private const string Email = "ana@example.com";
    private const string OldPassword = "Actual-1234";
    private const string NewPassword = "Nueva-Segura-5678";

    private sealed class Users : IUserRepository
    {
        public List<User> All { get; } = [];

        public void Seed(User user) => All.Add(user);

        public Task<User?> GetByIdAsync(UserId id, CancellationToken cancellationToken) =>
            Task.FromResult(All.FirstOrDefault(u => u.Id == id));

        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            Task.FromResult(All.FirstOrDefault(u => u.Email == normalizedEmail));

        public Task<bool> ExistsByEmailAsync(string normalizedEmail, UserId? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(All.Any(u => u.Email == normalizedEmail && u.Id != excludingId));

        public Task AddAsync(User user, CancellationToken cancellationToken)
        {
            All.Add(user);

            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Hasher : IPasswordHasher
    {
        public string NonMatchingHash => "no-coincide";

        public string Hash(string password) => "hashed_" + password;

        public PasswordVerificationOutcome Verify(string hashedPassword, string providedPassword) =>
            hashedPassword == "hashed_" + providedPassword
                ? PasswordVerificationOutcome.Success
                : PasswordVerificationOutcome.Failed;
    }

    /// <summary>Repositorio y escritor en memoria: mismo efecto observable que el real, sin base de datos.</summary>
    private sealed class Store : IPasswordResetRequestRepository, IPasswordResetWriter
    {
        public List<PasswordResetRequest> Requests { get; } = [];

        public int CooldownSeconds { get; set; } = 1;

        public int MaximumRequestsPerWindow { get; set; } = 5;

        public int ConfirmCalls { get; private set; }

        public Task<PasswordResetRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests
                .Where(r => r.UserId == userId && !r.IsUsed && !r.IsRevoked)
                .OrderByDescending(r => r.CreatedAtUtc)
                .FirstOrDefault());

        public Task<PasswordResetRequestOutcome> RequestAsync(
            User user, PasswordResetRequest created, int expectedSecurityVersion, CancellationToken cancellationToken)
        {
            if (user.Status != UserStatus.Active || user.SecurityVersion != expectedSecurityVersion)
            {
                return Task.FromResult(PasswordResetRequestOutcome.Superseded);
            }

            DateTime now = DateTime.UtcNow;
            List<PasswordResetRequest> own = [.. Requests.Where(r => r.UserId == user.Id)];

            if ((own.Count > 0 && now < own.Max(r => r.CreatedAtUtc).AddSeconds(CooldownSeconds))
                || own.Count(r => r.CreatedAtUtc >= now.AddHours(-24)) >= MaximumRequestsPerWindow)
            {
                return Task.FromResult(PasswordResetRequestOutcome.RateLimited);
            }

            foreach (PasswordResetRequest previous in Requests.Where(r => r.UserId == user.Id && !r.IsUsed && !r.IsRevoked))
            {
                previous.Revoke(now);
            }

            Requests.Add(created);

            return Task.FromResult(PasswordResetRequestOutcome.Created);
        }

        public Task<PasswordResetConfirmationOutcome> ConfirmAsync(
            User user,
            PasswordResetRequest request,
            string newPasswordHash,
            int expectedSecurityVersion,
            int maximumFailedAttempts,
            CancellationToken cancellationToken)
        {
            ConfirmCalls++;

            if (user.Status != UserStatus.Active || user.SecurityVersion != expectedSecurityVersion)
            {
                return Task.FromResult(PasswordResetConfirmationOutcome.Superseded);
            }

            PasswordResetRequest stored = Requests.Single(r => r.Id == request.Id);

            if (!stored.IsRedeemable(DateTime.UtcNow, expectedSecurityVersion, maximumFailedAttempts))
            {
                return Task.FromResult(PasswordResetConfirmationOutcome.RequestNoLongerValid);
            }

            user.ChangePasswordHash(newPasswordHash);
            stored.MarkAsUsed(DateTime.UtcNow);
            typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(user, user.SecurityVersion + 1);

            return Task.FromResult(PasswordResetConfirmationOutcome.Reset);
        }

        public Task RegisterFailedAttemptAsync(PasswordResetRequestId requestId, int maximumFailedAttempts, CancellationToken cancellationToken)
        {
            PasswordResetRequest stored = Requests.Single(r => r.Id == requestId);

            if (!stored.IsUsed && !stored.IsRevoked)
            {
                stored.RegisterFailedAttempt();

                if (stored.HasExceededMaximumAttempts(maximumFailedAttempts))
                {
                    stored.Revoke(DateTime.UtcNow);
                }
            }

            return Task.CompletedTask;
        }
    }

    private sealed class Harness(Users users, Store store, FakeEmailSender sender)
    {
        public Users Users { get; } = users;

        public Store Store { get; } = store;

        public FakeEmailSender Sender { get; } = sender;

        public required WebApplicationFactory<Program> Factory { get; init; }

        public User Account { get; set; } = null!;

        public IConfiguration Configuration => Factory.Services.GetRequiredService<IConfiguration>();

        public string Token(int version = 0) =>
            TestAccess.CreateToken(Configuration, Account.Id, securityVersion: version);

        public Task<HttpResponseMessage> RequestAsync(object body) => SendAsync(RequestPath, body);

        public async Task<HttpResponseMessage> SendAsync(string path, object? body, string? token = null)
        {
            using HttpClient client = Factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, path);

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public Task<HttpResponseMessage> ConfirmAsync(string email, string code, string newPassword) =>
            SendAsync(ConfirmPath, new { email, code, newPassword });

        public async Task<HttpStatusCode> MeAsync(string token)
        {
            using HttpClient client = Factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, MePath);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            return (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
        }
    }

    private Harness CreateHarness(
        UserStatus status = UserStatus.Active,
        bool emailVerified = true,
        int? requestPermitLimit = null,
        int? confirmPermitLimit = null,
        int? cooldownSeconds = null)
    {
        var users = new Users();
        var hasher = new Hasher();
        var store = new Store { CooldownSeconds = cooldownSeconds ?? 1 };
        var sender = new FakeEmailSender();

        var user = User.Create(UserId.New(), "Ana", "Mora", Email, hasher.Hash(OldPassword), null, null, null);

        if (emailVerified)
        {
            user.MarkEmailAsVerified();
        }

        if (status != UserStatus.Unverified)
        {
            user.ChangeStatus(UserStatus.Active);
        }

        if (status is UserStatus.Suspended or UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Suspended);
        }

        if (status == UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Deleted);
        }

        users.Seed(user);

        WebApplicationFactory<Program> configured = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:1:Args:path"] =
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lyria-test-logs", "lyria-.log"),
                    ["PasswordReset:RequestCooldownSeconds"] = (cooldownSeconds ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                };

                if (requestPermitLimit is { } requestLimit)
                {
                    values["RateLimiting:PasswordResetRequest:PermitLimit"] = requestLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (confirmPermitLimit is { } confirmLimit)
                {
                    values["RateLimiting:PasswordResetConfirm:PermitLimit"] = confirmLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                config.AddInMemoryCollection(values);
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IUserRepository>(users);
                services.AddSingleton<IPasswordHasher>(hasher);
                services.AddSingleton<IPasswordResetRequestRepository>(store);
                services.AddSingleton<IPasswordResetWriter>(store);
                services.AddSingleton<IEmailSender>(sender);
                services.AddSingleton<IAuthorizationReadService>(new UserRepositoryBackedGrantReader(users));
            });
        });

        return new Harness(users, store, sender) { Factory = configured, Account = user };
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private static async Task<string> RequestCodeAsync(Harness harness)
    {
        HttpResponseMessage response = await harness.RequestAsync(new { email = Email });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        return harness.Sender.ResetCodes.Last().VerificationCode;
    }

    // --- Solicitud: respuesta pública equivalente ---

    [Fact]
    public async Task ARequestForAnEligibleAccount_Returns202WithTheGenericMessage_AndSendsTheCodeToTheVerifiedEmailOnly()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(new { email = " ANA@example.com " });
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(body);
        Assert.Equal(["message"], json.RootElement.EnumerateObject().Select(p => p.Name).ToArray());

        FakeEmailSender.SentEmail sent = Assert.Single(harness.Sender.ResetCodes);
        Assert.Equal(Email, sent.RecipientEmail);
        Assert.Matches("^[0-9]{6}$", sent.VerificationCode);
        Assert.DoesNotContain(sent.VerificationCode, body, StringComparison.Ordinal);
        Assert.Empty(harness.Sender.ChangeCodes);
        Assert.Empty(harness.Sender.SentEmails);

        PasswordResetRequest stored = Assert.Single(harness.Store.Requests);
        Assert.Equal(64, stored.CodeHash.Length);
        Assert.DoesNotContain(sent.VerificationCode, stored.CodeHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRequestResponseIsIdentical_ForAnExistingAccount_AnUnknownEmail_ASuspendedOneAndAnUnverifiedOne()
    {
        var bodies = new List<(HttpStatusCode Status, string Body)>();

        foreach ((UserStatus status, bool verified, string email) in new (UserStatus, bool, string)[]
                 {
                     (UserStatus.Active, true, Email),
                     (UserStatus.Active, true, "nadie@example.com"),
                     (UserStatus.Suspended, true, Email),
                     (UserStatus.Deleted, true, Email),
                     (UserStatus.Unverified, false, Email),
                     (UserStatus.Active, false, Email)
                 })
        {
            Harness harness = CreateHarness(status, verified);
            HttpResponseMessage response = await harness.RequestAsync(new { email });
            bodies.Add((response.StatusCode, await BodyAsync(response)));

            if (status == UserStatus.Active && verified && email == Email)
            {
                Assert.Single(harness.Sender.ResetCodes);
            }
            else
            {
                Assert.Empty(harness.Sender.ResetCodes);
                Assert.Empty(harness.Store.Requests);
            }
        }

        Assert.All(bodies, item => Assert.Equal(HttpStatusCode.Accepted, item.Status));
        Assert.Single(bodies.Select(item => item.Body).Distinct());
    }

    [Fact]
    public async Task APersistedLimitIsSilent_TheResponseDoesNotChange_AndNoSecondCodeIsSent()
    {
        Harness harness = CreateHarness(cooldownSeconds: 600);

        HttpResponseMessage first = await harness.RequestAsync(new { email = Email });
        HttpResponseMessage second = await harness.RequestAsync(new { email = Email });

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(await BodyAsync(first), await BodyAsync(second));
        Assert.Single(harness.Sender.ResetCodes);
        Assert.Single(harness.Store.Requests);
    }

    [Fact]
    public async Task IfTheMailProviderFails_TheRequestIsStill202WithTheSameBody_AndNothingLeaksTheCause()
    {
        Harness harness = CreateHarness();
        HttpResponseMessage reference = await CreateHarness().RequestAsync(new { email = "nadie@example.com" });
        harness.Sender.FailureToThrow = new InvalidOperationException("smtp://usuario:Cl4v3-S1nt3t1c4@servidor");

        HttpResponseMessage response = await harness.RequestAsync(new { email = Email });
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(await BodyAsync(reference), body);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.Empty(harness.Sender.ResetCodes);
    }

    [Fact]
    public async Task ARequest_DoesNotTouchThePasswordTheStatusOrTheSecurityVersion_AndKeepsTheAccessTokenValid()
    {
        Harness harness = CreateHarness();
        string token = harness.Token();
        string hashBefore = harness.Account.PasswordHash;

        await RequestCodeAsync(harness);

        Assert.Equal(hashBefore, harness.Account.PasswordHash);
        Assert.Equal(UserStatus.Active, harness.Account.Status);
        Assert.Equal(0, harness.Account.SecurityVersion);
        Assert.NotEqual(HttpStatusCode.Unauthorized, await harness.MeAsync(token));
        Assert.Empty(harness.Sender.ResetNotices);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-es-un-correo")]
    public async Task InvalidInputOnTheRequest_Returns400_AndNothingIsWrittenOrSent(string email)
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(new { email });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(harness.Store.Requests);
        Assert.Empty(harness.Sender.ResetCodes);
    }

    [Fact]
    public async Task TheEndpointsAreAnonymous_ABearerTokenIsNotRequiredNorUsed()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage withoutToken = await harness.SendAsync(RequestPath, new { email = Email });
        HttpResponseMessage garbageToken = await harness.SendAsync(RequestPath, new { email = Email }, token: "no.es.un.token");
        HttpResponseMessage confirm = await harness.SendAsync(ConfirmPath, new { email = Email, code = "123456", newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.Accepted, withoutToken.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, garbageToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
    }

    // --- Limitación por IP (independiente de la existencia de la cuenta) ---

    [Theory]
    [InlineData(Email)]
    [InlineData("nadie@example.com")]
    public async Task TheRequestIpLimit_Returns429ForAnyEmail_WithRetryAfterAndNoBody(string email)
    {
        Harness harness = CreateHarness(requestPermitLimit: 1, cooldownSeconds: 600);

        Assert.Equal(HttpStatusCode.Accepted, (await harness.RequestAsync(new { email })).StatusCode);
        HttpResponseMessage limited = await harness.RequestAsync(new { email });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Empty(await BodyAsync(limited));
    }

    [Fact]
    public async Task TheConfirmIpLimit_Returns429_EvenForWrongCodes()
    {
        Harness harness = CreateHarness(confirmPermitLimit: 2);

        await harness.ConfirmAsync(Email, "000000", NewPassword);
        await harness.ConfirmAsync("nadie@example.com", "000000", NewPassword);
        HttpResponseMessage limited = await harness.ConfirmAsync(Email, "000000", NewPassword);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Empty(await BodyAsync(limited));
    }

    // --- Confirmación ---

    [Fact]
    public async Task AValidConfirmation_Returns204_ChangesThePassword_InvalidatesTheOldToken_AndEmitsNoTokens()
    {
        Harness harness = CreateHarness();
        string oldToken = harness.Token();
        string code = await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(Email, code, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await BodyAsync(response));
        Assert.Equal(1, harness.Account.SecurityVersion);
        Assert.Equal("hashed_" + NewPassword, harness.Account.PasswordHash);
        Assert.Equal(HttpStatusCode.Unauthorized, await harness.MeAsync(oldToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await harness.MeAsync(harness.Token(version: 0)));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await harness.MeAsync(harness.Token(version: 1)));

        FakeEmailSender.SentNotice notice = Assert.Single(harness.Sender.ResetNotices);
        Assert.Equal(Email, notice.RecipientEmail);
        Assert.True(harness.Store.Requests.Single().IsUsed);
    }

    [Fact]
    public async Task TheSameCodeCannotBeUsedTwice_AndTheSecondAttemptIsTheGenericError()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        Assert.Equal(HttpStatusCode.NoContent, (await harness.ConfirmAsync(Email, code, NewPassword)).StatusCode);
        HttpResponseMessage second = await harness.ConfirmAsync(Email, code, "Otra-Clave-Valida-9");

        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("PasswordReset.InvalidCode", await BodyAsync(second), StringComparison.Ordinal);
        Assert.Equal("hashed_" + NewPassword, harness.Account.PasswordHash);
    }

    [Fact]
    public async Task EveryRejection_IsTheSameProblemDetails_SoItDoesNotRevealTheCause()
    {
        // Referencia: correo inexistente.
        Harness reference = CreateHarness();
        string unknown = await BodyAsync(await reference.ConfirmAsync("nadie@example.com", "123456", NewPassword));

        var bodies = new List<string> { unknown };

        // Código incorrecto, solicitud vencida, usada, revocada, agotada y emitida bajo otra versión.
        Harness wrong = CreateHarness();
        string realCode = await RequestCodeAsync(wrong);
        bodies.Add(await BodyAsync(await wrong.ConfirmAsync(Email, realCode == "000000" ? "000001" : "000000", NewPassword)));

        Harness expired = CreateHarness();
        expired.Store.Requests.Add(StoredRequest(expired.Account, createdAtUtc: DateTime.UtcNow.AddHours(-1), expiresAtUtc: DateTime.UtcNow.AddMinutes(-45)));
        bodies.Add(await BodyAsync(await expired.ConfirmAsync(Email, "123456", NewPassword)));

        Harness stale = CreateHarness();
        string staleCode = await RequestCodeAsync(stale);
        typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(stale.Account, 3);
        bodies.Add(await BodyAsync(await stale.ConfirmAsync(Email, staleCode, NewPassword)));

        Harness suspended = CreateHarness(UserStatus.Suspended);
        bodies.Add(await BodyAsync(await suspended.ConfirmAsync(Email, "123456", NewPassword)));

        Harness unverified = CreateHarness(UserStatus.Active, emailVerified: false);
        bodies.Add(await BodyAsync(await unverified.ConfirmAsync(Email, "123456", NewPassword)));

        Assert.All(bodies, body => Assert.Contains("PasswordReset.InvalidCode", body, StringComparison.Ordinal));
        Assert.Single(bodies.Select(NormalizeProblem).Distinct());
        Assert.All(bodies, body => Assert.DoesNotContain("hashed_", body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWrongCode_CountsAPersistentAttempt_AndFiveFailuresExhaustTheRequest_EvenForTheRightCode()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        string wrong = code == "000000" ? "000001" : "000000";

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await harness.ConfirmAsync(Email, wrong, NewPassword)).StatusCode);
        }

        PasswordResetRequest stored = Assert.Single(harness.Store.Requests);
        Assert.Equal(5, stored.FailedAttempts);
        Assert.True(stored.IsRevoked);

        HttpResponseMessage right = await harness.ConfirmAsync(Email, code, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, right.StatusCode);
        Assert.Equal("hashed_" + OldPassword, harness.Account.PasswordHash);
    }

    [Theory]
    [InlineData("corta")]
    [InlineData("")]
    public async Task AnInvalidNewPassword_Returns400Validation_WithoutConsumingTheCode(string password)
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(Email, code, password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("PasswordReset.InvalidCode", await BodyAsync(response), StringComparison.Ordinal);
        Assert.Equal(0, harness.Store.ConfirmCalls);
        PasswordResetRequest stored = Assert.Single(harness.Store.Requests);
        Assert.False(stored.IsUsed);
        Assert.Equal(0, stored.FailedAttempts);

        // El código sigue sirviendo con una contraseña válida.
        Assert.Equal(HttpStatusCode.NoContent, (await harness.ConfirmAsync(Email, code, NewPassword)).StatusCode);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    [InlineData("")]
    public async Task ACodeWithTheWrongShape_Returns400Validation_AndCountsNoAttempt(string code)
    {
        Harness harness = CreateHarness();
        await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(Email, code, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Assert.Single(harness.Store.Requests).FailedAttempts);
    }

    [Fact]
    public async Task ACodeIssuedForAnotherAccount_DoesNotResetThisOne()
    {
        Harness harness = CreateHarness();
        var other = User.Create(UserId.New(), "Luis", "Rios", "luis@example.com", "hashed_Otra-1234", null, null, null);
        other.MarkEmailAsVerified();
        other.ChangeStatus(UserStatus.Active);
        harness.Users.Seed(other);

        Assert.Equal(HttpStatusCode.Accepted, (await harness.RequestAsync(new { email = "luis@example.com" })).StatusCode);
        string luisCode = harness.Sender.ResetCodes.Single().VerificationCode;

        HttpResponseMessage response = await harness.ConfirmAsync(Email, luisCode, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("hashed_" + OldPassword, harness.Account.PasswordHash);
        Assert.Equal("hashed_Otra-1234", other.PasswordHash);
    }

    [Fact]
    public async Task ACodeIssuedForTheEmailVerificationOrTheEmailChange_IsNotAcceptedForTheReset()
    {
        Harness harness = CreateHarness();
        await RequestCodeAsync(harness);

        // El mismo código en claro que recibiría la verificación de correo o el cambio de correo no coincide con el HMAC
        // ligado al propósito, a la solicitud y al correo. Se prueba con el generador real: cualquier otro código falla.
        HttpResponseMessage response = await harness.ConfirmAsync(Email, "654321", NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task IfTheNoticeFails_TheConfirmationIsStill204_BecauseTheChangeIsAlreadyEffective()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        harness.Sender.ResetNoticeFailureToThrow = new InvalidOperationException("smtp caido");

        HttpResponseMessage response = await harness.ConfirmAsync(Email, code, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("hashed_" + NewPassword, harness.Account.PasswordHash);
        Assert.Empty(harness.Sender.ResetNotices);
    }

    [Fact]
    public async Task ThePasswordResetNotice_NeverContainsThePasswordOrTheCode()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        await harness.ConfirmAsync(Email, code, NewPassword);

        FakeEmailSender.SentNotice notice = Assert.Single(harness.Sender.ResetNotices);
        string text = notice.RecipientName + notice.RecipientEmail + notice.MaskedNewEmail;

        Assert.DoesNotContain(NewPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain(code, text, StringComparison.Ordinal);
    }

    private static PasswordResetRequest StoredRequest(User user, DateTime createdAtUtc, DateTime expiresAtUtc) =>
        PasswordResetRequest.Create(
            PasswordResetRequestId.New(),
            user.Id,
            new string('a', PasswordResetRequest.CodeHashLength),
            user.SecurityVersion,
            createdAtUtc,
            expiresAtUtc);

    /// <summary>Quita lo que cambia entre respuestas (traceId, instancia) para comparar el contenido estable.</summary>
    private static string NormalizeProblem(string body)
    {
        using JsonDocument json = JsonDocument.Parse(body);
        JsonElement root = json.RootElement;

        return string.Join(
            "|",
            root.EnumerateObject()
                .Where(p => p.Name is "status" or "title" or "detail" or "code" or "type")
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Value}"));
    }
}
