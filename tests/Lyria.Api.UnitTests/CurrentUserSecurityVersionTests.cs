using System.Security.Claims;
using Lyria.Api.Security;
using Lyria.Application.Abstractions.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Lyria.Api.UnitTests;

public sealed class CurrentUserSecurityVersionTests
{
    private static readonly Guid UserGuid = Guid.NewGuid();

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTimeOffset InsideWindow = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterWindow = new(2027, 1, 14, 0, 0, 0, TimeSpan.Zero);

    private static CurrentUser Create(bool authenticated, DateTimeOffset now, params string[] securityVersions)
    {
        List<Claim> claims = [new("sub", UserGuid.ToString()), new("jti", Guid.NewGuid().ToString())];
        claims.AddRange(securityVersions.Select(value => new Claim("sv", value)));

        var identity = authenticated ? new ClaimsIdentity(claims, "test") : new ClaimsIdentity(claims);
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };

        return new CurrentUser(new HttpContextAccessor { HttpContext = context }, new FixedTime(now));
    }

    [Fact]
    public void AValidClaim_IsReadAsThatVersion()
    {
        SecurityVersionClaim claim = Create(true, InsideWindow, "7").SecurityVersion;

        Assert.Equal(SecurityVersionClaimKind.Version, claim.Kind);
        Assert.Equal(7, claim.Value);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1.5")]
    [InlineData("007")]
    [InlineData("2147483648")]
    public void AMalformedClaim_IsRejected(string raw)
    {
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, InsideWindow, raw).SecurityVersion.Kind);
    }

    [Fact]
    public void ADuplicatedClaim_IsRejected()
    {
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, InsideWindow, "1", "1").SecurityVersion.Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, InsideWindow, "0", "2").SecurityVersion.Kind);
    }

    [Fact]
    public void AnAbsentClaim_IsLegacyInsideTheWindow_AndRejectedAfterIt()
    {
        Assert.Equal(SecurityVersionClaimKind.LegacyAbsent, Create(true, InsideWindow).SecurityVersion.Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, AfterWindow).SecurityVersion.Kind);
    }

    [Fact]
    public void WithoutAnAuthenticatedIdentity_NoVersionIsAccredited_AndTheIdentityIsNull()
    {
        CurrentUser user = Create(false, InsideWindow, "0");

        Assert.Null(user.UserId);
        Assert.Equal(SecurityVersionClaimKind.Rejected, user.SecurityVersion.Kind);
    }

    [Fact]
    public void ThePlainSubject_StillResolvesTheUser_TheVersionDoesNotAlterTheIdentity()
    {
        CurrentUser user = Create(true, InsideWindow, "3");

        Assert.Equal(UserGuid, user.UserId!.Value.Value);
    }

    // El limite se escribe literal (no se deriva de la constante) y el reloj es fijo: ninguna prueba depende de la
    // fecha real de ejecucion. Limite exacto: 2027-01-14T00:00:00Z; un token sin sv se acepta ESTRICTAMENTE antes.
    private static readonly DateTimeOffset Limit = new(2027, 1, 14, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheLimitIsExactlyMidnightUtcOfJanuary14Of2027()
    {
        Assert.Equal(Limit.UtcDateTime, SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc);
        Assert.Equal(DateTimeKind.Utc, SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc.Kind);
    }

    [Fact]
    public void ATokenWithoutSv_IsAcceptedUntilTheLastTickBeforeTheLimit()
    {
        Assert.Equal(SecurityVersionClaimKind.LegacyAbsent, Create(true, Limit.AddTicks(-1)).SecurityVersion.Kind);
        Assert.Equal(SecurityVersionClaimKind.LegacyAbsent, Create(true, Limit.AddSeconds(-1)).SecurityVersion.Kind);
    }

    [Fact]
    public void ATokenWithoutSv_IsRejectedFromTheExactLimitOnwards()
    {
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, Limit).SecurityVersion.Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, Limit.AddTicks(1)).SecurityVersion.Kind);
        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, Limit.AddDays(400)).SecurityVersion.Kind);
    }

    [Fact]
    public void TheLimitIsEvaluatedInUtc_RegardlessOfTheOffsetOfTheClock()
    {
        // 2027-01-13T23:30-03:00 es 2027-01-14T02:30Z: ya fuera de la ventana aunque la hora local sea anterior.
        var local = new DateTimeOffset(2027, 1, 13, 23, 30, 0, TimeSpan.FromHours(-3));

        Assert.Equal(SecurityVersionClaimKind.Rejected, Create(true, local).SecurityVersion.Kind);
    }

    [Fact]
    public void AnExplicitSv_IsIndependentOfTheWindow_BeforeAndAfterTheLimit()
    {
        Assert.Equal(2, Create(true, Limit.AddTicks(-1), "2").SecurityVersion.Value);
        Assert.Equal(2, Create(true, Limit.AddYears(3), "2").SecurityVersion.Value);
    }
}
