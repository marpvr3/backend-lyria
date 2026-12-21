using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Media;
using Lyria.Application.UnitTests.Fakes;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Media;

public sealed class ImageUploadValidatorTests
{
    private readonly FakeImageInspector _inspector = new();
    private readonly FakeImageUploadPolicy _policy = new();
    private readonly ImageUploadValidator _sut;

    public ImageUploadValidatorTests()
    {
        _sut = new ImageUploadValidator(_policy, _inspector);
    }

    private Task<Lyria.Application.Common.Results.Result<ValidatedImage>> Validate(byte[] bytes, string? name) =>
        _sut.ValidateAsync(new MemoryStream(bytes), name, CancellationToken.None);

    [Theory]
    [InlineData("foto.png", "foto.png")]
    [InlineData("../../etc/passwd.png", "passwd.png")]
    [InlineData("C:\\Users\\x\\mi foto.png", "mi foto.png")]
    [InlineData("a<b>c:d|e?f*g\".png", "abcdefg.png")]
    [InlineData("con\u0001trol.png", "control.png")]
    [InlineData("...png", "imagen.png")]
    [InlineData(".png", "imagen.png")]
    [InlineData("  espacios  .png", "espacios.png")]
    public async Task TheDisplayName_IsSanitized_AndGetsTheCanonicalExtension(string original, string expected)
    {
        var result = await Validate([1, 2, 3], original);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.FileName);
    }

    [Fact]
    public async Task ADisplayName_IsTruncatedToTheColumnLength()
    {
        var result = await Validate([1, 2, 3], new string('a', 400) + ".png");

        Assert.Equal(255, result.Value.FileName.Length);
        Assert.EndsWith(".png", result.Value.FileName);
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg, "foto.JPG", ".jpg", "image/jpeg")]
    [InlineData(ImageFormat.Jpeg, "foto.jpeg", ".jpg", "image/jpeg")]
    [InlineData(ImageFormat.Png, "foto.PNG", ".png", "image/png")]
    [InlineData(ImageFormat.WebP, "foto.webp", ".webp", "image/webp")]
    public async Task TheFormat_ComesFromTheContent_NotFromTheClient(
        ImageFormat format, string name, string extension, string mime)
    {
        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, format, 8, 8);

        var result = await Validate([1, 2, 3], name);

        Assert.True(result.IsSuccess);
        Assert.Equal(extension, result.Value.Extension);
        Assert.Equal(mime, result.Value.MimeType);
        Assert.EndsWith(extension, result.Value.FileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABodyLargerThanTheLimit_IsNeverFullyBuffered()
    {
        _policy.MaxFileSizeBytes = 10;
        using var endless = new EndlessStream();

        var result = await _sut.ValidateAsync(endless, "foto.png", CancellationToken.None);

        Assert.Equal("Image.TooLarge", result.Error.Code);
        // Se leyó como mucho el límite más un byte (en bloques), no el cuerpo entero.
        Assert.True(endless.BytesRead <= 81920, $"Se leyeron {endless.BytesRead} bytes.");
    }

    [Fact]
    public async Task OnlyTheConfiguredFormats_AreAccepted()
    {
        _policy.AllowedFormats = new HashSet<ImageFormat> { ImageFormat.WebP };

        var result = await Validate([1, 2, 3], "foto.png");

        Assert.Equal("Image.UnsupportedFormat", result.Error.Code);
        Assert.Equal(0, _inspector.Calls);
    }

    [Fact]
    public async Task ADecoyContentType_CannotChangeTheOutcome_BecauseItIsNeverRead()
    {
        // El validador solo recibe flujo y nombre: no existe forma de que el tipo declarado influya.
        _inspector.Result = ImageInspection.Unrecognized;

        var result = await Validate([0x4D, 0x5A], "ejecutable.png");

        Assert.Equal("Image.UnsupportedFormat", result.Error.Code);
    }

    private sealed class EndlessStream : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            BytesRead += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
