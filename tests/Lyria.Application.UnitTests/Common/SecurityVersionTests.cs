using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Common;

public sealed class SecurityVersionTests
{
    private static readonly DateTime InsideWindow = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OutsideWindow = SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // --- Interpretación del claim ---

    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("42", 42)]
    [InlineData("2147483647", int.MaxValue)]
    public void AValidClaim_IsAVersion(string raw, int expected)
    {
        SecurityVersionClaim claim = SecurityVersionPolicy.Interpret([raw], InsideWindow);

        Assert.Equal(SecurityVersionClaimKind.Version, claim.Kind);
        Assert.Equal(expected, claim.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("01")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData("abc")]
    [InlineData("١")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("2147483648")]
    [InlineData("99999999999999999999")]
    public void AMalformedNegativeOrOverflowingClaim_IsRejected_NeverTreatedAsVersionZero(string raw)
    {
        Assert.Equal(SecurityVersionClaimKind.Rejected, SecurityVersionPolicy.Interpret([raw], InsideWindow).Kind);
    }

    [Fact]
    public void ADuplicatedClaim_IsRejected_EvenIfBothValuesAreEqual()
    {
        Assert.Equal(SecurityVersionClaimKind.Rejected, SecurityVersionPolicy.Interpret(["1", "1"], InsideWindow).Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, SecurityVersionPolicy.Interpret(["0", "1"], InsideWindow).Kind);
    }

    [Fact]
    public void AnAbsentClaim_IsLegacyOnlyInsideTheDocumentedWindow()
    {
        Assert.Equal(SecurityVersionClaimKind.LegacyAbsent, SecurityVersionPolicy.Interpret([], InsideWindow).Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, SecurityVersionPolicy.Interpret([], OutsideWindow).Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, SecurityVersionPolicy.Interpret([], OutsideWindow.AddYears(1)).Kind);
    }

    [Fact]
    public void TheCompatibilityWindow_IsAHardLimit_WithAFixedDate_NotAnIndefiniteException()
    {
        Assert.Equal(DateTimeKind.Utc, SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc.Kind);
        Assert.Equal(
            new DateTime(2027, 1, 14, 0, 0, 0, DateTimeKind.Utc),
            SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc);
    }

    // --- Comparación ---

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(2, 3, false)]
    [InlineData(4, 3, false)]
    [InlineData(0, 0, true)]
    public void AVersionClaim_IsAcceptedOnlyWhenItEqualsTheCurrentVersion(int claimed, int current, bool expected)
    {
        Assert.Equal(expected, SecurityVersionClaim.ForVersion(claimed).Accepts(current));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(7, false)]
    public void ALegacyToken_EquivalentToVersionZero_IsRejectedOnceTheAccountAdvanced(int current, bool expected)
    {
        Assert.Equal(expected, SecurityVersionClaim.LegacyAbsent.Accepts(current));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARejectedClaim_NeverMatches(int current)
    {
        Assert.False(SecurityVersionClaim.Rejected.Accepts(current));
    }

    // --- Evaluador: toda decisión pasa por la versión ---

    private readonly FakeAuthorizationReadService _reader = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly UserId _userId = UserId.New();

    private PermissionEvaluator Evaluator() => new(_currentUser, _reader);

    private void Arrange(int current, SecurityVersionClaim claim, params PermissionGrant[] grants)
    {
        _reader.SetUser(_userId, true, grants);
        _reader.SetSecurityVersion(_userId, current);
        _currentUser.UserId = _userId;
        _currentUser.SecurityVersion = claim;
    }

    private static AccessRequirement Own(UserId id) =>
        new(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(id));

    private static AccessRequirement AdminUsers() =>
        new(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global);

    [Fact]
    public async Task AMatchingVersion_Authorizes()
    {
        Arrange(3, SecurityVersionClaim.ForVersion(3), FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));

        Assert.Equal(AuthorizationOutcome.Allowed, await Evaluator().EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(AuthorizationOutcome.Allowed, await Evaluator().EvaluateAsync(Own(_userId), Token));
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(4, 3)]
    public async Task AnOlderOrNewerVersionThanTheCurrentOne_IsUnauthenticated_ForEveryKindOfRequirement(int claimed, int current)
    {
        Arrange(current, SecurityVersionClaim.ForVersion(claimed), FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAsync(AdminUsers(), Token));
        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAsync(Own(_userId), Token));
    }

    [Fact]
    public async Task ALegacyTokenWithoutSv_StillWorks_WhileTheAccountIsAtVersionZero()
    {
        Arrange(0, SecurityVersionClaim.LegacyAbsent);

        Assert.Equal(AuthorizationOutcome.Allowed, await Evaluator().EvaluateAsync(Own(_userId), Token));
    }

    [Fact]
    public async Task ATokenWithoutSv_IsRejected_OnceTheVersionIncreased()
    {
        Arrange(1, SecurityVersionClaim.LegacyAbsent);

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAsync(Own(_userId), Token));
    }

    [Fact]
    public async Task ARejectedClaim_IsUnauthenticated_EvenAtVersionZero()
    {
        Arrange(0, SecurityVersionClaim.Rejected);

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
        Assert.Equal(AuthorizationOutcome.Unauthenticated, await Evaluator().EvaluateAsync(Own(_userId), Token));
    }

    [Fact]
    public async Task AStaleToken_IsTheSameDecisionAsAnInactiveAccount_ItNeverReachesTheGrants()
    {
        Arrange(5, SecurityVersionClaim.ForVersion(4), FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));

        AuthorizationOutcome stale = await Evaluator().EvaluateAsync(AdminUsers(), Token);

        _reader.SetUser(_userId, false);
        AuthorizationOutcome inactive = await new PermissionEvaluator(_currentUser, _reader).EvaluateAsync(AdminUsers(), Token);

        Assert.Equal(inactive, stale);
        Assert.Equal(AuthorizationOutcome.Unauthenticated, stale);
    }
}
