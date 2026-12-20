using System.Buffers.Binary;
using System.IO.Compression;

namespace RetroSharp.AI.Host;

/// <summary>
/// A PNG image: a tileset's art, which a bundle carries (<see cref="AISceneView"/>), or the frame a RetroArch posts
/// (<see cref="RetroArchUdpConnection"/>): <see cref="Width"/> by <see cref="Height"/> pixels, row by row, each
/// <c>0xAARRGGBB</c>. It reads what the build's importer reads: 8-bit RGB, RGBA and indexed
/// colour (with <c>tRNS</c>), not interlaced. The host takes no project reference, so it reads them itself, as it writes
/// its own (<see cref="AIScreenView.ToPng"/>).
/// </summary>
internal sealed class AIPng
{
    private AIPng(int width, int height, uint[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public IReadOnlyList<uint> Pixels { get; }

    /// <summary>The image at <paramref name="path"/>; one the host cannot read is the bundle's error, naming the file.</summary>
    public static AIPng Read(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AIManifestException($"Failed to read the image '{path}': {ex.Message}", ex);
        }

        return Read(bytes, why => new AIManifestException($"The image '{path}' {why}: a tileset's image is an 8-bit RGB, RGBA or indexed PNG, as the build reads it."));
    }

    /// <summary>The image <paramref name="bytes"/> hold; one the host cannot read throws what <paramref name="invalid"/> makes of why.</summary>
    public static AIPng Read(byte[] bytes, Func<string, Exception> invalid)
    {
        Exception Invalid(string why) => invalid(why);
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        if (!bytes.AsSpan().StartsWith(signature))
        {
            throw Invalid("is not a PNG");
        }

        var (width, height, depth, colorType, interlace) = (0, 0, 0, -1, 0);
        byte[] palette = [];
        byte[] alphas = [];
        using var compressed = new MemoryStream();
        for (var at = signature.Length; at + 8 <= bytes.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at));
            if (length < 0 || length > bytes.Length - at - 12)
            {
                throw Invalid("is cut short");
            }

            var data = bytes.AsSpan(at + 8, length);
            switch (System.Text.Encoding.ASCII.GetString(bytes, at + 4, 4))
            {
                case "IHDR":
                    if (length != 13)
                    {
                        throw Invalid($"has a header of {length} bytes");
                    }

                    (width, height, depth, colorType, interlace) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]), data[8], data[9], data[12]);
                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    alphas = data.ToArray();
                    break;
                case "IDAT":
                    compressed.Write(data);
                    break;
            }

            at += 12 + length;
        }

        var channels = colorType switch { 2 => 3, 3 => 1, 6 => 4, _ => 0 };
        if (depth != 8 || channels == 0 || interlace != 0 || width <= 0 || height <= 0)
        {
            throw Invalid($"has {depth}-bit channels of colour type {colorType}{(interlace != 0 ? ", interlaced" : string.Empty)}");
        }

        // Deflate packs at most 1032 bytes into one, so an image that declares more rows than its data can hold is
        // refused before any is allocated.
        if ((long)height * (((long)width * channels) + 1) > Math.Min(compressed.Length * 1032, Array.MaxLength))
        {
            throw Invalid($"declares {width} by {height} pixels, more than its data holds");
        }

        var stride = width * channels;
        var rows = new byte[height * (stride + 1)];
        try
        {
            compressed.Position = 0;
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            zlib.ReadExactly(rows);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            throw Invalid("holds image data that does not inflate to its size");
        }

        // Each row: its filter, then its bytes, each filtered against the one to its left and the row above.
        var raw = new byte[height * stride];
        for (var y = 0; y < height; y++)
        {
            var filter = rows[y * (stride + 1)];
            for (var x = 0; x < stride; x++)
            {
                int left = x >= channels ? raw[(y * stride) + x - channels] : 0;
                int up = y > 0 ? raw[((y - 1) * stride) + x] : 0;
                int upLeft = y > 0 && x >= channels ? raw[((y - 1) * stride) + x - channels] : 0;
                var predicted = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw Invalid($"uses filter {filter}"),
                };
                raw[(y * stride) + x] = (byte)(rows[(y * (stride + 1)) + 1 + x] + predicted);
            }
        }

        var pixels = new uint[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var at = i * channels;
            pixels[i] = colorType switch
            {
                2 => 0xFF000000u | ((uint)raw[at] << 16) | ((uint)raw[at + 1] << 8) | raw[at + 2],
                6 => ((uint)raw[at + 3] << 24) | ((uint)raw[at] << 16) | ((uint)raw[at + 1] << 8) | raw[at + 2],
                _ => (raw[at] * 3) + 2 < palette.Length
                    ? ((raw[at] < alphas.Length ? (uint)alphas[raw[at]] : 0xFF) << 24) | ((uint)palette[raw[at] * 3] << 16) | ((uint)palette[(raw[at] * 3) + 1] << 8) | palette[(raw[at] * 3) + 2]
                    : throw Invalid($"uses colour {raw[at]}, which its palette does not hold"),
            };
        }

        return new AIPng(width, height, pixels);
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var (toLeft, toUp, toUpLeft) = (Math.Abs(estimate - left), Math.Abs(estimate - up), Math.Abs(estimate - upLeft));
        return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
    }
}
