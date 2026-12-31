namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>What the library's reader gives of a sprite's file (<c>SpriteArt.ReadForGame</c>).</summary>
internal sealed record Portable2DSprite(
    string File, int Width, int Height, int Frames,
    IReadOnlyList<Portable2DSpritePoint> Points, IReadOnlyList<Portable2DSpriteTag> Tags, IReadOnlyList<Portable2DSpriteOver> Overs,
    IReadOnlyList<Portable2DSpriteVariant> Variants);

internal sealed record Portable2DSpritePoint(string Name, int[] X, int[] Y, string? Problem);

internal sealed record Portable2DSpriteTag(string Name, int First, int Count);

internal sealed record Portable2DSpriteOver(
    string Over, string Under, IReadOnlyList<Portable2DSpritePoint> Points, string? Problem, IReadOnlyList<Portable2DSpriteVariantLook> Variants);

internal sealed record Portable2DSpriteVariant(string Name, string Part, bool Initial, Portable2DSpriteVariantLook Look);

internal sealed record Portable2DSpriteVariantLook(int[] Alike, IReadOnlyList<Portable2DSpritePoint> Points, string? Problem);

/// <summary>
/// The sprites of the program as the game analyzer reads them, each from its file for the console being built, and the
/// animations it plays over another (<see cref="Portable2DAnimationsOver"/>), whose frames follow the file's own in this
/// order. Those with variants the file does not show (<see cref="Portable2DSpriteLooks"/>) follow them all.
/// </summary>
internal sealed class Portable2DSprites(SdkPluginProgramAnalysis analysis)
{
    public const string SpriteType = "SpriteAsset";

    // The frame of a call is a byte.
    public const int MostFrames = 256;

    private readonly Dictionary<SdkPluginSymbol, Portable2DSprite?> read = [];

    public List<(SdkPluginSymbol Sprite, Portable2DSpriteOver Over)> Played { get; } = [];

    /// <summary>The file of a sprite, or null when the build refuses it at its declaration.</summary>
    public Portable2DSprite? Read(SdkPluginSymbol sprite) =>
        read.TryGetValue(sprite, out var file) ? file : read[sprite] = Portable2DReadings.Read<Portable2DSprite>(analysis, sprite);

    /// <summary>The frames of each sprite the game puts variants on.</summary>
    public Dictionary<SdkPluginSymbol, Portable2DSpriteLooks> Looks { get; } = [];

    /// <summary>The pairs of animations the game plays of a sprite.</summary>
    public Portable2DSpriteOver[] PlayedOf(SdkPluginSymbol sprite) => [.. Played.Where(pair => pair.Sprite == sprite).Select(pair => pair.Over)];

    /// <summary>How many frames a pair of animations adds to a sprite, with what they are of.</summary>
    public static (string Of, int Count) FramesOf(Portable2DSprite art, Portable2DSpriteOver pair)
    {
        int Count(string tag) => art.Tags.Single(each => each.Name == tag).Count;
        return ($"'{pair.Over}' over '{pair.Under}'", Count(pair.Over) * Count(pair.Under));
    }

    /// <summary>Refuses, at the call that adds them, frames that with those of the sprite's file are more than a sprite may have.</summary>
    public static void RequireFrames(SdkPluginSourceSpan at, SdkPluginSymbol sprite, Portable2DSprite art, IReadOnlyList<(string Of, int Count)> added, string hint = "")
    {
        var total = art.Frames + added.Sum(each => each.Count);
        if (total <= MostFrames) return;
        throw new Portable2DError(at, $"{sprite.Name} would have {total} frames, and a sprite has at most {MostFrames}: {art.Frames} of '{art.File}' and "
            + $"{string.Join(", ", added.Select(each => $"{each.Count} of {each.Of}"))}. Give the animations fewer drawings.{hint}");
    }

    /// <summary>
    /// The place of a point of a sprite in each of its frames, or what keeps the game from reading it, also with a variant it uses.
    /// </summary>
    public Portable2DSpritePoint Places(SdkPluginSymbol sprite, Portable2DSprite art, string point)
    {
        var own = Portable2DSpriteLooks.Joined(point, PlayedOf(sprite).Select(pair => pair.Points).Prepend(art.Points))!;
        return own.Problem is null && Looks.GetValueOrDefault(sprite) is { } looks ? looks.Places(own) : own;
    }

    /// <summary>Refuses a constant frame that the file of a sprite does not have.</summary>
    public static void RequireFrame(Portable2DSprite art, SdkPluginArgument frame)
    {
        if (frame.Constant is { } constant && Convert.ToInt64(constant, System.Globalization.CultureInfo.InvariantCulture) is var at && (at < 0 || at >= art.Frames))
            throw new Portable2DError(frame.Span, $"'{art.File}' has no frame {at}; {(art.Frames == 1 ? "it has only frame 0." : $"its frames are 0 to {art.Frames - 1}.")}");
    }

    /// <summary>The top-level variables of a type of the plugin's.</summary>
    public IEnumerable<SdkPluginSymbol> Declared(string type) =>
        analysis.View.Declarations.Where(symbol => symbol.Kind == SdkPluginSymbolKind.Global && symbol.Type?.Name == type);
}
