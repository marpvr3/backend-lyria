using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// PATCH /api/v1/users/me/password sobre el pipeline HTTP real: JWT firmado, <c>CurrentUser</c>, motor de
/// autorización, validación, limitador de solicitudes y ProblemDetails. Persistencia sustituida por dobles: el
/// escritor doble reproduce el efecto del real (hash nuevo y versión +1) para comprobar el contrato extremo a extremo;
/// la atomicidad y las carreras se prueban en Infrastructure (SQLite) y siguen pendientes en SQL Server real.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class ChangeOwnPasswordControllerTests(WebApplicationFactory<Program> factory)
{
    private const string Path = "/api/v1/users/me/password";
    private const string MePath = "/api/v1/users/me";
    private const string Current = "Actual-1234";
    private const string Next = "Nueva-5678";

    private sealed class Users : IUserRepository
    {
        private readonly List<User> _users = [];

        public void Seed(User user) => _users.Add(user);

        public Task<User?> GetByIdAsync(UserId id, CancellationToken cancellationToken) =>
            Task.FromResult(_users.FirstOrDefault(u => u.Id == id));

        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            Task.FromResult(_users.FirstOrDefault(u => u.Email == normalizedEmail));

        public Task<bool> ExistsByEmailAsync(string normalizedEmail, UserId? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task AddAsync(User user, CancellationToken cancellationToken)
        {
            _users.Add(user);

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

    private sealed class Writer : IPasswordChangeWriter
    {
        public PasswordChangeOutcome Outcome { get; set; } = PasswordChangeOutcome.Changed;

        public Exception? Failure { get; set; }

        public List<(UserId User, string Hash, int Version)> Calls { get; } = [];

        public Task<PasswordChangeOutcome> ChangeAsync(
            User user, string newPasswordHash, int expectedSecurityVersion, CancellationToken cancellationToken)
        {
            Calls.Add((user.Id, newPasswordHash, expectedSecurityVersion));

            if (Failure is not null)
            {
                throw Failure;
            }

            if (Outcome == PasswordChangeOutcome.Changed)
            {
                // Mismo efecto observable que el escritor real: hash nuevo y version +1.
                user.ChangePasswordHash(newPasswordHash);
                typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(user, user.SecurityVersion + 1);
            }

            return Task.FromResult(Outcome);
        }
    }

    private sealed class Harness(Users repository, Hasher passwordHasher, Writer changeWriter)
    {
        public Users Repository { get; } = repository;

        public Hasher PasswordHasher { get; } = passwordHasher;

        public Writer ChangeWriter { get; } = changeWriter;

        public required WebApplicationFactory<Program> Factory { get; init; }

        public User Account { get; set; } = null!;

        public IConfiguration Configuration => Factory.Services.GetRequiredService<IConfiguration>();

        public string Token(int version = 0, UserId? user = null) =>
            TestAccess.CreateToken(Configuration, user ?? Account.Id, securityVersion: version);

        public async Task<HttpResponseMessage> PatchAsync(object body, string? token, string path = Path)
        {
            using HttpClient client = Factory.CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = JsonContent.Create(body) };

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

    private Harness CreateHarness(UserStatus status = UserStatus.Active, int? permitLimit = null)
    {
        var users = new Users();
        var hasher = new Hasher();
        var writer = new Writer();

        var user = User.Create(UserId.New(), "Ana", "Mora", "ana@example.com", hasher.Hash(Current), null, null, null);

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
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
                };

                if (permitLimit is { } limit)
                {
                    values["RateLimiting:PasswordChange:PermitLimit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                config.AddInMemoryCollection(values);
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IUserRepository>(users);
                services.AddSingleton<IPasswordHasher>(hasher);
                services.AddSingleton<IPasswordChangeWriter>(writer);
                services.AddSingleton<IAuthorizationReadService>(new UserRepositoryBackedGrantReader(users));
            });
        });

        return new Harness(users, hasher, writer) { Factory = configured, Account = user };
    }

    // --- Contrato ---

    [Fact]
    public async Task AValidChange_Returns204WithoutBody_AndIssuesNoTokens()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, harness.Token());
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(body);
        Assert.False(response.Headers.Contains("Authorization"));
        Assert.DoesNotContain("token", string.Join(';', response.Headers.Select(h => h.Key)), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((harness.Account.Id, "hashed_" + Next, 0), Assert.Single(harness.ChangeWriter.Calls));
    }

    [Fact]
    public async Task AfterTheChange_TheOldAccessTokenStopsWorking_AndOnlyANewLoginTokenDoes()
    {
        Harness harness = CreateHarness();
        string old = harness.Token();

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(harness, old, Current, Next));

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.MeAsync(old));
        // El perfil real necesita la base de datos (no hay doble): basta con que la identidad ya no sea rechazada.
        Assert.NotEqual(HttpStatusCode.Unauthorized, await harness.MeAsync(harness.Token(version: 1)));
    }

    private static async Task<HttpStatusCode> StatusAsync(Harness harness, string token, string current, string next) =>
        (await harness.PatchAsync(new { currentPassword = current, newPassword = next }, token)).StatusCode;

    [Fact]
    public async Task TheIdentityComesOnlyFromTheToken_AUserIdInTheBodyIsIgnored()
    {
        Harness harness = CreateHarness();
        var other = UserId.New();

        HttpResponseMessage response = await harness.PatchAsync(
            new { userId = other.Value, currentPassword = Current, newPassword = Next }, harness.Token());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(harness.Account.Id, Assert.Single(harness.ChangeWriter.Calls).User);
    }

    // --- Autenticación ---

    [Fact]
    public async Task WithoutAToken_Returns401_AndNothingIsVerified()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ChangeWriter.Calls);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(3, 2)]
    public async Task ATokenWithAnOlderOrNewerVersion_Returns401_BeforeAnyPasswordIsVerified(int claimed, int current)
    {
        Harness harness = CreateHarness();
        typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(harness.Account, current);

        HttpResponseMessage response = await harness.PatchAsync(
            new { currentPassword = Current, newPassword = Next }, harness.Token(claimed));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ChangeWriter.Calls);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
    }

    [Theory]
    [InlineData(UserStatus.Suspended)]
    [InlineData(UserStatus.Unverified)]
    public async Task ANonActiveAccountWithALiveToken_Returns401(UserStatus status)
    {
        Harness harness = CreateHarness(status);

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, harness.Token());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    [Fact]
    public async Task AnExpiredToken_Returns401()
    {
        Harness harness = CreateHarness();
        string expired = TestAccess.CreateToken(harness.Configuration, harness.Account.Id, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(harness, expired, Current, Next));
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    // --- Validaciones ---

    [Fact]
    public async Task AWrongCurrentPassword_Returns400_WithoutEchoingAnyPasswordOrHash()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.PatchAsync(
            new { currentPassword = "Incorrecta-999", newPassword = Next }, harness.Token());
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Users.CurrentPasswordIncorrect", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Incorrecta-999", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Next, body, StringComparison.Ordinal);
        Assert.DoesNotContain("hashed_", body, StringComparison.Ordinal);
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    [Fact]
    public async Task ANewPasswordEqualToTheCurrentOne_Returns400()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Current }, harness.Token());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Users.NewPasswordMustDiffer", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    [Theory]
    [InlineData("", "Nueva-5678")]
    [InlineData("Actual-1234", "")]
    [InlineData("Actual-1234", "corta")]
    public async Task InvalidInput_Returns400_AndTheHandlerNeverRuns(string current, string next)
    {
        Harness harness = CreateHarness();

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(harness, harness.Token(), current, next));
        Assert.Empty(harness.ChangeWriter.Calls);
        Assert.Equal(0, harness.PasswordHasher.Verifications);
    }

    [Fact]
    public async Task AMissingBody_IsABadRequest_NotAServerError()
    {
        Harness harness = CreateHarness();
        using HttpClient client = harness.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Patch, Path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", harness.Token());

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType);
    }

    // --- Concurrencia y fallos ---

    [Fact]
    public async Task IfTheAccountChangedWhileProcessing_Returns409_AndTheClientCanRetry()
    {
        Harness harness = CreateHarness();
        harness.ChangeWriter.Outcome = PasswordChangeOutcome.Superseded;

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, harness.Token());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Users.PasswordChangeConflict", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APersistenceFailure_Returns500_WithoutLeakingTheCauseAndWithoutSuccess()
    {
        Harness harness = CreateHarness();
        harness.ChangeWriter.Failure = new InvalidOperationException("Server=interno;Password=Cl4v3-S1nt3t1c4!");

        HttpResponseMessage response = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, harness.Token());
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Server=", body, StringComparison.Ordinal);
    }

    // --- Limitación de solicitudes ---

    [Fact]
    public async Task TheRateLimit_IsPerAuthenticatedPerson_AndAnswers429WithRetryAfter()
    {
        Harness harness = CreateHarness(permitLimit: 2);
        string token = harness.Token();

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(harness, token, "Incorrecta-1", Next));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(harness, token, "Incorrecta-2", Next));

        HttpResponseMessage limited = await harness.PatchAsync(new { currentPassword = Current, newPassword = Next }, token);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Empty(await limited.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    [Fact]
    public async Task ThePartitionIsThePersonNotTheAddress_AnotherAuthenticatedPersonIsNotLimited()
    {
        Harness harness = CreateHarness(permitLimit: 1);
        var other = User.Create(UserId.New(), "Luis", "Rios", "luis@example.com", harness.PasswordHasher.Hash(Current), null, null, null);
        other.MarkEmailAsVerified();
        other.ChangeStatus(UserStatus.Active);
        harness.Repository.Seed(other);

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(harness, harness.Token(), Current, Next));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(harness, harness.Token(version: 1), Current, "Otra-9999"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(harness, harness.Token(user: other.Id), Current, Next));
    }

    [Fact]
    public async Task AForgedTokenCannotBurnAnotherPersonsQuota_ItFallsBackToTheAddress()
    {
        Harness harness = CreateHarness(permitLimit: 1);
        string forged = TestAccess.CreateToken(harness.Configuration, harness.Account.Id, signingKey: new string('x', 48));

        // Firma invalida: no hay principal autenticado, la cuota de la victima no se consume.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(harness, forged, Current, Next));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(harness, harness.Token(), Current, Next));
    }

    [Fact]
    public async Task TheLegacyAdministrativeRoute_StillExistsAsContained_AndDoesNotReachTheOwnHandler()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.PatchAsync(
            new { password = Next }, harness.Token(), $"/api/v1/users/{harness.Account.Id.Value}/password");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(harness.ChangeWriter.Calls);
    }

    [Fact]
    public async Task TheLegacyAdministrativeRoute_IsForbidden_EvenForAnAdministratorHoldingEveryPermissionGlobally()
    {
        var users = new Users();
        var hasher = new Hasher();
        var writer = new Writer();

        var admin = User.Create(UserId.New(), "Root", "Admin", "root@example.com", hasher.Hash(Current), null, null, null);
        admin.MarkEmailAsVerified();
        admin.ChangeStatus(UserStatus.Active);
        var target = User.Create(UserId.New(), "Ana", "Mora", "ana@example.com", hasher.Hash(Current), null, null, null);
        target.MarkEmailAsVerified();
        target.ChangeStatus(UserStatus.Active);
        users.Seed(admin);
        users.Seed(target);

        Lyria.Domain.Permissions.PermissionGrant[] everything =
        [.. Lyria.Domain.Permissions.PermissionCatalog.All.Select(p => TestAccess.Global(p.Code))];
        var grants = new Dictionary<UserId, UserPermissionGrants>
        {
            [admin.Id] = new UserPermissionGrants(true, everything)
        };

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
                services.AddSingleton<IPasswordChangeWriter>(writer);
                services.AddSingleton<IAuthorizationReadService>(new TestAccess.GrantReader(grants));
            });
        });

        string token = TestAccess.CreateToken(configured.Services.GetRequiredService<IConfiguration>(), admin.Id, securityVersion: 0);
        string targetHash = target.PasswordHash;

        using HttpClient client = configured.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{target.Id.Value}/password")
        {
            Content = JsonContent.Create(new { password = "Clave-Admin-9999" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(targetHash, target.PasswordHash);
        Assert.Equal(0, target.SecurityVersion);
        Assert.Empty(writer.Calls);
    }
}
