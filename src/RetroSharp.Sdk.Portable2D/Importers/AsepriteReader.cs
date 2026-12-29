namespace RetroSharp.Sdk.Portable2D;

using System.IO.Compression;
using System.Text;
using RetroSharp.Core;

/// <summary>
/// Reads a character from an Aseprite file: its layers, the drawings of its frames, its tags and the slice that marks its
/// box. What a build cannot show is a problem that says what to do in Aseprite. The format:
/// https://github.com/aseprite/aseprite/blob/main/docs/ase-file-specs.md. Messages count frames from 1, as Aseprite does.
/// </summary>
internal sealed class AsepriteReader
{
    private const string BoxSlice = "box";

    private readonly string path;
    private readonly BinaryReader file;
    private readonly List<AsepriteLayer> layers = [];
    // The last layer of each depth, which holds the ones inside it.
    private readonly List<AsepriteLayer> parents = [];
    private readonly List<AsepriteFrame> frames = [];
    private readonly List<(int From, int To, int Direction, int Repeat, string Name)> tags = [];
    private readonly Dictionary<(int Frame, int Layer), Image> images = [];
    private readonly HashSet<SpriteSheetBox> boxes = [];
    private readonly List<SpriteArtProblem> problems = [];
    private AsepriteColor[] palette = [.. Enumerable.Repeat(new AsepriteColor(0, 0, 0, 255), 256)];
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

    public static AsepriteFile Read(string path)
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

        var box = reader.Box();
        var tags = reader.Tags();
        var file = new AsepriteFile(path, reader.width, reader.height, box, reader.layers, reader.frames, tags, []);
        return file with { Problems = [.. file.PictureProblems(layer => layer.Shown, Enumerable.Range(0, file.Frames.Count)), .. reader.problems] };
    }

    private void ReadFile()
    {
        file.ReadUInt32();
        Require(file.ReadUInt16() == 0xA5E0);
        var frameCount = file.ReadUInt16();
        width = file.ReadUInt16();
        height = file.ReadUInt16();
        bytesPerPixel = file.ReadUInt16() / 8;
        Require(frameCount > 0 && width > 0 && height > 0 && bytesPerPixel is 1 or 2 or 4 && (long)width * height <= Array.MaxLength);
        var flags = file.ReadUInt32();
        layersHaveOpacity = (flags & 1) != 0;
        groupsBlend = (flags & 2) != 0;
        Skip(10);
        transparentIndex = file.ReadByte();
        file.BaseStream.Position = 128;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var end = ReadEnd();
            Require(file.ReadUInt16() == 0xF1FA);
            uint chunks = file.ReadUInt16();
            var milliseconds = file.ReadUInt16();
            Skip(2);
            chunks = file.ReadUInt32() is > 0 and var all ? all : chunks;
            var cels = new List<Cel>();
            for (var chunk = 0u; chunk < chunks; chunk++)
            {
                var chunkEnd = ReadEnd();
                ReadChunk(file.ReadUInt16(), chunkEnd, frame, cels);
                file.BaseStream.Position = chunkEnd;
            }

            frames.Add(new AsepriteFrame(milliseconds, [.. cels.OrderBy(cel => cel.Layer.Index + cel.Order).ThenBy(cel => cel.Order).Select(Resolved)]));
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
                palette[index++] = new AsepriteColor(scale(file.ReadByte()), scale(file.ReadByte()), scale(file.ReadByte()), 255);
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
            var color = new AsepriteColor(file.ReadByte(), file.ReadByte(), file.ReadByte(), file.ReadByte());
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
        Require(depth <= parents.Count);
        var parent = depth == 0 ? null : parents[depth - 1];
        var kind = type switch { 1 => AsepriteLayerKind.Group, 2 => AsepriteLayerKind.Tilemap, _ => AsepriteLayerKind.Image };
        var layer = new AsepriteLayer(layers.Count, name, parent, kind, Visible: (flags & 1) != 0, IsReference: (flags & 64) != 0, IsBackground: (flags & 8) != 0, parent?.Problems ?? []);

        // A group's own blend and opacity count only in a file that says so.
        var isGroup = kind == AsepriteLayerKind.Group;
        var own = new List<SpriteArtProblem>();
        if (kind == AsepriteLayerKind.Tilemap)
        {
            own.Add(Problem("tilemap", $"layer '{name}' is a tilemap; convert it to a normal layer, or hide it"));
        }

        if (blend != 0 && (!isGroup || groupsBlend))
        {
            own.Add(Problem("blend", $"layer '{name}' has a blend mode other than Normal; set it to Normal, or merge the layer down", ("blend", blend)));
        }

        if (opacity != 255 && (isGroup ? groupsBlend : layersHaveOpacity))
        {
            own.Add(Problem("opacity", $"layer '{name}' has an opacity of {opacity}; set it to 255, or merge the layer down", ("opacity", opacity)));
        }

        layer = layer with { Problems = [.. layer.Problems, .. own.Select(problem => problem with { Layer = layer.Path })] };
        parents.RemoveRange(depth, parents.Count - depth);
        parents.Add(layer);
        layers.Add(layer);
    }

    private void ReadCel(long end, int frame, List<Cel> cels)
    {
        var index = file.ReadUInt16();
        Require(index < layers.Count);
        var layer = layers[index];
        if (layer.Kind != AsepriteLayerKind.Image) return;
        int x = file.ReadInt16(), y = file.ReadInt16();
        var opacity = file.ReadByte();
        var type = file.ReadUInt16();
        var order = file.ReadInt16();
        Skip(5);
        var image = type switch
        {
            0 or 2 => ReadImage(end, compressed: type == 2),
            1 => images.GetValueOrDefault((file.ReadUInt16(), index)),
            _ => null,
        };
        Require(image is not null || !layer.Shown);
        if (image is null) return;
        images[(frame, index)] = image;
        var problem = opacity == 255 ? null : Problem(
            "opacity", $"layer '{layer.Name}' has an opacity of {opacity} in frame {frame + 1}; set that cel's opacity to 255", ("opacity", opacity));
        cels.Add(new Cel(layer, x, y, order, image, problem is null ? null : problem with { Layer = layer.Path, Frame = frame + 1 }));
    }

    // A cel with its colors, which a palette may change until its frame ends.
    private AsepriteCel Resolved(Cel cel) => new(
        cel.Layer, cel.X, cel.Y, cel.Order, cel.Image.Width, cel.Image.Height,
        [.. Enumerable.Range(0, cel.Image.Width * cel.Image.Height).Select(index => Pixel(cel, index))], cel.Problem);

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
            boxes.Add(new SpriteSheetBox(boxWidth, boxHeight, x, y));
        }
    }

    private SpriteSheetBox? Box()
    {
        if (boxes.Count > 1)
        {
            problems.Add(Problem("box-changes", $"slice '{BoxSlice}' is not the same in every frame; a character has one box, so keep one slice of that name, with one place and size"));
            return null;
        }

        foreach (var (boxWidth, boxHeight, x, y) in boxes)
        {
            if (x >= 0 && y >= 0 && boxWidth >= 1 && boxHeight >= 1 && (long)x + boxWidth <= width && (long)y + boxHeight <= height)
            {
                return new SpriteSheetBox(boxWidth, boxHeight, x, y);
            }

            problems.Add(Problem(
                "box-outside", $"slice '{BoxSlice}' at ({x}, {y}) with size {boxWidth}x{boxHeight} does not fit in the {width}x{height} canvas; move it inside, or enlarge the canvas",
                ("x", x), ("y", y), ("width", boxWidth), ("height", boxHeight)));
        }

        return null;
    }

    // The tags a build can play, read once every frame's duration is.
    private AsepriteTag[] Tags()
    {
        foreach (var repeated in tags.GroupBy(tag => tag.Name).Where(named => named.Count() > 1))
        {
            problems.Add(Problem("tag-repeated", $"{repeated.Count()} tags are named '{repeated.Key}'; give each animation a name of its own", ("count", repeated.Count())) with { Tag = repeated.Key });
        }

        return [.. tags.Select(Tag).OfType<AsepriteTag>()];
    }

    private AsepriteTag? Tag((int From, int To, int Direction, int Repeat, string Name) tag)
    {
        if (tag.From > tag.To || tag.To >= frames.Count || tag.Direction > 3)
        {
            problems.Add(Problem(
                "tag-frames", $"tag '{tag.Name}' names frames the file does not have; set its first and last frame again",
                ("first", tag.From + 1), ("last", tag.To + 1), ("frames", frames.Count)) with { Tag = tag.Name });
            return null;
        }

        // Aseprite counts each direction of a ping-pong tag as one time.
        var pingPong = tag.Direction >= 2;
        SdkPluginAnimationRepeat? plays = (pingPong, tag.Repeat) switch
        {
            (false, 0) => SdkPluginAnimationRepeat.Loop,
            (true, 0) => SdkPluginAnimationRepeat.PingPong,
            (_, 1) => SdkPluginAnimationRepeat.Once,
            (true, 2) => SdkPluginAnimationRepeat.PingPongOnce,
            _ => null,
        };
        if (plays is not { } repeat)
        {
            problems.Add(Problem(
                "tag-repeat", $"tag '{tag.Name}' repeats {tag.Repeat} times; an animation goes on without end (no repeat count) or plays once"
                    + (pingPong ? " (1 time in one direction, 2 there and back)" : " (1 time)"),
                ("repeats", tag.Repeat)) with { Tag = tag.Name });
            return null;
        }

        int[] drawings = [.. Enumerable.Range(tag.From, tag.To - tag.From + 1)];
        if (tag.Direction % 2 == 1) Array.Reverse(drawings);
        var steps = SdkPluginAnimationTimeline.Walk([.. drawings.Select(drawing => frames[drawing].Milliseconds)], repeat);
        return new AsepriteTag(
            (AsepriteDirection)tag.Direction, tag.Repeat,
            new SpriteTag(tag.Name, repeat, drawings, [.. steps.Select(step => (drawings[step.Frame], step.Duration))]));
    }

    private AsepriteColor Pixel(Cel cel, int index)
    {
        var pixels = cel.Image.Pixels;
        var at = index * bytesPerPixel;
        return bytesPerPixel switch
        {
            4 => new AsepriteColor(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]),
            2 => new AsepriteColor(pixels[at], pixels[at], pixels[at], pixels[at + 1]),
            // The transparent index is a color like any other in the background layer.
            _ => pixels[at] == transparentIndex && !cel.Layer.IsBackground ? default : palette[pixels[at]],
        };
    }

    // The end of a frame or a chunk, which starts with its size.
    private long ReadEnd()
    {
        var end = file.BaseStream.Position + file.ReadUInt32();
        Require(end >= file.BaseStream.Position && end <= file.BaseStream.Length);
        return end;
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

    private SpriteArtProblem Problem(string rule, string what, params (string Name, object Value)[] values) =>
        new(rule, path, $"'{Path.GetFileName(path)}': {what}.", values);

    private sealed record Image(int Width, int Height, byte[] Pixels);

    private sealed record Cel(AsepriteLayer Layer, int X, int Y, int Order, Image Image, SpriteArtProblem? Problem);
}
