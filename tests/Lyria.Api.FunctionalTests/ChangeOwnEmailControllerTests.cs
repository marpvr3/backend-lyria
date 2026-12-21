using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Application.Abstractions.Notifications;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// POST /api/v1/users/me/email-change/request y /confirm sobre el pipeline HTTP real: JWT firmado, <c>CurrentUser</c>, motor
/// de autorización, validación, limitadores, generador y HMAC reales del código y ProblemDetails. Persistencia y SMTP
/// sustituidos por dobles: el almacén en memoria reproduce el efecto observable del escritor real (guarda de versión,
/// unicidad, consumo y versión +1); la atomicidad y las carreras se prueban en Infrastructure (SQLite) y siguen pendientes
/// en SQL Server real. Ninguna prueba envía correo.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class ChangeOwnEmailControllerTests(WebApplicationFactory<Program> factory)
{
    private const string RequestPath = "/api/v1/users/me/email-change/request";
    private const string ConfirmPath = "/api/v1/users/me/email-change/confirm";
    private const string MePath = "/api/v1/users/me";
    private const string Password = "Actual-1234";
    private const string OldEmail = "ana@example.com";
    private const string NewEmail = "nueva@example.com";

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

        public int Verifications { get; private set; }

        public string Hash(string password) => "hashed_" + password;

        public PasswordVerificationOutcome Verify(string hashedPassword, string providedPassword)
        {
            Verifications++;

            return hashedPassword == "hashed_" + providedPassword
                ? PasswordVerificationOutcome.Success
                : PasswordVerificationOutcome.Failed;
        }
    }

    /// <summary>Repositorio y escritor en memoria: mismo efecto observable que el real, sin base de datos.</summary>
    private sealed class Store(Users users) : IEmailChangeRequestRepository, IEmailChangeWriter
    {
        public List<EmailChangeRequest> Requests { get; } = [];

        public Exception? ConfirmFailure { get; set; }

        /// <summary>Límites persistidos que el escritor real evalúa dentro de la transacción.</summary>
        public int CooldownSeconds { get; set; } = 1;

        public int MaximumRequestsPerWindow { get; set; } = 5;

        public int ConfirmCalls { get; private set; }

        public Task<EmailChangeRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests
                .Where(r => r.UserId == userId && !r.IsUsed && !r.IsRevoked)
                .OrderByDescending(r => r.CreatedAtUtc)
                .FirstOrDefault());

        public Task<DateTime?> GetLastCreatedAtUtcAsync(UserId userId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests.Where(r => r.UserId == userId).Select(r => (DateTime?)r.CreatedAtUtc).Max());

        public Task<int> CountCreatedSinceAsync(UserId userId, DateTime sinceUtc, CancellationToken cancellationToken) =>
            Task.FromResult(Requests.Count(r => r.UserId == userId && r.CreatedAtUtc >= sinceUtc));

        public Task<EmailChangeRequestOutcome> RequestAsync(
            User user, EmailChangeRequest created, int expectedSecurityVersion, CancellationToken cancellationToken)
        {
            if (user.Status != UserStatus.Active || user.SecurityVersion != expectedSecurityVersion)
            {
                return Task.FromResult(EmailChangeRequestOutcome.Superseded);
            }

            DateTime now = DateTime.UtcNow;
            List<EmailChangeRequest> own = [.. Requests.Where(r => r.UserId == user.Id)];

            if ((own.Count > 0 && now < own.Max(r => r.CreatedAtUtc).AddSeconds(CooldownSeconds))
                || own.Count(r => r.CreatedAtUtc >= now.AddHours(-24)) >= MaximumRequestsPerWindow)
            {
                return Task.FromResult(EmailChangeRequestOutcome.RateLimited);
            }

            foreach (EmailChangeRequest previous in Requests.Where(r => r.UserId == user.Id && !r.IsUsed && !r.IsRevoked))
            {
                previous.Revoke(DateTime.UtcNow);
            }

            Requests.Add(created);

            return Task.FromResult(EmailChangeRequestOutcome.Created);
        }

        public Task<EmailChangeConfirmationOutcome> ConfirmAsync(
            User user, EmailChangeRequest request, int expectedSecurityVersion, int maximumFailedAttempts, CancellationToken cancellationToken)
        {
            ConfirmCalls++;

            if (ConfirmFailure is not null)
            {
                throw ConfirmFailure;
            }

            if (user.Status != UserStatus.Active || user.SecurityVersion != expectedSecurityVersion)
            {
                return Task.FromResult(EmailChangeConfirmationOutcome.Superseded);
            }

            if (users.All.Any(u => u.Id != user.Id && u.Email == request.NewEmail))
            {
                return Task.FromResult(EmailChangeConfirmationOutcome.EmailTaken);
            }

            EmailChangeRequest stored = Requests.Single(r => r.Id == request.Id);

            if (!stored.IsRedeemable(DateTime.UtcNow, expectedSecurityVersion, maximumFailedAttempts))
            {
                return Task.FromResult(EmailChangeConfirmationOutcome.RequestNoLongerValid);
            }

            user.ConfirmEmailChange(stored.NewEmail);
            stored.MarkAsUsed(DateTime.UtcNow);
            typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(user, user.SecurityVersion + 1);

            return Task.FromResult(EmailChangeConfirmationOutcome.Changed);
        }

        public Task RegisterFailedAttemptAsync(EmailChangeRequestId requestId, int maximumFailedAttempts, CancellationToken cancellationToken)
        {
            EmailChangeRequest stored = Requests.Single(r => r.Id == requestId);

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

    private sealed class Harness(Users users, Hasher hasher, Store store, FakeEmailSender sender)
    {
        public Users Users { get; } = users;

        public Hasher PasswordHasher { get; } = hasher;

        public Store Store { get; } = store;

        public FakeEmailSender Sender { get; } = sender;

        public required WebApplicationFactory<Program> Factory { get; init; }

        public User Account { get; set; } = null!;

        public IConfiguration Configuration => Factory.Services.GetRequiredService<IConfiguration>();

        public string Token(int version = 0, UserId? user = null) =>
            TestAccess.CreateToken(Configuration, user ?? Account.Id, securityVersion: version);

        public Task<HttpResponseMessage> RequestAsync(object body, string? token, string path = RequestPath) =>
            SendAsync(HttpMethod.Post, path, body, token);

        public Task<HttpResponseMessage> ConfirmAsync(object body, string? token) =>
            SendAsync(HttpMethod.Post, ConfirmPath, body, token);

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string? token)
        {
            using HttpClient client = Factory.CreateClient();
            using var request = new HttpRequestMessage(method, path);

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

        public async Task<HttpStatusCode> MeAsync(string token)
        {
            using HttpClient client = Factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, MePath);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            return (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
        }
    }

    private Harness CreateHarness(
        UserStatus status = UserStatus.Active, int? requestPermitLimit = null, int? cooldownSeconds = null)
    {
        var users = new Users();
        var hasher = new Hasher();
        var store = new Store(users) { CooldownSeconds = cooldownSeconds ?? 1 };
        var sender = new FakeEmailSender();

        var user = User.Create(UserId.New(), "Ana", "Mora", OldEmail, hasher.Hash(Password), null, null, null);

        if (status != UserStatus.Unverified)
        {
            user.MarkEmailAsVerified();
            user.ChangeStatus(UserStatus.Active);
        }

        if (status == UserStatus.Suspended)
        {
            user.ChangeStatus(UserStatus.Suspended);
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
                    ["EmailChange:RequestCooldownSeconds"] = (cooldownSeconds ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                };

                if (requestPermitLimit is { } limit)
                {
                    values["RateLimiting:EmailChangeRequest:PermitLimit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                config.AddInMemoryCollection(values);
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IUserRepository>(users);
                services.AddSingleton<IPasswordHasher>(hasher);
                services.AddSingleton<IEmailChangeRequestRepository>(store);
                services.AddSingleton<IEmailChangeWriter>(store);
                services.AddSingleton<IEmailSender>(sender);
                services.AddSingleton<IAuthorizationReadService>(new UserRepositoryBackedGrantReader(users));
            });
        });

        return new Harness(users, hasher, store, sender) { Factory = configured, Account = user };
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private static object RequestBody(string password = Password, string email = NewEmail) =>
        new { currentPassword = password, newEmail = email };

    private static async Task<string> RequestCodeAsync(Harness harness, string? token = null, string email = NewEmail)
    {
        HttpResponseMessage response = await harness.RequestAsync(RequestBody(email: email), token ?? harness.Token());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        return harness.Sender.ChangeCodes.Last(c => c.RecipientEmail == email).VerificationCode;
    }

    // --- Solicitud ---

    [Fact]
    public async Task ARequest_Returns202WithOnlyTheExpiry_SendsTheCodeToTheNewEmailOnly_AndLeavesTheEmailUntouched()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(), harness.Token());
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(body);
        Assert.Equal(["expiresAtUtc"], json.RootElement.EnumerateObject().Select(p => p.Name).ToArray());

        FakeEmailSender.SentEmail sent = Assert.Single(harness.Sender.ChangeCodes);
        Assert.Equal(NewEmail, sent.RecipientEmail);
        Assert.Matches("^[0-9]{6}$", sent.VerificationCode);
        Assert.DoesNotContain(sent.VerificationCode, body, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, body, StringComparison.Ordinal);
        Assert.DoesNotContain(OldEmail, harness.Sender.ChangeCodes.Select(c => c.RecipientEmail));
        Assert.Empty(harness.Sender.SentEmails);

        Assert.Equal(OldEmail, harness.Account.Email);
        Assert.True(harness.Account.IsEmailVerified);
        Assert.Equal(0, harness.Account.SecurityVersion);

        EmailChangeRequest stored = Assert.Single(harness.Store.Requests);
        Assert.Equal(64, stored.CodeHash.Length);
        Assert.DoesNotContain(sent.VerificationCode, stored.CodeHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheIdentityComesOnlyFromTheToken_AUserIdInTheBodyIsIgnored()
    {
        Harness harness = CreateHarness();
        var other = UserId.New();

        HttpResponseMessage response = await harness.RequestAsync(
            new { userId = other.Value, currentPassword = Password, newEmail = NewEmail }, harness.Token());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(harness.Account.Id, Assert.Single(harness.Store.Requests).UserId);
    }

    [Fact]
    public async Task AWrongPassword_Returns400WithoutEchoingSecrets_AndNothingIsStoredOrSent()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(password: "Incorrecta-999"), harness.Token());
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Users.CurrentPasswordIncorrect", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Incorrecta-999", body, StringComparison.Ordinal);
        Assert.DoesNotContain("hashed_", body, StringComparison.Ordinal);
        Assert.Empty(harness.Store.Requests);
        Assert.Empty(harness.Sender.ChangeCodes);
    }

    [Theory]
    [InlineData("", "nuevo@example.com")]
    [InlineData("Actual-1234", "")]
    [InlineData("Actual-1234", "no-es-un-correo")]
    public async Task InvalidInput_Returns400_AndTheHandlerNeverRuns(string password, string email)
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(password, email), harness.Token());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
        Assert.Empty(harness.Store.Requests);
    }

    [Fact]
    public async Task TheSameEmail_Returns400_AndAnEmailOfAnotherAccount_Returns409()
    {
        Harness harness = CreateHarness();
        harness.Users.Seed(User.Create(UserId.New(), "Otro", "Usuario", "ocupado@example.com", "hash", null, null, null));

        HttpResponseMessage same = await harness.RequestAsync(RequestBody(email: " ANA@example.com "), harness.Token());
        HttpResponseMessage taken = await harness.RequestAsync(RequestBody(email: "Ocupado@Example.com"), harness.Token());

        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Contains("Users.NewEmailMustDiffer", await BodyAsync(same), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Contains("Users.EmailAlreadyExists", await BodyAsync(taken), StringComparison.Ordinal);
        Assert.Empty(harness.Sender.ChangeCodes);
    }

    [Fact]
    public async Task AMissingBody_IsABadRequest_NotAServerError()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.SendAsync(HttpMethod.Post, RequestPath, null, harness.Token());

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType);
    }

    // --- Autenticación (ambos endpoints) ---

    [Theory]
    [InlineData(RequestPath)]
    [InlineData(ConfirmPath)]
    public async Task WithoutAToken_Returns401_AndNothingIsVerified(string path)
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.SendAsync(
            HttpMethod.Post, path, path == RequestPath ? RequestBody() : new { code = "123456" }, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
        Assert.Empty(harness.Store.Requests);
    }

    [Theory]
    [InlineData(RequestPath, 1, 0)]
    [InlineData(RequestPath, 0, 1)]
    [InlineData(ConfirmPath, 1, 0)]
    [InlineData(ConfirmPath, 0, 2)]
    public async Task ATokenWithAnOlderOrNewerVersion_Returns401_BeforeAnythingIsVerified(string path, int claimed, int current)
    {
        Harness harness = CreateHarness();
        typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(harness.Account, current);

        HttpResponseMessage response = await harness.SendAsync(
            HttpMethod.Post, path, path == RequestPath ? RequestBody() : new { code = "123456" }, harness.Token(claimed));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
        Assert.Empty(harness.Store.Requests);
    }

    [Theory]
    [InlineData(RequestPath, UserStatus.Suspended)]
    [InlineData(RequestPath, UserStatus.Unverified)]
    [InlineData(ConfirmPath, UserStatus.Suspended)]
    [InlineData(ConfirmPath, UserStatus.Unverified)]
    public async Task ANonActiveAccountWithALiveToken_Returns401(string path, UserStatus status)
    {
        Harness harness = CreateHarness(status);

        HttpResponseMessage response = await harness.SendAsync(
            HttpMethod.Post, path, path == RequestPath ? RequestBody() : new { code = "123456" }, harness.Token());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.Store.Requests);
        Assert.Empty(harness.Sender.ChangeCodes);
    }

    [Theory]
    [InlineData(RequestPath)]
    [InlineData(ConfirmPath)]
    public async Task AnExpiredToken_Returns401(string path)
    {
        Harness harness = CreateHarness();
        string expired = TestAccess.CreateToken(harness.Configuration, harness.Account.Id, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));

        HttpResponseMessage response = await harness.SendAsync(
            HttpMethod.Post, path, path == RequestPath ? RequestBody() : new { code = "123456" }, expired);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(RequestPath)]
    [InlineData(ConfirmPath)]
    public async Task AnIdentityThatNoLongerExists_Returns401(string path)
    {
        Harness harness = CreateHarness();
        string orphan = harness.Token(user: UserId.New());

        HttpResponseMessage response = await harness.SendAsync(
            HttpMethod.Post, path, path == RequestPath ? RequestBody() : new { code = "123456" }, orphan);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- Confirmación: camino correcto ---

    [Fact]
    public async Task AValidConfirmation_Returns204WithoutBody_ChangesAndVerifiesTheEmail_IssuesNoTokens_AndNotifiesTheOldAddress()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await BodyAsync(response));
        Assert.DoesNotContain("token", string.Join(';', response.Headers.Select(h => h.Key)), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(NewEmail, harness.Account.Email);
        Assert.True(harness.Account.IsEmailVerified);
        Assert.Equal(1, harness.Account.SecurityVersion);

        FakeEmailSender.SentNotice notice = Assert.Single(harness.Sender.Notices);
        Assert.Equal(OldEmail, notice.RecipientEmail);
        Assert.Equal("n***@example.com", notice.MaskedNewEmail);
        Assert.DoesNotContain(code, notice.MaskedNewEmail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterTheConfirmation_TheOldAccessTokenStopsWorking_AndOnlyANewLoginTokenDoes()
    {
        Harness harness = CreateHarness();
        string old = harness.Token();
        string code = await RequestCodeAsync(harness, old);

        Assert.Equal(HttpStatusCode.NoContent, (await harness.ConfirmAsync(new { code }, old)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.MeAsync(old));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await harness.MeAsync(harness.Token(version: 1)));
    }

    [Fact]
    public async Task TheCodeCannotBeUsedTwice()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        Assert.Equal(HttpStatusCode.NoContent, (await harness.ConfirmAsync(new { code }, harness.Token())).StatusCode);

        // Con la versión nueva el token es válido, pero la solicitud ya está consumida.
        HttpResponseMessage second = await harness.ConfirmAsync(new { code }, harness.Token(version: 1));

        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("Users.EmailChangeCodeInvalid", await BodyAsync(second), StringComparison.Ordinal);
        Assert.Equal(1, harness.Store.ConfirmCalls);
        Assert.Single(harness.Sender.Notices);
    }

    // --- Confirmación: rechazos ---

    [Fact]
    public async Task AWrongCode_Returns400Generic_CountsTheAttempt_AndLeavesTheEmailUntouched()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        string wrong = code == "000000" ? "111111" : "000000";

        HttpResponseMessage response = await harness.ConfirmAsync(new { code = wrong }, harness.Token());
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Users.EmailChangeCodeInvalid", body, StringComparison.Ordinal);
        Assert.DoesNotContain(wrong, body, StringComparison.Ordinal);
        Assert.DoesNotContain(code, body, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(harness.Store.Requests).FailedAttempts);
        Assert.Equal(OldEmail, harness.Account.Email);
        Assert.Equal(0, harness.Store.ConfirmCalls);
    }

    [Fact]
    public async Task AfterTheMaximumFailedAttempts_TheRequestIsRevoked_AndEvenTheRightCodeIsRejected()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        string wrong = code == "000000" ? "111111" : "000000";

        for (int attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await harness.ConfirmAsync(new { code = wrong }, harness.Token())).StatusCode);
        }

        Assert.True(Assert.Single(harness.Store.Requests).IsRevoked);
        Assert.Equal(HttpStatusCode.BadRequest, (await harness.ConfirmAsync(new { code }, harness.Token())).StatusCode);
        Assert.Equal(OldEmail, harness.Account.Email);
    }

    [Fact]
    public async Task ANewRequest_InvalidatesThePreviousCode_AndDoesNotResetTheCountOfThePersistedWindow()
    {
        Harness harness = CreateHarness(cooldownSeconds: 1);
        string first = await RequestCodeAsync(harness);
        await Task.Delay(TimeSpan.FromMilliseconds(1100), TestContext.Current.CancellationToken);
        string second = await RequestCodeAsync(harness, email: "otra@example.com");

        // El código anterior ya no sirve aunque la solicitud nueva sea de otro correo.
        HttpResponseMessage stale = await harness.ConfirmAsync(new { code = first }, harness.Token());
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Equal(2, harness.Store.Requests.Count);
        Assert.Single(harness.Store.Requests, r => !r.IsRevoked);

        Assert.Equal(HttpStatusCode.NoContent, (await harness.ConfirmAsync(new { code = second }, harness.Token())).StatusCode);
        Assert.Equal("otra@example.com", harness.Account.Email);
    }

    [Fact]
    public async Task ARequestIssuedBeforeAVersionChange_CannotBeConfirmedWithTheNewToken()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);

        // Cambio de contraseña, suspension reactivada u otro evento: la version de la cuenta avanza.
        typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(harness.Account, 1);

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token(version: 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, harness.Store.ConfirmCalls);
        Assert.Equal(OldEmail, harness.Account.Email);
    }

    [Fact]
    public async Task ACodeFromAnotherPersonsRequest_DoesNotConfirmThisPersonsChange()
    {
        Harness harness = CreateHarness();
        var other = User.Create(UserId.New(), "Luis", "Rios", "luis@example.com", harness.PasswordHasher.Hash(Password), null, null, null);
        other.MarkEmailAsVerified();
        other.ChangeStatus(UserStatus.Active);
        harness.Users.Seed(other);

        string luisCode = await RequestCodeAsync(harness, harness.Token(user: other.Id), "luis-nuevo@example.com");
        await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(new { code = luisCode }, harness.Token());

        // Salvo coincidencia de los seis digitos (1 en un millon), el HMAC ligado al usuario y al correo lo rechaza.
        if (luisCode != harness.Sender.ChangeCodes.Last(c => c.RecipientEmail == NewEmail).VerificationCode)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(OldEmail, harness.Account.Email);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    public async Task AMalformedCode_Returns400_WithoutCountingAnAttempt(string code)
    {
        Harness harness = CreateHarness();
        await RequestCodeAsync(harness);

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Assert.Single(harness.Store.Requests).FailedAttempts);
    }

    [Fact]
    public async Task WithoutAPendingRequest_TheConfirmationIsTheSameGenericError()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.ConfirmAsync(new { code = "123456" }, harness.Token());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Users.EmailChangeCodeInvalid", await BodyAsync(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IfTheEmailWasTakenInTheMeantime_TheConfirmationIs409_AndTheCodeStaysUnconsumed()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        harness.Users.Seed(User.Create(UserId.New(), "Otro", "Usuario", NewEmail, "hash", null, null, null));

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Users.EmailAlreadyExists", await BodyAsync(response), StringComparison.Ordinal);
        Assert.Equal(OldEmail, harness.Account.Email);
        Assert.False(Assert.Single(harness.Store.Requests).IsUsed);
    }

    // --- Límites persistidos y fallos de envío ---

    [Fact]
    public async Task ASecondRequestInsideTheCooldown_Returns429_PersistedPerAccount_WithoutSendingAnything()
    {
        Harness harness = CreateHarness(cooldownSeconds: 600);

        Assert.Equal(HttpStatusCode.Accepted, (await harness.RequestAsync(RequestBody(), harness.Token())).StatusCode);
        HttpResponseMessage second = await harness.RequestAsync(RequestBody(email: "otra@example.com"), harness.Token());

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Contains("Users.EmailChangeTooManyRequests", await BodyAsync(second), StringComparison.Ordinal);
        Assert.Single(harness.Sender.ChangeCodes);
        Assert.Single(harness.Store.Requests);
    }

    [Fact]
    public async Task ARequest_NotifiesTheCurrentAddressWithoutTheCode_AndTheNewAddressReceivesTheCode()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(), harness.Token());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        FakeEmailSender.SentNotice notice = Assert.Single(harness.Sender.RequestNotices);
        Assert.Equal(OldEmail, notice.RecipientEmail);
        string code = Assert.Single(harness.Sender.ChangeCodes).VerificationCode;
        Assert.DoesNotContain(code, notice.MaskedNewEmail, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, notice.MaskedNewEmail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IfThePreventiveNoticeFails_TheRequestIsStill202_AndTheCodeIsSent()
    {
        Harness harness = CreateHarness();
        harness.Sender.RequestNoticeFailureToThrow = new InvalidOperationException("smtp caido");

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(), harness.Token());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Single(harness.Sender.ChangeCodes);
        Assert.Empty(harness.Sender.RequestNotices);
    }

    [Fact]
    public async Task IfTheInitialSendFails_Returns503ThatSaysTheCodeWasNotSent_WithoutLeakingTheCause_AndTheEmailIsUntouched()
    {
        Harness harness = CreateHarness();
        harness.Sender.FailureToThrow = new InvalidOperationException("smtp://usuario:Cl4v3-S1nt3t1c4@servidor");

        HttpResponseMessage response = await harness.RequestAsync(RequestBody(), harness.Token());
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Users.EmailChangeDeliveryFailed", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.DoesNotContain("smtp", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(OldEmail, harness.Account.Email);
        Assert.Empty(harness.Sender.ChangeCodes);
    }

    [Fact]
    public async Task IfTheNoticeToThePreviousAddressFails_TheConfirmationIsStill204_BecauseTheChangeIsAlreadyEffective()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        harness.Sender.NoticeFailureToThrow = new InvalidOperationException("smtp caido");

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(NewEmail, harness.Account.Email);
        Assert.Empty(harness.Sender.Notices);
    }

    [Fact]
    public async Task APersistenceFailureOnConfirm_Returns500_WithoutLeakingTheCause_AndNoNoticeIsSent()
    {
        Harness harness = CreateHarness();
        string code = await RequestCodeAsync(harness);
        harness.Store.ConfirmFailure = new InvalidOperationException("Server=interno;Password=Cl4v3-S1nt3t1c4!");

        HttpResponseMessage response = await harness.ConfirmAsync(new { code }, harness.Token());
        string body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Server=", body, StringComparison.Ordinal);
        Assert.Empty(harness.Sender.Notices);
    }

    // --- Limitación de solicitudes por persona ---

    [Fact]
    public async Task TheRequestRateLimit_IsPerAuthenticatedPerson_AnswersWith429AndRetryAfter_AndAnotherPersonIsNotLimited()
    {
        Harness harness = CreateHarness(requestPermitLimit: 1, cooldownSeconds: 600);
        var other = User.Create(UserId.New(), "Luis", "Rios", "luis@example.com", harness.PasswordHasher.Hash(Password), null, null, null);
        other.MarkEmailAsVerified();
        other.ChangeStatus(UserStatus.Active);
        harness.Users.Seed(other);

        Assert.Equal(HttpStatusCode.Accepted, (await harness.RequestAsync(RequestBody(), harness.Token())).StatusCode);

        HttpResponseMessage limited = await harness.RequestAsync(RequestBody(email: "otra@example.com"), harness.Token());

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Empty(await BodyAsync(limited));

        Assert.Equal(
            HttpStatusCode.Accepted,
            (await harness.RequestAsync(RequestBody(email: "luis-nuevo@example.com"), harness.Token(user: other.Id))).StatusCode);
    }

    [Fact]
    public async Task AForgedTokenCannotBurnAnotherPersonsQuota()
    {
        Harness harness = CreateHarness(requestPermitLimit: 1);
        string forged = TestAccess.CreateToken(harness.Configuration, harness.Account.Id, signingKey: new string('x', 48));

        Assert.Equal(HttpStatusCode.Unauthorized, (await harness.RequestAsync(RequestBody(), forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await harness.RequestAsync(RequestBody(), harness.Token())).StatusCode);
    }

    // --- Contención de la ruta administrativa ---

    [Fact]
    public async Task TheAdministrativeEmailRoute_IsForbidden_EvenForAnAdministratorHoldingEveryPermissionGlobally()
    {
        var users = new Users();
        var hasher = new Hasher();
        var store = new Store(users);

        var admin = User.Create(UserId.New(), "Root", "Admin", "root@example.com", hasher.Hash(Password), null, null, null);
        admin.MarkEmailAsVerified();
        admin.ChangeStatus(UserStatus.Active);
        var target = User.Create(UserId.New(), "Ana", "Mora", OldEmail, hasher.Hash(Password), null, null, null);
        target.MarkEmailAsVerified();
        target.ChangeStatus(UserStatus.Active);
        users.Seed(admin);
        users.Seed(target);

        Lyria.Domain.Permissions.PermissionGrant[] everything =
        [.. Lyria.Domain.Permissions.PermissionCatalog.All.Select(p => TestAccess.Global(p.Code))];
        var grants = new Dictionary<UserId, UserPermissionGrants> { [admin.Id] = new UserPermissionGrants(true, everything) };

        WebApplicationFactory<Program> configured = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:WriteTo:1:Args:path"] =
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
            }));

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IUserRepository>(users);
                services.AddSingleton<IPasswordHasher>(hasher);
                services.AddSingleton<IEmailChangeRequestRepository>(store);
                services.AddSingleton<IEmailChangeWriter>(store);
                services.AddSingleton<IEmailSender>(new FakeEmailSender());
                services.AddSingleton<IAuthorizationReadService>(new TestAccess.GrantReader(grants));
            });
        });

        string token = TestAccess.CreateToken(configured.Services.GetRequiredService<IConfiguration>(), admin.Id, securityVersion: 0);

        using HttpClient client = configured.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{target.Id.Value}/email")
        {
            Content = JsonContent.Create(new { email = "tomado@example.com" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(OldEmail, target.Email);
        Assert.True(target.IsEmailVerified);
        Assert.Empty(store.Requests);
    }
}
