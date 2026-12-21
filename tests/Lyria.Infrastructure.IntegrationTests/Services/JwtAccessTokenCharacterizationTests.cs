using Lyria.Domain.Users;
using Lyria.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Services;

/// <summary>
/// CARACTERIZACIÓN del access token que se emite HOY. Desde la entrega 8.2.1 incorpora el claim <c>sv</c> (versión de
/// seguridad) y conserva el resto de los claims; cualquier cambio futuro del JWT debe actualizar estas pruebas de forma
/// explícita, no borrarlas.
/// </summary>
public sealed class JwtAccessTokenCharacterizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 30, 45, 987, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static JwtOptions Options() => new()
    {
        Issuer = "lyria-pruebas",
        Audience = "lyria-clientes",
        SigningKey = new string('k', 48),
        AccessTokenMinutes = 15,
        RefreshTokenDays = 30
    };

    private static JsonWebToken Issue(UserId userId, DateTimeOffset? now = null)
    {
        var service = new JwtAccessTokenService(Microsoft.Extensions.Options.Options.Create(Options()), new FixedTime(now ?? Now));

        return new JsonWebTokenHandler().ReadJsonWebToken(service.Issue(userId, 0).Value);
    }

    [Fact]
    public void TheToken_CarriesTheIssuedAtClaim_IatIsReallyEmitted()
    {
        JsonWebToken token = Issue(UserId.New());

        Assert.True(token.TryGetPayloadValue("iat", out long iat));
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 30, 45, TimeSpan.Zero).ToUnixTimeSeconds(), iat);
    }

    [Fact]
    public void TheClaims_AreExactly_Sub_Jti_Iat_Nbf_Exp_Iss_Aud_Sv_NoRolesNoPermissionsNoSession()
    {
        JsonWebToken token = Issue(UserId.New());

        Assert.Equal(
            ["aud", "exp", "iat", "iss", "jti", "nbf", "sub", "sv"],
            token.Claims.Select(c => c.Type).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheSubject_IsTheUserId_AndEachTokenHasItsOwnJti()
    {
        UserId user = UserId.New();

        JsonWebToken first = Issue(user);
        JsonWebToken second = Issue(user);

        Assert.Equal(user.Value.ToString(), first.Subject);
        Assert.Equal(user.Value.ToString(), second.Subject);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void TheLifetime_IsExactlyTheConfiguredMinutes_AndTimesAreTruncatedToSeconds()
    {
        JsonWebToken token = Issue(UserId.New());

        Assert.Equal(TimeSpan.FromMinutes(15), token.ValidTo - token.ValidFrom);
        Assert.Equal(0, token.ValidFrom.Millisecond);
    }

    [Fact]
    public void TwoTokensIssuedInTheSameSecond_AreIndistinguishableByTheirIssuedAt()
    {
        UserId user = UserId.New();

        JsonWebToken first = Issue(user, Now);
        JsonWebToken second = Issue(user, Now.AddMilliseconds(10));

        // La precisión de iat es de un segundo: una marca temporal de «tokens válidos desde» no puede separar
        // un token emitido antes de un evento de seguridad de otro emitido en el mismo segundo.
        Assert.Equal(first.IssuedAt, second.IssuedAt);
    }

    private static JsonWebToken IssueWith(UserId userId, int securityVersion)
    {
        var service = new JwtAccessTokenService(Microsoft.Extensions.Options.Options.Create(Options()), new FixedTime(Now));

        return new JsonWebTokenHandler().ReadJsonWebToken(service.Issue(userId, securityVersion).Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2147483647)]
    public void TheSvClaim_IsExactlyTheVersionGivenAtIssuance_AsANumber(int version)
    {
        JsonWebToken token = IssueWith(UserId.New(), version);

        Assert.True(token.TryGetPayloadValue("sv", out int claimed));
        Assert.Equal(version, claimed);
        Assert.Single(token.Claims, claim => claim.Type == "sv");
    }

    [Fact]
    public void ANegativeVersion_CannotBeIssued()
    {
        var service = new JwtAccessTokenService(Microsoft.Extensions.Options.Options.Create(Options()), new FixedTime(Now));

        Assert.Throws<ArgumentOutOfRangeException>(() => service.Issue(UserId.New(), -1));
    }

    [Fact]
    public void ThePreviousClaimsAndTheLifetime_AreUnchanged_ByTheVersionClaim()
    {
        UserId user = UserId.New();

        JsonWebToken token = IssueWith(user, 5);

        Assert.Equal(user.Value.ToString(), token.Subject);
        Assert.Equal("lyria-pruebas", token.Issuer);
        Assert.Contains("lyria-clientes", token.Audiences);
        Assert.Equal(TimeSpan.FromMinutes(15), token.ValidTo - token.ValidFrom);
        Assert.Equal("HS256", token.Alg);
        Assert.False(token.TryGetPayloadValue("role", out string? _));
        Assert.False(token.TryGetPayloadValue("permissions", out string? _));
    }
}
