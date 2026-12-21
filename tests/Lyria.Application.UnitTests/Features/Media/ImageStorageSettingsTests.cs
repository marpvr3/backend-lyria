using Lyria.Application.Features.Media;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Media;

public sealed class ImageStorageSettingsTests
{
    private static string Absolute(string name) => Path.Combine(Path.GetTempPath(), name);

    private static bool Resolve(
        ImageStorageOptions options,
        out ImageStorageSettings? settings,
        out string? problem)
    {
        bool ok = ImageStorageSettings.TryResolve(options, out ImageStorageSettings? s, out string? p);
        settings = s;
        problem = p;
        return ok;
    }

    [Fact]
    public void AValidConfiguration_ResolvesTheFoldersAndTheRequestPath()
    {
        bool ok = Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = "https://api.lyria.test/media/" },
            out ImageStorageSettings? settings, out _);

        Assert.True(ok);
        Assert.Equal("https://api.lyria.test/media", settings!.PublicBaseUrl);
        Assert.Equal("/media", settings.RequestPath);
        Assert.True(settings.IsServedByApi);
        Assert.Equal(Path.Combine(Absolute("lyria-img"), "public"), settings.PublicDirectory);
        Assert.Equal(Path.Combine(Absolute("lyria-img"), "tmp"), settings.TemporaryDirectory);
    }

    [Fact]
    public void ThePublishedFolder_NeverContainsTheTemporaryFolder()
    {
        Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = "https://x.test/media" },
            out ImageStorageSettings? settings, out _);

        Assert.False(settings!.TemporaryDirectory.StartsWith(
            settings.PublicDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WithoutADirectory_ItDoesNotResolve(string? directory)
    {
        Assert.False(Resolve(
            new ImageStorageOptions { Directory = directory, PublicBaseUrl = "https://x.test/media" },
            out _, out string? problem));
        Assert.Contains("Directory", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutAPublicBaseUrl_ItDoesNotResolve(string? baseUrl)
    {
        Assert.False(Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = baseUrl },
            out _, out string? problem));
        Assert.Contains("PublicBaseUrl", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("imagenes")]
    [InlineData("..\\imagenes")]
    [InlineData("./imagenes")]
    public void ARelativeDirectory_IsRejected(string directory)
    {
        Assert.False(Resolve(
            new ImageStorageOptions { Directory = directory, PublicBaseUrl = "https://x.test/media" },
            out _, out string? problem));
        Assert.Contains("absoluta", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDriveRoot_IsRejected()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.False(Resolve(
            new ImageStorageOptions { Directory = root, PublicBaseUrl = "https://x.test/media" },
            out _, out _));
    }

    [Fact]
    public void ADirectoryInsideThePublishFolder_IsRejected_BecauseADeployWouldReplaceIt()
    {
        string insidePublish = Path.Combine(AppContext.BaseDirectory, "imagenes");

        Assert.False(Resolve(
            new ImageStorageOptions { Directory = insidePublish, PublicBaseUrl = "https://x.test/media" },
            out _, out string? problem));
        Assert.Contains("publicación", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ADirectoryNextToThePublishFolder_IsAccepted()
    {
        string sibling = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) + "-imagenes";

        Assert.True(Resolve(
            new ImageStorageOptions { Directory = sibling, PublicBaseUrl = "https://x.test/media" },
            out _, out _));
    }

    [Theory]
    [InlineData("ftp://x.test/media")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/media")]
    [InlineData("media")]
    [InlineData("https://x.test/media?x=1")]
    [InlineData("https://x.test/media#frag")]
    [InlineData("https://user:pass@x.test/media")]
    public void ABaseUrlThatIsNotAnAbsoluteHttpUrl_IsRejected(string baseUrl)
    {
        Assert.False(Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = baseUrl },
            out _, out _));
    }

    [Theory]
    [InlineData("https://x.test/api")]
    [InlineData("https://x.test/api/v1/media")]
    [InlineData("https://x.test/swagger")]
    [InlineData("https://x.test/SWAGGER/img")]
    public void ABaseUrlOnAReservedRoute_IsRejected(string baseUrl)
    {
        Assert.False(Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = baseUrl },
            out _, out string? problem));
        Assert.Contains("reservada", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ABaseUrlWithoutAPath_MeansAnotherHostServesTheFiles()
    {
        bool ok = Resolve(
            new ImageStorageOptions { Directory = Absolute("lyria-img"), PublicBaseUrl = "https://cdn.lyria.test" },
            out ImageStorageSettings? settings, out _);

        Assert.True(ok);
        Assert.False(settings!.IsServedByApi);
        Assert.Equal("https://cdn.lyria.test", settings.PublicBaseUrl);
    }
}
