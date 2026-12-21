using System.Buffers.Binary;
using System.IO.Compression;

namespace Lyria.Infrastructure.IntegrationTests.Storage;

/// <summary>
/// Generadores de imágenes sintéticas para las pruebas. El PNG es un archivo real (zlib y CRC
/// correctos); el JPEG y el WebP reproducen la estructura que el analizador valida.
/// </summary>
internal static class TestImages
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    // ------------------------------------------------------------------ PNG

    public static byte[] Png(
        int width = 4,
        int height = 3,
        byte colorType = 2,
        byte depth = 8,
        bool interlaced = false,
        bool withPalette = false,
        bool omitPalette = false,
        int? dataWidth = null,
        int? dataHeight = null)
    {
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        int bitsPerPixel = channels * depth;

        using var raw = new MemoryStream();

        // Las dimensiones del encabezado y las de los datos pueden diferir (archivos incoherentes).
        foreach ((int rows, int rowBytes) in PngPasses(
                     dataWidth ?? width, dataHeight ?? height, bitsPerPixel, interlaced))
        {
            for (int row = 0; row < rows; row++)
            {
                raw.WriteByte(0);
                raw.Write(new byte[rowBytes]);
            }
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = depth;
        header[9] = colorType;
        header[12] = (byte)(interlaced ? 1 : 0);
        WriteChunk(output, "IHDR", header);

        if ((colorType == 3 || withPalette) && !omitPalette)
        {
            WriteChunk(output, "PLTE", [10, 20, 30, 40, 50, 60]);
        }

        WriteChunk(output, "IDAT", Deflate(raw.ToArray()));
        WriteChunk(output, "IEND", []);

        return output.ToArray();
    }

    public static IEnumerable<(int Rows, int RowBytes)> PngPasses(int width, int height, int bitsPerPixel, bool interlaced)
    {
        if (!interlaced)
        {
            yield return (height, ((width * bitsPerPixel) + 7) / 8);
            yield break;
        }

        int[] startX = [0, 4, 0, 2, 0, 1, 0];
        int[] startY = [0, 0, 4, 0, 2, 0, 1];
        int[] stepX = [8, 8, 4, 4, 2, 2, 1];
        int[] stepY = [8, 8, 8, 4, 4, 2, 2];

        for (int pass = 0; pass < 7; pass++)
        {
            int passWidth = (width - startX[pass] + stepX[pass] - 1) / stepX[pass];
            int passHeight = (height - startY[pass] + stepY[pass] - 1) / stepY[pass];

            if (passWidth > 0 && passHeight > 0)
            {
                yield return (passHeight, ((passWidth * bitsPerPixel) + 7) / 8);
            }
        }
    }

    /// <summary>Escribe un fragmento PNG con su CRC; <paramref name="corruptCrc"/> lo invalida.</summary>
    public static void WriteChunk(Stream output, string type, byte[] data, bool corruptCrc = false)
    {
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        output.Write(length);

        byte[] body = [.. typeBytes, .. data];
        output.Write(body);

        byte[] crc = new byte[4];
        uint value = Crc32(body);
        BinaryPrimitives.WriteUInt32BigEndian(crc, corruptCrc ? ~value : value);
        output.Write(crc);
    }

    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();

        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    // ----------------------------------------------------------------- JPEG

    public static byte[] Jpeg(int width = 16, int height = 8, bool withEndOfImage = true, byte sofMarker = 0xC0)
    {
        using var output = new MemoryStream();
        output.Write([0xFF, 0xD8]);

        // APP0 (JFIF)
        output.Write([0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);

        // DQT
        output.Write([0xFF, 0xDB, 0x00, 0x43, 0x00]);
        output.Write(new byte[64]);

        // SOF
        output.Write([0xFF, sofMarker, 0x00, 0x11, 0x08]);
        output.WriteByte((byte)(height >> 8));
        output.WriteByte((byte)height);
        output.WriteByte((byte)(width >> 8));
        output.WriteByte((byte)width);
        output.Write([0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);

        // SOS + datos con un 0xFF 0x00 de relleno y un reinicio
        output.Write([0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00]);
        output.Write([0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD0, 0x78, 0x9A]);

        if (withEndOfImage)
        {
            output.Write([0xFF, 0xD9]);
        }

        return output.ToArray();
    }

    // ----------------------------------------------------------------- WebP

    /// <summary>WebP sin pérdida (VP8L).</summary>
    public static byte[] WebPLossless(int width = 10, int height = 6)
    {
        byte[] payload = new byte[13];
        payload[0] = 0x2F;
        uint bits = (uint)(width - 1) | ((uint)(height - 1) << 14);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1), bits);

        return WebPContainer(("VP8L", payload));
    }

    /// <summary>WebP con pérdida (VP8, cuadro clave).</summary>
    public static byte[] WebPLossy(int width = 10, int height = 6)
    {
        byte[] payload = new byte[12];
        payload[3] = 0x9D;
        payload[4] = 0x01;
        payload[5] = 0x2A;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8), (ushort)height);

        return WebPContainer(("VP8 ", payload));
    }

    /// <summary>WebP extendido (VP8X + VP8L).</summary>
    public static byte[] WebPExtended(int width = 10, int height = 6, int? canvasWidth = null, bool animated = false)
    {
        byte[] extended = new byte[10];
        extended[0] = (byte)(animated ? 0x02 : 0x00);
        int canvas = (canvasWidth ?? width) - 1;
        extended[4] = (byte)canvas;
        extended[5] = (byte)(canvas >> 8);
        extended[6] = (byte)(canvas >> 16);
        extended[7] = (byte)(height - 1);

        byte[] payload = new byte[13];
        payload[0] = 0x2F;
        BinaryPrimitives.WriteUInt32LittleEndian(
            payload.AsSpan(1), (uint)(width - 1) | ((uint)(height - 1) << 14));

        return WebPContainer(("VP8X", extended), ("VP8L", payload));
    }

    public static byte[] WebPContainer(params (string Type, byte[] Payload)[] chunks)
    {
        using var body = new MemoryStream();
        body.Write("WEBP"u8);

        foreach ((string type, byte[] payload) in chunks)
        {
            body.Write(System.Text.Encoding.ASCII.GetBytes(type));
            byte[] size = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)payload.Length);
            body.Write(size);
            body.Write(payload);

            if ((payload.Length & 1) == 1)
            {
                body.WriteByte(0);
            }
        }

        using var output = new MemoryStream();
        output.Write("RIFF"u8);
        byte[] total = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(total, (uint)body.Length);
        output.Write(total);
        output.Write(body.ToArray());

        return output.ToArray();
    }

    // ------------------------------------------------------------------ CRC

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;

        foreach (byte value in data)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFF;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];

        for (uint n = 0; n < 256; n++)
        {
            uint value = n;

            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            }

            table[n] = value;
        }

        return table;
    }
}
