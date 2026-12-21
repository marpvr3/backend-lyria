using System.Security.Claims;
using Lyria.Api.Authorization;
using Lyria.Api.Extensions;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lyria.Api.UnitTests;

public sealed class AuthorizationGateTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // --- Políticas ---

    [Fact]
    public void Policies_AreRegisteredFromTheCatalog_OnePerPermission()
    {
        var options = new AuthorizationOptions();

        PermissionPolicies.Register(options);

        foreach (PermissionDefinition definition in PermissionCatalog.All)
        {
            AuthorizationPolicy? policy = options.GetPolicy(definition.Code);

            Assert.NotNull(policy);
            Assert.Contains(policy.Requirements, r => r is DenyAnonymousAuthorizationRequirement);
            PermissionRequirement requirement = Assert.Single(
                policy.Requirements.OfType<PermissionRequirement>());
            Assert.Equal(definition.Code, requirement.PermissionCode);
        }
    }

    [Fact]
    public void Policies_AreNotRegisteredForCodesOutsideTheCatalog()
    {
        var options = new AuthorizationOptions();

        PermissionPolicies.Register(options);

        Assert.Null(options.GetPolicy("unknown:code"));
        Assert.Null(options.GetPolicy("Administrador"));
        Assert.Null(options.GetPolicy("establishments:read"));
    }

    [Fact]
    public void Policies_DoNotChangeTheDefaultNorDefineAGlobalOne()
    {
        var options = new AuthorizationOptions();

        PermissionPolicies.Register(options);

        Assert.Null(options.FallbackPolicy);
        Assert.Equal(PermissionCatalog.All.Count, CountRegisteredPolicies(options));
    }

    [Fact]
    public void AddLyriaAuthorization_RegistersThePoliciesAndTheHandlers()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddLyriaAuthorization();

        ServiceDescriptor handler = Assert.Single(
            services, d => d.ServiceType == typeof(IAuthorizationHandler)
                           && d.ImplementationType?.Name == "PermissionAuthorizationHandler");
        Assert.Equal(ServiceLifetime.Scoped, handler.Lifetime);
        Assert.Contains(services, d => d.ServiceType == typeof(IAuthorizationMiddlewareResultHandler));
    }

    private static int CountRegisteredPolicies(AuthorizationOptions options) =>
        PermissionCatalog.All.Count(definition => options.GetPolicy(definition.Code) is not null);

    // --- Manejador del Gate ---

    private static async Task<AuthorizationHandlerContext> EvaluateAsync(
        FixedEvaluator evaluator,
        string code,
        HttpContext? httpContext = null)
    {
        var handler = CreateHandler(evaluator);
        var requirement = new PermissionRequirement(code);
        var context = new AuthorizationHandlerContext(
            [requirement],
            new ClaimsPrincipal(new ClaimsIdentity("test")),
            httpContext);

        await handler.HandleAsync(context);

        return context;
    }

    private static IAuthorizationHandler CreateHandler(FixedEvaluator evaluator, ISecurityEventRecorder? recorder = null, UserId? actor = null)
    {
        Type type = typeof(PermissionRequirement).Assembly
            .GetType("Lyria.Api.Authorization.PermissionAuthorizationHandler", throwOnError: true)!;

        return (IAuthorizationHandler)Activator.CreateInstance(
            type, evaluator, CreateAudit(recorder ?? new GateRecorder(), actor), new HttpContextAccessor())!;
    }

    [Fact]
    public async Task TheGate_Succeeds_OnlyWhenTheEvaluatorAllows()
    {
        AuthorizationHandlerContext context = await EvaluateAsync(
            new FixedEvaluator(AuthorizationOutcome.Allowed), PermissionCodes.AdminManageUsers);

        Assert.True(context.HasSucceeded);
        Assert.False(context.HasFailed);
    }

    [Fact]
    public async Task TheGate_Fails_WhenTheEvaluatorDenies_WithoutTheAccountMarker()
    {
        AuthorizationHandlerContext context = await EvaluateAsync(
            new FixedEvaluator(AuthorizationOutcome.Denied), PermissionCodes.AdminManageUsers);

        Assert.False(context.HasSucceeded);
        Assert.True(context.HasFailed);
        Assert.DoesNotContain(
            context.FailureReasons,
            r => r.Message == "Lyria.AccountNotActive");
    }

    [Fact]
    public async Task TheGate_Fails_WithTheAccountMarker_WhenTheIdentityIsNotValid()
    {
        AuthorizationHandlerContext context = await EvaluateAsync(
            new FixedEvaluator(AuthorizationOutcome.Unauthenticated), PermissionCodes.AdminManageUsers);

        Assert.False(context.HasSucceeded);
        Assert.Contains(context.FailureReasons, r => r.Message == "Lyria.AccountNotActive");
    }

    [Fact]
    public async Task TheGate_NeverSucceeds_ForAnUnknownPermission_AndDoesNotConsultTheEvaluator()
    {
        var evaluator = new FixedEvaluator(AuthorizationOutcome.Allowed);

        AuthorizationHandlerContext context = await EvaluateAsync(evaluator, "unknown:code");

        Assert.False(context.HasSucceeded);
        Assert.True(context.HasFailed);
        Assert.Equal(0, evaluator.Calls);
    }

    [Fact]
    public async Task TheGate_DoesNotSwallowEvaluatorFailures()
    {
        var evaluator = new FixedEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("fallo")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => EvaluateAsync(evaluator, PermissionCodes.AdminManageUsers));
    }

    [Fact]
    public async Task TheGate_PassesTheRequestAbortedTokenToTheEvaluator()
    {
        using var source = new CancellationTokenSource();
        var httpContext = new DefaultHttpContext { RequestAborted = source.Token };
        var evaluator = new FixedEvaluator(AuthorizationOutcome.Allowed);

        await EvaluateAsync(evaluator, PermissionCodes.AdminManageUsers, httpContext);

        Assert.Equal(source.Token, evaluator.LastToken);
    }

    // --- Auditoría de denegaciones y fallos del Gate ---

    private static AccessAudit CreateAudit(ISecurityEventRecorder recorder, UserId? actor) =>
        new(
            new GateCurrentUser { UserId = actor },
            recorder,
            new SecurityEventThrottle(TimeProvider.System),
            NullLogger<AccessAudit>.Instance);

    [Fact]
    public async Task TheGate_RecordsADeniedEvent_ForAnAuthenticatedActor_WithTheCatalogCode()
    {
        var recorder = new GateRecorder();
        UserId actor = UserId.New();
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
            new ClaimsPrincipal(new ClaimsIdentity("test")),
            null);

        await CreateHandler(new FixedEvaluator(AuthorizationOutcome.Denied), recorder, actor).HandleAsync(context);

        SecurityEventDraft draft = Assert.Single(recorder.Drafts);
        Assert.Equal(SecurityEventTypes.AccessDenied, draft.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal(actor, draft.ActorUserId);
        Assert.Equal(PermissionCodes.AdminManageUsers, draft.Code);
        Assert.False(context.HasSucceeded);
    }

    [Fact]
    public async Task TheGate_DoesNotRecordAnything_WhenTheAccountIsNotActive_OrTheIdentityIsAbsent()
    {
        var recorder = new GateRecorder();
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
            new ClaimsPrincipal(new ClaimsIdentity("test")),
            null);

        await CreateHandler(new FixedEvaluator(AuthorizationOutcome.Unauthenticated), recorder, UserId.New())
            .HandleAsync(context);
        await CreateHandler(new FixedEvaluator(AuthorizationOutcome.Denied), recorder, actor: null)
            .HandleAsync(new AuthorizationHandlerContext(
                [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
                new ClaimsPrincipal(new ClaimsIdentity("test")),
                null));

        Assert.Empty(recorder.Drafts);
    }

    [Fact]
    public async Task TheGate_RecordsAFailedEvent_AndStillPropagatesTheEvaluatorFailure()
    {
        var recorder = new GateRecorder();
        var evaluator = new FixedEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("secreto-de-conexion")
        };
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
            new ClaimsPrincipal(new ClaimsIdentity("test")),
            null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateHandler(evaluator, recorder, UserId.New()).HandleAsync(context));

        SecurityEventDraft draft = Assert.Single(recorder.Drafts);
        Assert.Equal(SecurityEventOutcome.Failed, draft.Outcome);
        Assert.Equal(SecurityEventTypes.AuthorizationEvaluationFailed, draft.EventType);
        Assert.DoesNotContain("secreto", draft.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.False(context.HasSucceeded);
    }

    [Fact]
    public async Task TheGate_ThrottlesRepeatedDenials_OfTheSameActorAndType()
    {
        var recorder = new GateRecorder();
        UserId actor = UserId.New();
        IAuthorizationHandler handler = CreateHandler(new FixedEvaluator(AuthorizationOutcome.Denied), recorder, actor);

        for (int attempt = 0; attempt < SecurityEventThrottle.MaxEventsPerWindow + 10; attempt++)
        {
            await handler.HandleAsync(new AuthorizationHandlerContext(
                [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
                new ClaimsPrincipal(new ClaimsIdentity("test")),
                null));
        }

        Assert.Equal(SecurityEventThrottle.MaxEventsPerWindow, recorder.Drafts.Count);
    }

    [Fact]
    public async Task AFailingAuditWriter_NeverGrantsAccess()
    {
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement(PermissionCodes.AdminManageUsers)],
            new ClaimsPrincipal(new ClaimsIdentity("test")),
            null);
        IAuthorizationHandler handler = CreateHandler(
            new FixedEvaluator(AuthorizationOutcome.Denied),
            new GateRecorder { Failure = new InvalidOperationException("auditoria caida") },
            UserId.New());

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(context));

        Assert.False(context.HasSucceeded);
    }

    private sealed class GateCurrentUser : ICurrentUser
    {
        public UserId? UserId { get; init; }

        public SecurityVersionClaim SecurityVersion { get; init; } = SecurityVersionClaim.ForVersion(0);
    }

    private sealed class GateRecorder : ISecurityEventRecorder
    {
        public List<SecurityEventDraft> Drafts { get; } = [];

        public Exception? Failure { get; init; }

        public Task RecordAsync(SecurityEventDraft draft, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Drafts.Add(draft);
            return Task.CompletedTask;
        }
    }

    // --- Traducción de la respuesta ---

    [Fact]
    public async Task ResultHandler_AnswersWith401_WhenTheAccountIsNotActive()
    {
        var authentication = new RecordingAuthenticationService();
        HttpContext context = CreateHttpContext(authentication);
        PolicyAuthorizationResult result = PolicyAuthorizationResult.Forbid(
            AuthorizationFailure.Failed(
                [new AuthorizationFailureReason(handler: null!, "Lyria.AccountNotActive")]));

        await new LyriaAuthorizationMiddlewareResultHandler().HandleAsync(
            _ => Task.CompletedTask, context, new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), result);

        Assert.Equal(1, authentication.Challenges);
        Assert.Equal(0, authentication.Forbids);
    }

    [Fact]
    public async Task ResultHandler_KeepsTheDefaultForbid_ForAnOrdinaryDenial()
    {
        var authentication = new RecordingAuthenticationService();
        HttpContext context = CreateHttpContext(authentication);
        PolicyAuthorizationResult result = PolicyAuthorizationResult.Forbid(
            AuthorizationFailure.Failed([new AuthorizationFailureReason(handler: null!, "otro")]));

        await new LyriaAuthorizationMiddlewareResultHandler().HandleAsync(
            _ => Task.CompletedTask, context, new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), result);

        Assert.Equal(0, authentication.Challenges);
        Assert.Equal(1, authentication.Forbids);
    }

    [Fact]
    public async Task ResultHandler_ContinuesThePipeline_WhenAuthorizationSucceeds()
    {
        var authentication = new RecordingAuthenticationService();
        HttpContext context = CreateHttpContext(authentication);
        bool continued = false;

        await new LyriaAuthorizationMiddlewareResultHandler().HandleAsync(
            _ =>
            {
                continued = true;
                return Task.CompletedTask;
            },
            context,
            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
            PolicyAuthorizationResult.Success());

        Assert.True(continued);
        Assert.Equal(0, authentication.Challenges + authentication.Forbids);
    }

    [Fact]
    public void AuthorizationErrors_TranslateTo403And500AndTheExistingUnauthorizedTo401()
    {
        AssertProblem(
            Result.Failure(AuthorizationErrors.Forbidden()),
            StatusCodes.Status403Forbidden, "Authorization.Forbidden", "Acceso denegado");
        AssertProblem(
            Result.Failure(AuthorizationErrors.EvaluationFailed()),
            StatusCodes.Status500InternalServerError, "Authorization.EvaluationFailed",
            "Error interno del servidor");
        AssertProblem(
            Result.Failure(Lyria.Application.Features.Authentication.AuthenticationErrors.NotAuthenticated()),
            StatusCodes.Status401Unauthorized, "Authentication.NotAuthenticated", "No autenticado");
    }

    private static void AssertProblem(Result result, int status, string code, string title)
    {
        IActionResult action = result.ToProblemResult();
        var objectResult = Assert.IsType<ObjectResult>(action);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);

        Assert.Equal(status, objectResult.StatusCode);
        Assert.Equal(status, problem.Status);
        Assert.Equal(title, problem.Title);
        Assert.Equal(code, problem.Extensions["code"]);
    }

    private static DefaultHttpContext CreateHttpContext(IAuthenticationService authentication)
    {
        var services = new ServiceCollection();
        services.AddSingleton(authentication);

        return new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
    }

    // --- Dobles ---

    private sealed class FixedEvaluator(AuthorizationOutcome outcome) : IPermissionEvaluator
    {
        public int Calls { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public Exception? Failure { get; init; }

        public ValueTask<AuthorizationOutcome> EvaluateAccessAsync(
            string permissionCode, CancellationToken cancellationToken)
        {
            Calls++;
            LastToken = cancellationToken;

            if (Failure is not null)
            {
                throw Failure;
            }

            return new ValueTask<AuthorizationOutcome>(outcome);
        }

        public ValueTask<AuthorizationOutcome> EvaluateAsync(
            AccessRequirement required, CancellationToken cancellationToken) =>
            new(outcome);
    }

    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        public int Challenges { get; private set; }

        public int Forbids { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            Challenges++;
            return Task.CompletedTask;
        }

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            Forbids++;
            return Task.CompletedTask;
        }

        public Task SignInAsync(
            HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;
    }
}
