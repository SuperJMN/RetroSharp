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
internal sealed class Portable2DSprites(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main)
{
    public const string SpriteType = "SpriteAsset";

    /// <summary>The frames a byte numbers, and the entries a table read by a byte has.</summary>
    public const int ByteFrames = 256;

    // More would leave no room for the frames of a sprite's four orientations in 16 bits, whatever cartridge holds them.
    private const int MostFrames = 16384;

    // What no frame is where they take two bytes: past every number a sprite may have, and positive in both signs.
    private const int NoWideFrame = short.MaxValue;

    private readonly Dictionary<SdkPluginSymbol, Portable2DSprite?> read = [];

    public List<(SdkPluginSymbol Sprite, Portable2DSpriteOver Over)> Played { get; } = [];

    /// <summary>The file of a sprite, or null when the build refuses it at its declaration.</summary>
    public Portable2DSprite? Read(SdkPluginSymbol sprite) =>
        read.TryGetValue(sprite, out var file) ? file : read[sprite] = Portable2DReadings.Read<Portable2DSprite>(analysis, sprite);

    /// <summary>The frames of each sprite the game puts variants on.</summary>
    public Dictionary<SdkPluginSymbol, Portable2DSpriteLooks> Looks { get; } = [];

    /// <summary>How many frames a sprite has with those that the game's animations over others and its variants add.</summary>
    public int FramesOf(SdkPluginSymbol sprite, Portable2DSprite art) =>
        Looks.GetValueOrDefault(sprite)?.Count ?? art.Frames + PlayedOf(sprite).Sum(pair => FramesOf(art, pair).Count);

    /// <summary>
    /// The first sprite whose frames a byte does not number, once the game's animations over others and its variants have
    /// theirs, which gives a frame two bytes in the whole program: with one number more where the game asks for a pose it
    /// works out while it runs, which may be none. Null in a program whose frames take a byte.
    /// </summary>
    public SdkPluginSymbol? Wide()
    {
        var poses = sdk.Find("Animation.Pose");
        var none = walk.Edges(main, live: true).Any(edge => poses.Contains(edge.Callee.Function) && Portable2DCalls.Argument(edge.Call, 1).Constant is null);
        return Declared(SpriteType).FirstOrDefault(sprite => Read(sprite) is { } art && FramesOf(sprite, art) + (none ? 1 : 0) > ByteFrames);
    }

    /// <summary>
    /// Declares how many bytes a frame takes (<see cref="Wide"/>). A sprite declared in Main reaches no analyzer, so a frame
    /// of one past a byte is refused at its draw.
    /// </summary>
    public void DeclareWidth()
    {
        if (Wide() is { } wide)
        {
            analysis.DeclareConstant("", "__rs_no_frame", NoWideFrame, wide.Span!);
            return;
        }

        var draws = new[] { "Draw", "DrawWorld", "DrawTransformed" }.SelectMany(name => sdk.Find("Sprite." + name)).ToHashSet();
        foreach (var call in walk.Edges(main, live: true).Select(edge => edge.Call).Where(call => call.Target is { } target && draws.Contains(target)))
        {
            if (Portable2DCalls.Argument(call, 0).Symbol is null && Portable2DCalls.Argument(call, 3) is { Constant: { } constant } frame
                && Convert.ToInt64(constant, System.Globalization.CultureInfo.InvariantCulture) is >= ByteFrames and var number)
            {
                analysis.Report(frame.Span, $"Sprite.{call.Target!.Name}: no sprite declared at top level has a frame {number}: they have {ByteFrames} at most. "
                    + "Declare a larger one there, as SpriteAsset Name = Sprite.Asset(...);, since one declared in a function does not count.");
            }
        }
    }

    /// <summary>The pairs of animations the game plays of a sprite.</summary>
    public Portable2DSpriteOver[] PlayedOf(SdkPluginSymbol sprite) => [.. Played.Where(pair => pair.Sprite == sprite).Select(pair => pair.Over)];

    /// <summary>How many frames a pair of animations adds to a sprite, with what they are of.</summary>
    public static (string Of, int Count) FramesOf(Portable2DSprite art, Portable2DSpriteOver pair)
    {
        int Count(string tag) => art.Tags.Single(each => each.Name == tag).Count;
        return ($"'{pair.Over}' over '{pair.Under}'", Count(pair.Over) * Count(pair.Under));
    }

    /// <summary>Refuses, at the call that adds them, frames that with those of the sprite's file are more than a sprite may have.</summary>
    public static void RequireFrames(SdkPluginSourceSpan at, SdkPluginSymbol sprite, Portable2DSprite art, IReadOnlyList<(string Of, int Count)> added, string advice)
    {
        var total = art.Frames + added.Sum(each => each.Count);
        if (total <= MostFrames) return;
        throw new Portable2DError(at, $"{sprite.Name} would have {total} frames, and a sprite has at most {MostFrames}: {art.Frames} of '{art.File}' and "
            + $"{string.Join(", ", added.Select(each => $"{each.Count} of {each.Of}"))}. {advice}");
    }

    /// <summary>
    /// The place of a point of a sprite in each of its frames, or what keeps the game from reading it, also with a variant it uses.
    /// </summary>
    public Portable2DSpritePoint Places(SdkPluginSymbol sprite, Portable2DSprite art, string point)
    {
        var own = Portable2DSpriteLooks.Joined(point, PlayedOf(sprite).Select(pair => pair.Points).Prepend(art.Points))!;
        return own.Problem is null && Looks.GetValueOrDefault(sprite) is { } looks ? looks.Places(own) : own;
    }

    /// <summary>
    /// Takes each sprite that the calls Main reaches of <paramref name="function"/>, whose arguments are a sprite, the constant
    /// name of a <paramref name="kind"/> of its art and a frame, may name, with the index of the name among the
    /// <paramref name="names"/> of its art and where the call writes it: the sprite declared at top level, or for one chosen at
    /// run time every one that has the name. Gives the reporter of what is wrong with the calls.
    /// </summary>
    public Portable2DReporter EachNamed(
        string function, string kind, string example, Func<Portable2DSprite, IEnumerable<string>> names, Func<string, string> advice,
        Action<SdkPluginSymbol, Portable2DSprite, int, SdkPluginSourceSpan> take)
    {
        var reporter = new Portable2DReporter(analysis, function);
        var edges = walk.Edges(main, live: true);
        foreach (var arguments in edges.Where(edge => sdk.Find(function).Contains(edge.Callee.Function)).SelectMany(edge => walk.ResolveTogether(edge, 3, edges))
            .DistinctBy(arguments => (arguments[0].Symbol, arguments[1].Constant, arguments[1].Span, arguments[2].Span)))
        {
            reporter.Guard(() => Call(arguments[0].Symbol, arguments[1], arguments[2]));
        }

        return reporter;

        void Call(SdkPluginSymbol? sprite, SdkPluginArgument named, SdkPluginArgument frame)
        {
            if (named.Constant is not string name)
                throw new Portable2DError(named.Span, $"the name of a {kind} is a constant string, such as \"{example}\"; to choose between {kind}s while the game runs, choose between calls.");
            var one = sprite is { Kind: SdkPluginSymbolKind.Global };
            var able = (one ? [sprite!] : Declared(SpriteType)).Select(symbol => (Symbol: symbol, Art: Read(symbol))).ToArray();
            var having = able.Where(each => each.Art is not null)
                .Select(each => (each.Symbol, Art: each.Art!, Index: names(each.Art!).ToList().IndexOf(name)))
                .Where(each => each.Index >= 0).ToArray();
            if (having.Length == 0 && able.All(each => each.Art is not null))
            {
                if (!one) throw new Portable2DError(named.Span, $"no sprite declared at top level has a {kind} '{name}'.");
                var art = able[0].Art!;
                var others = string.Join(", ", names(art).Select(each => $"'{each}'"));
                throw new Portable2DError(named.Span, $"'{art.File}' has no {kind} '{name}'{(others == "" ? $", nor any other. {advice(name)}" : $"; it has {others}.")}");
            }

            foreach (var (symbol, art, index) in having)
            {
                if (one && frame.Constant is { } constant && Convert.ToInt64(constant, System.Globalization.CultureInfo.InvariantCulture) is var at && (at < 0 || at >= art.Frames))
                    throw new Portable2DError(frame.Span, $"'{art.File}' has no frame {at}; {(art.Frames == 1 ? "it has only frame 0." : $"its frames are 0 to {art.Frames - 1}.")}");
                take(symbol, art, index, named.Span);
            }
        }
    }

    /// <summary>The top-level variables of a type of the plugin's.</summary>
    public IEnumerable<SdkPluginSymbol> Declared(string type) =>
        analysis.View.Declarations.Where(symbol => symbol.Kind == SdkPluginSymbolKind.Global && symbol.Type?.Name == type);
}
