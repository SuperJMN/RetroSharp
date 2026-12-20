using System.Buffers.Binary;
using System.IO.Compression;

namespace RetroSharp.AI.Host;

/// <summary>
/// A picture of what the player sees (<see cref="AIScreen.LookAsync"/>: rebuilt from video memory, or the console's
/// frame, <see cref="AIFrameView"/>), or of a scene drawn from its map
/// (<see cref="AISceneView.Draw"/>), or of a window of either: <see cref="Pixels"/>,
/// row by row, each an index into <see cref="Palette"/>, whose colours are <c>0xRRGGBB</c>; the scene's pixel its
/// top-left pixel shows (<see cref="WorldX"/>, <see cref="WorldY"/>), and <see cref="Scale"/>, the side in pixels of
/// the square each of the screen's pixels takes.
/// </summary>
public sealed class AIScreenView
{
    private readonly byte[] pixels;

    internal AIScreenView(int width, int height, byte[] pixels, IReadOnlyList<uint> palette, int worldX, int worldY, int scale = 1)
    {
        Width = width;
        Height = height;
        this.pixels = pixels;
        Palette = palette;
        WorldX = worldX;
        WorldY = worldY;
        Scale = scale;
    }

    /// <summary>
    /// The picture of <paramref name="colors"/>, <c>0xRRGGBB</c> row by row, whose top-left pixel shows the scene's
    /// (<paramref name="worldX"/>, <paramref name="worldY"/>). Its palette is the colours given, each channel with fewer
    /// bits until they are 256 at most: an image the build quantizes, or a frame, may hold more than an indexed picture.
    /// </summary>
    internal static AIScreenView OfColors(int width, int height, IReadOnlyList<uint> colors, int worldX, int worldY)
    {
        var mask = 0xFFFFFFu;
        while (colors.Select(color => color & mask).Distinct().Count() > 256)
        {
            mask = (mask << 1) & 0xFEFEFE;
        }

        var palette = colors.Select(color => color & mask).Distinct().Order().ToList();
        var index = palette.Select((color, at) => (color, at)).ToDictionary(entry => entry.color, entry => (byte)entry.at);
        return new AIScreenView(width, height, [.. colors.Select(color => index[color & mask])], palette, worldX, worldY);
    }

    public int Width { get; }

    public int Height { get; }

    public IReadOnlyList<byte> Pixels => pixels;

    public IReadOnlyList<uint> Palette { get; }

    public int WorldX { get; }

    public int WorldY { get; }

    public int Scale { get; }

    /// <summary>
    /// The pixel of this picture that shows the scene's pixel (<paramref name="worldX"/>, <paramref name="worldY"/>), its
    /// top-left one when zoomed; outside the picture when the position is off it.
    /// </summary>
    public (int X, int Y) Locate(int worldX, int worldY) => ((worldX - WorldX) * Scale, (worldY - WorldY) * Scale);

    /// <summary>
    /// The window of <paramref name="width"/> by <paramref name="height"/> of the scene's pixels around a position of the
    /// scene, moved as little as it takes to lie inside this picture, and no larger than it.
    /// </summary>
    public AIScreenView Around(int worldX, int worldY, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        width = Math.Min(width, Width / Scale);
        height = Math.Min(height, Height / Scale);
        var left = Math.Clamp(worldX - (width / 2), WorldX, WorldX + (Width / Scale) - width);
        var top = Math.Clamp(worldY - (height / 2), WorldY, WorldY + (Height / Scale) - height);
        var (firstX, firstY) = Locate(left, top);
        var window = new byte[width * Scale * height * Scale];
        for (var y = 0; y < height * Scale; y++)
        {
            pixels.AsSpan(((firstY + y) * Width) + firstX, width * Scale).CopyTo(window.AsSpan(y * width * Scale));
        }

        return new AIScreenView(width * Scale, height * Scale, window, Palette, left, top, Scale);
    }

    /// <summary>This picture with each pixel as a square of <paramref name="factor"/> pixels a side.</summary>
    public AIScreenView Zoom(int factor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        var zoomed = new byte[pixels.Length * factor * factor];
        for (var y = 0; y < Height * factor; y++)
        {
            for (var x = 0; x < Width * factor; x++)
            {
                zoomed[(y * Width * factor) + x] = pixels[((y / factor) * Width) + (x / factor)];
            }
        }

        return new AIScreenView(Width * factor, Height * factor, zoomed, Palette, WorldX, WorldY, Scale * factor);
    }

    /// <summary>The picture as an indexed PNG of 8 bits a pixel.</summary>
    public byte[] ToPng()
    {
        // Each row: its filter, none, then its pixels.
        var rows = new byte[Height * (Width + 1)];
        for (var y = 0; y < Height; y++)
        {
            pixels.AsSpan(y * Width, Width).CopyTo(rows.AsSpan((y * (Width + 1)) + 1));
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(rows);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 8;
        header[9] = 3; // indexed colour
        var palette = new byte[Palette.Count * 3];
        for (var i = 0; i < Palette.Count; i++)
        {
            palette[i * 3] = (byte)(Palette[i] >> 16);
            palette[(i * 3) + 1] = (byte)(Palette[i] >> 8);
            palette[(i * 3) + 2] = (byte)Palette[i];
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "PLTE", palette);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    // A chunk: its data's length, its type, its data and the CRC-32 of the type and the data.
    private static void WriteChunk(Stream png, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        png.Write(word);
        var crc = 0xFFFFFFFFu;
        Span<byte> name = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        png.Write(name);
        png.Write(data);
        foreach (var part in new[] { name.ToArray(), data.ToArray() })
        {
            foreach (var value in part)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1)));
                }
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        png.Write(word);
    }
}
