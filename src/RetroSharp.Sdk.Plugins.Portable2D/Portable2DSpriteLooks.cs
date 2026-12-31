namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The frames of a sprite with the variants the game puts on it, by their places in its file. Those of the file and of its
/// pairs of animations wear the initial ones; after them come, for each other choice of a variant for each part, the frames
/// that look like no choice before it. A part's variant changes neither the drawings nor the points of another part.
/// </summary>
internal sealed class Portable2DSpriteLooks
{
    private readonly IReadOnlyList<Portable2DSpriteVariant> variants;
    private readonly IReadOnlyList<Portable2DSpriteOver> played;
    // The variants in use of each part that wears another than its initial one, which is the first.
    private readonly int[][] parts;
    // For each of them, the first of its part that looks the same in each frame of the file and of the pairs.
    private readonly Dictionary<int, int[]> alike;
    private readonly (int Frame, int[] Worn)[] all;

    /// <summary>The looks of <paramref name="sprite"/> with <paramref name="used"/>, refused at <paramref name="at"/> when they are too many.</summary>
    public Portable2DSpriteLooks(SdkPluginSourceSpan at, SdkPluginSymbol sprite, Portable2DSprite art, IReadOnlyList<Portable2DSpriteOver> played, IEnumerable<int> used)
    {
        (variants, this.played) = (art.Variants, played);
        parts = [.. used.Where(variant => !variants[variant].Initial).Distinct().Order().GroupBy(variant => variants[variant].Part)
            .Select(part => part.Prepend(variants.Index().Single(each => each.Item.Part == part.Key && each.Item.Initial).Index).ToArray())];
        alike = parts.SelectMany(part => part.Select(variant => (variant, Frames: AlikeIn(part, variant)))).ToDictionary(variant => variant.variant, variant => variant.Frames);

        var pairs = played.Select(pair => Portable2DSprites.FramesOf(art, pair)).ToArray();
        var frames = Enumerable.Range(0, art.Frames + pairs.Sum(pair => pair.Count)).ToArray();
        var added = parts.SelectMany(part => part.Skip(1)).Select(variant => (Of: $"'{variants[variant].Name}'", Count: frames.Count(frame => alike[variant][frame] == variant))).ToArray();
        var together = frames.Sum(frame => parts.Aggregate(1, (looks, part) => looks * part.Count(variant => alike[variant][frame] == variant)) - 1) - added.Sum(variant => variant.Count);
        Portable2DSprites.RequireFrames(at, sprite, art, [.. pairs, .. added, .. together == 0 ? Array.Empty<(string, int)>() : [("several variants at once", together)]], "Put on fewer variants, or give the animations fewer drawings.");

        var choices = parts.Aggregate((IEnumerable<int[]>)[[]], (chosen, part) => chosen.SelectMany(each => part.Select(variant => (int[])[.. each, variant])));
        all = [.. choices.SelectMany(worn => frames.Where(frame => worn.All(variant => alike[variant][frame] == variant)).Select(frame => (frame, worn)))];
        Added = [.. all.Skip(frames.Length).Select(look => (look.Frame, look.Worn.Where(variant => !variants[variant].Initial).ToArray()))];
    }

    /// <summary>How many frames the sprite has.</summary>
    public int Count => all.Length;

    /// <summary>The frames after those of the file and of the pairs: the one of those each is, and the variants it wears instead of the initial ones.</summary>
    public IReadOnlyList<(int Frame, int[] Worn)> Added { get; }

    /// <summary>For each frame of the sprite, the one that is the same but for <paramref name="variant"/>, which its part wears.</summary>
    public int[] Wearing(int variant)
    {
        var part = Array.FindIndex(parts, part => part.Contains(variant));
        if (part < 0) return [.. Enumerable.Range(0, all.Length)];
        var numbers = all.Index().ToDictionary(look => Key(look.Item.Frame, look.Item.Worn), look => look.Index);
        return [.. all.Select(look => numbers[Key(look.Frame, [.. look.Worn[..part], alike[variant][look.Frame], .. look.Worn[(part + 1)..]])])];

        static (int, string) Key(int frame, int[] worn) => (frame, string.Join(' ', worn));
    }

    /// <summary>The places in every frame of a point whose places in those of the file and of the pairs are <paramref name="own"/>.</summary>
    public Portable2DSpritePoint Places(Portable2DSpritePoint own)
    {
        var worn = alike.Keys.Select(variant => (variant, Places: Joined(own.Name, LooksOf(variant).Select(look => look.Points)))).Where(variant => variant.Places is not null)
            .ToDictionary(variant => variant.variant, variant => variant.Places!);
        if (worn.Values.FirstOrDefault(places => places.Problem is not null) is { } unread) return unread;
        // A point is of one part, whose variant gives its place, or of none.
        var places = Added.Select(look => (look.Frame, At: look.Worn.Where(worn.ContainsKey).Select(variant => worn[variant]).FirstOrDefault(own))).ToArray();
        return own with { X = [.. own.X, .. places.Select(look => look.At.X[look.Frame])], Y = [.. own.Y, .. places.Select(look => look.At.Y[look.Frame])] };
    }

    /// <summary>The point <paramref name="name"/> of consecutive <paramref name="frames"/> as one, with the first problem any has; null when they do not give it.</summary>
    public static Portable2DSpritePoint? Joined(string name, IEnumerable<IReadOnlyList<Portable2DSpritePoint>> frames)
    {
        var named = frames.Select(points => points.FirstOrDefault(point => point.Name == name)).OfType<Portable2DSpritePoint>().ToArray();
        return named.Length == 0 ? null
            : new(name, [.. named.SelectMany(point => point.X)], [.. named.SelectMany(point => point.Y)], named.Select(point => point.Problem).FirstOrDefault(problem => problem is not null));
    }

    private int[] AlikeIn(int[] part, int variant)
    {
        var looks = part.ToDictionary(each => each, each => LooksOf(each).SelectMany(look => look.Alike).ToArray());
        return [.. looks[variant].Index().Select(look => part.First(each => looks[each][look.Index] == look.Item))];
    }

    private IEnumerable<Portable2DSpriteVariantLook> LooksOf(int variant) => played.Select(pair => pair.Variants[variant]).Prepend(variants[variant].Look);
}
