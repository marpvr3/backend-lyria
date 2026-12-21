using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Behaviors;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Pruebas del Gate de autorización sobre el pipeline HTTP real: autenticación JWT firmada con
/// la clave de pruebas, políticas por permiso y manejador global de excepciones. Solo se
/// sustituye la lectura de concesiones. Los endpoints de sonda existen únicamente en este
/// ensamblado de pruebas; el código de producción no tiene ninguno.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class AuthorizationEngineTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public AuthorizationEngineTests(WebApplicationFactory<Program> factory)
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
                services.AddSingleton<IAuthorizationReadService>(harness.Reader);
                services.AddSingleton(harness.State);
                // El escritor real abriria una conexion a la base: se sustituye (no es lo que esta prueba verifica).
                services.AddSingleton<Lyria.Application.Abstractions.Security.ISecurityEventRecorder>(new TestAccess.RecordingSecurityEvents());
                services.AddControllers().AddApplicationPart(typeof(PermissionProbeController).Assembly);
                services.AddTransient(typeof(IPipelineBehavior<,>), typeof(OrderProbeBehavior<,>));
            });
        });

        harness.Client = configured.CreateClient();
        harness.Services = configured.Services;

        return harness;
    }

    // --- Autenticación ---

    [Fact]
    public async Task WithoutAToken_TheResponseIs401_AndTheEndpointDoesNotRun()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync("/__probe/admin-users", token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
        Assert.Equal(0, harness.Reader.GrantReads);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("wrong-key")]
    [InlineData("garbage")]
    public async Task WithAnInvalidToken_TheResponseIs401_AndTheEndpointDoesNotRun(string kind)
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageUsers));

        string token = kind switch
        {
            "expired" => harness.CreateToken(userId, expiresAtUtc: DateTime.UtcNow.AddMinutes(-1)),
            "wrong-key" => harness.CreateToken(userId, signingKey: Convert.ToBase64String(new byte[64])),
            _ => "esto-no-es-un-jwt"
        };

        HttpResponseMessage response = await harness.GetAsync("/__probe/admin-users", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
        Assert.Equal(0, harness.Reader.GrantReads);
    }

    [Fact]
    public async Task ATokenWithoutAValidSubject_IsRejectedWith401()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users",
            harness.CreateToken(userId: null, subject: "no-es-un-guid"));

        // El token es válido, pero la identidad no se puede resolver: nunca se concede.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    // --- Autorizado ---

    [Fact]
    public async Task AUserWithTheGlobalPermission_ReachesTheEndpoint()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageUsers));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, harness.State.Executions);
    }

    [Fact]
    public async Task ABasePermission_RequiresOnlyAnAuthenticatedActiveAccount()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true);

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/profile", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- Prohibido ---

    [Fact]
    public async Task AnAuthenticatedUserWithoutThePermission_Gets403_AndTheEndpointDoesNotRun()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true);

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    [Fact]
    public async Task AGlobalOnlyPermission_GrantedOnAnEstablishment_Gets403()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(
            true,
            new PermissionGrant(
                PermissionCodes.AdminManageUsers, ScopeType.Establishment, EstablishmentId.New(), null));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    [Fact]
    public async Task APermissionOfAnotherCode_DoesNotAuthorize()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageRoles));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AScopedPermission_ButGrantedAtAnInvalidScope_Gets403()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(
            true,
            new PermissionGrant(
                PermissionCodes.EstablishmentsUpdate,
                ScopeType.Branch,
                EstablishmentId.New(),
                EstablishmentBranchId.New()));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/establishments-update", harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    [Fact]
    public async Task AScopedPermission_WithAValidScope_PassesTheGate_ButTheResourceIsCheckedInApplication()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(
            true,
            new PermissionGrant(
                PermissionCodes.EstablishmentsUpdate, ScopeType.Establishment, EstablishmentId.New(), null));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/establishments-update", harness.CreateToken(userId));

        // El Gate solo comprueba que el permiso exista en un alcance válido; el recurso concreto
        // lo verifica AuthorizationBehavior (ver las pruebas de Application).
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- Cuenta no activa ---

    [Theory]
    [InlineData("/__probe/admin-users")]
    [InlineData("/__probe/profile")]
    public async Task AValidTokenOfANonActiveAccount_Gets401_AndTheEndpointDoesNotRun(string path)
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(false, FakeGlobal(PermissionCodes.AdminManageUsers));

        HttpResponseMessage response = await harness.GetAsync(path, harness.CreateToken(userId));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    [Fact]
    public async Task AValidTokenOfAnUnknownUser_Gets401()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/profile", harness.CreateToken(UserId.New()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- Falla cerrada ---

    [Fact]
    public async Task WhenTheEvaluatorFails_TheResponseIs500WithoutInternalDetails_AndTheEndpointDoesNotRun()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageUsers));
        harness.Reader.GrantFailure = new InvalidOperationException(
            "Server=interno;Password=secreto-de-prueba;detalle");

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(userId));

        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
        Assert.DoesNotContain("secreto-de-prueba", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Server=interno", body, StringComparison.Ordinal);

        using JsonDocument document = JsonDocument.Parse(body);
        Assert.Equal(500, document.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task APolicyForAnUnknownPermission_NeverAuthorizes()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal("unknown:code"), FakeGlobal(PermissionCodes.AdminManageUsers));

        HttpResponseMessage response = await harness.GetAsync(
            "/__probe/unknown-permission", harness.CreateToken(userId));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, harness.State.Executions);
    }

    // --- Una evaluación por solicitud y revocación ---

    [Fact]
    public async Task EachRequest_ReadsTheGrantsOnce_AndARevocationAppliesToTheNextRequest()
    {
        Harness harness = CreateHarness();
        UserId userId = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageUsers));
        string token = harness.CreateToken(userId);

        HttpResponseMessage first = await harness.GetAsync("/__probe/admin-users", token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, harness.Reader.GrantReads);

        // El permiso se revoca; el mismo token sigue siendo válido.
        harness.Reader.SetUser(userId, true);

        HttpResponseMessage second = await harness.GetAsync("/__probe/admin-users", token);
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Equal(2, harness.Reader.GrantReads);
    }

    [Fact]
    public async Task TwoUsers_NeverShareGrants()
    {
        Harness harness = CreateHarness();
        UserId admin = harness.AddUser(true, FakeGlobal(PermissionCodes.AdminManageUsers));
        UserId member = harness.AddUser(true);

        HttpResponseMessage forAdmin = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(admin));
        HttpResponseMessage forMember = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(member));
        HttpResponseMessage adminAgain = await harness.GetAsync(
            "/__probe/admin-users", harness.CreateToken(admin));

        Assert.Equal(HttpStatusCode.OK, forAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forMember.StatusCode);
        Assert.Equal(HttpStatusCode.OK, adminAgain.StatusCode);
    }

    // --- Compatibilidad: nada de lo existente cambia ---

    [Fact]
    public async Task AnAnonymousEndpoint_RemainsAnonymous()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync("/__probe/anonymous", token: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, harness.Reader.GrantReads);
    }

    [Fact]
    public async Task TheHealthEndpoint_DoesNotReadGrants()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage response = await harness.GetAsync("/api/health", token: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(0, harness.Reader.GrantReads);
    }

    [Fact]
    public async Task ExistingAuthorizedEndpoints_KeepTheirBehavior_AndDoNotUseThePermissionEngine()
    {
        Harness harness = CreateHarness();

        HttpResponseMessage withoutToken = await harness.GetAsync("/api/v1/users/me", token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutToken.StatusCode);
        Assert.Equal(0, harness.Reader.GrantReads);
    }

    [Fact]
    public async Task NoFallbackPolicyExists_SoUnannotatedEndpointsStayAnonymous()
    {
        Harness harness = CreateHarness();

        AuthorizationOptions options = harness.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<AuthorizationOptions>>().Value;

        Assert.Null(options.FallbackPolicy);
    }

    // --- Orden del pipeline de Mediator ---

    [Fact]
    public async Task AuthorizationRunsBeforeValidation_InTheMediatorPipeline()
    {
        Harness harness = CreateHarness();

        // El pipeline se resuelve por contenedor: el primero registrado es el más externo.
        using IServiceScope scope = harness.Services.CreateScope();
        Type[] order = [.. scope.ServiceProvider
            .GetServices<IPipelineBehavior<Lyria.Application.Features.Authentication.Login.LoginCommand,
                Lyria.Application.Common.Results.Result<Lyria.Application.Features.Authentication.AuthenticationResponse>>>()
            .Select(b => b.GetType().GetGenericTypeDefinition())];

        Assert.Equal(
            [typeof(AuthorizationBehavior<,>), typeof(ValidationBehavior<,>), typeof(OrderProbeBehavior<,>)],
            order);

        // Un mensaje con datos inválidos termina en la validación sin llegar a un comportamiento
        // registrado después: confirma que el primer registrado es el más externo.
        HttpResponseMessage response = await harness.Client.PostAsync(
            "/api/v1/auth/login",
            new StringContent("{\"email\":\"\",\"password\":\"\"}", Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, harness.State.OrderProbeExecutions);
    }

    // --- Doble y harness ---

    private static PermissionGrant FakeGlobal(string code) =>
        new(code, ScopeType.Global, null, null);

    private sealed class Harness
    {
        public FakeReader Reader { get; } = new();

        public ProbeState State { get; } = new();

        public HttpClient Client { get; set; } = null!;

        public IServiceProvider Services { get; set; } = null!;

        public UserId AddUser(bool isActive, params PermissionGrant[] grants)
        {
            var userId = UserId.New();
            Reader.SetUser(userId, isActive, grants);

            return userId;
        }

        public async Task<HttpResponseMessage> GetAsync(string path, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);

            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await Client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public string CreateToken(
            UserId? userId,
            string? subject = null,
            string? signingKey = null,
            DateTime? expiresAtUtc = null)
        {
            IConfiguration configuration = Services.GetRequiredService<IConfiguration>();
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
                Claims = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [JwtRegisteredClaimNames.Sub] =
                        subject ?? userId?.Value.ToString() ?? Guid.NewGuid().ToString(),
                    [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString(),
                    ["sv"] = 0
                }
            };

            return new JsonWebTokenHandler().CreateToken(descriptor);
        }
    }

    private sealed class FakeReader : IAuthorizationReadService
    {
        private readonly Dictionary<UserId, UserPermissionGrants> _users = [];
        private int _grantReads;

        public int GrantReads => Volatile.Read(ref _grantReads);

        public Exception? GrantFailure { get; set; }

        public void SetUser(UserId userId, bool isActive, params PermissionGrant[] grants) =>
            _users[userId] = new UserPermissionGrants(isActive, grants);

        public Task<UserPermissionGrants> GetUserGrantsAsync(
            UserId userId,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _grantReads);

            if (GrantFailure is not null)
            {
                throw GrantFailure;
            }

            return Task.FromResult(
                _users.TryGetValue(userId, out UserPermissionGrants? user)
                    ? user
                    : UserPermissionGrants.None);
        }

        public Task<EstablishmentId?> FindBranchEstablishmentIdAsync(
            EstablishmentBranchId branchId,
            CancellationToken cancellationToken) =>
            Task.FromResult<EstablishmentId?>(null);
    }
}

/// <summary>Contadores de las sondas de prueba.</summary>
public sealed class ProbeState
{
    private int _executions;
    private int _orderProbeExecutions;

    public int Executions => Volatile.Read(ref _executions);

    public int OrderProbeExecutions => Volatile.Read(ref _orderProbeExecutions);

    public void RecordExecution() => Interlocked.Increment(ref _executions);

    public void RecordOrderProbe() => Interlocked.Increment(ref _orderProbeExecutions);
}

/// <summary>
/// Endpoints de sonda. Existen solo en el ensamblado de pruebas y solo se agregan a los hosts de
/// <see cref="AuthorizationEngineTests"/>.
/// </summary>
[ApiController]
[Route("__probe")]
public sealed class PermissionProbeController(ProbeState state) : ControllerBase
{
    [HttpGet("admin-users")]
    [Authorize(Policy = PermissionCodes.AdminManageUsers)]
    public IActionResult AdminUsers()
    {
        state.RecordExecution();
        return Ok("ejecutado");
    }

    [HttpGet("establishments-update")]
    [Authorize(Policy = PermissionCodes.EstablishmentsUpdate)]
    public IActionResult EstablishmentsUpdate()
    {
        state.RecordExecution();
        return Ok("ejecutado");
    }

    [HttpGet("profile")]
    [Authorize(Policy = PermissionCodes.ProfilesReadOwn)]
    public IActionResult Profile()
    {
        state.RecordExecution();
        return Ok("ejecutado");
    }

    [HttpGet("unknown-permission")]
    [Authorize(Policy = "unknown:code")]
    public IActionResult UnknownPermission()
    {
        state.RecordExecution();
        return Ok("ejecutado");
    }

    [HttpGet("anonymous")]
    [AllowAnonymous]
    public IActionResult Anonymous() => Ok("anonimo");
}

/// <summary>
/// Comportamiento registrado después de los de la aplicación: si el pipeline ejecutara primero
/// el último registrado, correría antes que la validación.
/// </summary>
public sealed class OrderProbeBehavior<TMessage, TResponse>(ProbeState state)
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : IMessage
{
    public ValueTask<TResponse> Handle(
        TMessage message,
        MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken)
    {
        state.RecordOrderProbe();
        return next(message, cancellationToken);
    }
}
