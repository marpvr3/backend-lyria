using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Users;
using Lyria.Application.Features.Users.ChangeOwnPassword;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Users;

public sealed class ChangeOwnPasswordTests
{
    private const string CurrentPassword = "Actual-1234";
    private const string NewPassword = "Nueva-5678";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeUserRepository _users = new();
    private readonly FakePasswordHasher _hasher = new();
    private readonly FakePasswordChangeWriter _writer = new();
    private readonly RecordingSecurityEventRecorder _recorder = new();
    private readonly FakeCurrentUser _currentUser = new();
    private AuthorizationOutcome _evaluation = AuthorizationOutcome.Allowed;

    private User SeedUser(int signedInWithVersion = 0)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", "ana@example.com", _hasher.Hash(CurrentPassword), null, null, null);
        _users.Seed(user);
        _currentUser.UserId = user.Id;
        _currentUser.SecurityVersion = SecurityVersionClaim.ForVersion(signedInWithVersion);

        return user;
    }

    private ChangeOwnPasswordCommandHandler CreateHandler(FixedPermissionEvaluator? evaluator = null) =>
        new(_currentUser, evaluator ?? new FixedPermissionEvaluator(_evaluation), _users, _hasher, _writer, _recorder);

    private ValueTask<Result> Run(string current = CurrentPassword, string next = NewPassword, FixedPermissionEvaluator? evaluator = null) =>
        CreateHandler(evaluator).Handle(new ChangeOwnPasswordCommand(current, next), Token);

    // --- Camino correcto ---

    [Fact]
    public async Task AValidChange_HashesTheNewPassword_AndPassesTheTokenVersionAndTheVerifiedHashToTheWriter()
    {
        User user = SeedUser(signedInWithVersion: 3);
        string verifiedHash = user.PasswordHash;

        Result result = await Run();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.Calls);
        Assert.Same(user, _writer.User);
        Assert.Equal(_hasher.Hash(NewPassword), _writer.NewPasswordHash);
        Assert.Equal(3, _writer.ExpectedSecurityVersion);
        Assert.Equal(verifiedHash, _writer.HashAtTheTimeOfTheCall);
        Assert.DoesNotContain(NewPassword, _writer.NewPasswordHash!.Replace("hashed_" + NewPassword, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AValidChange_DoesNotTouchTheUserItself_TheWriterIsTheOnlyPathThatPersists()
    {
        User user = SeedUser();
        string before = user.PasswordHash;

        await Run();

        Assert.Equal(before, user.PasswordHash);
        Assert.Equal(0, _users.SaveChangesCallCount);
        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task ATokenWithoutSvInsideTheCompatibilityWindow_ExpectsVersionZero()
    {
        SeedUser();
        _currentUser.SecurityVersion = SecurityVersionClaim.LegacyAbsent;

        Assert.True((await Run()).IsSuccess);
        Assert.Equal(0, _writer.ExpectedSecurityVersion);
    }

    // --- Identidad y autenticidad ---

    [Fact]
    public async Task WithoutIdentity_TheResultIsNotAuthenticated_AndNothingIsVerifiedOrWritten()
    {
        SeedUser();
        _currentUser.UserId = null;

        Result result = await Run();

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(0, _writer.Calls);
        Assert.Empty(_hasher.VerifiedHashes);
    }

    [Fact]
    public async Task ARejectedSvClaim_IsNotAuthenticated_BeforeAnyPasswordIsVerified()
    {
        SeedUser();
        _currentUser.SecurityVersion = SecurityVersionClaim.Rejected;

        Result result = await Run();

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Empty(_hasher.VerifiedHashes);
        Assert.Equal(0, _writer.Calls);
    }

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task IfTheEngineDoesNotAllow_TheResultIsNotAuthenticated_NothingIsVerifiedOrWritten(AuthorizationOutcome outcome)
    {
        SeedUser();
        _evaluation = outcome;

        Result result = await Run();

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Empty(_hasher.VerifiedHashes);
        Assert.Equal(0, _writer.Calls);
        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task IfTheEngineFails_TheExceptionPropagates_AndNothingIsWritten()
    {
        SeedUser();
        var evaluator = new FixedPermissionEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("Server=interno;Password=secreto")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Run(evaluator: evaluator));

        Assert.Equal(0, _writer.Calls);
    }

    [Fact]
    public async Task AUserThatNoLongerExists_IsNotAuthenticated()
    {
        SeedUser();
        _currentUser.UserId = UserId.New();

        Result result = await Run();

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(0, _writer.Calls);
    }

    // --- Contraseña actual ---

    [Fact]
    public async Task AWrongCurrentPassword_Fails_RecordsADenialWithoutSecrets_AndNeverCallsTheWriter()
    {
        User user = SeedUser();

        Result result = await Run(current: "No-es-la-actual-1");

        Assert.Equal("Users.CurrentPasswordIncorrect", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(0, _writer.Calls);

        SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(SecurityEventTypes.PasswordChanged, draft.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal(user.Id, draft.ActorUserId);
        Assert.Equal("InvalidCurrentPassword", draft.Code);
        Assert.Null(draft.Detail);
    }

    // --- Nueva contraseña ---

    [Fact]
    public async Task ANewPasswordEqualToTheCurrentOne_IsRejected_AndNothingIsWritten()
    {
        SeedUser();

        Result result = await Run(next: CurrentPassword);

        Assert.Equal("Users.NewPasswordMustDiffer", result.Error.Code);
        Assert.Equal(0, _writer.Calls);
        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task APrefixOfTheCurrentPassword_IsTreatedAsEquivalentByTheHasherAndRejected()
    {
        SeedUser();

        // El doble verifica por prefijo: la candidata "Actual-12" «verifica» contra el hash actual.
        Result result = await Run(next: "Actual-12");

        Assert.Equal("Users.NewPasswordMustDiffer", result.Error.Code);
        Assert.Equal(0, _writer.Calls);
    }

    // --- Concurrencia: el escritor decide ---

    [Fact]
    public async Task IfTheWriterReportsSuperseded_TheResultIsAConflict_AndNoSessionIsAssumedInvalidated()
    {
        SeedUser();
        _writer.Outcome = PasswordChangeOutcome.Superseded;

        Result result = await Run();

        Assert.Equal("Users.PasswordChangeConflict", result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(1, _writer.Calls);
    }

    [Fact]
    public async Task AWriterFailure_PropagatesFailClosed_WithoutTranslatingItIntoSuccess()
    {
        SeedUser();
        _writer.FailureToThrow = new InvalidOperationException("Server=interno;Password=secreto");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Run());
    }

    [Fact]
    public async Task TheCancellationToken_ReachesTheWriter()
    {
        SeedUser();
        using var source = new CancellationTokenSource();

        await CreateHandler().Handle(new ChangeOwnPasswordCommand(CurrentPassword, NewPassword), source.Token);

        Assert.Equal(source.Token, _writer.ReceivedToken);
    }

    // --- Validación de entrada ---

    [Theory]
    [InlineData("", "Nueva-5678", false)]
    [InlineData("Actual-1234", "", false)]
    [InlineData("Actual-1234", "corta", false)]
    [InlineData("Actual-1234", "Nueva-5678", true)]
    public void TheValidator_AppliesTheRegistrationRulesToTheNewPassword(string current, string next, bool valid)
    {
        var validator = new ChangeOwnPasswordCommandValidator();

        Assert.Equal(valid, validator.Validate(new ChangeOwnPasswordCommand(current, next)).IsValid);
    }

    [Fact]
    public void TheValidator_RejectsPasswordsLongerThanTheRegistrationLimit()
    {
        var validator = new ChangeOwnPasswordCommandValidator();
        string tooLong = new('a', 129);

        Assert.False(validator.Validate(new ChangeOwnPasswordCommand(tooLong, NewPassword)).IsValid);
        Assert.False(validator.Validate(new ChangeOwnPasswordCommand(CurrentPassword, tooLong)).IsValid);
        Assert.True(validator.Validate(new ChangeOwnPasswordCommand(CurrentPassword, new string('a', 128))).IsValid);
    }

    [Fact]
    public void TheCommand_CarriesNoUserIdentifier_TheIdentityComesOnlyFromTheCurrentUser()
    {
        string[] properties = [.. typeof(ChangeOwnPasswordCommand).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(["CurrentPassword", "NewPassword"], properties);
    }
}
