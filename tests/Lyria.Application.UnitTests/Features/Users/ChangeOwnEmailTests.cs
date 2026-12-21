using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Users.ChangeOwnEmail;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Users;

public sealed class ChangeOwnEmailTests
{
    private const string CurrentPassword = "Actual-1234";
    private const string OldEmail = "ana@example.com";
    private const string NewEmail = "nueva@example.com";
    private const string Code = "482731";

    private static readonly DateTimeOffset UtcNow = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeUserRepository _users = new();
    private readonly FakePasswordHasher _passwordHasher = new();
    private readonly FakeEmailChangeRequestRepository _requests = new();
    private readonly FakeEmailChangeWriter _writer = new();
    private readonly FakeEmailVerificationCodeGenerator _generator = new() { FixedCode = Code };
    private readonly FakeEmailVerificationCodeHasher _codeHasher = new();
    private readonly FakeEmailChangeDefaults _defaults = new();
    private readonly FakeEmailSender _sender = new();
    private readonly RecordingSecurityEventRecorder _recorder = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly FixedTimeProvider _time = new(UtcNow);
    private AuthorizationOutcome _evaluation = AuthorizationOutcome.Allowed;

    private User SeedUser(int signedInWithVersion = 0)
    {
        var user = User.Create(UserId.New(), "Ana", "Mora", OldEmail, _passwordHasher.Hash(CurrentPassword), null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);
        _users.Seed(user);
        _currentUser.UserId = user.Id;
        _currentUser.SecurityVersion = SecurityVersionClaim.ForVersion(signedInWithVersion);

        return user;
    }

    private readonly List<string> _logs = [];

    private sealed class CapturingLogger<T>(List<string> sink) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Add(formatter(state, exception) + exception);
    }

    private RequestOwnEmailChangeCommandHandler CreateRequestHandler() =>
        new(_currentUser, new FixedPermissionEvaluator(_evaluation), _users, _passwordHasher, _writer,
            _generator, _codeHasher, _defaults, _sender, _recorder, _time,
            new CapturingLogger<RequestOwnEmailChangeCommandHandler>(_logs));

    private ConfirmOwnEmailChangeCommandHandler CreateConfirmHandler() =>
        new(_currentUser, new FixedPermissionEvaluator(_evaluation), _users, _requests, _writer, _codeHasher, _defaults,
            _sender, _recorder, _time, new CapturingLogger<ConfirmOwnEmailChangeCommandHandler>(_logs));

    private ValueTask<Result<OwnEmailChangeRequestedResponse>> Request(
        string password = CurrentPassword, string email = NewEmail, CancellationToken? token = null) =>
        CreateRequestHandler().Handle(new RequestOwnEmailChangeCommand(password, email), token ?? Token);

    private ValueTask<Result> Confirm(string code = Code, CancellationToken? token = null) =>
        CreateConfirmHandler().Handle(new ConfirmOwnEmailChangeCommand(code), token ?? Token);

    private EmailChangeRequest SeedRequest(
        User user,
        string newEmail = NewEmail,
        string code = Code,
        int version = 0,
        DateTime? createdAtUtc = null,
        UserId? boundTo = null)
    {
        DateTime created = createdAtUtc ?? UtcNow.UtcDateTime.AddMinutes(-1);
        var requestId = EmailChangeRequestId.New();
        var request = EmailChangeRequest.Create(
            requestId,
            user.Id,
            newEmail,
            _codeHasher.ComputeHash(EmailChangeBinding.Bind(boundTo ?? user.Id, requestId, newEmail, code)),
            version,
            created,
            created.AddMinutes(15));
        _requests.Seed(request);

        return request;
    }

    // --- Solicitud: camino correcto ---

    [Fact]
    public async Task ARequest_StoresOnlyTheBoundHash_SendsTheCodeToTheNewEmail_AndLeavesTheCurrentEmailUntouched()
    {
        User user = SeedUser(signedInWithVersion: 3);

        Result<OwnEmailChangeRequestedResponse> result = await Request(email: "  NUEVA@Example.com ");

        Assert.True(result.IsSuccess);
        Assert.Equal(UtcNow.UtcDateTime.AddMinutes(15), result.Value.ExpiresAtUtc);
        Assert.Equal(1, _writer.RequestCalls);
        Assert.Equal(3, _writer.ExpectedSecurityVersion);
        EmailChangeRequest created = _writer.CreatedRequest!;
        Assert.Equal(NewEmail, created.NewEmail);
        Assert.Equal(3, created.SecurityVersion);
        Assert.Equal(_codeHasher.ComputeHash(EmailChangeBinding.Bind(user.Id, created.Id, NewEmail, Code)), created.CodeHash);
        Assert.DoesNotContain(Code, created.CodeHash, StringComparison.Ordinal);

        FakeEmailSender.SentEmail sent = Assert.Single(_sender.ChangeCodes);
        Assert.Equal(NewEmail, sent.RecipientEmail);
        Assert.Equal(Code, sent.VerificationCode);
        Assert.Empty(_sender.SentEmails);
        Assert.Equal(OldEmail, user.Email);
        Assert.True(user.IsEmailVerified);
    }

    [Fact]
    public async Task TheResponseNeverContainsTheCode()
    {
        SeedUser();

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.DoesNotContain(Code, result.Value.ToString(), StringComparison.Ordinal);
        Assert.Equal(["ExpiresAtUtc"], typeof(OwnEmailChangeRequestedResponse).GetProperties().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task ACommand_CarriesNoUserIdentifier()
    {
        await Task.CompletedTask;

        Assert.Equal(
            ["CurrentPassword", "NewEmail"],
            typeof(RequestOwnEmailChangeCommand).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Code"], typeof(ConfirmOwnEmailChangeCommand).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToArray());
    }

    // --- Solicitud: identidad y autenticidad ---

    [Fact]
    public async Task WithoutIdentityOrWithARejectedVersion_TheRequestIsNotAuthenticated_AndNothingIsVerifiedWrittenOrSent()
    {
        SeedUser();
        _currentUser.UserId = null;
        Assert.Equal("Authentication.NotAuthenticated", (await Request()).Error.Code);

        SeedUser();
        _currentUser.SecurityVersion = SecurityVersionClaim.Rejected;
        Assert.Equal("Authentication.NotAuthenticated", (await Request()).Error.Code);

        Assert.Empty(_passwordHasher.VerifiedHashes);
        Assert.Equal(0, _writer.RequestCalls);
        Assert.Empty(_sender.ChangeCodes);
    }

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task IfTheEngineDoesNotAllow_TheRequestIsNotAuthenticated(AuthorizationOutcome outcome)
    {
        SeedUser();
        _evaluation = outcome;

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Empty(_passwordHasher.VerifiedHashes);
        Assert.Equal(0, _writer.RequestCalls);
    }

    [Fact]
    public async Task AWrongCurrentPassword_Fails_RecordsADenialWithoutSecrets_AndNothingIsWrittenOrSent()
    {
        User user = SeedUser();

        Result<OwnEmailChangeRequestedResponse> result = await Request(password: "No-es-la-actual-1");

        Assert.Equal("Users.CurrentPasswordIncorrect", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(0, _writer.RequestCalls);
        Assert.Empty(_sender.ChangeCodes);

        SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(SecurityEventTypes.EmailChangeRequested, draft.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal(user.Id, draft.ActorUserId);
        Assert.Equal("InvalidCurrentPassword", draft.Code);
        Assert.Null(draft.Detail);
    }

    // --- Solicitud: correo nuevo ---

    [Theory]
    [InlineData("ana@example.com")]
    [InlineData("  ANA@Example.COM ")]
    public async Task ANewEmailEqualToTheCurrentOne_IsRejected(string same)
    {
        SeedUser();

        Result<OwnEmailChangeRequestedResponse> result = await Request(email: same);

        Assert.Equal("Users.NewEmailMustDiffer", result.Error.Code);
        Assert.Equal(0, _writer.RequestCalls);
    }

    [Fact]
    public async Task ANewEmailAlreadyUsedByAnotherAccount_IsAConflict_AndNothingIsWrittenOrSent()
    {
        SeedUser();
        _users.Seed(User.Create(UserId.New(), "Otro", "Usuario", NewEmail, "hash", null, null, null));

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.Equal("Users.EmailAlreadyExists", result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(0, _writer.RequestCalls);
        Assert.Empty(_sender.ChangeCodes);
    }

    // --- Solicitud: límites persistidos (los evalúa el escritor dentro de la transacción; ver EmailChangeWriterTests) ---

    [Fact]
    public async Task IfTheWriterReportsRateLimited_TheResultIs429Semantics_AndNeitherTheCodeNorTheNoticeIsSent()
    {
        SeedUser();
        _writer.RequestOutcome = EmailChangeRequestOutcome.RateLimited;

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.Equal("Users.EmailChangeTooManyRequests", result.Error.Code);
        Assert.Equal(ErrorType.TooManyRequests, result.Error.Type);
        Assert.Equal(1, _writer.RequestCalls);
        Assert.Empty(_sender.ChangeCodes);
        Assert.Empty(_sender.RequestNotices);
    }

    // --- Solicitud: aviso preventivo al correo anterior ---

    [Fact]
    public async Task ARequest_NotifiesTheCurrentAddressBeforeTheCode_WithoutTheCodeNorTheFullNewAddress()
    {
        SeedUser();

        Assert.True((await Request()).IsSuccess);

        FakeEmailSender.SentNotice notice = Assert.Single(_sender.RequestNotices);
        Assert.Equal(OldEmail, notice.RecipientEmail);
        Assert.Equal(EmailChangeBinding.Mask(NewEmail), notice.MaskedNewEmail);
        Assert.DoesNotContain(Code, notice.MaskedNewEmail, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, notice.MaskedNewEmail, StringComparison.Ordinal);
        Assert.Equal(["requested-notice", "code"], _sender.Order);
        Assert.Single(_sender.ChangeCodes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IfThePreventiveNoticeFailsOrIsCancelled_TheRequestStillSucceedsAndTheCodeIsSent(bool cancelled)
    {
        SeedUser();
        _sender.RequestNoticeFailureToThrow = cancelled ? new OperationCanceledException() : new InvalidOperationException("smtp");

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.True(result.IsSuccess);
        Assert.Single(_sender.ChangeCodes);
        Assert.Empty(_sender.RequestNotices);
    }

    [Fact]
    public async Task IfTheCodeCannotBeSent_ThePreventiveNoticeWasStillSent_BecauseARequestExists()
    {
        SeedUser();
        _sender.FailureToThrow = new InvalidOperationException("smtp");

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.Equal("Users.EmailChangeDeliveryFailed", result.Error.Code);
        Assert.Single(_sender.RequestNotices);
    }

    // --- Solicitud: concurrencia, envío y cancelación ---

    [Fact]
    public async Task IfTheWriterReportsSuperseded_TheResultIsAConflict_AndNothingIsSent()
    {
        SeedUser();
        _writer.RequestOutcome = EmailChangeRequestOutcome.Superseded;

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.Equal("Users.EmailChangeConflict", result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Empty(_sender.ChangeCodes);
    }

    [Fact]
    public async Task IfTheInitialSendFails_TheResultSaysTheCodeWasNotSent_AndNeverClaimsASuccess()
    {
        SeedUser();
        _sender.FailureToThrow = new InvalidOperationException("smtp://usuario:clave@servidor");

        Result<OwnEmailChangeRequestedResponse> result = await Request();

        Assert.True(result.IsFailure);
        Assert.Equal("Users.EmailChangeDeliveryFailed", result.Error.Code);
        Assert.Equal(ErrorType.Unavailable, result.Error.Type);
        Assert.DoesNotContain("smtp", result.Error.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _writer.RequestCalls);
    }

    [Fact]
    public async Task AWriterFailure_PropagatesFailClosed_AndNothingIsSent()
    {
        SeedUser();
        _writer.FailureToThrow = new InvalidOperationException("Server=interno;Password=secreto");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Request());

        Assert.Empty(_sender.ChangeCodes);
    }

    [Fact]
    public async Task TheCancellationToken_ReachesTheWriter_OnRequestAndConfirm()
    {
        User user = SeedUser();
        using var source = new CancellationTokenSource();

        await Request(token: source.Token);
        Assert.Equal(source.Token, _writer.ReceivedToken);

        SeedRequest(user);
        using var other = new CancellationTokenSource();
        await Confirm(token: other.Token);
        Assert.Equal(other.Token, _writer.ReceivedToken);
    }

    // --- Confirmación: camino correcto ---

    [Fact]
    public async Task AValidConfirmation_CallsTheWriterWithTheTokenVersion_AndNotifiesTheOldAddressWithAMaskedNewOne()
    {
        User user = SeedUser(signedInWithVersion: 2);
        SeedRequest(user, version: 2);

        Result result = await Confirm();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.ConfirmCalls);
        Assert.Equal(2, _writer.ExpectedSecurityVersion);
        Assert.Equal(0, _writer.FailedAttemptCalls);

        FakeEmailSender.SentNotice notice = Assert.Single(_sender.Notices);
        Assert.Equal(OldEmail, notice.RecipientEmail);
        Assert.Equal("n***@example.com", notice.MaskedNewEmail);
        Assert.DoesNotContain("nueva", notice.MaskedNewEmail, StringComparison.Ordinal);
        Assert.Empty(_sender.ChangeCodes);
    }

    [Fact]
    public async Task TheHandlerDoesNotModifyTheUser_ThePersistenceIsTheWritersOnly()
    {
        User user = SeedUser();
        SeedRequest(user);

        await Confirm();

        Assert.Equal(OldEmail, user.Email);
        Assert.Equal(0, _users.SaveChangesCallCount);
    }

    [Fact]
    public async Task IfTheNoticeToThePreviousAddressFails_TheConfirmationIsStillASuccess()
    {
        User user = SeedUser();
        SeedRequest(user);
        _sender.NoticeFailureToThrow = new InvalidOperationException("Server=interno;Password=secreto");

        Result result = await Confirm();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task IfTheNoticeIsCancelledAfterTheCommit_TheConfirmationIsStillASuccess_TheChangeIsAlreadyEffective()
    {
        User user = SeedUser();
        SeedRequest(user);
        _sender.NoticeFailureToThrow = new OperationCanceledException("cancelado");

        Result result = await Confirm();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task IfTheClientCancelsWhileTheCodeIsBeingSent_TheCancellationPropagates_AndTheRequestStaysRegisteredWithoutAClaimOfSuccess()
    {
        SeedUser();
        _sender.FailureToThrow = new OperationCanceledException("cancelado");

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await Request());

        Assert.Equal(1, _writer.RequestCalls);
    }

    // --- Confirmación: rechazos ---

    [Fact]
    public async Task WithoutIdentity_OrWithARejectedVersion_OrWithoutEngineApproval_TheConfirmationIsNotAuthenticated()
    {
        SeedUser();
        _currentUser.UserId = null;
        Assert.Equal("Authentication.NotAuthenticated", (await Confirm()).Error.Code);

        SeedUser();
        _currentUser.SecurityVersion = SecurityVersionClaim.Rejected;
        Assert.Equal("Authentication.NotAuthenticated", (await Confirm()).Error.Code);

        SeedUser();
        _evaluation = AuthorizationOutcome.Denied;
        Assert.Equal("Authentication.NotAuthenticated", (await Confirm()).Error.Code);

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    private static void AssertInvalidCode(Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal("Users.EmailChangeCodeInvalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public async Task WithoutAPendingRequest_TheConfirmationIsTheGenericInvalidCode_AndCountsNoAttempt()
    {
        SeedUser();

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    [Fact]
    public async Task AWrongCode_IsTheGenericInvalidCode_CountsAPersistentAttempt_AndRecordsADenialWithoutTheCode()
    {
        User user = SeedUser();
        SeedRequest(user);

        Result result = await Confirm(code: "000000");

        AssertInvalidCode(result);
        Assert.Equal(1, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);

        SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(SecurityEventTypes.EmailChanged, draft.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal("InvalidCode", draft.Code);
        Assert.Null(draft.Detail);
        Assert.Empty(_sender.Notices);
    }

    [Fact]
    public async Task ACodeBoundToAnotherUser_DoesNotRedeemTheRequest_EvenIfItIsTheSameSixDigits()
    {
        User user = SeedUser();
        SeedRequest(user, boundTo: UserId.New());

        AssertInvalidCode(await Confirm());

        Assert.Equal(1, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task AnExpiredRequest_IsTheGenericInvalidCode_AndCountsNoAttempt()
    {
        User user = SeedUser();
        SeedRequest(user, createdAtUtc: UtcNow.UtcDateTime.AddMinutes(-16));

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task ARequestWithExhaustedAttempts_IsTheGenericInvalidCode_EvenWithTheRightCode()
    {
        User user = SeedUser();
        EmailChangeRequest request = SeedRequest(user);

        for (int i = 0; i < _defaults.MaximumFailedAttempts; i++)
        {
            request.RegisterFailedAttempt();
        }

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    public async Task ARequestIssuedUnderAnotherSecurityVersion_IsNotRedeemable_EvenWithTheRightCode(int tokenVersion, int requestVersion)
    {
        User user = SeedUser(signedInWithVersion: tokenVersion);
        SeedRequest(user, version: requestVersion);

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    [Fact]
    public async Task ARevokedOrUsedRequest_IsNotRedeemable()
    {
        User user = SeedUser();
        EmailChangeRequest revoked = SeedRequest(user);
        revoked.Revoke(UtcNow.UtcDateTime);

        AssertInvalidCode(await Confirm());
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    // --- Confirmación: resultados del escritor ---

    [Theory]
    [InlineData(EmailChangeConfirmationOutcome.EmailTaken, "Users.EmailAlreadyExists", ErrorType.Conflict)]
    [InlineData(EmailChangeConfirmationOutcome.Superseded, "Users.EmailChangeConflict", ErrorType.Conflict)]
    [InlineData(EmailChangeConfirmationOutcome.RequestNoLongerValid, "Users.EmailChangeCodeInvalid", ErrorType.Validation)]
    public async Task WhenTheWriterDoesNotConfirm_TheResultMapsTheOutcome_AndNoNoticeIsSent(
        EmailChangeConfirmationOutcome outcome, string code, ErrorType type)
    {
        User user = SeedUser();
        SeedRequest(user);
        _writer.ConfirmOutcome = outcome;

        Result result = await Confirm();

        Assert.Equal(code, result.Error.Code);
        Assert.Equal(type, result.Error.Type);
        Assert.Empty(_sender.Notices);
    }

    [Fact]
    public async Task AWriterFailureOnConfirm_PropagatesFailClosed_AndNoNoticeIsSent()
    {
        User user = SeedUser();
        SeedRequest(user);
        _writer.FailureToThrow = new InvalidOperationException("Server=interno;Password=secreto");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Confirm());

        Assert.Empty(_sender.Notices);
    }

    // --- Ausencia de secretos en los registros ---

    [Fact]
    public async Task TheLogs_NeverContainCodesPasswordsHashesOrAddresses_InAnyPath()
    {
        User user = SeedUser();

        // Solicitud correcta, contraseña incorrecta, envío fallido, confirmación errónea y correcta, aviso fallido.
        await Request();
        await Request(password: "Incorrecta-999");
        _sender.FailureToThrow = new InvalidOperationException("fallo del proveedor");
        _requests.Requests.Clear();
        await Request();
        _sender.FailureToThrow = null;
        SeedRequest(user);
        await Confirm(code: "000000");
        _sender.NoticeFailureToThrow = new InvalidOperationException("fallo del proveedor");
        await Confirm();

        Assert.NotEmpty(_logs);
        string everything = string.Concat(_logs);

        foreach (string secret in new[] { Code, "000000", CurrentPassword, "Incorrecta-999", "hashed_", NewEmail, OldEmail })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
        }
    }

    // --- Validación de entrada ---

    [Theory]
    [InlineData("", "nuevo@example.com", false)]
    [InlineData("Actual-1234", "", false)]
    [InlineData("Actual-1234", "no-es-un-correo", false)]
    [InlineData("Actual-1234", "nuevo@example.com", true)]
    public void TheRequestValidator_AppliesTheEmailAndPasswordRules(string password, string email, bool valid)
    {
        var validator = new RequestOwnEmailChangeCommandValidator();

        Assert.Equal(valid, validator.Validate(new RequestOwnEmailChangeCommand(password, email)).IsValid);
    }

    [Fact]
    public void TheRequestValidator_RejectsAnEmailLongerThanTheLimit_AndAPasswordLongerThanTheRegistrationLimit()
    {
        var validator = new RequestOwnEmailChangeCommandValidator();
        string longEmail = new string('a', 250) + "@x.com";

        Assert.False(validator.Validate(new RequestOwnEmailChangeCommand(CurrentPassword, longEmail)).IsValid);
        Assert.False(validator.Validate(new RequestOwnEmailChangeCommand(new string('a', 129), NewEmail)).IsValid);
    }

    [Theory]
    [InlineData("482731", true)]
    [InlineData("000000", true)]
    [InlineData("", false)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("12 345", false)]
    public void TheConfirmValidator_RequiresExactlySixDigits(string code, bool valid)
    {
        var validator = new ConfirmOwnEmailChangeCommandValidator();

        Assert.Equal(valid, validator.Validate(new ConfirmOwnEmailChangeCommand(code)).IsValid);
    }
}
