
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Api.Controllers.V1;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Features.Restrictions;
using Lyria.Domain.Restrictions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

[Collection(LyriaApiTestGroup.Name)]
public class RestrictionsControllerTests
{
    private readonly HttpClient _client;
    private readonly TestAccess _access = TestAccess.Everything();
    private readonly WebApplicationFactory<Program> _factory;

    public RestrictionsControllerTests(WebApplicationFactory<Program> factory)
    {
        var restriction = Restriction.Create(
            new RestrictionId(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")),
            "Vegano", "Sin productos de origen animal.");

        var readService = new FakeReadService();
        readService.Seed(new RestrictionResponse(
            restriction.Id.Value, restriction.Name, restriction.Description,
            restriction.IsActive, DateTime.UtcNow, null));

        var inactive = Restriction.Create(
            new RestrictionId(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")), "Retirada", "Ya no se usa.");
        inactive.Deactivate();
        readService.Seed(new RestrictionResponse(
            inactive.Id.Value, inactive.Name, inactive.Description, inactive.IsActive, DateTime.UtcNow, null));

        var repository = new FakeRepository();
        repository.Seed(restriction);
        repository.Seed(inactive);

        WebApplicationFactory<Program> configuredFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:1:Args:path"] =
                        Path.Combine(Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
                });
            });

            builder.ConfigureServices(services =>
            {
                _access.Install(services);
                services.AddSingleton<IRestrictionRepository>(repository);
                services.AddSingleton<IRestrictionReadService>(readService);
            });
        });
        _factory = configuredFactory;
        _client = _access.CreateClient(configuredFactory);
    }

    [Fact]
    public async Task Post_ValidRestriction_Returns201()
    {
        var body = new { name = "Sin TACC", description = "Opciones sin gluten." };

        var response = await _client.PostAsJsonAsync(
            "/api/v1/restrictions", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
    }

    [Fact]
    public async Task Post_EmptyName_Returns400()
    {
        var body = new { name = "", description = (string?)null };

        var response = await _client.PostAsJsonAsync(
            "/api/v1/restrictions", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Post_DuplicateName_Returns409()
    {
        var body = new { name = "Vegano", description = (string?)null };

        var response = await _client.PostAsJsonAsync(
            "/api/v1/restrictions", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("Restriction.NameAlreadyExists", root.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Get_List_Returns200WithData()
    {
        var response = await _client.GetAsync(
            "/api/v1/restrictions", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("items").GetArrayLength() > 0);
        Assert.True(root.GetProperty("totalItems").GetInt32() > 0);
    }

    [Fact]
    public async Task Get_List_SupportsPagination()
    {
        var response = await _client.GetAsync(
            "/api/v1/restrictions?page=1&pageSize=1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("page").GetInt32() >= 1);
    }

    [Fact]
    public async Task Get_List_SupportsIsActiveFilter()
    {
        var response = await _client.GetAsync(
            "/api/v1/restrictions?isActive=true", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Get_List_SupportsSearch()
    {
        var response = await _client.GetAsync(
            "/api/v1/restrictions?search=Vegano", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- GET /restrictions: lectura pública con datos limitados por el servidor ---

    private static async Task<(int Total, string[] Names)> ReadListAsync(HttpClient client, string query)
    {
        HttpResponseMessage response = await client.GetAsync(
            "/api/v1/restrictions" + query, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        string[] names = [.. doc.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()!)];

        return (doc.RootElement.GetProperty("totalItems").GetInt32(), names);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?isActive=true")]
    [InlineData("?search=Retirada")]
    [InlineData("?isActive=false")]
    [InlineData("?isActive=false&search=Retirada&pageSize=100")]
    public async Task Get_List_Anonymous_NeverReturnsInactiveRestrictions_WhateverTheParameters(string query)
    {
        using HttpClient anonymous = _factory.CreateClient();

        (int total, string[] names) = await ReadListAsync(anonymous, query);

        Assert.DoesNotContain("Retirada", names);
        Assert.True(total <= 1);
    }

    [Fact]
    public async Task Get_List_Anonymous_KeepsTheContractTheRegistrationScreenNeeds()
    {
        using HttpClient anonymous = _factory.CreateClient();

        (int total, string[] names) = await ReadListAsync(anonymous, "?isActive=true&page=1&pageSize=100");

        Assert.Equal(1, total);
        Assert.Equal(["Vegano"], names);
    }

    [Fact]
    public async Task Get_List_AnAuthenticatedUserWithoutCatalogPermission_GetsOnlyThePublicView()
    {
        var user = Lyria.Domain.Users.UserId.New();
        _access.SetUser(user, true);
        using HttpClient client = _access.CreateClient(_factory, user);

        (int total, string[] names) = await ReadListAsync(client, "?isActive=false");

        Assert.Equal(0, total);
        Assert.Empty(names);
    }

    [Fact]
    public async Task Get_List_ACatalogAdministrator_CanStillSeeInactiveRestrictions()
    {
        (int total, string[] names) = await ReadListAsync(_client, "?isActive=false");

        Assert.Equal(1, total);
        Assert.Equal(["Retirada"], names);
    }

    [Fact]
    public async Task Get_List_WhenTheEvaluatorFails_FallsBackToThePublicView_NotTo500AndNotToTheAdminView()
    {
        _access.Reader.GrantFailure = new InvalidOperationException("Server=interno;Password=secreto");

        (int total, string[] names) = await ReadListAsync(_client, "?isActive=false");

        Assert.Equal(0, total);
        Assert.Empty(names);
    }

    // --- GET /restrictions con un token invalidado (entrega 8.2.1): solo la vista publica ---

    private HttpClient WithToken(string token)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    [Fact]
    public async Task Get_List_ATokenInvalidatedByANewerVersion_GetsOnlyThePublicView_EvenForACatalogAdministrator()
    {
        _access.SetSecurityVersion(_access.MainUser, 1);
        string stale = TestAccess.CreateToken(
            _factory.Services.GetRequiredService<IConfiguration>(), _access.MainUser, securityVersion: 0);

        using HttpClient client = WithToken(stale);
        (int total, string[] names) = await ReadListAsync(client, "?isActive=false");

        Assert.Equal(0, total);
        Assert.Empty(names);
    }

    [Fact]
    public async Task Get_List_ATokenWithTheCurrentVersion_KeepsTheAdministrativeView()
    {
        _access.SetSecurityVersion(_access.MainUser, 1);
        string current = TestAccess.CreateToken(
            _factory.Services.GetRequiredService<IConfiguration>(), _access.MainUser, securityVersion: 1);

        using HttpClient client = WithToken(current);
        (int total, string[] names) = await ReadListAsync(client, "?isActive=false");

        Assert.Equal(1, total);
        Assert.Equal(["Retirada"], names);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    public async Task Get_List_AMalformedSv_GetsOnlyThePublicView(string raw)
    {
        string token = TestAccess.CreateToken(
            _factory.Services.GetRequiredService<IConfiguration>(), _access.MainUser, rawSecurityVersion: raw);

        using HttpClient client = WithToken(token);
        (int total, _) = await ReadListAsync(client, "?isActive=false");

        Assert.Equal(0, total);
    }

    [Fact]
    public async Task Put_ValidUpdate_Returns204()
    {
        var body = new { name = "Vegano actualizado", description = "Nueva descripción." };

        var response = await _client.PutAsJsonAsync(
            "/api/v1/restrictions/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Put_DuplicateName_Returns409()
    {
        // Seed another restriction with different name first
        var createBody = new { name = "Sin lactosa", description = (string?)null };
        await _client.PostAsJsonAsync("/api/v1/restrictions", createBody, TestContext.Current.CancellationToken);

        // Try to update the original to the same name
        var body = new { name = "Sin lactosa", description = (string?)null };

        var response = await _client.PutAsJsonAsync(
            "/api/v1/restrictions/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Activate_Returns204()
    {
        var body = new { isActive = true };

        var response = await _client.PatchAsJsonAsync(
            "/api/v1/restrictions/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa/status",
            body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Deactivate_Returns204()
    {
        var body = new { isActive = false };

        var response = await _client.PatchAsJsonAsync(
            "/api/v1/restrictions/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa/status",
            body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Delete_Returns405()
    {
        var response = await _client.DeleteAsync(
            "/api/v1/restrictions/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Post_SystemFieldsInBody_AreIgnored()
    {
        var body = new
        {
            name = "Con campos extra",
            description = (string?)null,
            id = Guid.NewGuid(),
            isActive = false,
            createdAtUtc = DateTime.UtcNow,
            updatedAtUtc = DateTime.UtcNow
        };

        var response = await _client.PostAsJsonAsync(
            "/api/v1/restrictions", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_ContainsRestrictionEndpoints()
    {
        var response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/restrictions", out var restrictionsPath));
        Assert.True(restrictionsPath.TryGetProperty("get", out _));
        Assert.True(restrictionsPath.TryGetProperty("post", out _));

        // Check individual restriction path exists
        bool hasRestrictionById = false;
        foreach (var path in paths.EnumerateObject())
        {
            if (path.Name.Contains("/api/v1/restrictions/") && path.Name.Contains("restrictionId") && !path.Name.Contains("status"))
            {
                hasRestrictionById = true;
                Assert.True(path.Value.TryGetProperty("get", out _));
                Assert.True(path.Value.TryGetProperty("put", out _));
                Assert.False(path.Value.TryGetProperty("delete", out _));
            }
        }
        Assert.True(hasRestrictionById);
    }

    [Fact]
    public async Task Swagger_DoesNotContainDeleteForRestrictions()
    {
        var response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");

        foreach (var path in paths.EnumerateObject())
        {
            if (path.Name.StartsWith("/api/v1/restrictions", StringComparison.Ordinal))
            {
                Assert.False(path.Value.TryGetProperty("delete", out _),
                    $"DELETE endpoint found at {path.Name}");
            }
        }
    }

    [Fact]
    public async Task Swagger_ContainsRestriccionesTag()
    {
        var response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Restricciones", json);
    }

    // --- Contrato de lecturas CONTENIDAS (recuperado de las pruebas HTTP retiradas en la entrega 7) ---
    // Por HTTP estas rutas responden 401/403 (CatalogAndEstablishmentEndpointsTests). Aquí se invoca la acción
    // con el pipeline real sin autorización para conservar el contrato de negocio: campos y códigos de error.

    [Fact]
    public async Task Contract_GetById_ExistingId_SerializesTheFields()
    {
        var outcome = await ControllerInvoker.InvokeAsync<RestrictionsController>(
            _factory,
            c => c.GetById(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), TestContext.Current.CancellationToken));

        Assert.Equal(200, outcome.Status);
        Assert.Equal("Vegano", outcome.Json.GetProperty("name").GetString());
        Assert.Equal("Sin productos de origen animal.", outcome.Json.GetProperty("description").GetString());
        Assert.True(outcome.Json.GetProperty("isActive").GetBoolean());
        Assert.True(outcome.Json.TryGetProperty("createdAtUtc", out _));
        Assert.True(outcome.Json.TryGetProperty("updatedAtUtc", out _));
    }

    [Fact]
    public async Task Contract_GetById_NonExistent_Answers404WithTheErrorCode()
    {
        var outcome = await ControllerInvoker.InvokeAsync<RestrictionsController>(
            _factory, c => c.GetById(Guid.NewGuid(), TestContext.Current.CancellationToken));

        Assert.Equal(404, outcome.Status);
        Assert.Equal("Restriction.NotFound", outcome.Code);
    }


    private sealed class FakeRepository : IRestrictionRepository
    {
        private readonly List<Restriction> _restrictions = [];

        public void Seed(Restriction restriction) => _restrictions.Add(restriction);

        public Task<Restriction?> GetByIdAsync(RestrictionId id, CancellationToken cancellationToken)
            => Task.FromResult(_restrictions.FirstOrDefault(r => r.Id == id));

        public Task<bool> ExistsByNameAsync(string normalizedName, RestrictionId? excludingId, CancellationToken cancellationToken)
            => Task.FromResult(_restrictions.Any(r =>
                string.Equals(r.Name, normalizedName, StringComparison.OrdinalIgnoreCase) &&
                (excludingId is null || r.Id != excludingId.Value)));

        public Task AddAsync(Restriction restriction, CancellationToken cancellationToken)
        {
            _restrictions.Add(restriction);
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeReadService : IRestrictionReadService
    {
        private readonly List<RestrictionResponse> _restrictions = [];

        public void Seed(RestrictionResponse response) => _restrictions.Add(response);

        public Task<RestrictionResponse?> GetByIdAsync(RestrictionId id, CancellationToken cancellationToken)
            => Task.FromResult(_restrictions.FirstOrDefault(r => r.Id == id.Value));

        public Task<PagedResponse<RestrictionListItemResponse>> ListAsync(RestrictionListFilter filter, CancellationToken cancellationToken)
        {
            var query = _restrictions.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                string search = filter.Search.Trim();
                query = query.Where(r => r.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            if (filter.IsActive.HasValue)
            {
                query = query.Where(r => r.IsActive == filter.IsActive.Value);
            }

            var all = query.OrderBy(r => r.Name).ToList();
            int total = all.Count;

            var items = all
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .Select(r => new RestrictionListItemResponse(r.Id, r.Name, r.Description, r.IsActive))
                .ToList();

            return Task.FromResult(new PagedResponse<RestrictionListItemResponse>(items, filter.Page, filter.PageSize, total));
        }
    }
}
