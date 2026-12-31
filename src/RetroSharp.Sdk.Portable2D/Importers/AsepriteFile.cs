namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// What an Aseprite file says of a character: its canvas and box, its tree of layers, the drawings of each frame, its
/// animations and its points, with every problem that keeps a build from showing it. <see cref="Sheet"/> flattens it into
/// the frames a target receives.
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
        shown ??= layer => layer.Shown;
        var pictures = Frames.Select(frame => Flatten(frame.Cels.Where(cel => shown(cel.Layer)), Width, Height));
        var sheet = SpriteSheet.Of(symbol, name, SourcePath, Width, Height, pictures) with { Tags = [.. Tags.Select(tag => tag.Animation)] };
        return Box is { } marked ? sheet with { Box = marked } : sheet;
    }

    /// <summary>
    /// The sheet with its frames also as the drawings of the character's parts (<see cref="SpriteParts"/>), for a target
    /// that may draw them apart.
    /// </summary>
    public SpriteSheet SheetInParts(string symbol, string name)
    {
        var sheet = Sheet(symbol, name);
        return sheet with { Parts = SpriteParts.Of(sheet, Frames, layer => layer.Shown) };
    }

    /// <summary>
    /// What pictures of <paramref name="frames"/>, counted from 0, with the layers <paramref name="shown"/> chooses would not
    /// show as Aseprite does.
    /// </summary>
    public IEnumerable<SpriteArtProblem> PictureProblems(Func<AsepriteLayer, bool> shown, IEnumerable<int> frames) =>
        Layers.Where(shown).SelectMany(layer => layer.Problems)
            .Concat(frames.SelectMany(frame => Frames[frame].Cels).Where(cel => shown(cel.Layer)).Select(cel => cel.Problem).OfType<SpriteArtProblem>())
            .Distinct();

    /// <summary>
    /// The groups directly inside each part, which are its variants when one of several shows; a part whose only group shows
    /// has nothing to change, and is left out.
    /// </summary>
    internal IEnumerable<IGrouping<string, AsepriteLayer>> PartGroups =>
        Layers.Where(layer => layer.IsPartGroup).GroupBy(layer => layer.Part!).Where(part => part.Any(group => !group.Visible) || part.Count() > 1);

    /// <summary>
    /// The variants a game may choose: the groups of each part that shows exactly one of its own, the one the character
    /// starts with. The groups of a part that shows several, or none, are layers as any other, as are those of a part whose
    /// names do not tell one from another.
    /// </summary>
    public IReadOnlyList<AsepriteLayer> Variants =>
        [.. PartGroups.Where(part => part.Count(variant => variant.Visible) == 1 && part.DistinctBy(variant => variant.Parent!.Index).Count() == 1 && !part.Any(variant => GroupsNamed(variant.Path) > 1)).SelectMany(part => part)];

    /// <summary>How many groups of any part have a path, which names with a slash of their own may give to those of two parts.</summary>
    internal int GroupsNamed(string path) => Layers.Count(layer => layer.IsPartGroup && layer.Path == path);

    /// <summary>
    /// The file as if the artist had left visible the variant at the path <paramref name="variant"/> instead of the other one
    /// of its part: itself for the one that shows, or without such a variant.
    /// </summary>
    public AsepriteFile Wearing(string variant)
    {
        var variants = Variants;
        if (variants.FirstOrDefault(each => each.Path == variant) is not { Visible: false } worn) return this;
        var part = variants.Where(each => each.Part == worn.Part).Select(each => each.Index).ToHashSet();
        var layers = new List<AsepriteLayer>();
        foreach (var layer in Layers)
        {
            layers.Add(layer with
            {
                Parent = layer.Parent is { } parent ? layers[parent.Index] : null,
                Visible = part.Contains(layer.Index) ? layer.Index == worn.Index : layer.Visible,
            });
        }

        return this with
        {
            Layers = layers,
            Frames = [.. Frames.Select(frame => frame with { Cels = [.. frame.Cels.Select(cel => cel with { Layer = layers[cel.Layer.Index] })] })],
        };
    }

    /// <summary>The layers, by their index, that a build draws, or would with some variant of their part.</summary>
    public IReadOnlySet<int> ShownWithSomeVariant
    {
        get
        {
            var variants = Variants.Select(variant => variant.Index).ToHashSet();
            return Layers.Where(layer => layer.ShownBy(each => each.Visible || variants.Contains(each.Index))).Select(layer => layer.Index).ToHashSet();
        }
    }

    /// <summary>
    /// The points the file names, in its order: each layer of the group 'points', whose one pixel in each frame is the point.
    /// </summary>
    public IReadOnlyList<AsepritePoint> Points
    {
        get
        {
            var variants = Variants;
            return [.. Layers.Where(layer => layer is { IsPoint: true, Kind: not AsepriteLayerKind.Group }).GroupBy(layer => layer.Path)
                .Select(named => Point([.. named], variants.FirstOrDefault(named.First().IsPointOf)))];
        }
    }

    /// <summary>
    /// The points as a game reads them with the variants the file shows: of two of one name, the one of a variant.
    /// </summary>
    public IReadOnlyList<AsepritePoint> ShownPoints =>
        [.. Points.Where(point => point.Variant is not { Visible: false }).GroupBy(point => point.Name).Select(named => named.FirstOrDefault(point => point.Variant is not null) ?? named.First())];

    /// <summary>
    /// The file with more frames after its own, where the program numbers them: those of each pair of its animations that
    /// plays one over the other (<see cref="AsepriteOver"/>), and then <paramref name="looks"/>, some of all those with other
    /// variants than the ones it shows.
    /// </summary>
    public AsepriteFile With(IReadOnlyList<SpriteOver> pairs, IReadOnlyList<SpriteLook> looks)
    {
        var (played, variants) = (With(pairs), Variants);
        var worn = new Dictionary<string, AsepriteFile>(StringComparer.Ordinal);
        return played with { Frames = [.. played.Frames, .. looks.Select(look => Worn(look.Variants).Frames[look.Frame])] };

        AsepriteFile Worn(IReadOnlyList<int> chosen)
        {
            var key = string.Join(' ', chosen);
            return worn.TryGetValue(key, out var file) ? file : worn[key] = chosen.Aggregate(this, (each, variant) => each.Wearing(variants[variant].Path)).With(pairs);
        }
    }

    private AsepriteFile With(IReadOnlyList<SpriteOver> pairs)
    {
        var (points, frames) = (ShownPoints, Frames.ToList());
        foreach (var pair in pairs)
        {
            if (frames.Count != pair.First) throw new InternalCompilerError($"The frames of '{pair.Over}' over '{pair.Under}' start at {frames.Count}, and the program numbers them from {pair.First}.");
            frames.AddRange(AsepriteOver.Of(this, points, Named(pair.Over), Named(pair.Under)).Frames);
        }

        return this with { Frames = frames };

        SpriteTag Named(string name) => Tags.Single(tag => tag.Animation.Name == name).Animation;
    }

    private AsepritePoint Point(AsepriteLayer[] layers, AsepriteLayer? variant)
    {
        var (file, name, path) = (Path.GetFileName(SourcePath), AsepritePoint.NameOf(layers[0], variant), layers[0].Path);
        var problems = new List<SpriteArtProblem>();
        void Problem(string rule, string what, int? frame, params (string Name, object Value)[] values) =>
            problems.Add(new SpriteArtProblem(rule, SourcePath, $"'{file}': {what}.", values) { Layer = path, Frame = frame });

        if (layers.Length > 1)
        {
            Problem("point-repeated", $"{layers.Length} layers are '{path}'; give each point a name of its own", null, ("count", layers.Length));
        }

        var places = Frames.Select((frame, index) =>
        {
            var pixels = frame.Cels.Where(cel => cel.Layer == layers[0])
                .SelectMany(cel => Enumerable.Range(0, cel.Pixels.Count).Where(at => cel.Pixels[at].A > 0).Select(at => (X: cel.X + (at % cel.Width), Y: cel.Y + (at / cel.Width))))
                .ToArray();
            switch (pixels)
            {
                case [var (x, y)]:
                    return (x - (Box?.OriginX ?? 0), y - (Box?.OriginY ?? 0));
                case []:
                    Problem("point-missing", $"point '{name}' is missing in frame {index + 1}; draw its pixel there in layer '{path}'", index + 1);
                    break;
                default:
                    Problem("point-size", $"point '{name}' has {pixels.Length} pixels in frame {index + 1}; leave only the one at its place in layer '{path}'", index + 1, ("pixels", pixels.Length));
                    break;
            }

            return ((int X, int Y)?)null;
        }).ToArray();
        return new AsepritePoint(layers[0], variant, places, problems);
    }

    /// <summary>The picture <paramref name="cels"/> make, from the back, on a canvas of the given size.</summary>
    internal static AsepriteColor[] Flatten(IEnumerable<AsepriteCel> cels, int width, int height)
    {
        var picture = new AsepriteColor[width * height];
        foreach (var cel in cels)
        {
            for (var y = Math.Max(0, -cel.Y); y < Math.Min(cel.Height, height - cel.Y); y++)
            {
                for (var x = Math.Max(0, -cel.X); x < Math.Min(cel.Width, width - cel.X); x++)
                {
                    ref var under = ref picture[((cel.Y + y) * width) + cel.X + x];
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
    /// <summary>The top-level group whose layers are points, which no build draws.</summary>
    private const string PointsGroup = "points";

    /// <summary>Whether it is the group of the points, or inside it.</summary>
    public bool IsPoint => Parent?.IsPoint ?? (Kind == AsepriteLayerKind.Group && Name == PointsGroup);

    /// <summary>The names of the groups that hold it, from the outermost, and its own.</summary>
    internal IEnumerable<string> Names => (Parent?.Names ?? []).Append(Name);

    /// <summary>
    /// The part of the character it is of: the top-level layer or group that holds it, or for a point the one its name
    /// starts with, such as head for <c>points/head</c> and <c>points/head/eye</c>.
    /// </summary>
    public string? Part => Parent is null ? (IsPoint ? null : Name) : Parent.Part ?? Name;

    /// <summary>Whether it is a group directly inside a part, such as <c>sword/long</c>.</summary>
    internal bool IsPartGroup => Kind == AsepriteLayerKind.Group && !IsPoint && Parent is { Parent: null };

    /// <summary>Whether it is a point inside the groups of <paramref name="variant"/>'s names, as <c>points/sword/long/tip</c> is of <c>sword/long</c>.</summary>
    internal bool IsPointOf(AsepriteLayer variant) =>
        Parent is { } group && (group.IsPointOf(variant) || (group.Name == variant.Name && group.Parent is { Parent.Parent: null } part && part.Name == variant.Part));

    /// <summary>Whether <paramref name="group"/>, of the same file, holds it, at any depth.</summary>
    public bool IsInside(AsepriteLayer group) => Parent is { } parent && (parent.Index == group.Index || parent.IsInside(group));

    /// <summary>Whether a build draws it: visible, inside visible groups, not a point and not a reference to draw over.</summary>
    public bool Shown => ShownBy(layer => layer.Visible);

    /// <summary>Whether a build would draw it if <paramref name="visible"/> said which layers are.</summary>
    internal bool ShownBy(Func<AsepriteLayer, bool> visible) => visible(this) && !IsReference && !IsPoint && Parent?.ShownBy(visible) != false;

    /// <summary>Its name after those of the groups that hold it, such as <c>body/arm</c>.</summary>
    public string Path => string.Join('/', Names);
}

/// <summary>
/// A point: its place in each frame, from the corner of the box, or null where the file does not give one, and every
/// problem that keeps a game from reading it, which stops only a build whose game does. <paramref name="Variant"/> is the
/// one it is of, as <c>points/sword/long/tip</c> is of <c>sword/long</c>, or null for a point of any.
/// </summary>
public sealed record AsepritePoint(AsepriteLayer Layer, AsepriteLayer? Variant, IReadOnlyList<(int X, int Y)?> Places, IReadOnlyList<SpriteArtProblem> Problems)
{
    /// <summary>The name a game reads it by, the same whichever variant it is of: <c>sword/tip</c>.</summary>
    public string Name => NameOf(Layer, Variant);

    /// <summary>Its path inside the group 'points', or inside the group of its variant there: <c>tip</c>.</summary>
    internal string InnerPath => InnerPathOf(Layer, Variant);

    internal static string NameOf(AsepriteLayer layer, AsepriteLayer? variant) => (variant is null ? "" : $"{variant.Part}/") + InnerPathOf(layer, variant);

    // A variant's group is in that of its part: points/sword/long.
    private static string InnerPathOf(AsepriteLayer layer, AsepriteLayer? variant) => string.Join('/', layer.Names.Skip(variant is null ? 1 : 3));
}

/// <summary>A frame: how long it shows and its drawings from back to front, those of hidden layers included.</summary>
public sealed record AsepriteFrame(int Milliseconds, IReadOnlyList<AsepriteCel> Cels);

/// <summary>
/// The drawing of a layer in a frame and its place in the canvas. <paramref name="Order"/> moves it past that many layers,
/// hidden ones and groups included.
/// </summary>
public sealed record AsepriteCel(AsepriteLayer Layer, int X, int Y, int Order, int Width, int Height, IReadOnlyList<AsepriteColor> Pixels, SpriteArtProblem? Problem)
{
    /// <summary>Its place from back to front among the drawings of its frame.</summary>
    internal (int, int) Depth => (Layer.Index + Order, Order);
}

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
