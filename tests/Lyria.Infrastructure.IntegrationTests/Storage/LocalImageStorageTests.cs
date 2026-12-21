using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Media;
using Lyria.Infrastructure.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Storage;

public sealed class LocalImageStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lyria-storage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private LocalImageStorage Create(string? directory = null, string baseUrl = "https://api.lyria.test/media") =>
        new(Options.Create(new ImageStorageOptions { Directory = directory ?? _root, PublicBaseUrl = baseUrl }));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PublicDirectory => Path.Combine(_root, "public");

    private string TemporaryDirectory => Path.Combine(_root, "tmp");

    [Fact]
    public async Task Save_WritesTheFile_UnderThePublicFolder_AndReturnsKeyAndUrl()
    {
        var id = Guid.NewGuid();
        byte[] content = TestImages.Png();

        StoredImage stored = await Create().SaveAsync("branches/abc", id, ".png", content, Token);

        Assert.Equal($"branches/abc/{id:N}.png", stored.StorageKey);
        Assert.Equal($"https://api.lyria.test/media/branches/abc/{id:N}.png", stored.PublicUrl);
        Assert.Equal(content, await File.ReadAllBytesAsync(
            Path.Combine(PublicDirectory, "branches", "abc", $"{id:N}.png"), Token));
    }

    [Fact]
    public async Task Save_NeverExposesAPhysicalPath_InTheKeyOrTheUrl()
    {
        StoredImage stored = await Create().SaveAsync("branches/abc", Guid.NewGuid(), ".jpg", TestImages.Jpeg(), Token);

        Assert.DoesNotContain(Path.GetTempPath(), stored.StorageKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetTempPath(), stored.PublicUrl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\", stored.PublicUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("public/", stored.StorageKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_LeavesNothingInTheTemporaryFolder()
    {
        await Create().SaveAsync("branches/abc", Guid.NewGuid(), ".webp", TestImages.WebPLossless(), Token);

        Assert.Empty(Directory.GetFiles(TemporaryDirectory));
    }

    [Fact]
    public async Task Save_NeverOverwritesAnExistingFile()
    {
        var id = Guid.NewGuid();
        LocalImageStorage sut = Create();
        byte[] original = TestImages.Png(2, 2);

        await sut.SaveAsync("branches/abc", id, ".png", original, Token);

        await Assert.ThrowsAsync<ImageStorageException>(() =>
            sut.SaveAsync("branches/abc", id, ".png", TestImages.Png(9, 9), Token));

        Assert.Equal(original, await File.ReadAllBytesAsync(
            Path.Combine(PublicDirectory, "branches", "abc", $"{id:N}.png"), Token));
        Assert.Empty(Directory.GetFiles(TemporaryDirectory));
    }

    [Fact]
    public async Task Save_WhenCanceled_LeavesNoPartialFile_NeitherPublishedNorTemporary()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create().SaveAsync("branches/abc", Guid.NewGuid(), ".png", TestImages.Png(), canceled.Token));

        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("branches/../../escape")]
    [InlineData("..")]
    [InlineData("/etc")]
    [InlineData("C:/Windows")]
    [InlineData("branches\\abc")]
    [InlineData("branches//abc")]
    [InlineData(".hidden/abc")]
    [InlineData("branches/a:b")]
    [InlineData("")]
    [InlineData("branches/ab c")]
    public async Task Save_RejectsAFolderThatCouldEscapeTheStorage(string folder)
    {
        await Assert.ThrowsAsync<ImageStorageException>(() =>
            Create().SaveAsync(folder, Guid.NewGuid(), ".png", TestImages.Png(), Token));

        // Ni dentro ni fuera de las carpetas del almacenamiento quedó archivo alguno.
        string[] files = Directory.Exists(_root)
            ? [.. Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)]
            : [];

        Assert.Empty(files);
    }

    [Theory]
    [InlineData(".exe")]
    [InlineData(".php")]
    [InlineData(".gif")]
    [InlineData(".svg")]
    [InlineData("png")]
    [InlineData(".PNG")]
    [InlineData("")]
    [InlineData(".png/../x")]
    public async Task Save_RejectsAnExtensionOutsideTheAllowedList(string extension)
    {
        await Assert.ThrowsAsync<ImageStorageException>(() =>
            Create().SaveAsync("branches/abc", Guid.NewGuid(), extension, TestImages.Png(), Token));
    }

    [Fact]
    public async Task Save_RejectsEmptyContentAndEmptyId()
    {
        await Assert.ThrowsAsync<ImageStorageException>(() =>
            Create().SaveAsync("branches/abc", Guid.NewGuid(), ".png", Array.Empty<byte>(), Token));

        await Assert.ThrowsAsync<ImageStorageException>(() =>
            Create().SaveAsync("branches/abc", Guid.Empty, ".png", TestImages.Png(), Token));
    }

    [Fact]
    public async Task Save_WithoutConfiguration_Fails_WithoutTouchingTheDisk()
    {
        var sut = new LocalImageStorage(Options.Create(new ImageStorageOptions()));

        await Assert.ThrowsAsync<ImageStorageException>(() =>
            sut.SaveAsync("branches/abc", Guid.NewGuid(), ".png", TestImages.Png(), Token));

        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task Save_WhenTheDirectoryCannotBeCreated_FailsWithAStorageException()
    {
        Directory.CreateDirectory(_root);
        string blocker = Path.Combine(_root, "es-un-archivo");
        await File.WriteAllTextAsync(blocker, "no es un directorio", Token);

        await Assert.ThrowsAsync<ImageStorageException>(() =>
            Create(Path.Combine(blocker, "dentro")).SaveAsync(
                "branches/abc", Guid.NewGuid(), ".png", TestImages.Png(), Token));
    }

    [Fact]
    public async Task Delete_RemovesTheFile_AndIsIdempotent()
    {
        LocalImageStorage sut = Create();
        StoredImage stored = await sut.SaveAsync("branches/abc", Guid.NewGuid(), ".png", TestImages.Png(), Token);
        string path = Path.Combine(PublicDirectory, "branches", "abc", Path.GetFileName(stored.StorageKey));

        await sut.DeleteAsync(stored.StorageKey, Token);
        Assert.False(File.Exists(path));

        await sut.DeleteAsync(stored.StorageKey, Token);
    }

    [Theory]
    [InlineData("../tmp/x.png")]
    [InlineData("../../outside.png")]
    [InlineData("branches/../../outside.png")]
    [InlineData("/absolute.png")]
    [InlineData("branches\\x.png")]
    public async Task Delete_RejectsAKeyThatCouldEscapeTheStorage(string key)
    {
        string outside = Path.Combine(Path.GetTempPath(), "lyria-outside-" + Guid.NewGuid().ToString("N") + ".png");
        await File.WriteAllBytesAsync(outside, TestImages.Png(), Token);

        try
        {
            await Assert.ThrowsAsync<ImageStorageException>(() => Create().DeleteAsync(key, Token));
            Assert.True(File.Exists(outside));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ResolveInside_NeverReturnsAPathOutsideTheRoot()
    {
        string root = Path.Combine(_root, "public");

        string resolved = LocalImageStorage.ResolveInside(root, "branches/abc/file.png");

        Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, resolved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConcurrentSaves_NeverCollide_AndAllFilesArePublished()
    {
        LocalImageStorage sut = Create();

        StoredImage[] stored = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            sut.SaveAsync("branches/abc", Guid.NewGuid(), ".png", TestImages.Png(), Token)));

        Assert.Equal(20, stored.Select(s => s.StorageKey).Distinct().Count());
        Assert.Equal(20, Directory.GetFiles(Path.Combine(PublicDirectory, "branches", "abc")).Length);
        Assert.Empty(Directory.GetFiles(TemporaryDirectory));
    }
}
