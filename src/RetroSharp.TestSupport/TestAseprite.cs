namespace RetroSharp.TestSupport;

using System.IO.Compression;
using System.Text;

/// <summary>
/// Encodes a small Aseprite file: layers from back to front, frames with their cels, tags and slices, in the order they
/// are added. An indexed file (<paramref name="depth"/> 8) draws a cel as rows of palette indices from '0', where 0 is
/// transparent; another depth takes a cel's bytes.
/// </summary>
internal sealed class TestAseprite(int width, int height, int depth = 8, uint flags = 1)
{
    private readonly List<byte[]> layers = [];
    private readonly List<(int Milliseconds, Cel[] Cels)> frames = [];
    private readonly List<(string Name, int From, int To, int Direction, int Repeat)> tags = [];
    private readonly List<byte[]> slices = [];

    /// <summary>The chunk that holds the palette: 0x0004, 0x0011 (components of 6 bits) or 0x2019, whose reader leaves out the older ones.</summary>
    public int PaletteChunk { get; init; } = 0x0004;

    /// <summary>The colors of the frames after the first, when they have others.</summary>
    public (byte R, byte G, byte B)[]? LaterPalette { get; init; }

    /// <summary>A drawing of a layer in a frame: its pixels, or the frame it is linked with.</summary>
    internal sealed record Cel(int Layer, int X, int Y, int Width, int Height, byte[] Pixels)
    {
        public int Order { get; init; }
        public byte Opacity { get; init; } = 255;
        public int? LinkedFrame { get; init; }
        public bool Compressed { get; init; } = true;

        public static Cel Of(int layer, int x, int y, params string[] rows) =>
            new(layer, x, y, rows[0].Length, rows.Length, [.. rows.SelectMany(row => row).Select(index => (byte)(index - '0'))]);
    }

    public static (byte R, byte G, byte B)[] Palette { get; } = [(9, 9, 9), (255, 255, 255), (117, 117, 117), (0, 0, 0), (255, 0, 0)];

    /// <summary>
    /// A file of one layer whose frames <paramref name="pixel"/> draws side by side, as one picture: its column runs on from a
    /// frame to the next.
    /// </summary>
    public static TestAseprite Of(int frameWidth, int frameHeight, int frameCount, Func<int, int, (byte R, byte G, byte B, byte A)> pixel) =>
        Enumerable.Range(0, frameCount).Aggregate(new TestAseprite(frameWidth, frameHeight, depth: 32).Layer("only"), (file, frame) =>
            file.Frame(100, new Cel(0, 0, 0, frameWidth, frameHeight,
            [
                .. from y in Enumerable.Range(0, frameHeight)
                   from x in Enumerable.Range(frame * frameWidth, frameWidth)
                   let color = pixel(x, y)
                   from component in new[] { color.R, color.G, color.B, color.A }
                   select component,
            ])));

    // Opaque pixels; null is fully transparent.
    public static TestAseprite Of(int frameWidth, int frameHeight, int frameCount, Func<int, int, (byte R, byte G, byte B)?> pixel) =>
        Of(frameWidth, frameHeight, frameCount, (x, y) => pixel(x, y) is { } rgb ? (rgb.R, rgb.G, rgb.B, (byte)0xFF) : ((byte)0, (byte)0, (byte)0, (byte)0));

    /// <summary>A file of 8x8 drawings, each shown for so many ticks of 60 Hz in the tag that holds it.</summary>
    public static TestAseprite OfTicks(params int[] ticks)
    {
        var (file, start) = (new TestAseprite(8, 8).Layer("only"), 0);
        foreach (var length in ticks)
        {
            file.Frame(Milliseconds(start + length) - Milliseconds(start), Cel.Of(0, 0, 0, "1"));
            start += length;
        }

        return file;

        static int Milliseconds(int tick) => (int)Math.Round(tick * 1000 / 60.0);
    }

    /// <summary>A layer: its flags (1 visible, 8 background, 64 reference), type (0 image, 1 group, 2 tilemap), depth in groups, blend mode and opacity.</summary>
    public TestAseprite Layer(string name, int layerFlags = 1, int type = 0, int level = 0, int blend = 0, byte opacity = 255)
    {
        layers.Add(Bytes(file =>
        {
            Words(file, layerFlags, type, level, 0, 0, blend);
            file.Write(opacity);
            file.Write(new byte[3]);
            Text(file, name);
        }));
        return this;
    }

    public TestAseprite Frame(int milliseconds, params Cel[] cels)
    {
        frames.Add((milliseconds, cels));
        return this;
    }

    /// <summary>A tag over the frames from and to, counted from 0: direction 0 forward, 1 reverse, 2 ping-pong, 3 ping-pong reverse; repeat 0 has no count.</summary>
    public TestAseprite Tag(string name, int from, int to, int direction = 0, int repeat = 0)
    {
        tags.Add((name, from, to, direction, repeat));
        return this;
    }

    /// <summary>A slice with a pivot, its place and size from each of the frames on.</summary>
    public TestAseprite Slice(string name, params (int Frame, int X, int Y, int Width, int Height)[] keys)
    {
        slices.Add(Bytes(file =>
        {
            foreach (var value in new[] { keys.Length, 2, 0 }) file.Write(value);
            Text(file, name);
            foreach (var key in keys)
            {
                foreach (var value in new[] { key.Frame, key.X, key.Y, key.Width, key.Height, 1, 1 }) file.Write(value);
            }
        }));
        return this;
    }

    /// <summary>Writes the file alone in a new directory, which it returns.</summary>
    public string WriteAlone(string fileName)
    {
        var directory = Directory.CreateTempSubdirectory("RetroSharp.TestAseprite-").FullName;
        Write(directory, fileName);
        return directory;
    }

    public string Write(string directory, string fileName) => Write(Path.Combine(directory, fileName));

    public string Write(string path)
    {
        File.WriteAllBytes(path, Encode());
        return path;
    }

    public byte[] Encode()
    {
        var body = Bytes(file =>
        {
            for (var index = 0; index < frames.Count; index++)
            {
                var chunks = frames[index].Cels.Select(cel => Chunk(0x2005, Encoded(cel)));
                if (index == 0)
                {
                    chunks = [.. PaletteChunks(Palette), .. layers.Select(layer => Chunk(0x2004, layer)), Chunk(0x2018, Tags()), .. slices.Select(slice => Chunk(0x2022, slice)), .. chunks];
                }
                else if (LaterPalette is { } later)
                {
                    chunks = [.. PaletteChunks(later), .. chunks];
                }

                var data = chunks.ToArray();
                file.Write(16 + data.Sum(chunk => chunk.Length));
                Words(file, 0xF1FA, data.Length, frames[index].Milliseconds, 0);
                file.Write(data.Length);
                foreach (var chunk in data) file.Write(chunk);
            }
        });
        return Bytes(file =>
        {
            file.Write(128 + body.Length);
            Words(file, 0xA5E0, frames.Count, width, height, depth);
            file.Write(flags);
            file.Write(new byte[128 - 18]);
            file.Write(body);
        });
    }

    private byte[] Encoded(Cel cel) => Bytes(file =>
    {
        Words(file, cel.Layer, cel.X, cel.Y);
        file.Write(cel.Opacity);
        Words(file, cel.LinkedFrame.HasValue ? 1 : cel.Compressed ? 2 : 0, cel.Order);
        file.Write(new byte[5]);
        if (cel.LinkedFrame is { } linked)
        {
            Words(file, linked);
            return;
        }

        Words(file, cel.Width, cel.Height);
        if (!cel.Compressed)
        {
            file.Write(cel.Pixels);
            return;
        }

        using var zlib = new ZLibStream(file.BaseStream, CompressionLevel.SmallestSize, leaveOpen: true);
        zlib.Write(cel.Pixels);
    });

    private byte[][] PaletteChunks((byte R, byte G, byte B)[] palette)
    {
        byte[] Old(Func<byte, byte> component) => Bytes(file =>
        {
            // The first color, then the rest as a packet of their own.
            Words(file, 2);
            file.Write([0, 1, component(palette[0].R), component(palette[0].G), component(palette[0].B), 0, (byte)(palette.Length - 1)]);
            foreach (var (r, g, b) in palette[1..]) file.Write([component(r), component(g), component(b)]);
        });
        return PaletteChunk switch
        {
            0x0004 => [Chunk(0x0004, Old(component => component))],
            0x0011 => [Chunk(0x0011, Old(component => (byte)(component >> 2)))],
            _ => [Chunk(0x2019, Bytes(file =>
            {
                foreach (var value in new[] { palette.Length, 0, palette.Length - 1, 0, 0 }) file.Write(value);
                foreach (var (r, g, b) in palette)
                {
                    Words(file, 1);
                    file.Write([r, g, b, 255]);
                    Text(file, "name");
                }
            })), Chunk(0x0004, Old(_ => 77)), Chunk(0x0011, Old(_ => 7))],
        };
    }

    private byte[] Tags() => Bytes(file =>
    {
        Words(file, tags.Count);
        file.Write(new byte[8]);
        foreach (var tag in tags)
        {
            Words(file, tag.From, tag.To);
            file.Write((byte)tag.Direction);
            Words(file, tag.Repeat);
            file.Write(new byte[10]);
            Text(file, tag.Name);
        }
    });

    private static byte[] Chunk(int type, byte[] data) => Bytes(file =>
    {
        file.Write(6 + data.Length);
        Words(file, type);
        file.Write(data);
    });

    private static void Words(BinaryWriter file, params int[] values)
    {
        foreach (var value in values) file.Write((ushort)value);
    }

    private static void Text(BinaryWriter file, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Words(file, bytes.Length);
        file.Write(bytes);
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        write(new BinaryWriter(stream));
        return stream.ToArray();
    }
}
