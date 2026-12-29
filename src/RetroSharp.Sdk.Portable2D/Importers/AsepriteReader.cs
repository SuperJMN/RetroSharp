namespace RetroSharp.Sdk.Portable2D;

using System.IO.Compression;
using System.Text;
using RetroSharp.Core;

/// <summary>
/// Reads a character from an Aseprite file: its frames, with the visible layers flattened as Aseprite shows them, its
/// tags and the slice that marks its box. What it does not draw is an error in the file that says what to do in Aseprite.
/// The format: https://github.com/aseprite/aseprite/blob/main/docs/ase-file-specs.md. Messages count frames from 1, as
/// Aseprite does.
/// </summary>
internal sealed class AsepriteReader
{
    private const string BoxSlice = "box";

    private readonly string path;
    private readonly BinaryReader file;
    private readonly List<Layer> layers = [];
    // Whether the last layer of each depth shows, which decides for the ones inside it.
    private readonly List<bool> shown = [];
    private readonly List<Frame> frames = [];
    private readonly List<(int From, int To, int Direction, int Repeat, string Name)> tags = [];
    private readonly Dictionary<(int Frame, int Layer), Image> images = [];
    private Rgba[] palette = [.. Enumerable.Repeat(new Rgba(0, 0, 0, 255), 256)];
    private SpriteSheetBox? box;
    private bool hasNewPalette;
    private int width;
    private int height;
    private int bytesPerPixel;
    private bool layersHaveOpacity;
    private bool groupsBlend;
    private int transparentIndex;

    private AsepriteReader(string path)
    {
        this.path = path;
        file = new BinaryReader(new MemoryStream(InputFiles.ReadAllBytes(path)));
    }

    public static SpriteSheet Read(string symbol, string name, string path)
    {
        var reader = new AsepriteReader(path);
        try
        {
            reader.ReadFile();
        }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
        {
            throw reader.Broken();
        }

        return reader.Sheet(symbol, name);
    }

    private SpriteSheet Sheet(string symbol, string name)
    {
        var pictures = Enumerable.Range(0, frames.Count).Select(Flatten).ToArray();
        var sheet = SpriteSheet.Of(symbol, name, path, width, height, frames.Count, (frame, x, y) =>
        {
            var pixel = pictures[frame][(y * width) + x];
            return (new PaletteRgb(pixel.R, pixel.G, pixel.B), pixel.A);
        }) with { Tags = Tags() };
        return box is { } marked ? sheet with { Box = marked, HasExplicitLayout = true } : sheet;
    }

    private void ReadFile()
    {
        file.ReadUInt32();
        Require(file.ReadUInt16() == 0xA5E0);
        var frameCount = file.ReadUInt16();
        width = file.ReadUInt16();
        height = file.ReadUInt16();
        bytesPerPixel = file.ReadUInt16() / 8;
        Require(frameCount > 0 && width > 0 && height > 0 && bytesPerPixel is 1 or 2 or 4);
        var flags = file.ReadUInt32();
        layersHaveOpacity = (flags & 1) != 0;
        groupsBlend = (flags & 2) != 0;
        Skip(10);
        transparentIndex = file.ReadByte();
        file.BaseStream.Position = 128;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var end = file.BaseStream.Position + file.ReadUInt32();
            Require(file.ReadUInt16() == 0xF1FA);
            uint chunks = file.ReadUInt16();
            var milliseconds = file.ReadUInt16();
            Skip(2);
            chunks = file.ReadUInt32() is > 0 and var all ? all : chunks;
            var cels = new List<Cel>();
            for (var chunk = 0u; chunk < chunks; chunk++)
            {
                var chunkEnd = file.BaseStream.Position + file.ReadUInt32();
                Require(chunkEnd >= file.BaseStream.Position);
                ReadChunk(file.ReadUInt16(), chunkEnd, frame, cels);
                file.BaseStream.Position = chunkEnd;
            }

            frames.Add(new Frame(milliseconds, cels, palette));
            file.BaseStream.Position = end;
        }
    }

    private void ReadChunk(int type, long end, int frame, List<Cel> cels)
    {
        switch (type)
        {
            case 0x0004 when !hasNewPalette:
                ReadOldPalette(component => component);
                break;
            case 0x0011 when !hasNewPalette:
                ReadOldPalette(component => (byte)((component << 2) | (component >> 4)));
                break;
            case 0x2004:
                ReadLayer();
                break;
            case 0x2005:
                ReadCel(end, frame, cels);
                break;
            case 0x2018:
                ReadTags();
                break;
            case 0x2019:
                ReadPalette();
                break;
            case 0x2022:
                ReadSlice();
                break;
        }
    }

    private void ReadOldPalette(Func<byte, byte> scale)
    {
        palette = [.. palette];
        var index = 0;
        for (var packets = file.ReadUInt16(); packets > 0; packets--)
        {
            index += file.ReadByte();
            for (var colors = file.ReadByte() is > 0 and var some ? some : 256; colors > 0; colors--)
            {
                Require(index < palette.Length);
                palette[index++] = new Rgba(scale(file.ReadByte()), scale(file.ReadByte()), scale(file.ReadByte()), 255);
            }
        }
    }

    private void ReadPalette()
    {
        hasNewPalette = true;
        palette = [.. palette];
        file.ReadUInt32();
        var first = file.ReadUInt32();
        var last = file.ReadUInt32();
        Skip(8);
        for (var index = first; index <= last; index++)
        {
            var named = (file.ReadUInt16() & 1) != 0;
            var color = new Rgba(file.ReadByte(), file.ReadByte(), file.ReadByte(), file.ReadByte());
            if (index < palette.Length) palette[index] = color;
            if (named) ReadText();
        }
    }

    private void ReadLayer()
    {
        var flags = file.ReadUInt16();
        var type = file.ReadUInt16();
        var depth = file.ReadUInt16();
        Skip(4);
        var blend = file.ReadUInt16();
        var opacity = file.ReadByte();
        Skip(3);
        var name = ReadText();
        Require(depth <= shown.Count);
        var isShown = (flags & 1) != 0 && (flags & 64) == 0 && (depth == 0 || shown[depth - 1]);
        shown.RemoveRange(depth, shown.Count - depth);
        shown.Add(isShown);
        layers.Add(new Layer(name, isShown, IsBackground: (flags & 8) != 0));
        if (!isShown) return;
        if (type == 2)
        {
            throw Unsupported($"layer '{name}' is a tilemap; convert it to a normal layer, or hide it");
        }

        // A group's own blend and opacity count only in a file that says so.
        var isGroup = type == 1;
        if (isGroup && !groupsBlend) return;
        if (blend != 0)
        {
            throw Unsupported($"layer '{name}' has a blend mode other than Normal; set it to Normal, or merge the layer down");
        }

        if (opacity != 255 && (isGroup || layersHaveOpacity))
        {
            throw Unsupported($"layer '{name}' has an opacity of {opacity}; set it to 255, or merge the layer down");
        }
    }

    private void ReadCel(long end, int frame, List<Cel> cels)
    {
        var layer = file.ReadUInt16();
        Require(layer < layers.Count);
        if (!layers[layer].Shown) return;
        int x = file.ReadInt16(), y = file.ReadInt16();
        var opacity = file.ReadByte();
        var type = file.ReadUInt16();
        var order = file.ReadInt16();
        Skip(5);
        if (opacity != 255)
        {
            throw Unsupported($"layer '{layers[layer].Name}' has an opacity of {opacity} in frame {frame + 1}; set that cel's opacity to 255");
        }

        var image = type switch
        {
            0 or 2 => ReadImage(end, compressed: type == 2),
            1 => images.GetValueOrDefault((file.ReadUInt16(), layer)),
            _ => null,
        };
        Require(image is not null);
        images[(frame, layer)] = image!;
        cels.Add(new Cel(layer, x, y, order, image!));
    }

    private Image ReadImage(long end, bool compressed)
    {
        int imageWidth = file.ReadUInt16(), imageHeight = file.ReadUInt16();
        var data = ReadBytes((int)(end - file.BaseStream.Position));
        using Stream source = compressed ? new ZLibStream(new MemoryStream(data), CompressionMode.Decompress) : new MemoryStream(data);
        Require((long)imageWidth * imageHeight * bytesPerPixel <= Array.MaxLength);
        var pixels = new byte[imageWidth * imageHeight * bytesPerPixel];
        source.ReadExactly(pixels);
        return new Image(imageWidth, imageHeight, pixels);
    }

    private void ReadTags()
    {
        var count = file.ReadUInt16();
        Skip(8);
        for (; count > 0; count--)
        {
            int from = file.ReadUInt16(), to = file.ReadUInt16();
            var direction = file.ReadByte();
            var repeat = file.ReadUInt16();
            Skip(10);
            tags.Add((from, to, direction, repeat, ReadText()));
        }
    }

    private void ReadSlice()
    {
        var keys = file.ReadUInt32();
        var flags = file.ReadUInt32();
        Skip(4);
        if (ReadText() != BoxSlice) return;
        for (; keys > 0; keys--)
        {
            Skip(4);
            int x = file.ReadInt32(), y = file.ReadInt32(), boxWidth = file.ReadInt32(), boxHeight = file.ReadInt32();
            Skip(((flags & 1) != 0 ? 16 : 0) + ((flags & 2) != 0 ? 8 : 0));
            var marked = new SpriteSheetBox(boxWidth, boxHeight, x, y);
            if (box is { } other && other != marked)
            {
                throw Unsupported($"slice '{BoxSlice}' is not the same in every frame; a character has one box, so keep one slice of that name, with one place and size");
            }

            if (x < 0 || y < 0 || boxWidth < 1 || boxHeight < 1 || (long)x + boxWidth > width || (long)y + boxHeight > height)
            {
                throw Unsupported($"slice '{BoxSlice}' at ({x}, {y}) with size {boxWidth}x{boxHeight} does not fit in the {width}x{height} canvas; move it inside, or enlarge the canvas");
            }

            box = marked;
        }
    }

    // The tags are read once every frame's duration is.
    private SpriteTag[] Tags()
    {
        if (tags.GroupBy(tag => tag.Name).FirstOrDefault(named => named.Count() > 1) is { } repeated)
        {
            throw Unsupported($"{repeated.Count()} tags are named '{repeated.Key}'; give each animation a name of its own");
        }

        return [.. tags.Select(tag =>
        {
            if (tag.From > tag.To || tag.To >= frames.Count || tag.Direction > 3)
            {
                throw Unsupported($"tag '{tag.Name}' names frames the file does not have; set its first and last frame again");
            }

            // Aseprite counts each direction of a ping-pong tag as one time.
            var pingPong = tag.Direction >= 2;
            var repeat = (pingPong, tag.Repeat) switch
            {
                (false, 0) => SdkPluginAnimationRepeat.Loop,
                (true, 0) => SdkPluginAnimationRepeat.PingPong,
                (_, 1) => SdkPluginAnimationRepeat.Once,
                (true, 2) => SdkPluginAnimationRepeat.PingPongOnce,
                _ => throw Unsupported($"tag '{tag.Name}' repeats {tag.Repeat} times; an animation goes on without end (no repeat count) or plays once"
                    + (pingPong ? " (1 time in one direction, 2 there and back)" : " (1 time)")),
            };
            int[] drawings = [.. Enumerable.Range(tag.From, tag.To - tag.From + 1)];
            if (tag.Direction % 2 == 1) Array.Reverse(drawings);
            // The tick a there-and-back animation holds its first drawing for is the clip's, not the file's.
            var steps = SdkPluginAnimationTimeline.Expand(
                [.. drawings.Select(drawing => frames[drawing].Milliseconds)],
                repeat == SdkPluginAnimationRepeat.PingPongOnce ? SdkPluginAnimationRepeat.PingPong : repeat);
            return new SpriteTag(tag.Name, repeat, [.. steps.Select(step => (drawings[step.Frame], step.Duration))]);
        })];
    }

    // A frame as Aseprite shows it: its drawings from back to front. A drawing's order moves it past that many layers,
    // hidden ones and groups included, and breaks a tie.
    private Rgba[] Flatten(int index)
    {
        var frame = frames[index];
        var picture = new Rgba[width * height];
        foreach (var cel in frame.Cels.OrderBy(cel => cel.Layer + cel.Order).ThenBy(cel => cel.Order))
        {
            for (var y = Math.Max(0, -cel.Y); y < Math.Min(cel.Image.Height, height - cel.Y); y++)
            {
                for (var x = Math.Max(0, -cel.X); x < Math.Min(cel.Image.Width, width - cel.X); x++)
                {
                    ref var under = ref picture[((cel.Y + y) * width) + cel.X + x];
                    under = Pixel(cel, (y * cel.Image.Width) + x, frame.Palette).Over(under);
                }
            }
        }

        return picture;
    }

    private Rgba Pixel(Cel cel, int index, Rgba[] colors)
    {
        var pixels = cel.Image.Pixels;
        var at = index * bytesPerPixel;
        return bytesPerPixel switch
        {
            4 => new Rgba(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]),
            2 => new Rgba(pixels[at], pixels[at], pixels[at], pixels[at + 1]),
            // The transparent index is a color like any other in the background layer.
            _ => pixels[at] == transparentIndex && !layers[cel.Layer].IsBackground ? default : colors[pixels[at]],
        };
    }

    private string ReadText() => Encoding.UTF8.GetString(ReadBytes(file.ReadUInt16()));

    private byte[] ReadBytes(int count)
    {
        Require(count >= 0);
        var bytes = file.ReadBytes(count);
        Require(bytes.Length == count);
        return bytes;
    }

    private void Skip(int bytes) => file.BaseStream.Position += bytes;

    private void Require(bool holds)
    {
        if (!holds) throw Broken();
    }

    private CompilerDiagnosticException Broken() =>
        ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"'{Path.GetFileName(path)}' is not a whole Aseprite file: save it again from Aseprite.");

    private CompilerDiagnosticException Unsupported(string what) =>
        ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"'{Path.GetFileName(path)}': {what}.");

    private sealed record Layer(string Name, bool Shown, bool IsBackground);

    private sealed record Image(int Width, int Height, byte[] Pixels);

    private sealed record Cel(int Layer, int X, int Y, int Order, Image Image);

    private sealed record Frame(int Milliseconds, IReadOnlyList<Cel> Cels, Rgba[] Palette);

    private readonly record struct Rgba(byte R, byte G, byte B, byte A)
    {
        // Aseprite's Normal blend, with its rounding.
        public Rgba Over(Rgba under)
        {
            if (A == 0) return under;
            if (A == 255 || under.A == 0) return this;
            var product = (A * under.A) + 0x80;
            var alpha = A + under.A - (((product >> 8) + product) >> 8);
            var opacity = A;
            byte Mix(byte over, byte below) => (byte)(below + ((over - below) * opacity / alpha));
            return new Rgba(Mix(R, under.R), Mix(G, under.G), Mix(B, under.B), (byte)alpha);
        }
    }
}
