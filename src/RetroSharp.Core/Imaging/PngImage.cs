using System.Buffers.Binary;
using System.IO.Compression;

namespace RetroSharp.Core.Imaging;

// Target-neutral PNG decoder and encoder. Produces RGBA pixels for tileset and sprite-sheet
// import, and writes them back for the tools that export pictures. It carries no Game Boy or NES specifics; each target quantizes the RGBA
// pixels into its own tile format.
public sealed class PngImage
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required byte[] RgbaPixels { get; init; }

    public static PngImage Read(string path)
    {
        var bytes = InputFiles.ReadAllBytes(path);
        if (bytes.Length < Signature.Length || !bytes.AsSpan(0, Signature.Length).SequenceEqual(Signature))
        {
            throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' is not a PNG file.");
        }

        int? width = null;
        int? height = null;
        byte? bitDepth = null;
        byte? colorType = null;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var idat = new MemoryStream();

        var offset = Signature.Length;
        while (offset < bytes.Length)
        {
            if (offset + 12 > bytes.Length)
            {
                throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' has a truncated chunk.");
            }

            var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4));
            offset += 4;
            var type = System.Text.Encoding.ASCII.GetString(bytes, offset, 4);
            offset += 4;

            if (length < 0 || offset + length + 4 > bytes.Length)
            {
                throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' has an invalid chunk length.");
            }

            var data = bytes.AsSpan(offset, length);
            offset += length + 4;

            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data[0..4]);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..8]);
                    bitDepth = data[8];
                    colorType = data[9];
                    if (data[10] != 0 || data[11] != 0 || data[12] != 0)
                    {
                        throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' uses unsupported compression, filter, or interlace settings.");
                    }

                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    transparency = data.ToArray();
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
                case "IEND":
                    offset = bytes.Length;
                    break;
            }
        }

        if (width is null || height is null || bitDepth is null || colorType is null)
        {
            throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' is missing its header.");
        }

        if (bitDepth != 8)
        {
            throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' must use 8-bit channels.");
        }

        var bytesPerPixel = colorType switch
        {
            2 => 3,
            3 => 1,
            6 => 4,
            _ => throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' uses unsupported color type {colorType}."),
        };

        if (colorType == 3 && palette is null)
        {
            throw Invalid(path, $"Indexed PNG image '{Path.GetFileName(path)}' is missing its palette.");
        }

        byte[] raw;
        try
        {
            raw = Inflate(idat.ToArray());
        }
        catch (InvalidDataException)
        {
            throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' has image data that cannot be decompressed.");
        }

        var scanlineLength = width.Value * bytesPerPixel;
        var expectedLength = height.Value * (scanlineLength + 1);
        if (raw.Length != expectedLength)
        {
            throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' has unexpected image data length.");
        }

        var pixels = Unfilter(raw, width.Value, height.Value, bytesPerPixel, path);
        return new PngImage
        {
            Width = width.Value,
            Height = height.Value,
            RgbaPixels = colorType switch
            {
                2 => ExpandRgb(pixels),
                3 => ExpandIndexed(pixels, palette!, transparency, path),
                6 => pixels,
                _ => throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' uses unsupported color type {colorType}."),
            },
        };
    }

    public int PixelOffset(int x, int y) => (y * Width + x) * 4;

    /// <summary>The image mirrored left to right.</summary>
    public PngImage MirroredX()
    {
        var pixels = new byte[RgbaPixels.Length];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                RgbaPixels.AsSpan(PixelOffset(Width - 1 - x, y), 4).CopyTo(pixels.AsSpan(PixelOffset(x, y), 4));
            }
        }

        return new PngImage { Width = Width, Height = Height, RgbaPixels = pixels };
    }

    /// <summary>The image as a PNG file of 8-bit RGBA.</summary>
    public byte[] Encode()
    {
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (var y = 0; y < Height; y++)
            {
                zlib.WriteByte(0); // the row's filter: none
                zlib.Write(RgbaPixels, PixelOffset(0, y), Width * 4);
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        (header[8], header[9]) = (8, 6);
        using var file = new MemoryStream();
        file.Write(Signature);
        WriteChunk(file, "IHDR"u8, header);
        WriteChunk(file, "IDAT"u8, data.ToArray());
        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    // The length of the data, the type, the data and the CRC-32 of both.
    private static void WriteChunk(MemoryStream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        file.Write(word);
        byte[] body = [.. type, .. data];
        file.Write(body);
        var crc = 0xFFFFFFFFu;
        foreach (var value in body)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1)));
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        file.Write(word);
    }

    private static byte[] Inflate(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static CompilerDiagnosticException Invalid(string path, string message) =>
        ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, message);

    private static byte[] Unfilter(byte[] raw, int width, int height, int bytesPerPixel, string path)
    {
        var stride = width * bytesPerPixel;
        var result = new byte[stride * height];
        var sourceOffset = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = raw[sourceOffset++];
            var rowOffset = y * stride;
            for (var x = 0; x < stride; x++)
            {
                var value = raw[sourceOffset++];
                var left = x >= bytesPerPixel ? result[rowOffset + x - bytesPerPixel] : 0;
                var up = y > 0 ? result[rowOffset - stride + x] : 0;
                var upLeft = y > 0 && x >= bytesPerPixel ? result[rowOffset - stride + x - bytesPerPixel] : 0;
                result[rowOffset + x] = filter switch
                {
                    0 => value,
                    1 => (byte)(value + left),
                    2 => (byte)(value + up),
                    3 => (byte)(value + ((left + up) / 2)),
                    4 => (byte)(value + Paeth(left, up, upLeft)),
                    _ => throw Invalid(path, $"PNG image '{Path.GetFileName(path)}' uses unsupported filter type {filter}."),
                };
            }
        }

        return result;
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var leftDistance = Math.Abs(estimate - left);
        var upDistance = Math.Abs(estimate - up);
        var upLeftDistance = Math.Abs(estimate - upLeft);

        if (leftDistance <= upDistance && leftDistance <= upLeftDistance) return left;
        return upDistance <= upLeftDistance ? up : upLeft;
    }

    private static byte[] ExpandRgb(byte[] pixels)
    {
        var result = new byte[pixels.Length / 3 * 4];
        for (var i = 0; i < pixels.Length / 3; i++)
        {
            result[i * 4] = pixels[i * 3];
            result[i * 4 + 1] = pixels[i * 3 + 1];
            result[i * 4 + 2] = pixels[i * 3 + 2];
            result[i * 4 + 3] = 255;
        }

        return result;
    }

    private static byte[] ExpandIndexed(byte[] pixels, byte[] palette, byte[]? transparency, string path)
    {
        if (palette.Length % 3 != 0)
        {
            throw Invalid(path, $"Indexed PNG image '{Path.GetFileName(path)}' has an invalid palette.");
        }

        var result = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var index = pixels[i];
            var paletteOffset = index * 3;
            if (paletteOffset + 2 >= palette.Length)
            {
                throw Invalid(path, $"Indexed PNG image '{Path.GetFileName(path)}' references a missing palette color.");
            }

            result[i * 4] = palette[paletteOffset];
            result[i * 4 + 1] = palette[paletteOffset + 1];
            result[i * 4 + 2] = palette[paletteOffset + 2];
            result[i * 4 + 3] = transparency is not null && index < transparency.Length ? transparency[index] : (byte)255;
        }

        return result;
    }
}
