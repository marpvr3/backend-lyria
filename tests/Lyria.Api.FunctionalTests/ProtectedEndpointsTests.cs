using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Lyria.Application.Common.Results;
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
/// Matriz de autorización de los 21 endpoints de la entrega 6 sobre el pipeline HTTP real: JWT
/// firmado, políticas, Gate, <c>AuthorizationBehavior</c>, evaluador real y manejador global de
/// excepciones. Solo se sustituyen la lectura de concesiones y, como último paso del pipeline, el
/// manejador del mensaje (un cortocircuito que cuenta las ejecuciones): aquí se prueba QUIÉN llega
/// al manejador, no lo que este hace; eso lo cubren las pruebas de cada controlador y las de
/// integración relacional.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class ProtectedEndpointsTests(WebApplicationFactory<Program> factory)
{
    internal enum Rule
    {
        AdminUsers,
        AdminAssignRoles,
        AdminRoles,
        OwnOrAdminRead,
        OwnerOnly,
        Contained
    }

    internal sealed record Endpoint(string Name, string Method, string Template, object? Body, Rule Rule);

    private static readonly Guid RestrictionId = Guid.NewGuid();
    private static readonly Guid AssignmentId = Guid.NewGuid();

    internal static readonly Endpoint[] Endpoints =
    [
        new("POST users", "POST", "/api/v1/users", new { Name = "Carlos", LastName = "García", Email = "carlos@example.com", Password = "SecurePass123!" }, Rule.Contained),
        new("GET users", "GET", "/api/v1/users", null, Rule.AdminUsers),
        new("GET users/{u}", "GET", "/api/v1/users/{u}", null, Rule.OwnOrAdminRead),
        new("PUT users/{u}", "PUT", "/api/v1/users/{u}", new { Name = "Ana", LastName = "Mora" }, Rule.OwnerOnly),
        new("PATCH users/{u}/email", "PATCH", "/api/v1/users/{u}/email", new { Email = "otro@example.com" }, Rule.Contained),
        new("PATCH users/{u}/password", "PATCH", "/api/v1/users/{u}/password", new { Password = "NuevaClave123!" }, Rule.Contained),
        new("PATCH users/{u}/status", "PATCH", "/api/v1/users/{u}/status", new { Status = "Suspended" }, Rule.AdminUsers),
        new("GET users/{u}/restrictions", "GET", "/api/v1/users/{u}/restrictions", null, Rule.OwnerOnly),
        new("GET users/{u}/restrictions/{r}", "GET", $"/api/v1/users/{{u}}/restrictions/{RestrictionId}", null, Rule.OwnerOnly),
        new("POST users/{u}/restrictions", "POST", "/api/v1/users/{u}/restrictions", new { RestrictionId, ImportanceLevel = "High" }, Rule.OwnerOnly),
        new("PUT users/{u}/restrictions/{r}", "PUT", $"/api/v1/users/{{u}}/restrictions/{RestrictionId}", new { ImportanceLevel = "Low" }, Rule.OwnerOnly),
        new("DELETE users/{u}/restrictions/{r}", "DELETE", $"/api/v1/users/{{u}}/restrictions/{RestrictionId}", null, Rule.OwnerOnly),
        new("GET users/{u}/roles", "GET", "/api/v1/users/{u}/roles", null, Rule.AdminAssignRoles),
        new("POST users/{u}/roles", "POST", "/api/v1/users/{u}/roles", new { RoleId = Guid.NewGuid(), ScopeType = "Global" }, Rule.AdminAssignRoles),
        new("PATCH users/{u}/roles/{ur}/active-status", "PATCH", $"/api/v1/users/{{u}}/roles/{AssignmentId}/active-status", new { IsActive = true }, Rule.AdminAssignRoles),
        new("PATCH users/{u}/roles/{ur}/finalize", "PATCH", $"/api/v1/users/{{u}}/roles/{AssignmentId}/finalize", null, Rule.AdminAssignRoles),
        new("POST roles", "POST", "/api/v1/roles", new { Name = "Gerente", Description = "Rol" }, Rule.AdminRoles),
        new("GET roles", "GET", "/api/v1/roles", null, Rule.AdminRoles),
        new("GET roles/{id}", "GET", $"/api/v1/roles/{Guid.NewGuid()}", null, Rule.AdminRoles),
        new("PUT roles/{id}", "PUT", $"/api/v1/roles/{Guid.NewGuid()}", new { Name = "Gerente", Description = "Rol" }, Rule.AdminRoles),
        new("PATCH roles/{id}/active-status", "PATCH", $"/api/v1/roles/{Guid.NewGuid()}/active-status", new { IsActive = true }, Rule.AdminRoles)
    ];

    public static TheoryData<string> Names() => [.. Endpoints.Select(e => e.Name)];

    private static Endpoint Find(string name) => Endpoints.Single(e => e.Name == name);

    private static string AdminPermission(Rule rule) => rule switch
    {
        Rule.AdminUsers or Rule.OwnOrAdminRead => PermissionCodes.AdminManageUsers,
        Rule.AdminAssignRoles => PermissionCodes.AdminAssignRoles,
        Rule.AdminRoles => PermissionCodes.AdminManageRoles,
        _ => throw new InvalidOperationException("La regla no tiene permiso administrativo.")
    };

    // --- Infraestructura de la prueba ---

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

        public IConfiguration Configuration => Factory.Services.GetRequiredService<IConfiguration>();

        public async Task<HttpResponseMessage> SendAsync(Endpoint endpoint, UserId routeUser, string? token)
        {
            using var request = new HttpRequestMessage(
                new HttpMethod(endpoint.Method), endpoint.Template.Replace("{u}", routeUser.Value.ToString(), StringComparison.Ordinal));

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
                services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ShortCircuitBehavior<,>));
            });
        });

        return new Harness { Access = access, Probe = probe, Factory = configured };
    }

    private static UserId Active(Harness harness, params PermissionGrant[] grants)
    {
        UserId user = UserId.New();
        harness.Access.SetUser(user, true, grants);

        return user;
    }

    private static PermissionGrant[] AdministratorGrants() => TestAccess.AdministratorGrants();

    // --- 401: identidad ausente o inválida ---

    [Theory]
    [MemberData(nameof(Names))]
    public async Task WithoutAToken_Answers401_AndTheHandlerDoesNotRun(string name)
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.SendAsync(Find(name), UserId.New(), token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
        Assert.Equal(0, harness.Access.Reader.GrantReads);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task WithAnInvalidOrExpiredToken_Answers401_AndTheHandlerDoesNotRun(string name)
    {
        Harness harness = CreateHarness();
        UserId admin = Active(harness, AdministratorGrants());

        string[] tokens =
        [
            TestAccess.CreateToken(harness.Configuration, admin, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1)),
            TestAccess.CreateToken(harness.Configuration, admin, signingKey: Convert.ToBase64String(new byte[64])),
            "esto-no-es-un-jwt"
        ];

        foreach (string token in tokens)
        {
            HttpResponseMessage response = await harness.SendAsync(Find(name), admin, token);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(0, harness.Probe.Executions);
        Assert.Equal(0, harness.Access.Reader.GrantReads);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task ANonActiveAccount_WithAValidToken_Answers401_ExceptContainedOperationsWhichAre403(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = UserId.New();
        harness.Access.SetUser(user, isActive: false, AdministratorGrants());

        HttpResponseMessage response = await harness.SendAsync(endpoint, user, harness.Token(user));

        Assert.Equal(
            endpoint.Rule == Rule.Contained ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized,
            response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- 403: sin permiso, sin propiedad, alcance insuficiente ---

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AnAuthenticatedUserWithoutPermission_Answers403_OnOthersResources(string name)
    {
        Harness harness = CreateHarness();
        UserId user = Active(harness);
        UserId other = UserId.New();

        HttpResponseMessage response = await harness.SendAsync(Find(name), other, harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AdministrativePermissionsInAnInsufficientScope_Answer403(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        var establishment = Domain.Establishments.EstablishmentId.New();
        UserId user = Active(
            harness,
            [.. AdministratorGrants().Select(g => new PermissionGrant(
                g.PermissionCode, ScopeType.Establishment, establishment, null))]);

        HttpResponseMessage response = await harness.SendAsync(endpoint, UserId.New(), harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AGlobalAdministrator_ReachesOnlyTheAdministrativeEndpoints(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId admin = Active(harness, AdministratorGrants());
        UserId other = UserId.New();

        HttpResponseMessage response = await harness.SendAsync(endpoint, other, harness.Token(admin));

        bool allowed = endpoint.Rule is Rule.AdminUsers or Rule.AdminAssignRoles or Rule.AdminRoles or Rule.OwnOrAdminRead;

        if (allowed)
        {
            Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode}");
            Assert.Equal(1, harness.Probe.Executions);
        }
        else
        {
            // Contenidas, perfil ajeno (PUT) y restricciones personales de terceros: nunca, ni para un administrador.
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, harness.Probe.Executions);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AUserWithOnlyOneOfTheAdministrativePermissions_CannotUseTheOthers(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);

        if (endpoint.Rule is Rule.OwnerOnly or Rule.Contained)
        {
            return;
        }

        string required = AdminPermission(endpoint.Rule);
        UserId user = Active(
            harness,
            [.. new[] { PermissionCodes.AdminManageUsers, PermissionCodes.AdminManageRoles, PermissionCodes.AdminAssignRoles }
                .Where(code => code != required)
                .Select(TestAccess.Global)]);

        HttpResponseMessage response = await harness.SendAsync(endpoint, UserId.New(), harness.Token(user));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- Éxito: propietario y permiso con alcance suficiente ---

    [Theory]
    [MemberData(nameof(Names))]
    public async Task TheLegitimateCaller_ReachesTheHandlerExactlyOnce(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId caller = Active(
            harness,
            endpoint.Rule is Rule.OwnerOnly ? [] : AdministratorGrants());

        HttpResponseMessage response = await harness.SendAsync(endpoint, caller, harness.Token(caller));

        if (endpoint.Rule == Rule.Contained)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, harness.Probe.Executions);

            return;
        }

        Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode}");
        Assert.Equal(1, harness.Probe.Executions);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task TheOwnerWithoutAnyRole_ReachesOnlyItsOwnResources(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId owner = Active(harness);

        HttpResponseMessage response = await harness.SendAsync(endpoint, owner, harness.Token(owner));

        bool own = endpoint.Rule is Rule.OwnerOnly or Rule.OwnOrAdminRead;

        Assert.Equal(own, response.IsSuccessStatusCode);
        Assert.Equal(own ? 1 : 0, harness.Probe.Executions);

        if (!own)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    // --- 500: fallo del evaluador ---

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AnEvaluatorFailure_Answers500WithoutSecrets_AndTheHandlerDoesNotRun(string name)
    {
        Harness harness = CreateHarness();
        Endpoint endpoint = Find(name);
        UserId user = Active(harness, AdministratorGrants());
        harness.Access.Reader.GrantFailure =
            new InvalidOperationException("Server=db.interno;Password=Cl4v3-S1nt3t1c4!");

        HttpResponseMessage response = await harness.SendAsync(endpoint, user, harness.Token(user));

        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        if (endpoint.Rule == Rule.Contained)
        {
            // La política contenida no consulta concesiones: nunca llega a evaluar.
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }

        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Server=", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, harness.Probe.Executions);
    }

    // --- Rutas que no cambian ---

    [Fact]
    public async Task TheOwnEndpoints_StillRespondWithTheirOriginalContract()
    {
        Harness harness = CreateHarness();
        UserId user = Active(harness);

        using HttpClient client = harness.Factory.CreateClient();

        HttpResponseMessage anonymous = await client.GetAsync(
            "/api/v1/users/me", TestContext.Current.CancellationToken);
        HttpResponseMessage anonymousRestrictions = await client.GetAsync(
            "/api/v1/users/me/restrictions", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRestrictions.StatusCode);
        Assert.NotEqual(Guid.Empty, user.Value);
    }
}
