using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.Common.Results;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Mediator;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Matriz de autorización de los 47 endpoints de catálogos, establecimientos, sedes y contenido de
/// sedes (entrega 7) sobre el pipeline HTTP real: JWT firmado, políticas, Gate, Behavior y evaluador
/// reales. Solo se sustituyen la lectura de concesiones y, como último paso del pipeline, el
/// manejador (un cortocircuito que cuenta ejecuciones): aquí se prueba QUIÉN llega al manejador.
/// La validación de entrada se retira del pipeline de estas pruebas porque no es lo que se verifica.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class CatalogAndEstablishmentEndpointsTests(WebApplicationFactory<Program> factory)
{
    internal enum Rule
    {
        /// <summary>Permiso solo Global: el Gate es completo.</summary>
        GlobalOnly,

        /// <summary>Permiso con alcance sobre el establecimiento de la ruta ({e}).</summary>
        OnEstablishment,

        /// <summary>Permiso con alcance sobre la sede de la ruta ({b}).</summary>
        OnBranch,

        /// <summary>Lectura sin política aprobada: contenida.</summary>
        ContainedRead,

        /// <summary>Lectura expresamente pública.</summary>
        Public
    }

    internal sealed record Endpoint(string Name, string Method, string Template, object? Body, string? Code, Rule Rule);

    private static readonly Guid ChildId = Guid.NewGuid();

    private static readonly object Named = new { Name = "Nombre", Description = "Descripción" };
    private static readonly object Status = new { IsActive = true };
    private static readonly object Establishment = new
    {
        CategoryId = Guid.NewGuid(),
        Name = "Local",
        Slug = "local",
        IsVerified = false
    };

    private static readonly object Branch = new { Name = "Sede", Street = "Calle 1" };

    private static readonly object Dietary = new { RestrictionId = ChildId, ComplianceLevel = 1, IsCertified = false };

    private static Endpoint W(string name, string method, string path, object? body, string code, Rule rule) =>
        new(name, method, path, body, code, rule);

    internal static readonly Endpoint[] Endpoints =
    [
        // Catálogos: admin:manage-catalogs (solo Global)
        W("POST restrictions", "POST", "/api/v1/restrictions", Named, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PUT restrictions/{x}", "PUT", $"/api/v1/restrictions/{ChildId}", Named, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PATCH restrictions/{x}/status", "PATCH", $"/api/v1/restrictions/{ChildId}/status", Status, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("POST services", "POST", "/api/v1/services", Named, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PUT services/{x}", "PUT", $"/api/v1/services/{ChildId}", Named, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PATCH services/{x}/status", "PATCH", $"/api/v1/services/{ChildId}/status", Status, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("POST establishment-categories", "POST", "/api/v1/establishment-categories", new { Name = "Cat", SortOrder = 1 }, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PUT establishment-categories/{x}", "PUT", $"/api/v1/establishment-categories/{ChildId}", new { Name = "Cat", SortOrder = 1 }, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),
        W("PATCH establishment-categories/{x}/status", "PATCH", $"/api/v1/establishment-categories/{ChildId}/status", Status, PermissionCodes.AdminManageCatalogs, Rule.GlobalOnly),

        // Establecimientos
        W("POST establishments", "POST", "/api/v1/establishments", Establishment, PermissionCodes.EstablishmentsCreate, Rule.GlobalOnly),
        W("PUT establishments/{e}", "PUT", "/api/v1/establishments/{e}", Establishment, PermissionCodes.EstablishmentsUpdate, Rule.OnEstablishment),
        W("PATCH establishments/{e}/status", "PATCH", "/api/v1/establishments/{e}/status", Status, PermissionCodes.EstablishmentsChangeStatus, Rule.GlobalOnly),

        // Sedes
        W("POST establishments/{e}/branches", "POST", "/api/v1/establishments/{e}/branches", Branch, PermissionCodes.BranchesCreate, Rule.OnEstablishment),
        W("PUT branches/{b}", "PUT", "/api/v1/branches/{b}", Branch, PermissionCodes.BranchesUpdate, Rule.OnBranch),
        W("PATCH branches/{b}/status", "PATCH", "/api/v1/branches/{b}/status", Status, PermissionCodes.BranchesChangeStatus, Rule.GlobalOnly),
        W("PATCH branches/{b}/time-zone", "PATCH", "/api/v1/branches/{b}/time-zone", new { TimeZoneId = "America/Bogota" }, PermissionCodes.BranchesUpdate, Rule.OnBranch),

        // Contenido de sedes
        W("GET branches/{b}/images", "GET", "/api/v1/branches/{b}/images", null, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("POST branches/{b}/images", "POST", "/api/v1/branches/{b}/images", new { Url = "https://x.example/a.jpg", FileName = "a.jpg", IsPrimary = false, SortOrder = 0 }, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("PUT branches/{b}/images/{x}", "PUT", $"/api/v1/branches/{{b}}/images/{ChildId}", new { Url = "https://x.example/a.jpg", FileName = "a.jpg", SortOrder = 0 }, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("PATCH branches/{b}/images/{x}/primary", "PATCH", $"/api/v1/branches/{{b}}/images/{ChildId}/primary", null, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("PATCH branches/{b}/images/{x}/status", "PATCH", $"/api/v1/branches/{{b}}/images/{ChildId}/status", Status, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("PUT branches/{b}/images/order", "PUT", "/api/v1/branches/{b}/images/order", new { Images = new[] { new { ImageId = ChildId, SortOrder = 0 } } }, PermissionCodes.BranchesManageImages, Rule.OnBranch),
        W("POST branches/{b}/restrictions", "POST", "/api/v1/branches/{b}/restrictions", Dietary, PermissionCodes.BranchesManageDietary, Rule.OnBranch),
        W("PUT branches/{b}/restrictions/{x}", "PUT", $"/api/v1/branches/{{b}}/restrictions/{ChildId}", new { ComplianceLevel = 1, IsCertified = false }, PermissionCodes.BranchesManageDietary, Rule.OnBranch),
        W("PATCH branches/{b}/restrictions/{x}/status", "PATCH", $"/api/v1/branches/{{b}}/restrictions/{ChildId}/status", Status, PermissionCodes.BranchesManageDietary, Rule.OnBranch),
        W("PUT branches/{b}/schedules", "PUT", "/api/v1/branches/{b}/schedules", new { Schedules = new[] { new { DayOfWeek = 1, IsClosed = true } } }, PermissionCodes.BranchesManageHours, Rule.OnBranch),
        W("PUT branches/{b}/special-schedules/{date}", "PUT", "/api/v1/branches/{b}/special-schedules/2026-12-24", new { IsClosed = true, TimeSlots = Array.Empty<object>() }, PermissionCodes.BranchesManageHours, Rule.OnBranch),
        W("POST branches/{b}/services", "POST", "/api/v1/branches/{b}/services", new { ServiceId = ChildId, IsAvailable = true }, PermissionCodes.BranchesManageServices, Rule.OnBranch),
        W("PUT branches/{b}/services/{x}", "PUT", $"/api/v1/branches/{{b}}/services/{ChildId}", new { IsAvailable = true }, PermissionCodes.BranchesManageServices, Rule.OnBranch),
        W("PATCH branches/{b}/services/{x}/status", "PATCH", $"/api/v1/branches/{{b}}/services/{ChildId}/status", Status, PermissionCodes.BranchesManageServices, Rule.OnBranch),

        // Lecturas contenidas (sin política aprobada)
        new("GET restrictions/{x}", "GET", $"/api/v1/restrictions/{ChildId}", null, null, Rule.ContainedRead),
        new("GET services", "GET", "/api/v1/services", null, null, Rule.ContainedRead),
        new("GET services/{x}", "GET", $"/api/v1/services/{ChildId}", null, null, Rule.ContainedRead),
        new("GET establishments", "GET", "/api/v1/establishments", null, null, Rule.ContainedRead),
        new("GET establishments/{e}", "GET", "/api/v1/establishments/{e}", null, null, Rule.ContainedRead),
        new("GET establishments/{e}/branches", "GET", "/api/v1/establishments/{e}/branches", null, null, Rule.ContainedRead),
        new("GET branches/{b}", "GET", "/api/v1/branches/{b}", null, null, Rule.ContainedRead),
        new("GET branches/{b}/restrictions", "GET", "/api/v1/branches/{b}/restrictions", null, null, Rule.ContainedRead),
        new("GET branches/{b}/restrictions/{x}", "GET", $"/api/v1/branches/{{b}}/restrictions/{ChildId}", null, null, Rule.ContainedRead),
        new("GET branches/{b}/schedules", "GET", "/api/v1/branches/{b}/schedules", null, null, Rule.ContainedRead),
        new("GET branches/{b}/schedules/today", "GET", "/api/v1/branches/{b}/schedules/today", null, null, Rule.ContainedRead),
        new("GET branches/{b}/services", "GET", "/api/v1/branches/{b}/services", null, null, Rule.ContainedRead),
        new("GET branches/{b}/services/{x}", "GET", $"/api/v1/branches/{{b}}/services/{ChildId}", null, null, Rule.ContainedRead),
        new("GET branches/{b}/special-schedules", "GET", "/api/v1/branches/{b}/special-schedules?from=2026-12-01&to=2026-12-31", null, null, Rule.ContainedRead),

        // Lecturas públicas
        new("GET restrictions", "GET", "/api/v1/restrictions", null, null, Rule.Public),
        new("GET establishment-categories", "GET", "/api/v1/establishment-categories", null, null, Rule.Public),
        new("GET establishment-categories/{x}", "GET", $"/api/v1/establishment-categories/{ChildId}", null, null, Rule.Public)
    ];

    public static TheoryData<string> Names() => [.. Endpoints.Select(e => e.Name)];

    public static TheoryData<string> ProtectedNames() =>
        [.. Endpoints.Where(e => e.Code is not null).Select(e => e.Name)];

    public static TheoryData<string> ContainedNames() =>
        [.. Endpoints.Where(e => e.Rule == Rule.ContainedRead).Select(e => e.Name)];

    public static TheoryData<string> PublicNames() =>
        [.. Endpoints.Where(e => e.Rule == Rule.Public).Select(e => e.Name)];

    public static TheoryData<string> GlobalOnlyNames() =>
        [.. Endpoints.Where(e => e.Rule == Rule.GlobalOnly).Select(e => e.Name)];

    public static TheoryData<string> ScopedNames() =>
        [.. Endpoints.Where(e => e.Rule is Rule.OnEstablishment or Rule.OnBranch).Select(e => e.Name)];

    private static Endpoint Find(string name) => Endpoints.Single(e => e.Name == name);

    // --- Infraestructura ---

    private sealed class Probe
    {
        private int _executions;

        public int Executions => Volatile.Read(ref _executions);

        public void Record() => Interlocked.Increment(ref _executions);
    }

    private sealed class ShortCircuitBehavior<TMessage, TResponse>(Probe probe) : IPipelineBehavior<TMessage, TResponse>
        where TMessage : IMessage
    {
        public ValueTask<TResponse> Handle(
            TMessage message,
            MessageHandlerDelegate<TMessage, TResponse> next,
            CancellationToken cancellationToken)
        {
            probe.Record();

            if (typeof(TResponse) == typeof(Result))
            {
                return new ValueTask<TResponse>((TResponse)(object)Result.Success());
            }

            if (typeof(TResponse).IsGenericType && typeof(TResponse).GetGenericTypeDefinition() == typeof(Result<>))
            {
                object success = typeof(Result)
                    .GetMethods()
                    .Single(m => m.Name == nameof(Result.Success) && m.IsGenericMethodDefinition)
                    .MakeGenericMethod(typeof(TResponse).GetGenericArguments()[0])
                    .Invoke(null, [null])!;

                return new ValueTask<TResponse>((TResponse)success);
            }

            return new ValueTask<TResponse>(default(TResponse)!);
        }
    }

    private sealed class Harness
    {
        public required TestAccess Access { get; init; }

        public required Probe Probe { get; init; }

        public required WebApplicationFactory<Program> Factory { get; init; }

        public EstablishmentId E1 { get; } = EstablishmentId.New();

        public EstablishmentId E2 { get; } = EstablishmentId.New();

        public EstablishmentBranchId B1 { get; } = EstablishmentBranchId.New();

        public EstablishmentBranchId B2 { get; } = EstablishmentBranchId.New();

        public EstablishmentBranchId B3 { get; } = EstablishmentBranchId.New();

        public IConfiguration Configuration => Factory.Services.GetRequiredService<IConfiguration>();

        public async Task<HttpResponseMessage> SendAsync(
            Endpoint endpoint,
            string? token,
            EstablishmentId? establishment = null,
            EstablishmentBranchId? branch = null)
        {
            string path = endpoint.Template
                .Replace("{e}", (establishment ?? E1).Value.ToString(), StringComparison.Ordinal)
                .Replace("{b}", (branch ?? B1).Value.ToString(), StringComparison.Ordinal);

            using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), path);

            if (endpoint.Body is not null)
            {
                request.Content = JsonContent.Create(endpoint.Body);
            }

            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using HttpClient client = Factory.CreateClient();

            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public string Token(UserId user) => TestAccess.CreateToken(Configuration, user);

        public UserId User(bool isActive = true, params PermissionGrant[] grants)
        {
            UserId user = UserId.New();
            Access.SetUser(user, isActive, grants);

            return user;
        }
    }

    private Harness CreateHarness()
    {
        var access = new TestAccess(UserId.New(), administrator: false);
        var probe = new Probe();

        WebApplicationFactory<Program> configured = factory.WithWebHostBuilder(builder =>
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
                access.Install(services);
                services.AddSingleton(probe);

                // La validación de entrada no es lo que se prueba aquí.
                services.Remove(services.Single(d => d.ImplementationType == typeof(ValidationBehavior<,>)));
                services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ShortCircuitBehavior<,>));
            });
        });

        var harness = new Harness { Access = access, Probe = probe, Factory = configured };

        access.Reader.AddBranch(harness.B1, harness.E1);
        access.Reader.AddBranch(harness.B3, harness.E1);
        access.Reader.AddBranch(harness.B2, harness.E2);

        return harness;
    }

    private static PermissionGrant Global(string code) => TestAccess.Global(code);

    private static PermissionGrant InEstablishment(string code, EstablishmentId id) =>
        new(code, ScopeType.Establishment, id, null);

    private static PermissionGrant InBranch(string code, EstablishmentBranchId id, EstablishmentId? establishment = null) =>
        new(code, ScopeType.Branch, establishment, id);

    private static string[] AllOtherCodes(string code) =>
        [.. PermissionCatalog.Stored.Select(d => d.Code).Where(c => c != code)];

    // --- 401 ---

    [Theory]
    [MemberData(nameof(Names))]
    public async Task WithoutAToken_ProtectedAndContainedAnswer401_PublicOnesStayPublic(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);

        HttpResponseMessage response = await harness.SendAsync(endpoint, token: null);

        if (endpoint.Rule == Rule.Public)
        {
            Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode}");
            Assert.Equal(1, harness.Probe.Executions);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, harness.Probe.Executions);
            Assert.Equal(0, harness.Access.Reader.GrantReads);
        }
    }

    [Theory]
    [MemberData(nameof(ProtectedNames))]
    public async Task AnInvalidOrExpiredToken_Answers401_AndTheHandlerDoesNotRun(string name)
    {
        Harness harness = CreateHarness();
        UserId user = harness.User(true, [.. PermissionCatalog.Stored.Select(d => Global(d.Code))]);

        string[] tokens =
        [
            TestAccess.CreateToken(harness.Configuration, user, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1)),
            TestAccess.CreateToken(harness.Configuration, user, signingKey: Convert.ToBase64String(new byte[64])),
            "esto-no-es-un-jwt"
        ];

        foreach (string token in tokens)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await harness.SendAsync(Find(name), token)).StatusCode);
        }

        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task ASuspendedOrDeletedAccount_IsDenied(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = harness.User(false, [.. PermissionCatalog.Stored.Select(d => Global(d.Code))]);

        HttpResponseMessage response = await harness.SendAsync(endpoint, harness.Token(user));

        switch (endpoint.Rule)
        {
            case Rule.Public:
                Assert.True(response.IsSuccessStatusCode);
                break;

            case Rule.ContainedRead:
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal(0, harness.Probe.Executions);
                break;

            default:
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal(0, harness.Probe.Executions);
                break;
        }
    }

    // --- 403 ---

    [Theory]
    [MemberData(nameof(ProtectedNames))]
    public async Task AnAuthenticatedUserWithoutAnyPermission_Answers403(string name)
    {
        Harness harness = CreateHarness();
        UserId user = harness.User();

        HttpResponseMessage response = await harness.SendAsync(Find(name), harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(ProtectedNames))]
    public async Task HoldingEveryOtherPermission_ButNotTheRequiredOne_Answers403(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = harness.User(true, [.. AllOtherCodes(endpoint.Code!).Select(Global)]);

        HttpResponseMessage response = await harness.SendAsync(endpoint, harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(GlobalOnlyNames))]
    public async Task GlobalOnlyPermissions_GrantedInTheWrongScope_Answer403(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId inEstablishment = harness.User(true, InEstablishment(endpoint.Code!, harness.E1));
        UserId inBranch = harness.User(true, InBranch(endpoint.Code!, harness.B1, harness.E1));

        Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, harness.Token(inEstablishment))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, harness.Token(inBranch))).StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- Éxito: Global ---

    [Theory]
    [MemberData(nameof(ProtectedNames))]
    public async Task AGlobalHolder_OfTheRequiredPermission_ReachesTheHandlerOnce(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = harness.User(true, Global(endpoint.Code!));

        HttpResponseMessage response = await harness.SendAsync(endpoint, harness.Token(user), harness.E2, harness.B2);

        Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode}");
        Assert.Equal(1, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(ContainedNames))]
    public async Task ContainedReads_AreDenied_EvenToAUserHoldingEveryPermission(string name)
    {
        Harness harness = CreateHarness();
        UserId user = harness.User(true, [.. PermissionCatalog.Stored.Select(d => Global(d.Code))]);

        HttpResponseMessage response = await harness.SendAsync(Find(name), harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- Alcance: gestor de establecimiento ---

    [Theory]
    [MemberData(nameof(ScopedNames))]
    public async Task AnEstablishmentManager_ActsOnItsOwnEstablishment_AndItsBranches_NotOnOthers(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId manager = harness.User(true, InEstablishment(endpoint.Code!, harness.E1));
        string token = harness.Token(manager);

        if (endpoint.Rule == Rule.OnEstablishment)
        {
            Assert.True((await harness.SendAsync(endpoint, token, harness.E1)).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, token, harness.E2)).StatusCode);
        }
        else
        {
            // Una sede propia (B1 y B3 pertenecen a E1) y una ajena (B2 pertenece a E2).
            Assert.True((await harness.SendAsync(endpoint, token, branch: harness.B1)).IsSuccessStatusCode);
            Assert.True((await harness.SendAsync(endpoint, token, branch: harness.B3)).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, token, branch: harness.B2)).StatusCode);
        }

        Assert.Equal(endpoint.Rule == Rule.OnEstablishment ? 1 : 2, harness.Probe.Executions);
    }

    // --- Alcance: gestor de sede ---

    [Theory]
    [MemberData(nameof(ScopedNames))]
    public async Task ABranchManager_ActsOnlyOnItsBranch_NeverOnOthersNorOnTheParentOrNewBranches(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId manager = harness.User(true, InBranch(endpoint.Code!, harness.B1, harness.E1));
        string token = harness.Token(manager);

        if (endpoint.Rule == Rule.OnEstablishment)
        {
            // establishments:update y branches:create no admiten el alcance Branch: una asignación a una
            // sede no autoriza modificar su establecimiento ni crear otras sedes.
            Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, token, harness.E1)).StatusCode);
            Assert.Equal(0, harness.Probe.Executions);

            return;
        }

        Assert.True((await harness.SendAsync(endpoint, token, branch: harness.B1)).IsSuccessStatusCode);
        // Otra sede del MISMO establecimiento y una de otro establecimiento.
        Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, token, branch: harness.B3)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await harness.SendAsync(endpoint, token, branch: harness.B2)).StatusCode);
        Assert.Equal(1, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(ScopedNames))]
    public async Task ThePermissionOfOneGrant_IsNeverCombinedWithTheScopeOfAnother(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);

        // Posee el permiso requerido solo sobre E2/B2 y los demás permisos sobre E1: no cubre E1/B1.
        UserId user = harness.User(
            true,
            [
                endpoint.Rule == Rule.OnEstablishment
                    ? InEstablishment(endpoint.Code!, harness.E2)
                    : InBranch(endpoint.Code!, harness.B2, harness.E2),
                .. AllOtherCodes(endpoint.Code!).Select(code => InEstablishment(code, harness.E1))
            ]);

        HttpResponseMessage response = await harness.SendAsync(endpoint, harness.Token(user), harness.E1, harness.B1);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(ScopedNames))]
    public async Task ABranchWhoseEstablishmentCannotBeResolved_IsCoveredOnlyByAGlobalGrant(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);

        if (endpoint.Rule != Rule.OnBranch)
        {
            return;
        }

        var unknownBranch = EstablishmentBranchId.New();
        UserId establishmentManager = harness.User(true, InEstablishment(endpoint.Code!, harness.E1));
        UserId global = harness.User(true, Global(endpoint.Code!));

        HttpResponseMessage denied = await harness.SendAsync(
            endpoint, harness.Token(establishmentManager), branch: unknownBranch);
        HttpResponseMessage allowed = await harness.SendAsync(endpoint, harness.Token(global), branch: unknownBranch);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True(allowed.IsSuccessStatusCode);
    }

    // --- 500 ---

    [Theory]
    [MemberData(nameof(ProtectedNames))]
    public async Task AnEvaluatorFailure_Answers500WithoutSecrets_AndTheHandlerDoesNotRun(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = harness.User(true, Global(endpoint.Code!));
        harness.Access.Reader.GrantFailure = new InvalidOperationException("Server=db.interno;Password=Cl4v3-S1nt3t1c4!");

        HttpResponseMessage response = await harness.SendAsync(endpoint, harness.Token(user));
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Server=", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- Públicos ---

    [Theory]
    [MemberData(nameof(PublicNames))]
    public async Task ThePublicReads_StayPublic_ForAnyCaller(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId nobody = harness.User();

        Assert.True((await harness.SendAsync(endpoint, token: null)).IsSuccessStatusCode);
        Assert.True((await harness.SendAsync(endpoint, harness.Token(nobody))).IsSuccessStatusCode);
        Assert.Equal(2, harness.Probe.Executions);
    }
}
