using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Categories;
using Xunit;

namespace Lyria.Domain.UnitTests.Establishments;

public sealed class EstablishmentLogoTests
{
    private static Establishment Create(string? logoUrl = null) =>
        Establishment.Create(
            EstablishmentId.New(), EstablishmentCategoryId.New(),
            "Let It V", "let-it-v", null, null, null, logoUrl, null, null);

    private static void Update(Establishment establishment, string? logoUrl) =>
        establishment.UpdateDetails("Let It V", "let-it-v", null, null, null, logoUrl, null, null);

    [Fact]
    public void ANewEstablishment_HasNoStorageKey_EvenWithAnExternalLogo()
    {
        Establishment establishment = Create("https://externo.example.com/logo.png");

        Assert.Equal("https://externo.example.com/logo.png", establishment.LogoUrl);
        Assert.Null(establishment.LogoStorageKey);
    }

    [Fact]
    public void ReplaceLogo_SetsTheUrlAndTheKey_Together()
    {
        Establishment establishment = Create("https://externo.example.com/logo.png");

        establishment.ReplaceLogo("https://api.test/media/establishments/e/logo/0123.png", "establishments/e/logo/0123.png");

        Assert.Equal("https://api.test/media/establishments/e/logo/0123.png", establishment.LogoUrl);
        Assert.Equal("establishments/e/logo/0123.png", establishment.LogoStorageKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("ftp://x.test/logo.png")]
    [InlineData("/relativa/logo.png")]
    public void ReplaceLogo_RejectsAnUrlThatIsNotAbsoluteHttp(string url)
    {
        Establishment establishment = Create();

        Assert.Throws<EstablishmentException>(() => establishment.ReplaceLogo(url, "establishments/e/logo/0123.png"));
        Assert.Null(establishment.LogoUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ReplaceLogo_RequiresAStorageKey(string key)
    {
        Establishment establishment = Create();

        Assert.Throws<EstablishmentException>(() => establishment.ReplaceLogo("https://api.test/media/x.png", key));
    }

    [Fact]
    public void ReplaceLogo_RejectsAKeyLongerThanTheColumn()
    {
        Establishment establishment = Create();

        Assert.Throws<EstablishmentException>(() => establishment.ReplaceLogo(
            "https://api.test/media/x.png", new string('a', Establishment.LogoStorageKeyMaxLength + 1)));
    }

    [Fact]
    public void UpdatingTheDetailsWithTheSameLogo_KeepsTheKey()
    {
        Establishment establishment = Create();
        establishment.ReplaceLogo("https://api.test/media/x.png", "establishments/e/logo/x.png");

        Update(establishment, "https://api.test/media/x.png");

        Assert.Equal("establishments/e/logo/x.png", establishment.LogoStorageKey);
    }

    [Theory]
    [InlineData("https://externo.example.com/otro.png")]
    [InlineData(null)]
    [InlineData("")]
    public void UpdatingTheDetailsWithAnotherLogo_DropsTheKey(string? logoUrl)
    {
        Establishment establishment = Create();
        establishment.ReplaceLogo("https://api.test/media/x.png", "establishments/e/logo/x.png");

        Update(establishment, logoUrl);

        Assert.Null(establishment.LogoStorageKey);
    }
}
