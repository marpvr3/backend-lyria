using System.Text.Json;
using System.Text.RegularExpressions;
using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Valida el documento OpenAPI que consume Swagger UI: cada operación protegida debe declarar el requisito Bearer
/// (si no, «Authorize» no hace que se envíe la cabecera <c>Authorization</c>) y cada operación anónima, ninguno.
/// </summary>
/// <remarks>
/// La referencia de verdad no es el filtro de Swagger, sino los endpoints reales (ApiExplorer): el defecto que
/// motivó estas pruebas dejó TODAS las operaciones protegidas con un requisito vacío (<c>"security": [ {} ]</c>),
/// y una prueba que solo comprobaba que «security» existiera y no estuviera vacía lo dejó pasar.
/// </remarks>
[Collection(LyriaApiTestGroup.Name)]
public sealed class OpenApiSecurityTests(WebApplicationFactory<Program> factory)
{
    private static readonly string[] HttpMethods = ["get", "put", "post", "patch", "delete", "head", "options"];

    private sealed record RuntimeOperation(string Method, string Path, bool Protected, string?[] Policies);

    private async Task<JsonDocument> GetDocumentAsync()
    {
        using HttpClient client = factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/swagger/v1/swagger.json", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Operaciones del documento: método + ruta (con el formato de OpenAPI) y su elemento JSON.</summary>
    private static Dictionary<string, JsonElement> DocumentOperations(JsonDocument document)
    {
        var operations = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (JsonProperty path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (JsonProperty method in path.Value.EnumerateObject().Where(p => HttpMethods.Contains(p.Name)))
            {
                operations[$"{method.Name.ToUpperInvariant()} {path.Name}"] = method.Value;
            }
        }

        return operations;
    }

    /// <summary>Operaciones reales de la API, con su exigencia de autenticación, según los metadatos del endpoint.</summary>
    private List<RuntimeOperation> RuntimeOperations()
    {
        var provider = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>();
        var result = new List<RuntimeOperation>();

        foreach (ApiDescription description in provider.ApiDescriptionGroups.Items.SelectMany(g => g.Items))
        {
            IList<object> metadata = description.ActionDescriptor.EndpointMetadata;
            bool anonymous = metadata.OfType<IAllowAnonymous>().Any();
            IAuthorizeData[] authorize = [.. metadata.OfType<IAuthorizeData>()];

            // «{userId:guid}» y «{x?}» se documentan en OpenAPI como «{userId}» y «{x}».
            string path = "/" + Regex.Replace(description.RelativePath ?? string.Empty, @"\{([^}:?]+)[^}]*\}", "{$1}");

            result.Add(new RuntimeOperation(
                description.HttpMethod!.ToUpperInvariant(),
                path,
                !anonymous && authorize.Length > 0,
                [.. authorize.Select(a => a.Policy)]));
        }

        return result;
    }

    /// <summary>Requisito tal como lo lee Swagger UI, en forma compacta (el documento llega con sangría).</summary>
    private static string RequirementJson(JsonElement operation) =>
        operation.TryGetProperty("security", out JsonElement security) ? JsonSerializer.Serialize(security) : "(ausente)";

    // -------------------------------------------------------- esquema y global

    [Fact]
    public async Task TheBearerScheme_IsDeclaredAsAnHttpBearerJwtScheme()
    {
        using JsonDocument document = await GetDocumentAsync();

        JsonElement scheme = document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");

        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
    }

    [Fact]
    public async Task TheDocument_HasNoGlobalRequirement_SoAnonymousEndpointsStayAnonymous()
    {
        using JsonDocument document = await GetDocumentAsync();

        bool hasGlobal = document.RootElement.TryGetProperty("security", out JsonElement security)
                         && security.GetArrayLength() > 0;

        Assert.False(hasGlobal);
    }

    // ------------------------------------------------- el defecto, de forma directa

    [Fact]
    public async Task NoOperation_DeclaresAnEmptyRequirement()
    {
        using JsonDocument document = await GetDocumentAsync();

        // «security»: [ {} ] significa «sin credenciales»: Swagger UI no enviaría la cabecera Authorization.
        string[] empty = [.. DocumentOperations(document)
            .Where(o => o.Value.TryGetProperty("security", out JsonElement s)
                        && s.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.Object && !r.EnumerateObject().Any()))
            .Select(o => o.Key)
            .Order(StringComparer.Ordinal)];

        Assert.Empty(empty);
    }

    [Fact]
    public async Task EveryProtectedOperation_DeclaresExactlyOneRequirement_NamingBearer_WithNoScopes()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> documented = DocumentOperations(document);

        List<RuntimeOperation> protectedOperations = [.. RuntimeOperations().Where(o => o.Protected)];

        Assert.NotEmpty(protectedOperations);

        foreach (RuntimeOperation operation in protectedOperations)
        {
            string key = $"{operation.Method} {operation.Path}";

            Assert.True(documented.TryGetValue(key, out JsonElement element), $"{key} no está en el documento OpenAPI.");

            JsonElement[] requirements = [.. element.GetProperty("security").EnumerateArray()];
            JsonElement requirement = Assert.Single(requirements);
            JsonProperty scheme = Assert.Single(requirement.EnumerateObject());

            Assert.True(scheme.Name == "Bearer", $"{key}: el requisito debe nombrar «Bearer» y declara {RequirementJson(element)}.");
            Assert.Equal(0, scheme.Value.GetArrayLength());
        }
    }

    [Fact]
    public async Task EveryAnonymousOperation_DeclaresNoRequirement()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> documented = DocumentOperations(document);

        foreach (RuntimeOperation operation in RuntimeOperations().Where(o => !o.Protected))
        {
            string key = $"{operation.Method} {operation.Path}";

            Assert.True(documented.TryGetValue(key, out JsonElement element), $"{key} no está en el documento OpenAPI.");

            bool declares = element.TryGetProperty("security", out JsonElement security) && security.GetArrayLength() > 0;

            Assert.False(declares, $"{key} es anónima y declara {RequirementJson(element)}.");
        }
    }

    [Fact]
    public async Task TheDocument_AndTheApi_AgreeOnWhichOperationsExist_AndWhichAreProtected()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> documented = DocumentOperations(document);
        List<RuntimeOperation> runtime = RuntimeOperations();

        string[] documentedProtected = [.. documented
            .Where(o => o.Value.TryGetProperty("security", out JsonElement s) && s.GetArrayLength() > 0)
            .Select(o => o.Key).Order(StringComparer.Ordinal)];

        string[] runtimeProtected = [.. runtime
            .Where(o => o.Protected)
            .Select(o => $"{o.Method} {o.Path}").Order(StringComparer.Ordinal)];

        Assert.Equal(runtimeProtected, documentedProtected);
        Assert.Equal(runtime.Count, documented.Count);
    }

    [Fact]
    public async Task EveryRequirement_NamesAScheme_ThatIsDeclaredInTheDocument()
    {
        using JsonDocument document = await GetDocumentAsync();

        HashSet<string> declared = [.. document.RootElement.GetProperty("components").GetProperty("securitySchemes")
            .EnumerateObject().Select(p => p.Name)];

        foreach ((string key, JsonElement operation) in DocumentOperations(document))
        {
            if (!operation.TryGetProperty("security", out JsonElement security))
            {
                continue;
            }

            foreach (JsonProperty name in security.EnumerateArray().SelectMany(r => r.EnumerateObject()))
            {
                Assert.True(declared.Contains(name.Name), $"{key} referencia el esquema «{name.Name}», que no está declarado.");
            }
        }
    }

    // ------------------------------------ los endpoints del reporte, uno por uno

    [Theory]
    [InlineData("GET", "/api/v1/users/me")]
    [InlineData("PUT", "/api/v1/establishments/{id}/logo")]
    [InlineData("POST", "/api/v1/branches/{branchId}/images/upload")]
    [InlineData("GET", "/api/v1/branches/{branchId}/images")]
    [InlineData("POST", "/api/v1/branches/{branchId}/images")]
    [InlineData("PATCH", "/api/v1/branches/{branchId}/images/{imageId}/primary")]
    [InlineData("POST", "/api/v1/establishments")]
    [InlineData("PUT", "/api/v1/branches/{branchId}")]
    public async Task TheNamedProtectedOperations_RequireBearer(string method, string path)
    {
        using JsonDocument document = await GetDocumentAsync();

        JsonElement operation = DocumentOperations(document)[$"{method} {path}"];

        Assert.Equal("""[{"Bearer":[]}]""", RequirementJson(operation));
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/login")]
    [InlineData("POST", "/api/v1/auth/refresh")]
    [InlineData("GET", "/api/v1/public/establishments")]
    [InlineData("GET", "/api/v1/public/establishments/{slug}")]
    public async Task TheNamedAnonymousOperations_DeclareNoRequirement(string method, string path)
    {
        using JsonDocument document = await GetDocumentAsync();

        JsonElement operation = DocumentOperations(document)[$"{method} {path}"];

        Assert.Equal("(ausente)", RequirementJson(operation));
    }

    [Fact]
    public async Task TheUploadEndpoints_HaveExactlyTheSameRequirementAsUsersMe()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> operations = DocumentOperations(document);

        string me = RequirementJson(operations["GET /api/v1/users/me"]);

        Assert.Equal(me, RequirementJson(operations["PUT /api/v1/establishments/{id}/logo"]));
        Assert.Equal(me, RequirementJson(operations["POST /api/v1/branches/{branchId}/images/upload"]));
    }

    // ---------------------------- el permiso nuevo y el resto de políticas

    [Fact]
    public async Task TheUploadPermission_IsUsedByExactlyTheTwoUploadOperations_AndBothAreDocumentedAsProtected()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> documented = DocumentOperations(document);

        string[] usingTheBasePermission = [.. RuntimeOperations()
            .Where(o => o.Policies.Contains(PermissionCodes.MediaUploadImages))
            .Select(o => $"{o.Method} {o.Path}").Order(StringComparer.Ordinal)];

        Assert.Equal(
            ["POST /api/v1/branches/{branchId}/images/upload", "PUT /api/v1/establishments/{id}/logo"],
            usingTheBasePermission);

        Assert.All(usingTheBasePermission, key => Assert.Equal("""[{"Bearer":[]}]""", RequirementJson(documented[key])));
    }

    [Fact]
    public async Task EveryKindOfPolicy_ProducesTheSameBearerRequirement_BecauseSwaggerOnlyDependsOnAuthenticationNotOnThePermission()
    {
        using JsonDocument document = await GetDocumentAsync();
        Dictionary<string, JsonElement> documented = DocumentOperations(document);

        // Sin política (/me), permiso base (cargas), con alcance (galería), solo Global (crear establecimiento)
        // y contenida (Lyria.Contained): todas se documentan igual.
        var kinds = new Dictionary<string, Func<RuntimeOperation, bool>>
        {
            ["sin política"] = o => o.Protected && o.Policies.All(p => p is null),
            ["permiso base"] = o => o.Policies.Any(p => p is { } code && PermissionCatalog.Find(code)?.Kind == PermissionKind.Base),
            ["con alcance"] = o => o.Policies.Any(p => p is { } code && PermissionCatalog.Find(code)?.Kind == PermissionKind.Scoped),
            ["solo Global"] = o => o.Policies.Any(p => p is { } code && PermissionCatalog.Find(code)?.Kind == PermissionKind.GlobalOnly),
            ["contenida"] = o => o.Policies.Any(p => p == "Lyria.Contained")
        };

        foreach ((string kind, Func<RuntimeOperation, bool> selector) in kinds)
        {
            RuntimeOperation[] operations = [.. RuntimeOperations().Where(selector)];

            Assert.True(operations.Length > 0, $"No hay operaciones de la clase «{kind}».");

            foreach (RuntimeOperation operation in operations)
            {
                Assert.Equal(
                    """[{"Bearer":[]}]""",
                    RequirementJson(documented[$"{operation.Method} {operation.Path}"]));
            }
        }
    }
}
