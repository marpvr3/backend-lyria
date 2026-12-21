using System.Net;
using System.Net.Http.Headers;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.Common.Results;
using Lyria.Domain.Users;
using Mediator;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// El claim <c>sv</c> (versión de seguridad) sobre el pipeline HTTP real: JWT firmado, <c>CurrentUser</c>, políticas,
/// Behavior y evaluador reales. Solo se sustituyen la lectura de concesiones y, como último paso, el manejador. Cubre
/// los caminos que aceptan un access token: endpoints con política (Gate), con propiedad (Behavior), <c>/me</c> y
/// <c>/me/restrictions</c> (evaluador en el manejador). Un 401 nunca revela la versión vigente.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public class SecurityVersionEndpointsTests(WebApplicationFactory<Program> factory)
{
    private const string AdminPath = "/api/v1/users";

    private static readonly int[] DuplicatedClaim = [0, 0];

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

        public UserId Admin { get; } = UserId.New();

        public async Task<HttpStatusCode> GetAsync(string path, string token, UserId? routeUser = null)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, path.Replace("{u}", (routeUser ?? Admin).Value.ToString(), StringComparison.Ordinal));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpClient client = Factory.CreateClient();
            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            return response.StatusCode;
        }

        public string Token(int securityVersion = 0, object? raw = null, bool omit = false) =>
            TestAccess.CreateToken(Configuration, Admin, securityVersion: securityVersion, rawSecurityVersion: raw, omitSecurityVersion: omit);
    }

    private Harness CreateHarness(DateTimeOffset? now = null)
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
                services.Remove(services.Single(d => d.ImplementationType == typeof(ValidationBehavior<,>)));
                services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ShortCircuitBehavior<,>));

                if (now is { } fixedNow)
                {
                    services.AddSingleton<TimeProvider>(new FixedTime(fixedNow));
                }
            });
        });

        var harness = new Harness { Access = access, Probe = probe, Factory = configured };
        access.SetUser(harness.Admin, true, TestAccess.AdministratorGrants());

        return harness;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // --- Endpoint protegido por política (Gate) ---

    [Fact]
    public async Task APolicyEndpoint_AcceptsATokenWhoseVersionMatches()
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, 3);

        Assert.Equal(HttpStatusCode.NoContent, await harness.GetAsync(AdminPath, harness.Token(3)));
        Assert.Equal(1, harness.Probe.Executions);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(4, 3)]
    [InlineData(0, 1)]
    public async Task APolicyEndpoint_Answers401_ToATokenWithAnOlderOrNewerVersion_AndTheHandlerDoesNotRun(
        int claimed, int current)
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, current);

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(claimed)));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Fact]
    public async Task ATokenWithoutSv_IsAcceptedWhileTheAccountIsAtVersionZero_InsideTheCompatibilityWindow()
    {
        Harness harness = CreateHarness(now: new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(HttpStatusCode.NoContent, await harness.GetAsync(AdminPath, harness.Token(omit: true)));
    }

    [Fact]
    public async Task ATokenWithoutSv_IsRejected_AsSoonAsTheAccountVersionIncreased()
    {
        Harness harness = CreateHarness(now: new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        harness.Access.SetSecurityVersion(harness.Admin, 1);

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(omit: true)));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Fact]
    public async Task ATokenWithoutSv_IsRejected_AfterTheCompatibilityWindowEnds_EvenAtVersionZero()
    {
        Harness harness = CreateHarness(now: new DateTimeOffset(2027, 1, 14, 0, 0, 1, TimeSpan.Zero));

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(omit: true)));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Theory]
    [InlineData("2027-01-13T23:59:59.9999999Z", HttpStatusCode.NoContent)]
    [InlineData("2027-01-14T00:00:00.0000000Z", HttpStatusCode.Unauthorized)]
    [InlineData("2027-01-14T00:00:00.0000001Z", HttpStatusCode.Unauthorized)]
    public async Task ATokenWithoutSv_AtTheCompatibilityLimit_FollowsTheExactBoundary_WithAFixedClock(
        string instant, HttpStatusCode expected)
    {
        Harness harness = CreateHarness(now: DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(expected, await harness.GetAsync(AdminPath, harness.Token(omit: true)));
    }

    [Fact]
    public async Task ATokenWithoutSv_JustBeforeTheLimit_IsStillRejectedIfTheVersionIncreased()
    {
        Harness harness = CreateHarness(now: DateTimeOffset.Parse("2027-01-13T23:59:59.9999999Z", System.Globalization.CultureInfo.InvariantCulture));
        harness.Access.SetSecurityVersion(harness.Admin, 1);

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(omit: true)));
    }

    public static TheoryData<string> MalformedClaims() =>
        ["abc", "-1", "1.5", "007", "", "99999999999999999999"];

    [Theory]
    [MemberData(nameof(MalformedClaims))]
    public async Task AMalformedSv_IsRejected_NeverTreatedAsVersionZero(string raw)
    {
        Harness harness = CreateHarness();

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(raw: raw)));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Fact]
    public async Task ANegativeNumericSv_IsRejected()
    {
        Harness harness = CreateHarness();

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(raw: -1)));
    }

    [Fact]
    public async Task ADuplicatedSv_IsRejected_EvenWhenBothValuesMatchTheAccount()
    {
        Harness harness = CreateHarness();

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(raw: DuplicatedClaim)));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Fact]
    public async Task ATamperedToken_WhosePayloadWasSwapped_FailsTheSignature_ItCannotRaiseItsVersion()
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, 5);
        string[] stale = harness.Token(0).Split('.');
        string[] current = harness.Token(5).Split('.');

        string forged = $"{stale[0]}.{current[1]}.{stale[2]}";

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, forged));
        Assert.Equal(0, harness.Probe.Executions);
    }

    [Fact]
    public async Task TheUnauthorizedResponse_NeverRevealsTheCurrentVersion()
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, 987654);

        using var request = new HttpRequestMessage(HttpMethod.Get, AdminPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", harness.Token(0));
        using HttpClient client = harness.Factory.CreateClient();
        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("987654", body, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", string.Join(';', response.Headers.Select(h => string.Join(',', h.Value))), StringComparison.Ordinal);
    }

    // --- Endpoints propios y por propiedad ---

    [Theory]
    [InlineData("/api/v1/users/{u}/restrictions")]
    [InlineData("/api/v1/users/{u}")]
    public async Task OwnerEndpoints_AnswerAccordingToTheVersion(string path)
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, 2);

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(path, harness.Token(1)));
        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(path, harness.Token(3)));
        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(path, harness.Token(omit: true)));
    }

    [Fact]
    public async Task AnOwnerEndpoint_WithTheMatchingVersion_ReachesTheHandler()
    {
        Harness harness = CreateHarness();
        harness.Access.SetSecurityVersion(harness.Admin, 2);

        Assert.Equal(HttpStatusCode.NoContent, await harness.GetAsync("/api/v1/users/{u}/restrictions", harness.Token(2)));
        Assert.Equal(1, harness.Probe.Executions);
    }

    [Fact]
    public async Task AnInactiveAccount_WithAMatchingVersion_IsStillUnauthorized()
    {
        Harness harness = CreateHarness();
        harness.Access.SetUser(harness.Admin, isActive: false, TestAccess.AdministratorGrants());

        Assert.Equal(HttpStatusCode.Unauthorized, await harness.GetAsync(AdminPath, harness.Token(0)));
    }

    // --- Falla cerrada ---

    [Fact]
    public async Task WhenTheVersionCannotBeRead_TheResponseIs500_NeverAnAcceptedToken()
    {
        Harness harness = CreateHarness();
        harness.Access.Reader.GrantFailure = new InvalidOperationException("Server=interno;Password=Cl4v3-S1nt3t1c4!");

        using var request = new HttpRequestMessage(HttpMethod.Get, AdminPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", harness.Token(0));
        using HttpClient client = harness.Factory.CreateClient();
        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Cl4v3", body, StringComparison.Ordinal);
        Assert.Equal(0, harness.Probe.Executions);
    }
}
