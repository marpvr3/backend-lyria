using Lyria.Application.Common.Authorization;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Common;

public sealed class SecurityEventTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // --- Borrador controlado ---

    [Fact]
    public void ADraft_AcceptsControlledCodesAndTemplates()
    {
        var draft = SecurityEventDraft.Create(
            SecurityEventTypes.RoleAssigned,
            SecurityEventOutcome.Succeeded,
            UserId.New(),
            "UserRole",
            Guid.NewGuid(),
            "Authorization.SelfAssignment",
            $"targetUser={Guid.NewGuid()};role={Guid.NewGuid()};scope=Global");

        Assert.Equal(SecurityEventTypes.RoleAssigned, draft.EventType);
    }

    [Theory]
    [InlineData("persona@example.com")]
    [InlineData("password=secreto de usuario")]
    [InlineData("Bearer eyJhbGciOi")]
    [InlineData("\"quoted\"")]
    [InlineData("C:\\ruta\\archivo")]
    [InlineData("https://host/ruta")]
    [InlineData("con espacios")]
    [InlineData("salto\nlinea")]
    public void ADetail_WithFreeTextOrSpecialCharacters_IsRejected(string detail)
    {
        Assert.Throws<ArgumentException>(() => SecurityEventDraft.Create(
            SecurityEventTypes.RoleAssigned, SecurityEventOutcome.Denied, detail: detail));
    }

    [Fact]
    public void ACode_OrAResourceType_WithSpecialCharacters_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => SecurityEventDraft.Create(
            SecurityEventTypes.RoleAssigned, SecurityEventOutcome.Denied, code: "con espacio"));
        Assert.Throws<ArgumentException>(() => SecurityEventDraft.Create(
            SecurityEventTypes.RoleAssigned, SecurityEventOutcome.Denied, resourceType: "a@b"));
    }

    [Fact]
    public void AnEventType_OutsideTheControlledList_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => SecurityEventDraft.Create(
            "TextoLibre", SecurityEventOutcome.Denied));
    }

    [Fact]
    public void AnOverlongDetail_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => SecurityEventDraft.Create(
            SecurityEventTypes.RoleAssigned,
            SecurityEventOutcome.Denied,
            detail: new string('a', SecurityEvent.DetailMaxLength + 1)));
    }

    [Fact]
    public void EveryEventType_FitsTheColumn_AndIsUnique()
    {
        Assert.All(SecurityEventTypes.All, t => Assert.InRange(t.Length, 1, SecurityEvent.EventTypeMaxLength));
        Assert.Equal(SecurityEventTypes.All.Count, SecurityEventTypes.All.Distinct().Count());
    }

    // --- Limitador ---

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void TheThrottle_AllowsUpToTheLimit_PerActorAndType_ThenRefuses()
    {
        var time = new ManualTime();
        var throttle = new SecurityEventThrottle(time);
        UserId actor = UserId.New();

        int allowed = Enumerable.Range(0, SecurityEventThrottle.MaxEventsPerWindow + 3)
            .Count(_ => throttle.TryAcquire(actor, SecurityEventTypes.AccessDenied));

        Assert.Equal(SecurityEventThrottle.MaxEventsPerWindow, allowed);
        Assert.True(throttle.TryAcquire(UserId.New(), SecurityEventTypes.AccessDenied));
        Assert.True(throttle.TryAcquire(actor, SecurityEventTypes.RoleAssigned));
    }

    [Fact]
    public void TheThrottle_AllowsAgainWhenTheWindowPasses()
    {
        var time = new ManualTime();
        var throttle = new SecurityEventThrottle(time);
        UserId actor = UserId.New();

        for (int i = 0; i < SecurityEventThrottle.MaxEventsPerWindow; i++)
        {
            throttle.TryAcquire(actor, SecurityEventTypes.AccessDenied);
        }

        Assert.False(throttle.TryAcquire(actor, SecurityEventTypes.AccessDenied));

        time.Now += SecurityEventThrottle.Window;

        Assert.True(throttle.TryAcquire(actor, SecurityEventTypes.AccessDenied));
    }

    // --- Auditoría de acceso ---

    [Fact]
    public async Task AccessAudit_WithAnUnknownCode_RecordsAGenericCode_NeverTheArbitraryValue()
    {
        var recorder = new RecordingSecurityEventRecorder();
        AccessAudit audit = recorder.CreateAudit(new FakeCurrentUser { UserId = UserId.New() });

        await audit.DeniedAsync("password=secreto", Token);

        Assert.Equal("Authorization.Forbidden", Assert.Single(recorder.Drafts).Code);
    }

    [Fact]
    public async Task AccessAudit_WithoutAnActor_RecordsNoDenial()
    {
        var recorder = new RecordingSecurityEventRecorder();
        AccessAudit audit = recorder.CreateAudit(new FakeCurrentUser());

        await audit.DeniedAsync(PermissionCodes.AdminManageUsers, Token);

        Assert.Empty(recorder.Drafts);
    }

    [Fact]
    public async Task AccessAudit_RecordsAnEvaluationFailure_WithoutDetail()
    {
        var recorder = new RecordingSecurityEventRecorder();
        AccessAudit audit = recorder.CreateAudit(new FakeCurrentUser { UserId = UserId.New() });

        await audit.EvaluationFailedAsync(Token);

        SecurityEventDraft draft = Assert.Single(recorder.Drafts);
        Assert.Equal(SecurityEventOutcome.Failed, draft.Outcome);
        Assert.Null(draft.Detail);
    }

    // --- Errores ---

    [Fact]
    public void TheGuardErrors_UseTheAuthorizationPrefix_AndTheRightTypes()
    {
        Assert.Equal(Application.Common.Errors.ErrorType.Forbidden, AuthorizationErrors.SelfAssignment().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Forbidden, AuthorizationErrors.SelfRoleModification().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Forbidden, AuthorizationErrors.PrivilegeEscalation().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Forbidden, AuthorizationErrors.UnknownPermission().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Forbidden, AuthorizationErrors.MobileRoleProtected().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Conflict, AuthorizationErrors.LastAdministrator().Type);
        Assert.Equal(Application.Common.Errors.ErrorType.Conflict, AuthorizationErrors.OperationBusy().Type);
        Assert.All(
            new[]
            {
                AuthorizationErrors.SelfAssignment(), AuthorizationErrors.SelfRoleModification(),
                AuthorizationErrors.PrivilegeEscalation(), AuthorizationErrors.UnknownPermission(),
                AuthorizationErrors.MobileRoleProtected(), AuthorizationErrors.LastAdministrator(),
                AuthorizationErrors.OperationBusy()
            },
            error => Assert.StartsWith("Authorization.", error.Code, StringComparison.Ordinal));
    }

    [Fact]
    public void TheGuardErrorMessages_DoNotRevealInternals()
    {
        string[] messages =
        [
            AuthorizationErrors.PrivilegeEscalation().Description,
            AuthorizationErrors.MobileRoleProtected().Description,
            AuthorizationErrors.LastAdministrator().Description,
            AuthorizationErrors.OperationBusy().Description
        ];

        Assert.All(messages, message =>
        {
            Assert.DoesNotContain("Server=", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sp_getapplock", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DefaultRoleId", message, StringComparison.OrdinalIgnoreCase);
        });
    }
}
