using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Media;
using Lyria.Infrastructure.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Services;

public sealed class ImageUploadPolicyTests
{
    private static ImageUploadPolicy Create(ImageStorageOptions? options = null) =>
        new(Options.Create(options ?? new ImageStorageOptions()));

    [Fact]
    public void TheDefaults_AreFiveMegabytes_TenImages_AndTheThreeFormats()
    {
        ImageUploadPolicy policy = Create();

        Assert.Equal(5L * 1024 * 1024, policy.MaxFileSizeBytes);
        Assert.Equal(10, policy.MaxActiveImagesPerBranch);
        Assert.Equal(40_000_000, policy.MaxImagePixels);
        Assert.Equivalent(new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.WebP }, policy.AllowedFormats);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public void ANonPositiveSize_FallsBackToTheDefault(long configured)
    {
        Assert.Equal(
            ImageStorageOptions.DefaultMaxFileSizeBytes,
            Create(new ImageStorageOptions { MaxFileSizeBytes = configured }).MaxFileSizeBytes);
    }

    [Fact]
    public void ASizeAboveTheAbsoluteCeiling_IsCapped()
    {
        Assert.Equal(
            ImageStorageOptions.MaxAllowedFileSizeBytes,
            Create(new ImageStorageOptions { MaxFileSizeBytes = long.MaxValue }).MaxFileSizeBytes);
    }

    [Fact]
    public void ASmallerConfiguredSize_IsHonored()
    {
        Assert.Equal(
            2_000_000,
            Create(new ImageStorageOptions { MaxFileSizeBytes = 2_000_000 }).MaxFileSizeBytes);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(4, 4)]
    [InlineData(1000, 50)]
    public void TheImageLimit_IsNormalized(int configured, int expected)
    {
        Assert.Equal(
            expected,
            Create(new ImageStorageOptions { MaxActiveImagesPerBranch = configured }).MaxActiveImagesPerBranch);
    }

    [Fact]
    public void TheFormatList_CanOnlyRestrict_NeverWiden()
    {
        ImageUploadPolicy policy = Create(new ImageStorageOptions { AllowedFormats = ["png", "WEBP", "gif", "svg", "exe"] });

        Assert.Equivalent(new[] { ImageFormat.Png, ImageFormat.WebP }, policy.AllowedFormats);
    }

    [Fact]
    public void AListOfOnlyUnknownFormats_AllowsNothing_InsteadOfEverything()
    {
        Assert.Empty(Create(new ImageStorageOptions { AllowedFormats = ["gif", "bmp"] }).AllowedFormats);
    }

    [Fact]
    public void AnEmptyList_MeansTheDefaultSet()
    {
        Assert.Equal(3, Create(new ImageStorageOptions { AllowedFormats = [] }).AllowedFormats.Count);
    }

    [Theory]
    [InlineData(0L, 40_000_000L)]
    [InlineData(1_000_000L, 1_000_000L)]
    [InlineData(long.MaxValue, 100_000_000L)]
    public void ThePixelLimit_IsNormalized(long configured, long expected)
    {
        Assert.Equal(expected, Create(new ImageStorageOptions { MaxImagePixels = configured }).MaxImagePixels);
    }
}
