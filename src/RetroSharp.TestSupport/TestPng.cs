namespace RetroSharp.TestSupport;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

/// <summary>Encodes test art as 8-bit PNG: RGBA pixels, or palette indices with their transparency.</summary>
internal static class TestPng
{
    public static void Write(string path, int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var offset = ((y * width) + x) * 4;
                rgba[offset] = r;
                rgba[offset + 1] = g;
                rgba[offset + 2] = b;
                rgba[offset + 3] = a;
            }
        }

        File.WriteAllBytes(path, EncodeRgba(width, height, rgba));
    }

    // Opaque pixels; null is fully transparent.
    public static void Write(string path, int width, int height, Func<int, int, (byte R, byte G, byte B)?> pixel) =>
        Write(path, width, height, (x, y) => pixel(x, y) is { } rgb ? (rgb.R, rgb.G, rgb.B, (byte)0xFF) : ((byte)0, (byte)0, (byte)0, (byte)0));

    // Sprite frames side by side, each row a string of palette indices from '0'.
    public static void WriteFrames(
        string path,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        params string[][] frames) =>
        Write(path, frameWidth * frames.Length, frameHeight, (x, y) => palette[frames[x / frameWidth][y][x % frameWidth] - '0']);

    public static byte[] EncodeRgba(int width, int height, byte[] rgba) =>
        Encode(width, height, colorType: 6, rgba, width * 4, []);

    public static byte[] EncodeIndexed(int width, int height, byte[] pixels, byte[] palette, byte[] transparency) =>
        Encode(width, height, colorType: 3, pixels, width, [("PLTE", palette), ("tRNS", transparency)]);

    private static byte[] Encode(int width, int height, byte colorType, byte[] pixels, int stride, (string Type, byte[] Data)[] chunks)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            raw.Write(pixels, y * stride, stride);
        }

        var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(output, "IHDR", [.. BigEndian(width), .. BigEndian(height), 8, colorType, 0, 0, 0]);
        foreach (var (type, data) in chunks)
        {
            Chunk(output, type, data);
        }

        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(BigEndian(data.Length));
        output.Write(typeBytes);
        output.Write(data);
        output.Write(BigEndian((int)Crc32([.. typeBytes, .. data])));
    }

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
