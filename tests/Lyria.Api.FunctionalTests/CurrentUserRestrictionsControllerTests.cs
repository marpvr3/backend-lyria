using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Features.UserRestrictions;
using Lyria.Domain.Restrictions;
using Lyria.Domain.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Pruebas de <c>GET /api/v1/users/me/restrictions</c>. La autenticación es real (JWT
/// firmado con la clave de pruebas); solo el servicio de lectura se sustituye por un doble.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class CurrentUserRestrictionsControllerTests
{
    private const string Path = "/api/v1/users/me/restrictions";

    private readonly WebApplicationFactory<Program> _factory;

    public CurrentUserRestrictionsControllerTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    private Harness CreateHarness()
    {
        var harness = new Harness();

        WebApplicationFactory<Program> configured = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:1:Args:path"] =
                        System.IO.Path.Combine(
                            System.IO.Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IUserRestrictionReadService>(harness.ReadService);
                harness.Access.Install(services);
            });
        });

        harness.Client = configured.CreateClient();
        harness.Services = configured.Services;

        return harness;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);

    // --- Respuesta ---

    [Fact]
    public async Task GetCurrentRestrictions_WithValidToken_ReturnsTheOwnRestrictions()
    {
        Harness harness = CreateHarness();
        Guid restrictionId = Guid.NewGuid();
        UserId userId = harness.AddActiveUser("Andres Perez", (restrictionId, "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        JsonElement body = await ReadJsonAsync(response);

        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        JsonElement item = Assert.Single(body.EnumerateArray());
        Assert.Equal("Andres Perez", item.GetProperty("name").GetString());
        Assert.Equal("Sin TACC", item.GetProperty("restrictionName").GetString());
        Assert.Equal(restrictionId, item.GetProperty("restrictionId").GetGuid());
    }

    [Fact]
    public async Task GetCurrentRestrictions_ResponseContract_ExposesOnlyTheThreeFields()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));
        JsonElement item = Assert.Single((await ReadJsonAsync(response)).EnumerateArray());

        Assert.Equal(
            ["name", "restrictionId", "restrictionName"],
            item.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GetCurrentRestrictions_ForAUserWithoutRestrictions_ReturnsAnEmptyArray()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez");

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetCurrentRestrictions_ForAnUnknownUser_WithAValidToken_ReturnsUnauthorized()
    {
        // Cambio aprobado en ADR-024 (entrega 8.1): antes 200 con lista vacia, indistinguible de un usuario sin restricciones.
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync(
            harness.CreateToken(UserId.New()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_EachUserReceivesOnlyTheirOwn()
    {
        Harness harness = CreateHarness();
        UserId ana = harness.AddActiveUser("Ana Mora", (Guid.NewGuid(), "Sin TACC"));
        UserId luis = harness.AddActiveUser("Luis Rey", (Guid.NewGuid(), "Vegano"));

        JsonElement anaBody = await ReadJsonAsync(await harness.GetAsync(harness.CreateToken(ana)));
        JsonElement luisBody = await ReadJsonAsync(await harness.GetAsync(harness.CreateToken(luis)));

        JsonElement anaItem = Assert.Single(anaBody.EnumerateArray());
        JsonElement luisItem = Assert.Single(luisBody.EnumerateArray());

        Assert.Equal("Ana Mora", anaItem.GetProperty("name").GetString());
        Assert.Equal("Sin TACC", anaItem.GetProperty("restrictionName").GetString());
        Assert.Equal("Luis Rey", luisItem.GetProperty("name").GetString());
        Assert.Equal("Vegano", luisItem.GetProperty("restrictionName").GetString());
    }

    /// <summary>
    /// Un identificador enviado por el cliente, en la query string o en una cabecera, no
    /// cambia el resultado: la identidad sale exclusivamente del token.
    /// </summary>
    [Fact]
    public async Task GetCurrentRestrictions_IgnoresIdentifiersSuppliedByTheClient()
    {
        Harness harness = CreateHarness();
        UserId ana = harness.AddActiveUser("Ana Mora", (Guid.NewGuid(), "Sin TACC"));
        UserId luis = harness.AddActiveUser("Luis Rey", (Guid.NewGuid(), "Vegano"));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{Path}?userId={luis.Value}&UsuarioId={luis.Value}");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", harness.CreateToken(ana));
        request.Headers.Add("X-User-Id", luis.Value.ToString());

        HttpResponseMessage response = await harness.Client.SendAsync(
            request, TestContext.Current.CancellationToken);

        JsonElement item = Assert.Single((await ReadJsonAsync(response)).EnumerateArray());
        Assert.Equal("Ana Mora", item.GetProperty("name").GetString());
        Assert.Equal(ana, Assert.Single(harness.ReadService.Calls));
    }

    [Fact]
    public async Task GetCurrentRestrictions_ResponseNeverExposesSensitiveOrOutOfScopeData()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));
        string body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);

        foreach (string forbidden in new[]
        {
            "passwordHash", "hashContrasena", "email", "phone", "importance", "refreshToken",
            "userId", userId.Value.ToString()
        })
        {
            Assert.DoesNotContain(forbidden, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    // --- Autenticación ---

    [Fact]
    public async Task GetCurrentRestrictions_WithoutToken_ReturnsUnauthorized()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.Client.GetAsync(
            Path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_WithMalformedToken_ReturnsUnauthorized()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync("no-es-un-jwt");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_WithExpiredToken_ReturnsUnauthorized()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(
            harness.CreateToken(userId, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_WithInvalidSignature_ReturnsUnauthorized()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(
            harness.CreateToken(userId, signingKey: Convert.ToBase64String(new byte[64])));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    /// <summary>
    /// El token es criptográficamente válido pero no acredita una identidad utilizable: la
    /// autenticación pasa y es el caso de uso quien lo rechaza.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("no-es-un-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetCurrentRestrictions_WithoutAUsableSubject_ReturnsUnauthorized(
        string? subject)
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync(
            harness.CreateToken(userId: null, subject: subject, includeSubject: subject is not null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    // --- Versión de seguridad (entrega 8.2.1) ---

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    public async Task GetCurrentRestrictions_WithAnOlderOrNewerVersion_ReturnsUnauthorized_AndNeverReads(int claimed, int current)
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        harness.Access.SetSecurityVersion(userId, current);
        string token = TestAccess.CreateToken(
            harness.Services.GetRequiredService<IConfiguration>(), userId, securityVersion: claimed);

        HttpResponseMessage response = await harness.GetAsync(token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_WithTheMatchingVersion_Works()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        harness.Access.SetSecurityVersion(userId, 4);
        string token = TestAccess.CreateToken(
            harness.Services.GetRequiredService<IConfiguration>(), userId, securityVersion: 4);

        Assert.Equal(HttpStatusCode.OK, (await harness.GetAsync(token)).StatusCode);
    }

    // --- Cuenta no activa con token vigente (ADR-024, entrega 8.1) ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetCurrentRestrictions_ForANonActiveAccount_WithAValidToken_ReturnsUnauthorized_AndNeverReads(
        bool hasRestrictions)
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser(
            "Andres Perez",
            hasRestrictions ? [(Guid.NewGuid(), "Sin TACC")] : []);
        harness.Access.SetUser(userId, isActive: false);

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(harness.ReadService.Calls);
        Assert.DoesNotContain("Sin TACC", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Andres", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetCurrentRestrictions_WhenTheEvaluationFails_Answers500WithoutSecrets_AndNeverReads()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        harness.Access.Reader.GrantFailure = new InvalidOperationException("Server=db.interno;Password=Cl4v3-S1nt3t1c4!");

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.Empty(harness.ReadService.Calls);
    }

    [Fact]
    public async Task GetCurrentRestrictions_AnActiveUserWithoutAdministrativePermissions_IsAllowed()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));

        HttpResponseMessage response = await harness.GetAsync(harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(userId, Assert.Single(harness.ReadService.Calls));
    }

    // --- Swagger ---

    [Fact]
    public async Task Swagger_DocumentsTheEndpoint_AsAuthenticatedWithoutParameters()
    {
        Harness harness = CreateHarness();

        JsonElement document = await harness.Client.GetFromJsonAsync<JsonElement>(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        JsonElement operation = document
            .GetProperty("paths").GetProperty(Path).GetProperty("get");

        Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(operation.GetProperty("responses").TryGetProperty("401", out _));
        Assert.True(operation.TryGetProperty("security", out _));
        Assert.False(operation.TryGetProperty("parameters", out JsonElement parameters) &&
                     parameters.GetArrayLength() > 0);
    }

    // --- Harness ---

    private sealed class Harness
    {
        public FakeReadService ReadService { get; } = new();

        public TestAccess Access { get; } = new(UserId.New(), administrator: false);

        public HttpClient Client { get; set; } = null!;

        public IServiceProvider Services { get; set; } = null!;

        public UserId AddActiveUser(
            string fullName,
            params (Guid RestrictionId, string Name)[] restrictions)
        {
            var userId = UserId.New();
            ReadService.Seed(userId, fullName, restrictions);
            Access.SetUser(userId, isActive: true);

            return userId;
        }

        public async Task<HttpResponseMessage> GetAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            return await Client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Fabrica un access token con parámetros arbitrarios para probar cada
        /// validación del middleware por separado.
        /// </summary>
        public string CreateToken(
            UserId? userId,
            string? subject = null,
            string? signingKey = null,
            DateTime? expiresAtUtc = null,
            bool includeSubject = true)
        {
            IConfiguration configuration = Services.GetRequiredService<IConfiguration>();

            var claims = new Dictionary<string, object>(StringComparer.Ordinal);

            if (includeSubject)
            {
                claims[JwtRegisteredClaimNames.Sub] = subject
                    ?? userId?.Value.ToString()
                    ?? Guid.NewGuid().ToString();
            }

            claims[JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString();
            claims["sv"] = 0;

            DateTime now = DateTime.UtcNow;

            var descriptor = new SecurityTokenDescriptor
            {
                Issuer = configuration["Jwt:Issuer"],
                Audience = configuration["Jwt:Audience"],
                IssuedAt = now.AddMinutes(-2),
                NotBefore = now.AddMinutes(-2),
                Expires = expiresAtUtc ?? now.AddMinutes(15),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                        signingKey ?? configuration["Jwt:SigningKey"]!)),
                    SecurityAlgorithms.HmacSha256),
                Claims = claims
            };

            return new JsonWebTokenHandler().CreateToken(descriptor);
        }
    }

    private sealed class FakeReadService : IUserRestrictionReadService
    {
        private readonly Dictionary<UserId, (string FullName, List<(Guid Id, string Name)> Items)> _users = [];

        public List<UserId> Calls { get; } = [];

        public void Seed(UserId userId, string fullName, (Guid RestrictionId, string Name)[] items) =>
            _users[userId] = (fullName, items.Select(i => (i.RestrictionId, i.Name)).ToList());

        public Task<IReadOnlyList<CurrentUserRestrictionResponse>> ListByActiveUserAsync(
            UserId userId, CancellationToken cancellationToken)
        {
            Calls.Add(userId);

            IReadOnlyList<CurrentUserRestrictionResponse> found =
                _users.TryGetValue(userId, out var user)
                    ? user.Items
                        .Select(i => new CurrentUserRestrictionResponse(user.FullName, i.Name, i.Id))
                        .ToList()
                    : [];

            return Task.FromResult(found);
        }

        public Task<IReadOnlyList<UserRestrictionResponse>> GetByUserIdAsync(
            UserId userId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<UserRestrictionResponse>>([]);

        public Task<UserRestrictionResponse?> GetByIdsAsync(
            UserId userId, RestrictionId restrictionId, CancellationToken cancellationToken)
            => Task.FromResult<UserRestrictionResponse?>(null);
    }
}
