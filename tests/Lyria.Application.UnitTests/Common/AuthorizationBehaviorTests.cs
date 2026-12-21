using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Mediator;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lyria.Application.UnitTests.Common;

public sealed class AuthorizationBehaviorTests
{
    private static readonly EstablishmentId EstablishmentA = EstablishmentId.New();
    private static readonly EstablishmentId EstablishmentB = EstablishmentId.New();
    private static readonly EstablishmentBranchId BranchOfA = EstablishmentBranchId.New();

    private readonly FakeAuthorizationReadService _reader = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly RecordingSecurityEventRecorder _recorder = new();
    private readonly RecordingLogger<AuthorizationBehavior<ProtectedQuery, Result<string>>> _logger = new();
    private readonly UserId _userId = UserId.New();

    public AuthorizationBehaviorTests()
    {
        _currentUser.UserId = _userId;
        _reader.AddBranch(BranchOfA, EstablishmentA);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private AuthorizationBehavior<ProtectedQuery, Result<string>> CreateBehavior(
        IPermissionEvaluator? evaluator = null) =>
        new(evaluator ?? new Lyria.Application.Common.Authorization.PermissionEvaluator(_currentUser, _reader), _recorder.CreateAudit(_currentUser), _logger);

    private static ProtectedQuery Query(params AccessRequirement[] requirements) => new(requirements);

    private sealed class HandlerProbe
    {
        public int Calls { get; private set; }

        public MessageHandlerDelegate<ProtectedQuery, Result<string>> Next =>
            (_, _) =>
            {
                Calls++;
                return new ValueTask<Result<string>>(Result.Success("ejecutado"));
            };
    }

    // --- Autorizado ---

    [Fact]
    public async Task WhenAuthorized_TheHandlerRunsExactlyOnce()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.True(result.IsSuccess);
        Assert.Equal("ejecutado", result.Value);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task OnTheOwnResource_TheHandlerRuns()
    {
        _reader.SetUser(_userId, true);
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(
                PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(_userId))),
            probe.Next,
            Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task OnAnotherUsersResource_TheHandlerDoesNotRun_AndTheResultIsForbidden()
    {
        _reader.SetUser(_userId, true);
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(
                PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(UserId.New()))),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    // --- Denegado ---

    [Fact]
    public async Task WhenDenied_TheHandlerDoesNotRun_AndTheErrorIsForbidden()
    {
        _reader.SetUser(
            _userId, true, FakeAuthorizationReadService.EstablishmentGrant(
                PermissionCodes.EstablishmentsUpdate, EstablishmentA));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(
                PermissionCodes.EstablishmentsUpdate,
                AuthorizationTarget.ForEstablishment(EstablishmentB))),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal("Authorization.Forbidden", result.Error.Code);
    }

    [Fact]
    public async Task OnABranchOfAnotherEstablishment_TheHandlerDoesNotRun()
    {
        _reader.SetUser(
            _userId, true, FakeAuthorizationReadService.EstablishmentGrant(
                PermissionCodes.BranchesUpdate, EstablishmentB));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(
                PermissionCodes.BranchesUpdate, AuthorizationTarget.ForBranch(BranchOfA))),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    [Fact]
    public async Task WithoutRequirements_NothingIsAuthorized()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(Query(), probe.Next, Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    [Fact]
    public async Task AnUnknownPermission_IsDenied()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant("unknown:code"));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement("unknown:code", AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    // --- Cualquiera de los permisos declarados ---

    [Fact]
    public async Task WithAlternatives_SatisfyingAnyOneAuthorizes()
    {
        _reader.SetUser(
            _userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(
                new AccessRequirement(
                    PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(UserId.New())),
                new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task WithAlternatives_SatisfyingNoneDenies()
    {
        _reader.SetUser(_userId, true);
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(
                new AccessRequirement(
                    PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(UserId.New())),
                new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    // --- No autenticado ---

    [Fact]
    public async Task WithoutIdentity_TheHandlerDoesNotRun_AndTheErrorIsUnauthorized()
    {
        _currentUser.UserId = null;
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
    }

    [Fact]
    public async Task WithAnInactiveAccount_TheHandlerDoesNotRun_AndTheErrorIsUnauthorized()
    {
        _reader.SetUser(
            _userId, false, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    // --- Falla cerrada ---

    [Fact]
    public async Task WhenTheEvaluatorFails_TheHandlerDoesNotRun_AndTheErrorIsAGenericFailure()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        _reader.GrantFailure = new InvalidOperationException(
            "Server=interno;Password=secreto;detalle-de-infraestructura");
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Failure, result.Error.Type);
        Assert.Equal("Authorization.EvaluationFailed", result.Error.Code);
        Assert.DoesNotContain("secreto", result.Error.Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Server", result.Error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WhenTheEvaluatorFails_TheFailureIsLoggedWithoutTheRequestData()
    {
        _reader.GrantFailure = new InvalidOperationException("fallo");

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        RecordedLog entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        // Se registra el tipo de la excepción, nunca el objeto ni su mensaje.
        Assert.Null(entry.Exception);
        Assert.Contains(nameof(InvalidOperationException), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("fallo", entry.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ProtectedQuery), entry.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Server=tcp:db.interno.example,1433;Database=Lyria;User Id=lyria_app;Password=Cl4v3-S1nt3t1c4!;")]
    [InlineData("Login failed for user 'sa' con la contrasena Cl4v3-S1nt3t1c4!")]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ4In0.firma-sintetica")]
    [InlineData("SmtpPassword=app-password-sintetica;Host=smtp.example.com")]
    public async Task AnExceptionWithSyntheticSecrets_NeverReachesTheLogs(string secret)
    {
        _reader.GrantFailure = new InvalidOperationException(secret, new TimeoutException(secret));

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        RecordedLog entry = Assert.Single(_logger.Entries);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Cl4v3", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Server=", entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("eyJ", entry.Message, StringComparison.Ordinal);
        // La capacidad de diagnóstico se conserva: tipos de la cadena de excepciones.
        Assert.Contains("InvalidOperationException>TimeoutException", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADatabaseException_LogsItsNumericCode_ButNeverItsMessage()
    {
        _reader.GrantFailure = new FakeDatabaseException("Cannot open server with Password=Cl4v3-S1nt3t1c4!", 4060);

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        RecordedLog entry = Assert.Single(_logger.Entries);
        Assert.Contains("4060", entry.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(FakeDatabaseException), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Cl4v3", entry.Message, StringComparison.Ordinal);
        Assert.Null(entry.Exception);
    }

    private sealed class FakeDatabaseException(string message, int code) : System.Data.Common.DbException(message, code);

    [Fact]
    public async Task WhenTheEvaluatorThrowsFromAnyOfTheAlternatives_TheHandlerDoesNotRun()
    {
        var throwing = new ThrowingEvaluator();
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior(throwing).Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.Equal(0, probe.Calls);
        Assert.Equal(ErrorType.Failure, result.Error.Type);
    }

    [Fact]
    public async Task WhenTheRequestIsCanceled_TheCancellationPropagates_AndTheHandlerDoesNotRun()
    {
        _reader.GrantFailure = new OperationCanceledException();
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var probe = new HandlerProbe();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await CreateBehavior().Handle(
                Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
                probe.Next,
                source.Token));

        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task TheCancellationToken_ReachesTheEvaluator_AndTheHandler()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        using var source = new CancellationTokenSource();
        CancellationToken received = default;

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            (_, token) =>
            {
                received = token;
                return new ValueTask<Result<string>>(Result.Success("ok"));
            },
            source.Token);

        Assert.Equal(source.Token, Assert.Single(_reader.GrantTokens));
        Assert.Equal(source.Token, received);
    }

    // --- Mensajes sin autorización y tipos de respuesta ---

    [Fact]
    public async Task AMessageThatIsNotProtected_PassesThroughWithoutEvaluating()
    {
        var evaluator = new ThrowingEvaluator();
        var behavior = new AuthorizationBehavior<UnprotectedQuery, Result<string>>(
            evaluator, new RecordingSecurityEventRecorder().CreateAudit(new FakeCurrentUser()), new RecordingLogger<AuthorizationBehavior<UnprotectedQuery, Result<string>>>());
        int calls = 0;

        Result<string> result = await behavior.Handle(
            new UnprotectedQuery(),
            (_, _) =>
            {
                calls++;
                return new ValueTask<Result<string>>(Result.Success("ok"));
            },
            Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, calls);
        Assert.Equal(0, evaluator.Calls);
    }

    [Fact]
    public async Task ACommandWithoutValue_IsDeniedWithAResult()
    {
        var behavior = new AuthorizationBehavior<ProtectedCommand, Result>(
            new FixedEvaluator(AuthorizationOutcome.Denied), new RecordingSecurityEventRecorder().CreateAudit(new FakeCurrentUser()),
            new RecordingLogger<AuthorizationBehavior<ProtectedCommand, Result>>());
        int calls = 0;

        Result result = await behavior.Handle(
            new ProtectedCommand(),
            (_, _) =>
            {
                calls++;
                return new ValueTask<Result>(Result.Success());
            },
            Token);

        Assert.Equal(0, calls);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
    }

    [Fact]
    public async Task AProtectedMessageThatDoesNotReturnAResult_IsNeverExecuted()
    {
        var behavior = new AuthorizationBehavior<ProtectedRawQuery, string>(
            new FixedEvaluator(AuthorizationOutcome.Denied), new RecordingSecurityEventRecorder().CreateAudit(new FakeCurrentUser()),
            new RecordingLogger<AuthorizationBehavior<ProtectedRawQuery, string>>());
        int calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await behavior.Handle(
                new ProtectedRawQuery(),
                (_, _) =>
                {
                    calls++;
                    return new ValueTask<string>("ok");
                },
                Token));

        Assert.Equal(0, calls);
    }

    // --- Mensajes y dobles de prueba ---

    // --- Auditoría de denegaciones y fallos ---

    [Fact]
    public async Task ADenial_OfAnAuthenticatedActor_IsRecordedAsDenied_WithTheRequiredCode()
    {
        _reader.SetUser(_userId, true);
        var probe = new HandlerProbe();

        Result<string> result = await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            probe.Next,
            Token);

        Assert.True(result.IsFailure);
        Lyria.Application.Common.Authorization.SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(Lyria.Domain.SecurityEvents.SecurityEventTypes.AccessDenied, draft.EventType);
        Assert.Equal(Lyria.Domain.SecurityEvents.SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal(_userId, draft.ActorUserId);
        Assert.Equal(PermissionCodes.AdminManageUsers, draft.Code);
    }

    [Fact]
    public async Task AnUnauthenticatedRequest_IsNotRecorded()
    {
        _currentUser.UserId = null;

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task AnEvaluatorFailure_IsRecordedAsFailed_AndTheResponseStaysAGenericFailure()
    {
        Result<string> result = await CreateBehavior(new ThrowingEvaluator()).Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        Assert.Equal("Authorization.EvaluationFailed", result.Error.Code);
        Lyria.Application.Common.Authorization.SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(Lyria.Domain.SecurityEvents.SecurityEventOutcome.Failed, draft.Outcome);
        Assert.Null(draft.Detail);
    }

    [Fact]
    public async Task ASuccessfulAuthorization_RecordsNothing_TheSuccessEventBelongsToTheOperation()
    {
        _reader.SetUser(_userId, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));

        await CreateBehavior().Handle(
            Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
            new HandlerProbe().Next,
            Token);

        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task RepeatedDenials_AreLimitedPerActorAndType()
    {
        _reader.SetUser(_userId, true);
        AuthorizationBehavior<ProtectedQuery, Result<string>> behavior = CreateBehavior();

        for (int attempt = 0; attempt < Lyria.Application.Common.Authorization.SecurityEventThrottle.MaxEventsPerWindow + 7; attempt++)
        {
            await behavior.Handle(
                Query(new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)),
                new HandlerProbe().Next,
                Token);
        }

        Assert.Equal(
            Lyria.Application.Common.Authorization.SecurityEventThrottle.MaxEventsPerWindow,
            _recorder.Drafts.Count);
    }

    private sealed record ProtectedQuery(IReadOnlyList<AccessRequirement> AccessRequirements)
        : Lyria.Application.Abstractions.Messaging.IQuery<Result<string>>, IAuthorizedRequest;

    private sealed record UnprotectedQuery : Lyria.Application.Abstractions.Messaging.IQuery<Result<string>>;

    private sealed record ProtectedCommand : Lyria.Application.Abstractions.Messaging.ICommand, IAuthorizedRequest
    {
        public IReadOnlyList<AccessRequirement> AccessRequirements { get; } =
            [new(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)];
    }

    private sealed record ProtectedRawQuery : Mediator.IQuery<string>, IAuthorizedRequest
    {
        public IReadOnlyList<AccessRequirement> AccessRequirements { get; } =
            [new(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global)];
    }

    private sealed class FixedEvaluator(AuthorizationOutcome outcome) : IPermissionEvaluator
    {
        public ValueTask<AuthorizationOutcome> EvaluateAccessAsync(
            string permissionCode, CancellationToken cancellationToken) => new(outcome);

        public ValueTask<AuthorizationOutcome> EvaluateAsync(
            AccessRequirement required, CancellationToken cancellationToken) => new(outcome);
    }

    private sealed class ThrowingEvaluator : IPermissionEvaluator
    {
        public int Calls { get; private set; }

        public ValueTask<AuthorizationOutcome> EvaluateAccessAsync(
            string permissionCode, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("fallo");
        }

        public ValueTask<AuthorizationOutcome> EvaluateAsync(
            AccessRequirement required, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("fallo");
        }
    }

    private sealed record RecordedLog(LogLevel Level, Exception? Exception, string Message);

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<RecordedLog> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add(new RecordedLog(logLevel, exception, formatter(state, exception)));
    }
}
