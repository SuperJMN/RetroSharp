namespace RetroSharp.Art.Tests;

using RetroSharp.Core.Imaging;

/// <summary>Decodes an animated GIF whose frames each cover the whole picture with a palette of their own.</summary>
internal static class TestGif
{
    public static (bool Loops, IReadOnlyList<(PngImage Picture, int Milliseconds, int Tables)> Frames) Read(byte[] bytes)
    {
        using var file = new BinaryReader(new MemoryStream(bytes));
        Xunit.Assert.Equal("GIF89a"u8.ToArray(), file.ReadBytes(6));
        file.ReadBytes(7);
        var loops = false;
        var (milliseconds, transparent) = (0, -1);
        var frames = new List<(PngImage, int, int)>();
        while (file.ReadByte() is var block && block != 0x3B)
        {
            if (block == 0x21)
            {
                var kind = file.ReadByte();
                var data = Blocks(file);
                loops |= kind == 0xFF;
                if (kind == 0xF9) (milliseconds, transparent) = (BitConverter.ToUInt16(data, 1) * 10, (data[0] & 1) != 0 ? data[3] : -1);
                continue;
            }

            file.ReadBytes(4);
            int width = file.ReadUInt16(), height = file.ReadUInt16();
            var palette = file.ReadBytes(3 << ((file.ReadByte() & 7) + 1));
            var (pixels, tables) = Expanded(file.ReadByte(), Blocks(file));
            Xunit.Assert.Equal(width * height, pixels.Count);
            byte[] rgba = [.. pixels.SelectMany(pixel => pixel == transparent ? new byte[4] : [.. palette.AsSpan(pixel * 3, 3), 255])];
            frames.Add((new PngImage { Width = width, Height = height, RgbaPixels = rgba }, milliseconds, tables));
        }

        return (loops, frames);
    }

    private static byte[] Blocks(BinaryReader file)
    {
        var data = new List<byte>();
        while (file.ReadByte() is > 0 and var length) data.AddRange(file.ReadBytes(length));
        return [.. data];
    }

    // The pixels, and how many times the table of codes started.
    private static (List<byte> Pixels, int Tables) Expanded(int bits, byte[] data)
    {
        var pixels = new List<byte>();
        var codes = new List<byte[]>();
        byte[]? last = null;
        var tables = 0;
        for (int at = 0, size = bits + 1; ; )
        {
            var code = Enumerable.Range(at, size).Sum(bit => (data[bit / 8] >> (bit % 8) & 1) << (bit - at));
            at += size;
            if (code == (1 << bits) + 1) return (pixels, tables);
            if (code == 1 << bits)
            {
                codes = [.. Enumerable.Range(0, (1 << bits) + 2).Select(value => new[] { (byte)value })];
                tables++;
                (last, size) = (null, bits + 1);
                continue;
            }

            var shown = code < codes.Count ? codes[code] : [.. last!, last![0]];
            pixels.AddRange(shown);
            if (last is not null && codes.Count < 4096) codes.Add([.. last, shown[0]]);
            if (codes.Count == 1 << size && size < 12) size++;
            last = shown;
        }
    }
}
