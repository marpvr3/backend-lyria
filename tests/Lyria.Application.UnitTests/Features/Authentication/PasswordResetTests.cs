using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication.PasswordReset;
using Lyria.Application.Features.Users.ChangeOwnEmail;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Lyria.Domain.Users.PasswordResets;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Authentication;

public sealed class PasswordResetTests
{
    private const string Email = "ana@example.com";
    private const string OldPassword = "Actual-1234";
    private const string NewPassword = "Nueva-Segura-5678";
    private const string Code = "482731";

    private static readonly DateTimeOffset UtcNow = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeUserRepository _users = new();
    private readonly FakePasswordHasher _passwordHasher = new();
    private readonly FakePasswordResetRequestRepository _requests = new();
    private readonly FakePasswordResetWriter _writer = new();
    private readonly FakeEmailVerificationCodeGenerator _generator = new() { FixedCode = Code };
    private readonly FakeEmailVerificationCodeHasher _codeHasher = new();
    private readonly FakePasswordResetDefaults _defaults = new();
    private readonly FakeEmailSender _sender = new();
    private readonly RecordingSecurityEventRecorder _recorder = new();
    private readonly FixedTimeProvider _time = new(UtcNow);
    private readonly List<string> _logs = [];

    private User SeedUser(UserStatus status = UserStatus.Active, bool verified = true, string email = Email)
    {
        var user = User.Create(UserId.New(), "Ana", "Mora", email, _passwordHasher.Hash(OldPassword), null, null, null);

        if (verified)
        {
            user.MarkEmailAsVerified();
        }

        if (status != UserStatus.Unverified)
        {
            user.ChangeStatus(UserStatus.Active);
        }

        if (status is UserStatus.Suspended or UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Suspended);
        }

        if (status == UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Deleted);
        }

        _users.Seed(user);

        return user;
    }

    private sealed class CapturingLogger<T>(List<string> sink) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Add(formatter(state, exception) + exception);
    }

    private ValueTask<Result<PasswordResetRequestedResponse>> Request(string email = Email, CancellationToken? token = null) =>
        new RequestPasswordResetCommandHandler(
            _users, _writer, _generator, _codeHasher, _defaults, _sender, _time,
            new CapturingLogger<RequestPasswordResetCommandHandler>(_logs))
            .Handle(new RequestPasswordResetCommand(email), token ?? Token);

    private ValueTask<Result> Confirm(string email = Email, string code = Code, string password = NewPassword, CancellationToken? token = null) =>
        new ConfirmPasswordResetCommandHandler(
            _users, _requests, _writer, _codeHasher, _passwordHasher, _defaults, _sender, _recorder, _time,
            new CapturingLogger<ConfirmPasswordResetCommandHandler>(_logs))
            .Handle(new ConfirmPasswordResetCommand(email, code, password), token ?? Token);

    private PasswordResetRequest SeedRequest(
        User user,
        string code = Code,
        int version = 0,
        DateTime? createdAtUtc = null,
        UserId? boundTo = null,
        string? boundEmail = null)
    {
        DateTime created = createdAtUtc ?? UtcNow.UtcDateTime.AddMinutes(-1);
        var requestId = PasswordResetRequestId.New();
        var request = PasswordResetRequest.Create(
            requestId,
            user.Id,
            _codeHasher.ComputeHash(PasswordResetBinding.Bind(boundTo ?? user.Id, requestId, boundEmail ?? user.Email, code)),
            version,
            created,
            created.AddMinutes(15));
        _requests.Seed(request);

        return request;
    }

    private static void AssertInvalidCode(Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal("PasswordReset.InvalidCode", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    // --- Solicitud ---

    [Fact]
    public async Task ARequestForAnEligibleAccount_StoresOnlyTheBoundHash_AndSendsTheCodeToTheVerifiedEmail()
    {
        User user = SeedUser();

        Result<PasswordResetRequestedResponse> result = await Request(" ANA@Example.com ");

        Assert.True(result.IsSuccess);
        Assert.Equal(PasswordResetRequestedResponse.GenericMessage, result.Value.Message);
        Assert.Equal(1, _writer.RequestCalls);
        PasswordResetRequest created = _writer.CreatedRequest!;
        Assert.Equal(user.Id, created.UserId);
        Assert.Equal(0, created.SecurityVersion);
        Assert.Equal(UtcNow.UtcDateTime.AddMinutes(15), created.ExpiresAtUtc);
        Assert.Equal(_codeHasher.ComputeHash(PasswordResetBinding.Bind(user.Id, created.Id, Email, Code)), created.CodeHash);
        Assert.DoesNotContain(Code, created.CodeHash, StringComparison.Ordinal);

        FakeEmailSender.SentEmail sent = Assert.Single(_sender.ResetCodes);
        Assert.Equal(Email, sent.RecipientEmail);
        Assert.Equal(Code, sent.VerificationCode);
        Assert.Empty(_sender.ChangeCodes);
        Assert.Empty(_sender.SentEmails);
    }

    [Fact]
    public async Task TheRequestResponse_IsTheSameForEveryAccountSituation_AndOnlyAnEligibleOneIsWrittenOrNotified()
    {
        SeedUser(email: "activa@example.com");
        SeedUser(UserStatus.Suspended, email: "suspendida@example.com");
        SeedUser(UserStatus.Deleted, email: "eliminada@example.com");
        SeedUser(UserStatus.Unverified, verified: false, email: "pendiente@example.com");
        SeedUser(UserStatus.Active, verified: false, email: "sinverificar@example.com");

        Result<PasswordResetRequestedResponse>[] results =
        [
            await Request("activa@example.com"),
            await Request("nadie@example.com"),
            await Request("suspendida@example.com"),
            await Request("eliminada@example.com"),
            await Request("pendiente@example.com"),
            await Request("sinverificar@example.com")
        ];

        Assert.All(results, r => Assert.Equal(Result.Success(PasswordResetRequestedResponse.Generic()).Value, r.Value));
        Assert.Equal(1, _writer.RequestCalls);
        Assert.Equal("activa@example.com", Assert.Single(_sender.ResetCodes).RecipientEmail);
    }

    [Theory]
    [InlineData(PasswordResetRequestOutcome.RateLimited)]
    [InlineData(PasswordResetRequestOutcome.Superseded)]
    public async Task IfTheWriterDoesNotCreate_TheResponseIsStillTheGenericOne_AndNothingIsSent(PasswordResetRequestOutcome outcome)
    {
        SeedUser();
        _writer.RequestOutcome = outcome;

        Result<PasswordResetRequestedResponse> result = await Request();

        Assert.True(result.IsSuccess);
        Assert.Equal(PasswordResetRequestedResponse.GenericMessage, result.Value.Message);
        Assert.Empty(_sender.ResetCodes);
    }

    [Fact]
    public async Task IfTheSendFails_TheResponseIsStillTheGenericOne_AndTheRequestStaysRegistered()
    {
        SeedUser();
        _sender.FailureToThrow = new InvalidOperationException("smtp://usuario:Cl4v3@servidor");

        Result<PasswordResetRequestedResponse> result = await Request();

        Assert.True(result.IsSuccess);
        Assert.Equal(PasswordResetRequestedResponse.GenericMessage, result.Value.Message);
        Assert.Equal(1, _writer.RequestCalls);
        Assert.Empty(_sender.ResetCodes);
    }

    [Fact]
    public async Task IfTheClientCancelsWhileTheCodeIsSent_TheCancellationPropagates_AfterTheRequestWasRegistered()
    {
        SeedUser();
        _sender.FailureToThrow = new OperationCanceledException();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await Request());

        Assert.Equal(1, _writer.RequestCalls);
    }

    [Fact]
    public async Task AWriterFailure_PropagatesFailClosed_AndNothingIsSent()
    {
        SeedUser();
        _writer.FailureToThrow = new InvalidOperationException("base de datos");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Request());

        Assert.Empty(_sender.ResetCodes);
    }

    [Fact]
    public async Task TheRequest_NeverChangesThePasswordTheStatusOrTheSecurityVersion_NorRecordsEventsItself()
    {
        User user = SeedUser();
        string hash = user.PasswordHash;

        await Request();

        Assert.Equal(hash, user.PasswordHash);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task TheCancellationToken_ReachesTheWriter_OnRequestAndConfirm()
    {
        User user = SeedUser();
        SeedRequest(user);
        using var source = new CancellationTokenSource();

        await Request(token: source.Token);
        Assert.Equal(source.Token, _writer.ReceivedToken);

        await Confirm(token: source.Token);
        Assert.Equal(source.Token, _writer.ReceivedToken);
    }

    // --- Confirmación: camino correcto ---

    [Fact]
    public async Task AValidConfirmation_HashesTheNewPassword_CallsTheWriterWithTheAccountVersion_AndNotifiesTheAccount()
    {
        User user = SeedUser();
        SeedRequest(user);

        Result result = await Confirm();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.ConfirmCalls);
        Assert.Equal(_passwordHasher.Hash(NewPassword), _writer.ReceivedPasswordHash);
        Assert.NotEqual(user.PasswordHash, _writer.ReceivedPasswordHash);
        Assert.Equal(0, _writer.ExpectedSecurityVersion);
        Assert.Equal(0, _writer.FailedAttemptCalls);

        FakeEmailSender.SentNotice notice = Assert.Single(_sender.ResetNotices);
        Assert.Equal(Email, notice.RecipientEmail);
        Assert.DoesNotContain(NewPassword, notice.RecipientName + notice.RecipientEmail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheHandlerDoesNotModifyTheUser_ThePersistenceIsTheWritersOnly()
    {
        User user = SeedUser();
        SeedRequest(user);
        string hash = user.PasswordHash;

        await Confirm();

        Assert.Equal(hash, user.PasswordHash);
        Assert.Equal(0, user.SecurityVersion);
    }

    // --- Confirmación: rechazos genéricos ---

    [Fact]
    public async Task AnUnknownEmail_IsTheGenericInvalidCode_AndNothingIsHashedCountedOrWritten()
    {
        int hashesBefore = _passwordHasher.HashCallCount;
        Result result = await Confirm("nadie@example.com");

        AssertInvalidCode(result);
        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
        Assert.Equal(hashesBefore, _passwordHasher.HashCallCount);
        Assert.Empty(_recorder.Drafts);
    }

    [Theory]
    [InlineData(UserStatus.Suspended, true)]
    [InlineData(UserStatus.Deleted, true)]
    [InlineData(UserStatus.Unverified, false)]
    [InlineData(UserStatus.Active, false)]
    public async Task ANonEligibleAccount_IsTheGenericInvalidCode_EvenWithAnApplicableRequest(UserStatus status, bool verified)
    {
        User user = SeedUser(status, verified);
        SeedRequest(user);

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    [Fact]
    public async Task WithoutAPendingRequest_TheConfirmationIsTheGenericInvalidCode_AndCountsNoAttempt()
    {
        SeedUser();

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.FailedAttemptCalls);
        Assert.Empty(_recorder.Drafts);
    }

    [Fact]
    public async Task AWrongCode_IsTheGenericInvalidCode_CountsAPersistentAttempt_AndRecordsADenialWithoutTheCode()
    {
        User user = SeedUser();
        SeedRequest(user);
        int hashesBefore = _passwordHasher.HashCallCount;

        AssertInvalidCode(await Confirm(code: "000000"));

        Assert.Equal(1, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(hashesBefore, _passwordHasher.HashCallCount);

        SecurityEventDraft draft = Assert.Single(_recorder.Drafts);
        Assert.Equal(SecurityEventTypes.PasswordReset, draft.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, draft.Outcome);
        Assert.Equal("InvalidCode", draft.Code);
        Assert.Null(draft.Detail);
        Assert.Empty(_sender.ResetNotices);
    }

    [Fact]
    public async Task ACodeBoundToAnotherUserAnotherEmailOrAnotherRequest_DoesNotRedeemTheRequest()
    {
        User user = SeedUser();
        SeedRequest(user, boundTo: UserId.New());
        AssertInvalidCode(await Confirm());

        _requests.Requests.Clear();
        SeedRequest(user, boundEmail: "otro@example.com");
        AssertInvalidCode(await Confirm());

        // El hash de una solicitud no sirve para otra solicitud del mismo usuario y correo.
        _requests.Requests.Clear();
        PasswordResetRequest other = SeedRequest(user);
        string foreign = _codeHasher.ComputeHash(PasswordResetBinding.Bind(user.Id, PasswordResetRequestId.New(), Email, Code));
        Assert.NotEqual(foreign, other.CodeHash);

        Assert.Equal(2, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    [Fact]
    public void ACodeFromTheOtherFeatures_NeverMatchesTheResetHash()
    {
        User user = SeedUser();
        var requestId = PasswordResetRequestId.New();
        string verificationHash = _codeHasher.ComputeHash(Code);
        string emailChangeHash = _codeHasher.ComputeHash(
            EmailChangeBinding.Bind(user.Id, EmailChangeRequestId.New(), Email, Code));
        string resetHash = _codeHasher.ComputeHash(PasswordResetBinding.Bind(user.Id, requestId, Email, Code));

        Assert.NotEqual(resetHash, verificationHash);
        Assert.NotEqual(resetHash, emailChangeHash);
        Assert.StartsWith("password-reset|", PasswordResetBinding.Bind(user.Id, requestId, Email, Code), StringComparison.Ordinal);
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
        PasswordResetRequest request = SeedRequest(user);

        for (int i = 0; i < _defaults.MaximumFailedAttempts; i++)
        {
            request.RegisterFailedAttempt();
        }

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 0)]
    public async Task ARequestIssuedUnderAnotherSecurityVersion_IsNotRedeemable_EvenWithTheRightCode(int accountVersion, int requestVersion)
    {
        User user = SeedUser();
        typeof(User).GetProperty(nameof(User.SecurityVersion))!.SetValue(user, accountVersion);
        SeedRequest(user, version: requestVersion);

        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.FailedAttemptCalls);
        Assert.Equal(0, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task ARevokedOrUsedRequest_IsNotRedeemable()
    {
        User user = SeedUser();
        PasswordResetRequest revoked = SeedRequest(user);
        revoked.Revoke(UtcNow.UtcDateTime);
        AssertInvalidCode(await Confirm());

        PasswordResetRequest used = SeedRequest(user, createdAtUtc: UtcNow.UtcDateTime.AddMinutes(-2));
        used.MarkAsUsed(UtcNow.UtcDateTime.AddSeconds(-30));
        AssertInvalidCode(await Confirm());

        Assert.Equal(0, _writer.ConfirmCalls);
        Assert.Equal(0, _writer.FailedAttemptCalls);
    }

    [Theory]
    [InlineData(PasswordResetConfirmationOutcome.Superseded)]
    [InlineData(PasswordResetConfirmationOutcome.RequestNoLongerValid)]
    public async Task WhenTheWriterDoesNotConfirm_TheResultIsTheGenericInvalidCode_AndNoNoticeIsSent(PasswordResetConfirmationOutcome outcome)
    {
        User user = SeedUser();
        SeedRequest(user);
        _writer.ConfirmOutcome = outcome;

        AssertInvalidCode(await Confirm());

        Assert.Empty(_sender.ResetNotices);
    }

    [Fact]
    public async Task AWriterFailureOnConfirm_PropagatesFailClosed_AndNoNoticeIsSent()
    {
        User user = SeedUser();
        SeedRequest(user);
        _writer.FailureToThrow = new InvalidOperationException("auditoria obligatoria");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Confirm());

        Assert.Empty(_sender.ResetNotices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IfTheNoticeFailsOrIsCancelled_TheConfirmationIsStillASuccess_TheChangeIsAlreadyEffective(bool cancelled)
    {
        User user = SeedUser();
        SeedRequest(user);
        _sender.ResetNoticeFailureToThrow = cancelled ? new OperationCanceledException() : new InvalidOperationException("smtp");

        Result result = await Confirm();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _writer.ConfirmCalls);
    }

    [Fact]
    public async Task TheLogs_NeverContainCodesPasswordsHashesOrAddresses_InAnyPath()
    {
        User user = SeedUser();
        SeedRequest(user);
        _sender.FailureToThrow = new InvalidOperationException("fallo " + Code);

        await Request();
        _sender.FailureToThrow = null;
        await Confirm(code: "000000");
        await Confirm();
        await Confirm("nadie@example.com");

        string all = string.Join("\n", _logs);

        Assert.NotEmpty(_logs);
        Assert.DoesNotContain(NewPassword, all, StringComparison.Ordinal);
        Assert.DoesNotContain(OldPassword, all, StringComparison.Ordinal);
        Assert.DoesNotContain("000000", all, StringComparison.Ordinal);
        Assert.DoesNotContain(Email, all, StringComparison.Ordinal);
        Assert.DoesNotContain("hashed", all, StringComparison.OrdinalIgnoreCase);
    }

    // --- Validación de entrada ---

    [Theory]
    [InlineData("", false)]
    [InlineData("no-es-un-correo", false)]
    [InlineData("ana@example.com", true)]
    public void TheRequestValidator_AppliesTheEmailRules(string email, bool valid) =>
        Assert.Equal(valid, new RequestPasswordResetCommandValidator().Validate(new RequestPasswordResetCommand(email)).IsValid);

    [Theory]
    [InlineData("ana@example.com", "123456", "Nueva-Segura-5678", true)]
    [InlineData("ana@example.com", "012345", "Nueva-Segura-5678", true)]
    [InlineData("ana@example.com", "12345", "Nueva-Segura-5678", false)]
    [InlineData("ana@example.com", "1234567", "Nueva-Segura-5678", false)]
    [InlineData("ana@example.com", "12345a", "Nueva-Segura-5678", false)]
    [InlineData("", "123456", "Nueva-Segura-5678", false)]
    [InlineData("ana@example.com", "123456", "", false)]
    [InlineData("ana@example.com", "123456", "corta", false)]
    public void TheConfirmValidator_AppliesTheCodeAndPasswordPolicies(string email, string code, string password, bool valid) =>
        Assert.Equal(
            valid,
            new ConfirmPasswordResetCommandValidator().Validate(new ConfirmPasswordResetCommand(email, code, password)).IsValid);

    [Fact]
    public void TheCommands_CarryNoUserIdentifier_NoToken_AndNoPasswordOnTheRequest()
    {
        Assert.Equal(["Email"], typeof(RequestPasswordResetCommand).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToArray());
        Assert.Equal(
            ["Code", "Email", "NewPassword"],
            typeof(ConfirmPasswordResetCommand).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order(StringComparer.Ordinal).ToArray());
    }
}
