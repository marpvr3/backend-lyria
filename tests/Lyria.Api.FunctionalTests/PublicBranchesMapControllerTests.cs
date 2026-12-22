using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Features.PublicCatalog;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

[Collection(LyriaApiTestGroup.Name)]
public class PublicBranchesMapControllerTests
{
    private const string MapPath = "/api/v1/public/branches/map";

    private static readonly Guid BranchId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid RestrictionA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid RestrictionB = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private readonly CapturingMapReadService _readService = new();
    private readonly HttpClient _client;

    public PublicBranchesMapControllerTests(WebApplicationFactory<Program> factory)
    {
        WebApplicationFactory<Program> configuredFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:LyriaDatabase"] =
                        "Server=(localdb)\\mssqllocaldb;Database=LyriaTest;Trusted_Connection=True",
                    ["Serilog:WriteTo:1:Args:path"] =
                        Path.Combine(Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IPublicBranchMapReadService>(_readService);
            });
        });

        _client = configuredFactory.CreateClient();
    }

    private Task<HttpResponseMessage> GetAsync(string query = "") =>
        _client.GetAsync(
            query.Length == 0 ? MapPath : $"{MapPath}?{query}",
            TestContext.Current.CancellationToken);

    // --- Ruta y acceso ---

    [Fact]
    public async Task GetMap_IsPublic_ReturnsOkWithoutCredentials()
    {
        HttpResponseMessage response = await GetAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetMap_IsNotCapturedByBranchIdRoute()
    {
        await GetAsync();

        // Si "map" se hubiera enrutado como {branchId} habría respondido 400 (Guid inválido).
        Assert.NotNull(_readService.LastFilter);
    }

    [Fact]
    public async Task GetMap_ReturnsPagedEnvelopeWithItemContract()
    {
        HttpResponseMessage response = await GetAsync("pageSize=5");

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(5, body.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, body.GetProperty("totalItems").GetInt32());
        Assert.Equal(1, body.GetProperty("totalPages").GetInt32());

        JsonElement item = body.GetProperty("items")[0];
        Assert.Equal(BranchId.ToString(), item.GetProperty("branchId").GetString());
        Assert.Equal("Sede Chapinero", item.GetProperty("name").GetString());
        Assert.Equal("let-it-v", item.GetProperty("establishment").GetProperty("slug").GetString());
        Assert.True(item.GetProperty("establishment").TryGetProperty("logoUrl", out _));
        Assert.Equal("Restaurante", item.GetProperty("establishment").GetProperty("category").GetProperty("name").GetString());
        Assert.Equal(4.65m, item.GetProperty("location").GetProperty("latitude").GetDecimal());
        Assert.Equal(-74.05m, item.GetProperty("location").GetProperty("longitude").GetDecimal());
        Assert.Equal("Calle 1", item.GetProperty("address").GetProperty("street").GetString());
        Assert.Equal("https://cdn.lyria.com/p.jpg", item.GetProperty("primaryImage").GetProperty("url").GetString());
        Assert.Equal("Vegano", item.GetProperty("restrictions")[0].GetProperty("name").GetString());
        Assert.True(item.GetProperty("restrictions")[0].GetProperty("isCertified").GetBoolean());
        Assert.False(item.GetProperty("availability").GetProperty("isOpen").GetBoolean());
        Assert.Equal(1.234, item.GetProperty("distanceKm").GetDouble());
    }

    // --- Binding de parámetros ---

    [Fact]
    public async Task GetMap_BindsAllFilters()
    {
        string query = string.Join('&',
            "search=pizza",
            $"categoryId={Guid.Parse("cccccccc-0000-0000-0000-000000000001")}",
            "city=Bogota",
            $"restrictionIds={RestrictionA}",
            $"restrictionIds={RestrictionB}",
            "restrictionMatch=any",
            "complianceLevel=2",
            "isCertified=true",
            "openNow=true",
            "lat=4.65",
            "lng=-74.05",
            "radiusKm=5.5",
            "page=2",
            "pageSize=10");

        HttpResponseMessage response = await GetAsync(query);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        PublicBranchMapFilter filter = Assert.IsType<PublicBranchMapFilter>(_readService.LastFilter);
        Assert.Equal("pizza", filter.Search);
        Assert.Equal(Guid.Parse("cccccccc-0000-0000-0000-000000000001"), filter.CategoryId);
        Assert.Equal("Bogota", filter.City);
        Assert.Equal([RestrictionA, RestrictionB], filter.RestrictionIds);
        Assert.False(filter.MatchAllRestrictions);
        Assert.Equal(2, filter.ComplianceLevel);
        Assert.True(filter.IsCertified);
        Assert.True(filter.OpenNow);
        Assert.Equal(4.65m, filter.Latitude);
        Assert.Equal(-74.05m, filter.Longitude);
        Assert.Equal(5.5, filter.RadiusKm);
        Assert.Equal(2, filter.Page);
        Assert.Equal(10, filter.PageSize);
    }

    [Fact]
    public async Task GetMap_BindsBounds()
    {
        HttpResponseMessage response = await GetAsync("minLat=4.5&minLng=-74.2&maxLat=4.8&maxLng=-73.9");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        PublicBranchMapFilter filter = Assert.IsType<PublicBranchMapFilter>(_readService.LastFilter);
        Assert.True(filter.HasBounds);
        Assert.Equal(4.5m, filter.MinLatitude);
        Assert.Equal(-74.2m, filter.MinLongitude);
        Assert.Equal(4.8m, filter.MaxLatitude);
        Assert.Equal(-73.9m, filter.MaxLongitude);
    }

    [Fact]
    public async Task GetMap_Defaults_AreMatchAllPageOneSizeTwenty()
    {
        await GetAsync();

        PublicBranchMapFilter filter = Assert.IsType<PublicBranchMapFilter>(_readService.LastFilter);
        Assert.True(filter.MatchAllRestrictions);
        Assert.Empty(filter.RestrictionIds);
        Assert.Equal(1, filter.Page);
        Assert.Equal(20, filter.PageSize);
        Assert.False(filter.HasReferencePoint);
        Assert.False(filter.HasBounds);
    }

    // --- Validación (400, sin llegar al servicio de lectura) ---

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("lat=4.6")]
    [InlineData("lng=-74")]
    [InlineData("lat=91&lng=0")]
    [InlineData("lat=0&lng=181")]
    [InlineData("radiusKm=5")]
    [InlineData("lat=1&lng=1&radiusKm=0")]
    [InlineData("lat=1&lng=1&radiusKm=100.5")]
    [InlineData("minLat=1&minLng=1&maxLat=2")]
    [InlineData("minLat=5&minLng=1&maxLat=2&maxLng=3")]
    [InlineData("minLat=1&minLng=5&maxLat=2&maxLng=3")]
    [InlineData("complianceLevel=4")]
    [InlineData("restrictionMatch=some")]
    public async Task GetMap_InvalidParameters_ReturnsBadRequest(string query)
    {
        HttpResponseMessage response = await GetAsync(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_readService.LastFilter);
    }

    [Fact]
    public async Task GetMap_DuplicateRestrictionIds_ReturnsBadRequest()
    {
        HttpResponseMessage response = await GetAsync($"restrictionIds={RestrictionA}&restrictionIds={RestrictionA}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_readService.LastFilter);
    }

    [Fact]
    public async Task GetMap_TooManyRestrictionIds_ReturnsBadRequest()
    {
        string query = string.Join('&', Enumerable.Range(0, 11).Select(_ => $"restrictionIds={Guid.NewGuid()}"));

        HttpResponseMessage response = await GetAsync(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetMap_MalformedRestrictionId_ReturnsBadRequest()
    {
        HttpResponseMessage response = await GetAsync("restrictionIds=no-es-un-guid");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetMap_MaximumRadiusAndPageSize_AreAccepted()
    {
        HttpResponseMessage response = await GetAsync("lat=1&lng=1&radiusKm=100&pageSize=100");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetMap_ReferencePointWithoutRadius_IsAccepted()
    {
        HttpResponseMessage response = await GetAsync("lat=1&lng=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(_readService.LastFilter!.RadiusKm);
    }

    // --- Contrato OpenAPI ---

    [Fact]
    public async Task SwaggerJson_DescribesMapEndpoint()
    {
        JsonElement doc = await GetSwaggerDocAsync();

        Assert.True(doc.GetProperty("paths").TryGetProperty(MapPath, out JsonElement path));
        Assert.True(path.TryGetProperty("get", out JsonElement get));
        foreach (string method in new[] { "post", "put", "patch", "delete" })
        {
            Assert.False(path.TryGetProperty(method, out _));
        }

        // Público: sin requisitos de seguridad.
        Assert.False(get.TryGetProperty("security", out JsonElement security) && security.GetArrayLength() > 0);

        string[] parameters = get.GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()!)
            .ToArray();

        string[] expected =
        [
            "search", "categoryId", "city", "restrictionIds", "restrictionMatch", "complianceLevel",
            "isCertified", "openNow", "lat", "lng", "radiusKm", "minLat", "minLng", "maxLat", "maxLng",
            "page", "pageSize"
        ];
        Assert.Equal(expected.Order(), parameters.Order());

        JsonElement restrictionIds = get.GetProperty("parameters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "restrictionIds");
        Assert.Equal("array", restrictionIds.GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal("uuid", restrictionIds.GetProperty("schema").GetProperty("items").GetProperty("format").GetString());
        Assert.Equal("query", restrictionIds.GetProperty("in").GetString());

        JsonElement responses = get.GetProperty("responses");
        Assert.True(responses.TryGetProperty("200", out _));
        Assert.True(responses.TryGetProperty("400", out _));
    }

    [Fact]
    public async Task SwaggerJson_MapResponseSchemaExposesContractFields()
    {
        JsonElement doc = await GetSwaggerDocAsync();

        JsonElement ok = doc.GetProperty("paths").GetProperty(MapPath).GetProperty("get")
            .GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");

        string schemaName = ok.GetProperty("$ref").GetString()!.Split('/')[^1];
        JsonElement schemas = doc.GetProperty("components").GetProperty("schemas");
        JsonElement pagedItems = schemas.GetProperty(schemaName).GetProperty("properties").GetProperty("items")
            .GetProperty("items");
        string itemName = pagedItems.GetProperty("$ref").GetString()!.Split('/')[^1];
        JsonElement itemProps = schemas.GetProperty(itemName).GetProperty("properties");

        foreach (string field in new[]
                 {
                     "branchId", "name", "establishment", "location", "address",
                     "primaryImage", "restrictions", "availability", "distanceKm"
                 })
        {
            Assert.True(itemProps.TryGetProperty(field, out _), $"Falta '{field}' en el esquema.");
        }
    }

    // --- Regresión de endpoints públicos existentes ---

    [Fact]
    public async Task SwaggerJson_ExistingPublicBranchRoutesRemain()
    {
        JsonElement paths = (await GetSwaggerDocAsync()).GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/public/branches/{branchId}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/public/branches/{branchId}/open-status", out _));
        Assert.True(paths.TryGetProperty("/api/v1/public/establishments", out _));
        Assert.True(paths.TryGetProperty("/api/v1/public/establishments/{slug}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/public/catalogs", out _));
    }

    [Fact]
    public async Task GetBranchById_WithInvalidGuid_StillReturnsBadRequest()
    {
        HttpResponseMessage response = await _client.GetAsync(
            "/api/v1/public/branches/not-a-guid", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<JsonElement> GetSwaggerDocAsync()
    {
        HttpResponseMessage response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
    }

    private sealed class CapturingMapReadService : IPublicBranchMapReadService
    {
        public PublicBranchMapFilter? LastFilter { get; private set; }

        public Task<PagedResponse<PublicBranchMapItemResponse>> ListAsync(
            PublicBranchMapFilter filter, CancellationToken cancellationToken)
        {
            LastFilter = filter;

            var item = new PublicBranchMapItemResponse(
                BranchId,
                "Sede Chapinero",
                new PublicBranchMapEstablishmentResponse(
                    Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    "Let It V",
                    "let-it-v",
                    null,
                    new PublicCategoryBriefResponse(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "Restaurante")),
                new PublicBranchLocationResponse(4.65m, -74.05m),
                new PublicBranchAddressResponse("Calle 1", "10", null, "Chapinero", "Bogota", "Cundinamarca", null, "Colombia"),
                new PublicBranchImageResponse(Guid.NewGuid(), "https://cdn.lyria.com/p.jpg", null, true, 0),
                [new PublicBranchRestrictionResponse(RestrictionA, "Vegano", null, 1, "Garantizado", true, null)],
                PublicBranchAvailabilityResponse.CreateNoSchedule(filter.EvaluatedAtUtc),
                1.234);

            return Task.FromResult(new PagedResponse<PublicBranchMapItemResponse>(
                [item], filter.Page, filter.PageSize, 1));
        }
    }
}
