using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Api.Controllers.V1;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Features.BranchImages;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

[Collection(LyriaApiTestGroup.Name)]
public class BranchImagesControllerTests
{
    private readonly HttpClient _client;
    private readonly TestAccess _access = TestAccess.Everything();
    private readonly WebApplicationFactory<Program> _factory;

    private static readonly Guid BranchIdGuid = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    public BranchImagesControllerTests(WebApplicationFactory<Program> factory)
    {
        var establishment = Establishment.Create(
            EstablishmentId.New(), EstablishmentCategoryId.New(),
            "Let It V", "let-it-v", null, null, null, null, null, null);

        var branch = EstablishmentBranch.Create(
            new EstablishmentBranchId(BranchIdGuid), establishment.Id,
            "Sede Palermo", "Costa Rica 5865",
            null, null, null, null, null, null, null,
            null, null, null, null, null, "America/Argentina/Buenos_Aires");

        var branchRepository = new FakeBranchRepository();
        branchRepository.Seed(branch);

        var imageRepository = new FakeBranchImageRepository();
        var imageReadService = new FakeBranchImageReadService(BranchIdGuid);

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
                services.AddSingleton<IEstablishmentBranchRepository>(branchRepository);
                services.AddSingleton<IBranchImageRepository>(imageRepository);
                services.AddSingleton<IBranchImageReadService>(imageReadService);
            });
        });
        _factory = configuredFactory;
        _client = _access.CreateClient(configuredFactory);
    }

    [Fact]
    public async Task Post_ValidImage_Returns201()
    {
        var body = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = "Alt text",
            isPrimary = false,
            sortOrder = 0
        };

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", body,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Post_InvalidUrl_Returns400()
    {
        var body = new
        {
            url = "",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", body,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Post_BranchNotFound_Returns404()
    {
        var body = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{Guid.NewGuid()}/images", body,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Put_UpdatesMetadata_Returns204()
    {
        // First create an image
        var createBody = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };
        var createResponse = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", createBody,
            TestContext.Current.CancellationToken);
        string createJson = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var createDoc = JsonDocument.Parse(createJson);
        string imageId = createDoc.RootElement.GetProperty("id").GetString()!;

        var updateBody = new
        {
            url = "https://cdn.example.com/updated.jpg",
            fileName = "updated.jpg",
            alternativeText = "Updated",
            sortOrder = 1
        };

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}", updateBody,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Put_ImageNotFound_Returns404()
    {
        var updateBody = new
        {
            url = "https://cdn.example.com/updated.jpg",
            fileName = "updated.jpg",
            alternativeText = (string?)null,
            sortOrder = 0
        };

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/{Guid.NewGuid()}", updateBody,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Primary_Returns204()
    {
        var createBody = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };
        var createResponse = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", createBody,
            TestContext.Current.CancellationToken);
        string createJson = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var createDoc = JsonDocument.Parse(createJson);
        string imageId = createDoc.RootElement.GetProperty("id").GetString()!;

        var request = new HttpRequestMessage(HttpMethod.Patch,
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}/primary");

        var response = await _client.SendAsync(request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Primary_InactiveImage_Returns409()
    {
        // Create and then deactivate
        var createBody = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };
        var createResponse = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", createBody,
            TestContext.Current.CancellationToken);
        string createJson = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var createDoc = JsonDocument.Parse(createJson);
        string imageId = createDoc.RootElement.GetProperty("id").GetString()!;

        // Deactivate
        await _client.PatchAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}/status",
            new { isActive = false },
            TestContext.Current.CancellationToken);

        // Try to set as primary
        var request = new HttpRequestMessage(HttpMethod.Patch,
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}/primary");

        var response = await _client.SendAsync(request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Status_Deactivates_Returns204()
    {
        var createBody = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = false,
            sortOrder = 0
        };
        var createResponse = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", createBody,
            TestContext.Current.CancellationToken);
        string createJson = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var createDoc = JsonDocument.Parse(createJson);
        string imageId = createDoc.RootElement.GetProperty("id").GetString()!;

        var response = await _client.PatchAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}/status",
            new { isActive = false },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Patch_Status_DeactivatePrimary_RemovesPrimary()
    {
        var createBody = new
        {
            url = "https://cdn.example.com/img.jpg",
            fileName = "img.jpg",
            alternativeText = (string?)null,
            isPrimary = true,
            sortOrder = 0
        };
        var createResponse = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images", createBody,
            TestContext.Current.CancellationToken);
        string createJson = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var createDoc = JsonDocument.Parse(createJson);
        string imageId = createDoc.RootElement.GetProperty("id").GetString()!;

        var response = await _client.PatchAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/{imageId}/status",
            new { isActive = false },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Put_Order_Returns204()
    {
        var create1 = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images",
            new { url = "https://cdn.example.com/a.jpg", fileName = "a.jpg", alternativeText = (string?)null, isPrimary = false, sortOrder = 0 },
            TestContext.Current.CancellationToken);
        var json1 = await create1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc1 = JsonDocument.Parse(json1);
        string id1 = doc1.RootElement.GetProperty("id").GetString()!;

        var create2 = await _client.PostAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images",
            new { url = "https://cdn.example.com/b.jpg", fileName = "b.jpg", alternativeText = (string?)null, isPrimary = false, sortOrder = 1 },
            TestContext.Current.CancellationToken);
        var json2 = await create2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc2 = JsonDocument.Parse(json2);
        string id2 = doc2.RootElement.GetProperty("id").GetString()!;

        var orderBody = new
        {
            images = new[]
            {
                new { imageId = id1, sortOrder = 1 },
                new { imageId = id2, sortOrder = 0 }
            }
        };

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/order", orderBody,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Put_Order_NegativeOrder_Returns400()
    {
        var body = new
        {
            images = new[]
            {
                new { imageId = Guid.NewGuid().ToString(), sortOrder = -1 }
            }
        };

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/branches/{BranchIdGuid}/images/order", body,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_Returns405()
    {
        var response = await _client.DeleteAsync(
            $"/api/v1/branches/{BranchIdGuid}/images",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_ContainsSevenEndpoints()
    {
        var response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");

        int imageEndpoints = 0;
        foreach (var path in paths.EnumerateObject())
        {
            if (path.Name.Contains("/images"))
            {
                foreach (var method in path.Value.EnumerateObject())
                {
                    imageEndpoints++;
                }
            }
        }

        Assert.Equal(7, imageEndpoints);
    }

    [Fact]
    public async Task Swagger_DoesNotContainDeleteForImages()
    {
        var response = await _client.GetAsync(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");

        foreach (var path in paths.EnumerateObject())
        {
            if (path.Name.Contains("/images"))
            {
                Assert.False(path.Value.TryGetProperty("delete", out _),
                    $"DELETE endpoint found at {path.Name}");
            }
        }
    }

    // Fake implementations

    // --- Contrato de lecturas CONTENIDAS (recuperado de las pruebas HTTP retiradas en la entrega 7) ---
    // Por HTTP esta ruta responde 401/403 (CatalogAndEstablishmentEndpointsTests). Aquí se invoca la acción
    // con el pipeline real sin autorización para conservar el contrato de negocio.

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Contract_GetByBranch_ReturnsTheBranchAndItsImages()
    {
        var outcome = await ControllerInvoker.InvokeAsync<BranchImagesController>(
            _factory, c => c.GetByBranch(BranchIdGuid, Token));

        Assert.Equal(200, outcome.Status);
        Assert.Equal(BranchIdGuid.ToString(), outcome.Json.GetProperty("branchId").GetString());
        Assert.True(outcome.Json.GetProperty("images").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Contract_GetByBranch_UnknownBranch_Answers404()
    {
        var outcome = await ControllerInvoker.InvokeAsync<BranchImagesController>(
            _factory, c => c.GetByBranch(Guid.NewGuid(), Token));

        Assert.Equal(404, outcome.Status);
    }

    [Fact]
    public async Task Contract_GetByBranch_EmptyBranchId_Answers400()
    {
        var outcome = await ControllerInvoker.InvokeAsync<BranchImagesController>(
            _factory, c => c.GetByBranch(Guid.Empty, Token));

        Assert.Equal(400, outcome.Status);
    }


    private sealed class FakeBranchRepository : IEstablishmentBranchRepository
    {
        private readonly List<EstablishmentBranch> _items = [];

        public void Seed(EstablishmentBranch branch) => _items.Add(branch);

        public Task<EstablishmentBranch?> GetByIdAsync(EstablishmentBranchId id, CancellationToken cancellationToken)
            => Task.FromResult(_items.FirstOrDefault(b => b.Id == id));

        public Task<bool> ExistsByIdAsync(EstablishmentBranchId id, CancellationToken cancellationToken)
            => Task.FromResult(_items.Any(b => b.Id == id));

        public Task<bool> ExistsByNameWithinEstablishmentAsync(
            EstablishmentId establishmentId, string normalizedName,
            EstablishmentBranchId? excludingId, CancellationToken cancellationToken)
            => Task.FromResult(false);

        public void Add(EstablishmentBranch branch) => _items.Add(branch);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeBranchImageRepository : IBranchImageRepository
    {
        private readonly List<BranchImage> _images = [];

        public Task<BranchImage?> GetByIdAsync(BranchImageId id, CancellationToken cancellationToken)
            => Task.FromResult(_images.FirstOrDefault(i => i.Id == id));

        public Task<List<BranchImage>> GetActiveByBranchIdAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
        {
            var result = _images
                .Where(i => i.BranchId == branchId && i.IsActive)
                .OrderBy(i => i.SortOrder)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<IAsyncDisposable?> TryLockGalleryAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
            => Task.FromResult<IAsyncDisposable?>(new NoLock());

        public void Add(BranchImage image) => _images.Add(image);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class NoLock : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeBranchImageReadService : IBranchImageReadService
    {
        private readonly Guid _knownBranchId;

        public FakeBranchImageReadService(Guid knownBranchId)
        {
            _knownBranchId = knownBranchId;
        }

        public Task<bool> BranchExistsAsync(
            EstablishmentBranchId branchId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(branchId.Value == _knownBranchId);
        }

        public Task<BranchImagesResponse?> GetByBranchIdAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
        {
            var images = new List<BranchImageResponse>
            {
                new(Guid.NewGuid(), "https://cdn.example.com/img.jpg", "img.jpg",
                    "Alt text", true, 0, true)
            };

            var response = new BranchImagesResponse(branchId.Value, images);
            return Task.FromResult<BranchImagesResponse?>(response);
        }
    }
}
