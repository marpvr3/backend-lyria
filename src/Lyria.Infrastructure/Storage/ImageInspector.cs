using System.Buffers.Binary;
using System.IO.Compression;
using Lyria.Application.Abstractions.Storage;

namespace Lyria.Infrastructure.Storage;

/// <summary>
/// Analiza la firma y la estructura de JPEG, PNG y WebP sin bibliotecas externas.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qué garantiza:</b> que el contenido real es uno de los tres formatos (la firma manda, no la
/// extensión ni el tipo de contenido del cliente); que la estructura está completa y es coherente
/// (marcadores JPEG hasta el fin de imagen, todos los fragmentos PNG con su CRC y el flujo de datos
/// descomprimido con el tamaño exacto que dictan las dimensiones, contenedor WebP con tamaños
/// consistentes); y que las dimensiones están dentro de los límites.
/// </para>
/// <para>
/// <b>Qué no hace:</b> no decodifica los píxeles de JPEG ni de WebP, ni reencoda la imagen (por lo
/// que conserva metadatos EXIF). La publicación compensa esto: se sirve con
/// <c>X-Content-Type-Options: nosniff</c>, solo con tipos de imagen y sin ejecución. Si se necesitara
/// reencodar o decodificar, este puerto permite sustituir la implementación por una biblioteca.
/// </para>
/// </remarks>
internal sealed class ImageInspector : IImageInspector
{
    /// <summary>Lado máximo. Acota el trabajo de la validación y coincide con el límite de WebP.</summary>
    internal const int MaxSide = 16383;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly uint[] Crc32Table = BuildCrcTable();

    private static readonly int[] AdamStartX = [0, 4, 0, 2, 0, 1, 0];
    private static readonly int[] AdamStartY = [0, 0, 4, 0, 2, 0, 1];
    private static readonly int[] AdamStepX = [8, 8, 4, 4, 2, 2, 1];
    private static readonly int[] AdamStepY = [8, 8, 8, 4, 4, 2, 2];

    public ImageInspection Inspect(ReadOnlySpan<byte> content, long maxPixels)
    {
        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            return InspectJpeg(content, maxPixels);
        }

        if (content.Length >= PngSignature.Length && content[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            return InspectPng(content, maxPixels);
        }

        if (content.Length >= 12
            && content[..4].SequenceEqual("RIFF"u8)
            && content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return InspectWebP(content, maxPixels);
        }

        return ImageInspection.Unrecognized;
    }

    // ---------------------------------------------------------------- JPEG

    private static ImageInspection InspectJpeg(ReadOnlySpan<byte> data, long maxPixels)
    {
        ImageInspection corrupted = ImageInspection.Corrupted(ImageFormat.Jpeg);

        int position = 2;
        bool frameSeen = false;
        bool scanSeen = false;
        int width = 0;
        int height = 0;

        while (true)
        {
            if (position >= data.Length || data[position] != 0xFF)
            {
                return corrupted;
            }

            while (position < data.Length && data[position] == 0xFF)
            {
                position++;
            }

            if (position >= data.Length)
            {
                return corrupted;
            }

            byte marker = data[position++];

            // Marcadores sin longitud: TEM y RSTn se toleran; un cero o un segundo SOI no son válidos.
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            if (marker is 0x00 or 0xD8)
            {
                return corrupted;
            }

            if (marker == 0xD9)
            {
                // Fin de imagen: solo es válido si hubo cuadro y al menos un barrido. Lo que haya
                // después (por ejemplo la segunda imagen de un JPEG con mapa de ganancia) no se evalúa.
                return frameSeen && scanSeen
                    ? Finish(ImageFormat.Jpeg, width, height, maxPixels)
                    : corrupted;
            }

            if (position + 2 > data.Length)
            {
                return corrupted;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);

            if (length < 2 || position + length > data.Length)
            {
                return corrupted;
            }

            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
            {
                // Solo se aceptan los modos habituales: secuencial base (C0), extendido (C1) y progresivo (C2).
                if (marker is not (0xC0 or 0xC1 or 0xC2))
                {
                    return ImageInspection.Unrecognized;
                }

                if (frameSeen || length < 8)
                {
                    return corrupted;
                }

                byte precision = data[position + 2];
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 3)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 5)..]);
                byte components = data[position + 7];

                if (precision != 8 || width == 0 || height == 0
                    || components is not (1 or 3 or 4)
                    || length != 8 + (3 * components))
                {
                    return corrupted;
                }

                frameSeen = true;
            }

            position += length;

            if (marker != 0xDA)
            {
                continue;
            }

            if (!frameSeen)
            {
                return corrupted;
            }

            scanSeen = true;

            // Datos del barrido: hasta el siguiente marcador real (no un 0x00 de relleno ni un RSTn).
            while (true)
            {
                int next = data[position..].IndexOf((byte)0xFF);

                if (next < 0)
                {
                    return corrupted;
                }

                position += next;

                if (position + 1 >= data.Length)
                {
                    return corrupted;
                }

                byte following = data[position + 1];

                if (following == 0x00 || following is >= 0xD0 and <= 0xD7)
                {
                    position += 2;
                    continue;
                }

                if (following == 0xFF)
                {
                    position++;
                    continue;
                }

                break;
            }
        }
    }

    // ----------------------------------------------------------------- PNG

    private static ImageInspection InspectPng(ReadOnlySpan<byte> data, long maxPixels)
    {
        ImageInspection corrupted = ImageInspection.Corrupted(ImageFormat.Png);

        int position = PngSignature.Length;

        if (!TryReadPngChunk(data, position, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> payload, out int next)
            || !type.SequenceEqual("IHDR"u8)
            || payload.Length != 13)
        {
            return corrupted;
        }

        uint widthValue = BinaryPrimitives.ReadUInt32BigEndian(payload);
        uint heightValue = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
        byte depth = payload[8];
        byte colorType = payload[9];
        byte compression = payload[10];
        byte filter = payload[11];
        byte interlace = payload[12];

        if (widthValue == 0 || heightValue == 0 || widthValue > int.MaxValue || heightValue > int.MaxValue
            || compression != 0 || filter != 0 || interlace > 1
            || !IsValidPngDepth(colorType, depth))
        {
            return corrupted;
        }

        int width = (int)widthValue;
        int height = (int)heightValue;

        // Se comprueban los límites antes de descomprimir nada.
        ImageInspection limits = Finish(ImageFormat.Png, width, height, maxPixels);
        if (limits.Status != ImageInspectionStatus.Valid)
        {
            return limits;
        }

        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        int bitsPerPixel = channels * depth;

        position = next;
        using var imageData = new MemoryStream();
        bool paletteSeen = false;
        bool dataSeen = false;
        bool dataEnded = false;
        bool endSeen = false;

        while (!endSeen)
        {
            if (!TryReadPngChunk(data, position, out type, out payload, out next))
            {
                return corrupted;
            }

            if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded || (colorType == 3 && !paletteSeen))
                {
                    return corrupted;
                }

                dataSeen = true;
                imageData.Write(payload);
            }
            else
            {
                dataEnded = dataEnded || dataSeen;

                if (type.SequenceEqual("PLTE"u8))
                {
                    if (paletteSeen || dataSeen || colorType is 0 or 4
                        || payload.Length is 0 or > 768 || payload.Length % 3 != 0)
                    {
                        return corrupted;
                    }

                    paletteSeen = true;
                }
                else if (type.SequenceEqual("IEND"u8))
                {
                    if (payload.Length != 0 || next != data.Length)
                    {
                        return corrupted;
                    }

                    endSeen = true;
                }
                else if (type.SequenceEqual("IHDR"u8) || char.IsAsciiLetterUpper((char)type[0]))
                {
                    // Un fragmento crítico desconocido no puede ignorarse con seguridad.
                    return corrupted;
                }
            }

            position = next;
        }

        if (!dataSeen || (colorType == 3 && !paletteSeen))
        {
            return corrupted;
        }

        imageData.Position = 0;

        return VerifyPngImageData(imageData, width, height, bitsPerPixel, interlace == 1)
            ? limits
            : corrupted;
    }

    private static bool IsValidPngDepth(byte colorType, byte depth) => colorType switch
    {
        0 => depth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => depth is 8 or 16,
        3 => depth is 1 or 2 or 4 or 8,
        _ => false
    };

    /// <summary>
    /// Descomprime el flujo zlib y comprueba que contiene exactamente las líneas que dictan las
    /// dimensiones, cada una con un filtro válido. Detecta imágenes truncadas o alteradas.
    /// </summary>
    private static bool VerifyPngImageData(
        MemoryStream compressed,
        int width,
        int height,
        int bitsPerPixel,
        bool interlaced)
    {
        var passes = new List<(int Rows, long RowBytes)>();

        if (interlaced)
        {
            for (int pass = 0; pass < 7; pass++)
            {
                int passWidth = (width - AdamStartX[pass] + AdamStepX[pass] - 1) / AdamStepX[pass];
                int passHeight = (height - AdamStartY[pass] + AdamStepY[pass] - 1) / AdamStepY[pass];

                if (passWidth > 0 && passHeight > 0)
                {
                    passes.Add((passHeight, (((long)passWidth * bitsPerPixel) + 7) / 8));
                }
            }
        }
        else
        {
            passes.Add((height, (((long)width * bitsPerPixel) + 7) / 8));
        }

        try
        {
            using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
            byte[] scratch = new byte[64 * 1024];
            Span<byte> filterByte = stackalloc byte[1];

            foreach ((int rows, long rowBytes) in passes)
            {
                for (int row = 0; row < rows; row++)
                {
                    if (inflater.Read(filterByte) != 1 || filterByte[0] > 4)
                    {
                        return false;
                    }

                    long remaining = rowBytes;

                    while (remaining > 0)
                    {
                        int read = inflater.Read(scratch, 0, (int)Math.Min(scratch.Length, remaining));

                        if (read == 0)
                        {
                            return false;
                        }

                        remaining -= read;
                    }
                }
            }

            // No debe sobrar nada: ni datos extra ni un flujo sin terminar.
            return inflater.Read(filterByte) == 0;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool TryReadPngChunk(
        ReadOnlySpan<byte> data,
        int position,
        out ReadOnlySpan<byte> type,
        out ReadOnlySpan<byte> payload,
        out int next)
    {
        type = default;
        payload = default;
        next = 0;

        if (position + 12 > data.Length)
        {
            return false;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);

        if (length > int.MaxValue || position + 12L + length > data.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> typeAndPayload = data.Slice(position + 4, 4 + (int)length);
        uint expected = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8 + (int)length)..]);

        if (Crc32(typeAndPayload) != expected)
        {
            return false;
        }

        type = typeAndPayload[..4];
        payload = typeAndPayload[4..];
        next = position + 12 + (int)length;

        return true;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;

        foreach (byte value in data)
        {
            crc = Crc32Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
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

    // ---------------------------------------------------------------- WebP

    private static ImageInspection InspectWebP(ReadOnlySpan<byte> data, long maxPixels)
    {
        ImageInspection corrupted = ImageInspection.Corrupted(ImageFormat.WebP);

        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);

        // El tamaño que declara el contenedor debe coincidir con el archivo: detecta truncamientos.
        if (riffSize < 12 || (long)riffSize + 8 != data.Length)
        {
            return corrupted;
        }

        int position = 12;
        int width = 0;
        int height = 0;
        int canvasWidth = 0;
        int canvasHeight = 0;
        bool extended = false;
        bool imageSeen = false;
        bool first = true;

        while (position < data.Length)
        {
            if (position + 8 > data.Length)
            {
                return corrupted;
            }

            ReadOnlySpan<byte> fourCc = data.Slice(position, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            int start = position + 8;
            long end = (long)start + size;
            long padded = end + (size & 1);

            if (padded > data.Length)
            {
                return corrupted;
            }

            ReadOnlySpan<byte> payload = data.Slice(start, (int)size);
            bool isVp8 = fourCc.SequenceEqual("VP8 "u8);
            bool isVp8L = fourCc.SequenceEqual("VP8L"u8);
            bool isVp8X = fourCc.SequenceEqual("VP8X"u8);

            if (first && !(isVp8 || isVp8L || isVp8X))
            {
                return corrupted;
            }

            first = false;

            if (fourCc.SequenceEqual("ANIM"u8) || fourCc.SequenceEqual("ANMF"u8))
            {
                // Las imágenes animadas no están soportadas.
                return ImageInspection.Unrecognized;
            }

            if (isVp8X)
            {
                if (position != 12 || extended || payload.Length < 10)
                {
                    return corrupted;
                }

                if ((payload[0] & 0x02) != 0)
                {
                    return ImageInspection.Unrecognized;
                }

                extended = true;
                canvasWidth = 1 + (payload[4] | (payload[5] << 8) | (payload[6] << 16));
                canvasHeight = 1 + (payload[7] | (payload[8] << 8) | (payload[9] << 16));
            }
            else if (isVp8)
            {
                // Cabecera de un cuadro clave: etiqueta de 3 bytes, código de inicio y dimensiones.
                if (imageSeen || payload.Length < 10 || (payload[0] & 0x01) != 0
                    || payload[3] != 0x9D || payload[4] != 0x01 || payload[5] != 0x2A)
                {
                    return corrupted;
                }

                width = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]) & 0x3FFF;
                height = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]) & 0x3FFF;
                imageSeen = true;
            }
            else if (isVp8L)
            {
                if (imageSeen || payload.Length < 5 || payload[0] != 0x2F)
                {
                    return corrupted;
                }

                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);

                if ((bits >> 29) != 0)
                {
                    return corrupted;
                }

                width = (int)(bits & 0x3FFF) + 1;
                height = (int)((bits >> 14) & 0x3FFF) + 1;
                imageSeen = true;
            }

            position = (int)padded;
        }

        if (!imageSeen || width == 0 || height == 0)
        {
            return corrupted;
        }

        if (extended && (canvasWidth != width || canvasHeight != height))
        {
            return corrupted;
        }

        return Finish(ImageFormat.WebP, width, height, maxPixels);
    }

    // -------------------------------------------------------------- límites

    private static ImageInspection Finish(ImageFormat format, int width, int height, long maxPixels)
    {
        if (width > MaxSide || height > MaxSide || (long)width * height > maxPixels)
        {
            return new ImageInspection(ImageInspectionStatus.TooManyPixels, format, width, height);
        }

        return new ImageInspection(ImageInspectionStatus.Valid, format, width, height);
    }
}
