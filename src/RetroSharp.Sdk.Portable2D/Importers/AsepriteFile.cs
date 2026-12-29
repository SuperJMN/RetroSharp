namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// What an Aseprite file says of a character: its canvas and box, its tree of layers, the drawings of each frame and its
/// animations, with every problem that keeps a build from showing it. <see cref="Sheet"/> flattens it into the frames a
/// target receives.
/// </summary>
public sealed record AsepriteFile(
    string SourcePath,
    int Width,
    int Height,
    SpriteSheetBox? Box,
    IReadOnlyList<AsepriteLayer> Layers,
    IReadOnlyList<AsepriteFrame> Frames,
    IReadOnlyList<AsepriteTag> Tags,
    IReadOnlyList<SpriteArtProblem> Problems)
{
    /// <summary>The file at <paramref name="path"/>; one that is not whole is an error in it.</summary>
    public static AsepriteFile Read(string path) => AsepriteReader.Read(path);

    /// <summary>
    /// The sheet of the file's frames as Aseprite shows them, or with the layers <paramref name="shown"/> chooses instead of
    /// the visible ones.
    /// </summary>
    public SpriteSheet Sheet(string symbol, string name, Func<AsepriteLayer, bool>? shown = null)
    {
        var pictures = Frames.Select(frame => Flatten(frame, shown ?? (layer => layer.Shown))).ToArray();
        var sheet = SpriteSheet.Of(symbol, name, SourcePath, Width, Height, Frames.Count, (frame, x, y) =>
        {
            var pixel = pictures[frame][(y * Width) + x];
            return (new PaletteRgb(pixel.R, pixel.G, pixel.B), pixel.A);
        }) with { Tags = [.. Tags.Select(tag => tag.Animation)] };
        return Box is { } marked ? sheet with { Box = marked, HasExplicitLayout = true } : sheet;
    }

    /// <summary>
    /// What pictures of <paramref name="frames"/>, counted from 0, with the layers <paramref name="shown"/> chooses would not
    /// show as Aseprite does.
    /// </summary>
    public IEnumerable<SpriteArtProblem> PictureProblems(Func<AsepriteLayer, bool> shown, IEnumerable<int> frames) =>
        Layers.Where(shown).SelectMany(layer => layer.Problems)
            .Concat(frames.SelectMany(frame => Frames[frame].Cels).Where(cel => shown(cel.Layer)).Select(cel => cel.Problem).OfType<SpriteArtProblem>())
            .Distinct();

    private AsepriteColor[] Flatten(AsepriteFrame frame, Func<AsepriteLayer, bool> shown)
    {
        var picture = new AsepriteColor[Width * Height];
        foreach (var cel in frame.Cels.Where(cel => shown(cel.Layer)))
        {
            for (var y = Math.Max(0, -cel.Y); y < Math.Min(cel.Height, Height - cel.Y); y++)
            {
                for (var x = Math.Max(0, -cel.X); x < Math.Min(cel.Width, Width - cel.X); x++)
                {
                    ref var under = ref picture[((cel.Y + y) * Width) + cel.X + x];
                    under = cel.Pixels[(y * cel.Width) + x].Over(under);
                }
            }
        }

        return picture;
    }
}

public enum AsepriteLayerKind { Image, Group, Tilemap }

/// <summary>
/// A layer or group, by its place in the file from the back, groups counted. <paramref name="Visible"/> is its own mark,
/// whatever its group's; <paramref name="Problems"/> are what a picture that shows it would get wrong, its group's included.
/// </summary>
public sealed record AsepriteLayer(
    int Index,
    string Name,
    AsepriteLayer? Parent,
    AsepriteLayerKind Kind,
    bool Visible,
    bool IsReference,
    bool IsBackground,
    IReadOnlyList<SpriteArtProblem> Problems)
{
    /// <summary>Whether a build draws it: visible, inside visible groups and not a reference to draw over.</summary>
    public bool Shown => Visible && !IsReference && Parent is not { Shown: false };

    /// <summary>Its name after those of the groups that hold it, such as <c>body/arm</c>.</summary>
    public string Path => Parent is null ? Name : $"{Parent.Path}/{Name}";
}

/// <summary>A frame: how long it shows and its drawings from back to front, those of hidden layers included.</summary>
public sealed record AsepriteFrame(int Milliseconds, IReadOnlyList<AsepriteCel> Cels);

/// <summary>
/// The drawing of a layer in a frame and its place in the canvas. <paramref name="Order"/> moves it past that many layers,
/// hidden ones and groups included.
/// </summary>
public sealed record AsepriteCel(AsepriteLayer Layer, int X, int Y, int Order, int Width, int Height, IReadOnlyList<AsepriteColor> Pixels, SpriteArtProblem? Problem);

public enum AsepriteDirection { Forward, Reverse, PingPong, PingPongReverse }

/// <summary>A tag as the file writes it, with its repeat count (0 without one), and the animation it is.</summary>
public sealed record AsepriteTag(AsepriteDirection Direction, int Repeats, SpriteTag Animation);

public readonly record struct AsepriteColor(byte R, byte G, byte B, byte A)
{
    // Aseprite's Normal blend, with its rounding.
    internal AsepriteColor Over(AsepriteColor under)
    {
        if (A == 0) return under;
        if (A == 255 || under.A == 0) return this;
        var product = (A * under.A) + 0x80;
        var alpha = A + under.A - (((product >> 8) + product) >> 8);
        var opacity = A;
        byte Mix(byte over, byte below) => (byte)(below + ((over - below) * opacity / alpha));
        return new AsepriteColor(Mix(R, under.R), Mix(G, under.G), Mix(B, under.B), (byte)alpha);
    }
}

/// <summary>
/// A rule of the SDK that the art of a character breaks. A build stops at the first one of the art it uses;
/// <see cref="Frame"/> counts from 1, as Aseprite does.
/// </summary>
public sealed record SpriteArtProblem(string Rule, string SourcePath, string Message, params (string Name, object Value)[] Values)
{
    public string? Tag { get; init; }

    public int? Frame { get; init; }

    public string? Layer { get; init; }

    public CompilerDiagnosticException Error() => ResourceFiles.Error(SourcePath, DiagnosticCodes.ResourceContentInvalid, Message);
}
