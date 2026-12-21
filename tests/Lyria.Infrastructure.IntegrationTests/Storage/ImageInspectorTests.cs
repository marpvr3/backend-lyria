using Lyria.Application.Abstractions.Storage;
using Lyria.Infrastructure.Storage;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Storage;

public sealed class ImageInspectorTests
{
    private const long Plenty = 100_000_000;

    private readonly ImageInspector _sut = new();

    private ImageInspection Inspect(byte[] content, long maxPixels = Plenty) => _sut.Inspect(content, maxPixels);

    // ---------------------------------------------------------------- válidos

    [Theory]
    [InlineData((byte)0, (byte)8)]
    [InlineData((byte)0, (byte)1)]
    [InlineData((byte)2, (byte)8)]
    [InlineData((byte)2, (byte)16)]
    [InlineData((byte)3, (byte)8)]
    [InlineData((byte)3, (byte)2)]
    [InlineData((byte)4, (byte)8)]
    [InlineData((byte)6, (byte)8)]
    [InlineData((byte)6, (byte)16)]
    public void Png_AllColorTypes_AreValid(byte colorType, byte depth)
    {
        ImageInspection result = Inspect(TestImages.Png(5, 7, colorType, depth));

        Assert.Equal(ImageInspectionStatus.Valid, result.Status);
        Assert.Equal(ImageFormat.Png, result.Format);
        Assert.Equal(5, result.Width);
        Assert.Equal(7, result.Height);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(13, 9)]
    public void Png_Interlaced_IsValid(int width, int height)
    {
        ImageInspection result = Inspect(TestImages.Png(width, height, interlaced: true));

        Assert.Equal(ImageInspectionStatus.Valid, result.Status);
        Assert.Equal(width, result.Width);
        Assert.Equal(height, result.Height);
    }

    [Fact]
    public void Jpeg_Baseline_IsValid()
    {
        ImageInspection result = Inspect(TestImages.Jpeg(32, 16));

        Assert.Equal(ImageInspectionStatus.Valid, result.Status);
        Assert.Equal(ImageFormat.Jpeg, result.Format);
        Assert.Equal(32, result.Width);
        Assert.Equal(16, result.Height);
    }

    [Fact]
    public void Jpeg_Progressive_IsValid()
    {
        Assert.Equal(ImageInspectionStatus.Valid, Inspect(TestImages.Jpeg(sofMarker: 0xC2)).Status);
    }

    [Fact]
    public void Jpeg_WithDataAfterEndOfImage_IsValid()
    {
        // Un JPEG con mapa de ganancia lleva una segunda imagen tras el primer EOI.
        byte[] content = [.. TestImages.Jpeg(), .. TestImages.Jpeg(4, 4)];

        Assert.Equal(ImageInspectionStatus.Valid, Inspect(content).Status);
    }

    [Theory]
    [MemberData(nameof(WebPVariants))]
    public void WebP_AllVariants_AreValid(byte[] content, int width, int height)
    {
        ImageInspection result = Inspect(content);

        Assert.Equal(ImageInspectionStatus.Valid, result.Status);
        Assert.Equal(ImageFormat.WebP, result.Format);
        Assert.Equal(width, result.Width);
        Assert.Equal(height, result.Height);
    }

    public static TheoryData<byte[], int, int> WebPVariants() => new()
    {
        { TestImages.WebPLossless(10, 6), 10, 6 },
        { TestImages.WebPLossy(33, 21), 33, 21 },
        { TestImages.WebPExtended(40, 30), 40, 30 }
    };

    // --------------------------------------------------------- no reconocidos

    [Fact]
    public void Empty_And_Tiny_AreUnrecognized()
    {
        Assert.Equal(ImageInspectionStatus.Unrecognized, Inspect([]).Status);
        Assert.Equal(ImageInspectionStatus.Unrecognized, Inspect([0xFF]).Status);
    }

    [Theory]
    [InlineData("GIF89a")]
    [InlineData("<?php echo 1; ?>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("MZ\u0090\u0000\u0003")]
    [InlineData("%PDF-1.7")]
    [InlineData("BM123456")]
    public void OtherFormats_AreUnrecognized(string text)
    {
        Assert.Equal(
            ImageInspectionStatus.Unrecognized,
            Inspect(System.Text.Encoding.Latin1.GetBytes(text)).Status);
    }

    [Fact]
    public void WebP_Animated_IsNotSupported()
    {
        Assert.Equal(ImageInspectionStatus.Unrecognized, Inspect(TestImages.WebPExtended(animated: true)).Status);
    }

    [Fact]
    public void Jpeg_Lossless_And_Arithmetic_AreNotSupported()
    {
        Assert.Equal(ImageInspectionStatus.Unrecognized, Inspect(TestImages.Jpeg(sofMarker: 0xC3)).Status);
        Assert.Equal(ImageInspectionStatus.Unrecognized, Inspect(TestImages.Jpeg(sofMarker: 0xC9)).Status);
    }

    // ------------------------------------------------------------- corruptos

    [Fact]
    public void Png_Truncated_IsCorrupted()
    {
        byte[] png = TestImages.Png(20, 20);

        foreach (int cut in new[] { 9, 20, 33, png.Length / 2, png.Length - 13, png.Length - 1 })
        {
            Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(png[..cut]).Status);
        }
    }

    [Fact]
    public void Png_FlippedByteInData_IsCorrupted()
    {
        byte[] png = TestImages.Png(20, 20);
        png[png.Length / 2] ^= 0xFF;

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(png).Status);
    }

    [Fact]
    public void Png_WrongChunkCrc_IsCorrupted()
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        header[3] = 4;
        header[7] = 4;
        header[8] = 8;
        header[9] = 2;
        TestImages.WriteChunk(output, "IHDR", header, corruptCrc: true);

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(output.ToArray()).Status);
    }

    [Fact]
    public void Png_DataTooShortForItsDimensions_IsCorrupted()
    {
        // El encabezado declara 100x100, pero los datos (con CRC válidos) solo alcanzan para 4x3.
        Assert.Equal(
            ImageInspectionStatus.Corrupted,
            Inspect(TestImages.Png(100, 100, dataWidth: 4, dataHeight: 3)).Status);
    }

    [Fact]
    public void Png_DataLongerThanItsDimensions_IsCorrupted()
    {
        // El encabezado declara 4x3, pero los datos traen líneas de más.
        Assert.Equal(
            ImageInspectionStatus.Corrupted,
            Inspect(TestImages.Png(4, 3, dataWidth: 100, dataHeight: 100)).Status);
    }

    [Fact]
    public void Png_TrailingDataAfterEnd_IsCorrupted()
    {
        byte[] content = [.. TestImages.Png(), .. "<?php system($_GET['c']); ?>"u8.ToArray()];

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(content).Status);
    }

    [Fact]
    public void Png_WithoutImageData_IsCorrupted()
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        header[3] = 4;
        header[7] = 4;
        header[8] = 8;
        header[9] = 2;
        TestImages.WriteChunk(output, "IHDR", header);
        TestImages.WriteChunk(output, "IEND", []);

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(output.ToArray()).Status);
    }

    [Fact]
    public void Png_PaletteImageWithoutPalette_IsCorrupted()
    {
        Assert.Equal(
            ImageInspectionStatus.Corrupted,
            Inspect(TestImages.Png(4, 3, colorType: 3, depth: 8, omitPalette: true)).Status);
    }

    [Fact]
    public void Png_ImpossibleColorTypeAndDepth_IsCorrupted()
    {
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(TestImages.Png(4, 3, colorType: 2, depth: 4)).Status);
    }

    [Fact]
    public void Jpeg_WithoutEndOfImage_IsCorrupted()
    {
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(TestImages.Jpeg(withEndOfImage: false)).Status);
    }

    [Fact]
    public void Jpeg_Truncated_IsCorrupted()
    {
        byte[] jpeg = TestImages.Jpeg();

        foreach (int cut in new[] { 3, 10, 25, jpeg.Length - 8, jpeg.Length - 3 })
        {
            Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(jpeg[..cut]).Status);
        }
    }

    [Fact]
    public void Jpeg_WithZeroDimensions_IsCorrupted()
    {
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(TestImages.Jpeg(0, 8)).Status);
    }

    [Fact]
    public void Jpeg_OnlyHeader_IsCorrupted()
    {
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect([0xFF, 0xD8, 0xFF]).Status);
    }

    [Fact]
    public void WebP_RiffSizeDoesNotMatchFile_IsCorrupted()
    {
        byte[] webp = TestImages.WebPLossless();

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(webp[..^3]).Status);
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect([.. webp, 0x00, 0x00]).Status);
    }

    [Fact]
    public void WebP_WithoutImageChunk_IsCorrupted()
    {
        byte[] content = TestImages.WebPContainer(("EXIF", new byte[8]));

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(content).Status);
    }

    [Fact]
    public void WebP_CanvasDoesNotMatchImage_IsCorrupted()
    {
        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(TestImages.WebPExtended(10, 6, canvasWidth: 99)).Status);
    }

    [Fact]
    public void WebP_LossyWithoutKeyFrameStartCode_IsCorrupted()
    {
        byte[] webp = TestImages.WebPLossy();
        int vp8 = IndexOf(webp, "VP8 "u8);
        webp[vp8 + 8 + 3] = 0x00;

        Assert.Equal(ImageInspectionStatus.Corrupted, Inspect(webp).Status);
    }

    // ------------------------------------------------------------- límites

    [Fact]
    public void MorePixelsThanAllowed_IsRejected_ForEveryFormat()
    {
        Assert.Equal(ImageInspectionStatus.TooManyPixels, Inspect(TestImages.Png(100, 100), maxPixels: 9_999).Status);
        Assert.Equal(ImageInspectionStatus.TooManyPixels, Inspect(TestImages.Jpeg(100, 100), maxPixels: 9_999).Status);
        Assert.Equal(ImageInspectionStatus.TooManyPixels, Inspect(TestImages.WebPLossless(100, 100), maxPixels: 9_999).Status);
    }

    [Fact]
    public void ExactlyTheAllowedPixels_IsAccepted()
    {
        Assert.Equal(ImageInspectionStatus.Valid, Inspect(TestImages.Png(100, 100), maxPixels: 10_000).Status);
    }

    [Fact]
    public void SideLongerThanTheMaximum_IsRejected_EvenWithFewPixels()
    {
        // 1 x 20000: pocos píxeles, pero un lado enorme obligaría a recorrer demasiadas líneas.
        Assert.Equal(ImageInspectionStatus.TooManyPixels, Inspect(TestImages.Png(1, 20_000), maxPixels: Plenty).Status);
    }

    [Fact]
    public void Png_HugeDeclaredDimensions_AreRejectedWithoutDecompressing()
    {
        // Encabezado bien formado de 30000 x 30000 con un solo byte de datos: una bomba de descompresión.
        // Si se intentara descomprimir, el flujo no alcanzaría; el resultado correcto es el rechazo por
        // tamaño, que se decide antes de tocar los datos.
        byte[] png = TestImages.Png(30_000, 30_000, dataWidth: 1, dataHeight: 1);

        Assert.Equal(ImageInspectionStatus.TooManyPixels, Inspect(png).Status);
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> pattern) => data.AsSpan().IndexOf(pattern);
}
