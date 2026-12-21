using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Api.Controllers.V1;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Features.EstablishmentCategories;
using Lyria.Application.Features.Establishments;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Categories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

[Collection(LyriaApiTestGroup.Name)]
public class EstablishmentsControllerTests
{
    private const string BasePath = "/api/v1/establishments";

    private static readonly Guid CategoryId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid EstablishmentId1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid NonExistentId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private readonly FakeRepository _fakeRepository;
    private readonly FakeReadService _fakeReadService;
    private readonly FakeCategoryReadService _fakeCategoryReadService;
    private readonly HttpClient _client;
    private readonly TestAccess _access = TestAccess.Everything();
    private readonly WebApplicationFactory<Program> _factory;

    public EstablishmentsControllerTests(WebApplicationFactory<Program> factory)
    {
        _fakeRepository = new FakeRepository();
        _fakeReadService = new FakeReadService();
        _fakeCategoryReadService = new FakeCategoryReadService();

        _fakeCategoryReadService.Seed(new EstablishmentCategoryResponse(
            CategoryId, "Restaurante", null, null, 1, true));

        _fakeReadService.Seed(new EstablishmentResponse(
            EstablishmentId1, CategoryId, "Restaurante", "Let It V", "let-it-v",
            "Vegano", "https://letitv.com", "@letitv", null, null, null, false, null, true,
            new DateTime(2026, 7, 15, 5, 0, 0, DateTimeKind.Utc), null));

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
                _access.Install(services);
                services.AddSingleton<IEstablishmentRepository>(_fakeRepository);
                services.AddSingleton<IEstablishmentReadService>(_fakeReadService);
                services.AddSingleton<IEstablishmentCategoryReadService>(_fakeCategoryReadService);
            });
        });

        _factory = configuredFactory;
        _client = _access.CreateClient(configuredFactory);
    }

    // --- GET /api/v1/establishments ---

    // --- GET /api/v1/establishments/{id} ---

    // --- POST /api/v1/establishments ---

    [Fact]
    public async Task Create_ValidInput_ReturnsCreated()
    {
        var request = new
        {
            CategoryId,
            Name = "Café Zen",
            Slug = "cafe-zen",
            Description = (string?)null,
            Website = (string?)null,
            Instagram = (string?)null
        };

        HttpResponseMessage response = await _client.PostAsJsonAsync(
            BasePath, request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
    }

    [Fact]
    public async Task Create_InvalidCategory_ReturnsBadRequest()
    {
        var request = new
        {
            CategoryId = Guid.NewGuid(),
            Name = "Test",
            Slug = "test-slug",
            Description = (string?)null,
            Website = (string?)null,
            Instagram = (string?)null
        };

        HttpResponseMessage response = await _client.PostAsJsonAsync(
            BasePath, request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- Audit fields in responses ---

    [Fact]
    public async Task Create_RequestDoesNotAcceptAuditFields()
    {
        var request = new
        {
            CategoryId,
            Name = "Audit Test",
            Slug = "audit-test",
            Description = (string?)null,
            Website = (string?)null,
            Instagram = (string?)null,
            CreatedAtUtc = "2020-01-01T00:00:00Z",
            UpdatedAtUtc = "2020-01-01T00:00:00Z"
        };

        HttpResponseMessage response = await _client.PostAsJsonAsync(
            BasePath, request, TestContext.Current.CancellationToken);

        // The extra fields should be ignored — creation should still succeed
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // --- New fields in responses ---

    [Fact]
    public async Task Create_RequestDoesNotAcceptVerifiedAtUtc()
    {
        var request = new
        {
            CategoryId,
            Name = "Verificación Test",
            Slug = "verificacion-test",
            Description = (string?)null,
            Website = (string?)null,
            Instagram = (string?)null,
            LogoUrl = (string?)null,
            ContactEmail = (string?)null,
            ContactPhone = (string?)null,
            VerifiedAtUtc = "2026-01-01T00:00:00Z"
        };

        HttpResponseMessage response = await _client.PostAsJsonAsync(
            BasePath, request, TestContext.Current.CancellationToken);

        // The VerifiedAtUtc field should be ignored — creation should still succeed
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // --- DELETE (not allowed) ---

    [Fact]
    public async Task Delete_ReturnsMethodNotAllowed()
    {
        HttpResponseMessage response = await _client.DeleteAsync(
            $"{BasePath}/{EstablishmentId1}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    // --- Inline fakes ---

    // --- Contrato de lecturas CONTENIDAS (recuperado de las pruebas HTTP retiradas en la entrega 7) ---
    // Por HTTP estas rutas responden 401/403 (CatalogAndEstablishmentEndpointsTests). Aquí se invoca la acción
    // con el pipeline real sin autorización para conservar el contrato de negocio.

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Contract_List_ReturnsAPagedResponse()
    {
        var outcome = await ControllerInvoker.InvokeAsync<EstablishmentsController>(
            _factory, c => c.List(null, null, null, null, 1, 20, Token));

        Assert.Equal(200, outcome.Status);
        Assert.True(outcome.Json.TryGetProperty("items", out _));
        Assert.True(outcome.Json.TryGetProperty("page", out _));
        Assert.True(outcome.Json.TryGetProperty("pageSize", out _));
        Assert.True(outcome.Json.TryGetProperty("totalItems", out _));
    }

    [Fact]
    public async Task Contract_GetById_ExistingId_SerializesAllFields()
    {
        var outcome = await ControllerInvoker.InvokeAsync<EstablishmentsController>(
            _factory, c => c.GetById(EstablishmentId1, Token));

        Assert.Equal(200, outcome.Status);
        Assert.Equal(EstablishmentId1.ToString(), outcome.Json.GetProperty("id").GetString());
        Assert.Equal("Let It V", outcome.Json.GetProperty("name").GetString());
        Assert.Equal("let-it-v", outcome.Json.GetProperty("slug").GetString());
        Assert.Equal("Vegano", outcome.Json.GetProperty("description").GetString());
        Assert.Equal("https://letitv.com", outcome.Json.GetProperty("website").GetString());
        Assert.Equal("@letitv", outcome.Json.GetProperty("instagram").GetString());
        Assert.False(outcome.Json.GetProperty("isVerified").GetBoolean());
        Assert.True(outcome.Json.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Contract_GetById_ContainsTheAuditAndTheNewFields()
    {
        var outcome = await ControllerInvoker.InvokeAsync<EstablishmentsController>(
            _factory, c => c.GetById(EstablishmentId1, Token));

        foreach (string field in new[]
                 {
                     "createdAtUtc", "updatedAtUtc", "logoUrl", "contactEmail", "contactPhone", "verifiedAtUtc"
                 })
        {
            Assert.True(outcome.Json.TryGetProperty(field, out _), field);
        }
    }

    [Fact]
    public async Task Contract_GetById_NonExistent_Answers404WithTheErrorCode()
    {
        var outcome = await ControllerInvoker.InvokeAsync<EstablishmentsController>(
            _factory, c => c.GetById(NonExistentId, Token));

        Assert.Equal(404, outcome.Status);
        Assert.Equal(404, outcome.Json.GetProperty("status").GetInt32());
        Assert.Equal("Establishments.NotFound", outcome.Code);
    }

    [Fact]
    public async Task Contract_GetById_AnEmptyId_IsRejectedByTheValidation_With400()
    {
        var outcome = await ControllerInvoker.InvokeAsync<EstablishmentsController>(
            _factory, c => c.GetById(Guid.Empty, Token));

        Assert.Equal(400, outcome.Status);
        Assert.Equal(400, outcome.Json.GetProperty("status").GetInt32());
    }


    private sealed class FakeRepository : IEstablishmentRepository
    {
        private readonly List<Establishment> _establishments = [];

        public Task<Establishment?> GetByIdAsync(
            EstablishmentId id, CancellationToken cancellationToken)
            => Task.FromResult(_establishments.FirstOrDefault(e => e.Id == id));

        public Task<bool> ExistsBySlugAsync(
            string normalizedSlug, EstablishmentId? excludingId, CancellationToken cancellationToken)
            => Task.FromResult(_establishments.Any(e =>
                e.Slug == normalizedSlug &&
                (excludingId is null || e.Id != excludingId.Value)));

        public Task AddAsync(
            Establishment establishment, CancellationToken cancellationToken)
        {
            _establishments.Add(establishment);
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class FakeReadService : IEstablishmentReadService
    {
        private readonly List<EstablishmentResponse> _responses = [];

        public void Seed(EstablishmentResponse response) => _responses.Add(response);

        public Task<EstablishmentResponse?> GetByIdAsync(
            EstablishmentId id, CancellationToken cancellationToken)
            => Task.FromResult(_responses.FirstOrDefault(r => r.Id == id.Value));

        public Task<PagedResponse<EstablishmentListItemResponse>> ListAsync(
            EstablishmentListFilter filter, CancellationToken cancellationToken)
        {
            IEnumerable<EstablishmentResponse> query = _responses;

            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                string search = filter.Search.Trim();
                query = query.Where(r =>
                    r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    r.Slug.Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            if (filter.CategoryId.HasValue)
            {
                query = query.Where(r => r.CategoryId == filter.CategoryId.Value);
            }

            if (filter.IsActive.HasValue)
            {
                query = query.Where(r => r.IsActive == filter.IsActive.Value);
            }

            if (filter.IsVerified.HasValue)
            {
                query = query.Where(r => r.IsVerified == filter.IsVerified.Value);
            }

            var all = query.OrderBy(r => r.Name).ToList();
            int totalItems = all.Count;
            var items = all
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .Select(r => new EstablishmentListItemResponse(
                    r.Id, r.CategoryId, r.CategoryName, r.Name, r.Slug, r.IsVerified, r.IsActive))
                .ToList();

            return Task.FromResult(new PagedResponse<EstablishmentListItemResponse>(
                items, filter.Page, filter.PageSize, totalItems));
        }
    }

    private sealed class FakeCategoryReadService : IEstablishmentCategoryReadService
    {
        private readonly List<EstablishmentCategoryResponse> _data = [];

        public void Seed(EstablishmentCategoryResponse response) => _data.Add(response);

        public Task<EstablishmentCategoryResponse?> GetActiveByIdAsync(
            EstablishmentCategoryId id, CancellationToken cancellationToken)
            => Task.FromResult(_data.FirstOrDefault(r => r.Id == id.Value && r.IsActive));

        public Task<IReadOnlyList<EstablishmentCategoryResponse>> ListActiveAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<EstablishmentCategoryResponse>>(
                _data.Where(r => r.IsActive).OrderBy(r => r.SortOrder).ThenBy(r => r.Name).ToList());
    }
}
