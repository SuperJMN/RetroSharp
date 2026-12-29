namespace RetroSharp.Art;

using RetroSharp.Core.Imaging;

/// <summary>Writes an animated GIF: https://www.w3.org/Graphics/GIF/spec-gif89a.txt.</summary>
internal static class Gif
{
    private const int MostCodes = 4096;

    /// <summary>The pictures, all of one size, each for its hundredths of a second, played without end or once.</summary>
    public static byte[] Encode(IReadOnlyList<(PngImage Picture, int Hundredths)> frames, bool loops)
    {
        using var stream = new MemoryStream();
        using var file = new BinaryWriter(stream);
        var (width, height) = ((ushort)frames[0].Picture.Width, (ushort)frames[0].Picture.Height);
        file.Write("GIF89a"u8);
        file.Write(width);
        file.Write(height);
        file.Write([0, 0, 0]);
        if (loops)
        {
            file.Write([0x21, 0xFF, 11]);
            file.Write("NETSCAPE2.0"u8);
            file.Write([3, 1, 0, 0, 0]);
        }

        foreach (var (picture, hundredths) in frames)
        {
            var (colors, pixels) = Indexed(picture);
            var bits = 2;
            while (1 << bits < colors.Count) bits++;

            // Clear the picture before the next one, since it may have transparent pixels.
            var transparent = colors.IndexOf(0);
            file.Write([0x21, 0xF9, 4, (byte)((2 << 2) | (transparent < 0 ? 0 : 1))]);
            file.Write((ushort)hundredths);
            file.Write([(byte)Math.Max(transparent, 0), 0]);
            file.Write([0x2C, 0, 0, 0, 0]);
            file.Write(width);
            file.Write(height);
            file.Write((byte)(0x80 | (bits - 1)));
            for (var index = 0; index < 1 << bits; index++)
            {
                var color = index < colors.Count ? colors[index] : 0;
                file.Write([(byte)color, (byte)(color >> 8), (byte)(color >> 16)]);
            }

            file.Write((byte)bits);
            foreach (var block in Compressed(pixels, bits).Chunk(255))
            {
                file.Write((byte)block.Length);
                file.Write(block);
            }

            file.Write((byte)0);
        }

        file.Write((byte)0x3B);
        return stream.ToArray();
    }

    // The colors of the picture, 0 for a transparent one, and the index of each pixel's.
    private static (List<uint> Colors, byte[] Pixels) Indexed(PngImage picture)
    {
        var colors = new List<uint>();
        var known = new Dictionary<uint, byte>();
        var pixels = new byte[picture.Width * picture.Height];
        for (var index = 0; index < pixels.Length; index++)
        {
            var color = BitConverter.ToUInt32(picture.RgbaPixels, index * 4);
            if (!known.TryGetValue(color, out var entry))
            {
                if (colors.Count == 256) throw new RefusedException("a frame has more than the 256 colors of a GIF; draw it as a .png");
                known[color] = entry = (byte)colors.Count;
                colors.Add(color);
            }

            pixels[index] = entry;
        }

        return (colors, pixels);
    }

    // LZW with codes that grow from one bit more than a pixel's to 12, and start again when they run out.
    private static List<byte> Compressed(byte[] pixels, int bits)
    {
        var bytes = new List<byte>();
        var (pending, held) = (0, 0);
        var (clear, end) = (1 << bits, (1 << bits) + 1);
        var codes = new Dictionary<(int Prefix, byte Pixel), int>();
        var (next, size) = (end + 1, bits + 1);
        Emit(clear);
        int prefix = pixels[0];
        foreach (var pixel in pixels.AsSpan(1))
        {
            if (codes.TryGetValue((prefix, pixel), out var code))
            {
                prefix = code;
                continue;
            }

            Emit(prefix);
            if (next == MostCodes)
            {
                Emit(clear);
                codes.Clear();
                (next, size) = (end + 1, bits + 1);
            }
            else
            {
                if (next == 1 << size) size++;
                codes[(prefix, pixel)] = next++;
            }

            prefix = pixel;
        }

        Emit(prefix);
        Emit(end);
        if (held > 0) bytes.Add((byte)pending);
        return bytes;

        void Emit(int code)
        {
            pending |= code << held;
            for (held += size; held >= 8; held -= 8)
            {
                bytes.Add((byte)pending);
                pending >>= 8;
            }
        }
    }
}
