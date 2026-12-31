namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The sprite assets and animation clips of a program on one target, the only way a target gets them: the sheet of each
/// asset, read from the file its console loads, and the timeline of each clip by its handle's symbol.
/// </summary>
public sealed class SpriteArt
{
    private readonly IReadOnlyDictionary<string, SpriteAnimationClip> clips;

    private SpriteArt(IReadOnlyList<(SdkPluginSpriteAssetResourceDeclaration Declaration, SpriteSheet Sheet)> sprites, IReadOnlyDictionary<string, SpriteAnimationClip> clips) =>
        (Sprites, this.clips) = (sprites, clips);

    public IReadOnlyList<(SdkPluginSpriteAssetResourceDeclaration Declaration, SpriteSheet Sheet)> Sprites { get; }

    /// <summary>
    /// The clips, by their handle's symbol, for the target that emits <paramref name="plan"/>, once each Animation.Pose
    /// of the plan is one this art can answer (<see cref="SpriteAnimationClip.CheckPose"/>).
    /// </summary>
    public IReadOnlyDictionary<string, SpriteAnimationClip> ClipsOf(Sdk2DProgram plan)
    {
        foreach (var pose in plan.Poses)
        {
            SpriteAnimationClip.CheckPose(clips, pose);
        }

        return clips;
    }

    /// <summary>
    /// Reads the art the resources of <paramref name="setup"/> declare, in their order, from the files that
    /// <paramref name="platform"/> loads, with the frames of the animations the program plays over another and of the
    /// variants it puts on them.
    /// <paramref name="targetName"/> names the target in an error at a declaration.
    /// </summary>
    public static SpriteArt Read(SdkStaticSetupPlan setup, string targetName, string platform, string? baseDirectory)
    {
        var resources = setup.TypedResources;
        var tags = resources.OfType<SdkPluginAnimationClipResourceDeclaration>().ToDictionary(clip => clip.Handle.Symbol, StringComparer.Ordinal);
        var sprites = resources.OfType<SdkPluginSpriteAssetResourceDeclaration>()
            .Select(sprite => (Declaration: sprite, Sheet: ReadSheet(sprite,
                [.. setup.AnimationOvers.Where(pair => tags[pair.Over].Sprite.Symbol == sprite.Handle.Symbol).Select(pair => new SpriteOver(tags[pair.Over].Tag, tags[pair.Under].Tag, pair.First))],
                [.. setup.SpriteLooks.Where(look => look.Sprite == sprite.Handle.Symbol).Select(look => look.Look)],
                targetName, platform, baseDirectory)))
            .ToArray();
        var sheets = sprites.ToDictionary(sprite => sprite.Sheet.Symbol, sprite => sprite.Sheet, StringComparer.Ordinal);
        var clips = tags.ToDictionary(clip => clip.Key, clip => SpriteAnimationClip.From(clip.Value, sheets[clip.Value.Sprite.Symbol]) with { NoFrame = setup.NoFrame }, StringComparer.Ordinal);
        return new SpriteArt(sprites, clips);
    }

    /// <summary>The frames with other variants that the game analyzer declared, each with the symbol of its sprite.</summary>
    internal static IReadOnlyList<(string Sprite, SpriteLook Look)> LooksFrom(IReadOnlyList<SdkDeclaredFact> facts)
    {
        var looks = new List<(string Sprite, SpriteLook Look)>();
        foreach (var fact in facts)
        {
            if (fact.Name == Portable2DIds.SpriteLookFactId) looks.Add((fact.ResolvedSymbols[0], new SpriteLook(fact.Value, [])));
            else if (fact.Name == Portable2DIds.SpriteWornFactId) looks[^1] = (looks[^1].Sprite, looks[^1].Look with { Variants = [.. looks[^1].Look.Variants, fact.Value] });
        }

        return looks;
    }

    private static SpriteSheet ReadSheet(SdkPluginSpriteAssetResourceDeclaration declaration, IReadOnlyList<SpriteOver> overs, IReadOnlyList<SpriteLook> looks, string targetName, string platform, string? baseDirectory)
    {
        var sprite = declaration.Descriptor;
        var declared = SdkCallReader.ResolveHostPath(sprite.DeclaredPath, baseDirectory);
        var extension = Path.GetExtension(declared);
        var isAseprite = extension.Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase);
        if (!isAseprite && !extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset '{sprite.DeclaredPath}' must be an .aseprite file, or a .png file for one still picture.");
        }

        var path = PlatformAssetPathResolver.ResolveImageVariant(declared, platform);
        if (!File.Exists(path))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset file '{sprite.DeclaredPath}' does not exist.");
        }

        return isAseprite ? ReadAseprite(declaration, overs, looks, path) : SpriteSheet.Read(declaration.Handle.Symbol, declaration.Handle.Name, path);
    }

    // Every file of the character is read, whichever this target loads, so what is wrong between them, or in one, is
    // reported on any target's build.
    private static SpriteSheet ReadAseprite(SdkPluginSpriteAssetResourceDeclaration declaration, IReadOnlyList<SpriteOver> overs, IReadOnlyList<SpriteLook> looks, string path)
    {
        var files = ReadCharacter(path);
        var character = files.Single(file => file.SourcePath == path).With(overs, looks);
        var (symbol, name) = (declaration.Handle.Symbol, declaration.Handle.Name);
        var loaded = overs.Count == 0 && looks.Count == 0 ? character.Sheet(symbol, name) : character.SheetInParts(symbol, name);
        var first = loaded.Frames.Count - looks.Count;
        return loaded with
        {
            Variants = [.. character.Variants.Index()
                .Select(variant => (variant.Item.Path, Frames: (IReadOnlyList<int>)[.. looks.Index().Where(look => look.Item.Variants.Contains(variant.Index)).Select(look => first + look.Index)]))
                .Where(variant => variant.Frames.Count > 0)],
            Tags = [.. loaded.Tags.Select(tag => tag with
            {
                Files = [.. files.Select(file => (Path.GetFileName(file.SourcePath), file.Tags.Single(same => same.Animation.Name == tag.Name).Animation.Poses.Count))],
            })],
        };
    }

    private static AsepriteFile[] ReadCharacter(string path)
    {
        var files = CharacterFiles(path).Select(AsepriteFile.Read).ToArray();
        return files.SelectMany(file => file.Problems).Concat(Disagreements(files)).FirstOrDefault() is { } problem ? throw problem.Error() : files;
    }

    /// <summary>
    /// What a game may read of the sprite at <paramref name="declared"/>, from the file <paramref name="platform"/> loads: its
    /// points, its tags, those that play over another and its variants; null for a path whose declaration the build refuses. A
    /// PNG has none.
    /// </summary>
    public static SpriteReading? ReadForGame(string declared, string platform)
    {
        var path = PlatformAssetPathResolver.ResolveImageVariant(declared, platform);
        if (!File.Exists(path)) return null;
        var name = Path.GetFileName(path);
        if (!Path.GetExtension(path).Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase)) return new SpriteReading(name, 0, 0, 0, [], [], [], []);
        var files = ReadCharacter(path);
        var loaded = files.Single(file => file.SourcePath == path);
        var named = files.SelectMany(file => file.Points).Select(point => (point.Name, Part: point.Variant?.Part)).Distinct().ToArray();
        var shown = SpriteWearing.Of(files, loaded, named);
        var problems = Variants(files).ToDictionary(variant => variant.Name, variant => variant.Problems.Count > 0 ? variant.Problems[0].Message : null, StringComparer.Ordinal);
        // The file's own come first, in its order, by which the program names them.
        var variants = loaded.Variants.Select(variant => variant.Path).Union(problems.Keys)
            .Select(variant => (Name: variant, Group: loaded.Variants.FirstOrDefault(each => each.Path == variant), Problem: problems[variant])).ToArray();
        var worn = variants.Select(variant => variant is { Problem: null, Group: { } group }
            ? group.Visible ? shown : SpriteWearing.Of([.. files.Select(file => file.Wearing(variant.Name))], loaded.Wearing(variant.Name), named)
            : null).ToArray();
        return new SpriteReading(
            name, loaded.Box?.Width ?? loaded.Width, loaded.Box?.Height ?? loaded.Height, loaded.Frames.Count,
            shown.Own.Points,
            [.. loaded.Tags.Select(tag => new SpriteTagFrames(tag.Animation.Name, tag.Animation.Poses.Min(), tag.Animation.Poses.Count))],
            [.. shown.Overs.Index().Where(pair => pair.Item.Frames.Frames.Count > 0).Select(pair =>
                new SpriteOverReading(pair.Item.Over, pair.Item.Under, pair.Item.Frames.Points, pair.Item.Problem, [.. variants.Index().Select(variant => Look(variant.Index, each => (each.Overs[pair.Index].Frames, each.Overs[pair.Index].Problem)))]))],
            [.. variants.Index().Select(variant => new SpriteVariantReading(
                variant.Item.Name, variant.Item.Group?.Part ?? "", variant.Item.Group is { Visible: true }, Look(variant.Index, each => (each.Own, null)) with { Problem = variant.Item.Problem }))]);

        SpriteVariantLook Look(int variant, Func<SpriteWearing, (SpriteWearingFrames Frames, string? Problem)> of)
        {
            if (worn[variant] is not { } wearing) return new SpriteVariantLook([], [], null);
            var part = variants[variant].Group!.Part!;
            var names = named.Where(point => point.Part == part).Select(point => point.Name).ToHashSet();
            var (frames, problem) = of(wearing);
            var alike = Enumerable.Range(0, variant + 1).Where(each => worn[each] is not null && variants[each].Group!.Part == part).Select(each => (Index: each, of(worn[each]!).Frames)).ToArray();
            return new SpriteVariantLook(
                [.. Enumerable.Range(0, frames.Frames.Count).Select(frame => alike.First(each => frames.SameAs(each.Frames, frame, part)).Index)],
                [.. frames.Points.Where(point => names.Contains(point.Name))], problem);
        }
    }

    /// <summary>
    /// The variants of a character's <paramref name="files"/>, each with what keeps a game from choosing it on some console:
    /// what is wrong with its part, which goes for them all, or a drawing of its own that a build cannot show.
    /// </summary>
    public static IEnumerable<(string Name, IReadOnlyList<SpriteArtProblem> Problems)> Variants(IReadOnlyList<AsepriteFile> files) =>
        files.SelectMany(file => file.PartGroups).Select(part => part.Key).Distinct().SelectMany(part =>
        {
            var groups = files.Select(file => (File: file, Groups: file.Layers.Where(layer => layer.IsPartGroup && layer.Part == part).ToArray())).ToArray();
            var names = groups.SelectMany(file => file.Groups).Select(group => group.Path).Distinct().ToArray();
            SpriteArtProblem[] wrong = [.. groups.SelectMany(file => PartProblems(file.File, file.Groups))];
            return names.Select(name => (name, (IReadOnlyList<SpriteArtProblem>)(wrong.Length > 0 ? wrong
                : [.. files.SelectMany(file => Undrawable(file, file.Variants.Single(variant => variant.Path == name)))])));

            IEnumerable<SpriteArtProblem> PartProblems(AsepriteFile file, AsepriteLayer[] own)
            {
                var source = Path.GetFileName(file.SourcePath);
                SpriteArtProblem Problem(string rule, string layer, string message, params (string Name, object Value)[] values) => new(rule, file.SourcePath, message, values) { Layer = layer };
                foreach (var missing in names.Except(own.Select(group => group.Path)))
                {
                    var other = Path.GetFileName(groups.First(each => each.Groups.Any(group => group.Path == missing)).File.SourcePath);
                    yield return Problem("variant-only-in-other", missing, $"'{source}' and '{other}' are files of one character, and variant '{missing}' is only in '{other}': add group '{missing}' to '{source}'.", ("other", other));
                }

                if (own.Length == 0) yield break;
                if (own.DistinctBy(group => group.Parent!.Index).Count() is > 1 and var holders)
                {
                    yield return Problem("variant-part-repeated", part, $"'{source}': {holders} top-level groups are '{part}'; put its variants inside one.", ("count", holders));
                    yield break;
                }

                foreach (var repeated in own.Select(group => group.Path).Distinct().Where(path => file.GroupsNamed(path) > 1))
                {
                    yield return Problem("variant-repeated", repeated, $"'{source}': {file.GroupsNamed(repeated)} groups are '{repeated}'; give each variant a name of its own.", ("count", file.GroupsNamed(repeated)));
                }

                if (!own[0].Parent!.Visible) yield return Problem("variant-hidden", part, $"'{source}': part '{part}' is hidden, so none of its variants shows; make it visible.");
                string[] visible = [.. own.Where(group => group.Visible).Select(group => group.Path)];
                if (visible.Length != 1)
                {
                    yield return Problem(
                        "variant-initial", part,
                        $"'{source}': part '{part}' shows {(visible.Length == 0 ? "none of its variants" : $"{visible.Length} of its variants, {string.Join(", ", visible.Select(each => $"'{each}'"))}")}; "
                            + $"leave visible only the one the character starts with{(visible.Length == 0 ? $", or an empty group such as '{part}/none'" : "")}.",
                        ("visible", visible));
                    yield break;
                }

                if (groups[0].Groups.Where(group => group.Visible).Select(group => group.Path).ToArray() is [var first] && first != visible[0])
                {
                    yield return Problem(
                        "variant-initial-differs", part,
                        $"'{source}' and '{Path.GetFileName(files[0].SourcePath)}' are files of one character, and part '{part}' starts with '{visible[0]}' in the first and '{first}' in the second: leave the same one visible in both.",
                        ("visible", visible[0]), ("otherVisible", first));
                }
            }

            static IEnumerable<SpriteArtProblem> Undrawable(AsepriteFile file, AsepriteLayer variant) =>
                file.Wearing(variant.Path).PictureProblems(layer => layer.Shown && layer.IsInside(variant), Enumerable.Range(0, file.Frames.Count));
        }).DistinctBy(variant => variant.name);

    /// <summary>
    /// The files of the character <paramref name="path"/> belongs to, the one every console may read first. The path is one of
    /// them even with a suffix that no platform's own file has.
    /// </summary>
    public static IReadOnlyList<string> CharacterFiles(string path) => [.. PlatformAssetPathResolver.ImageFiles(path).Append(path).Distinct()];

    /// <summary>What the files of one character do not agree on with the first: the tags they have, how each repeats and how long it lasts.</summary>
    public static IEnumerable<SpriteArtProblem> Disagreements(IReadOnlyList<AsepriteFile> files) =>
        files.Skip(1).SelectMany(other => Disagreements(files[0], other));

    private static IEnumerable<SpriteArtProblem> Disagreements(AsepriteFile first, AsepriteFile other)
    {
        var (firstFile, otherFile) = (Path.GetFileName(first.SourcePath), Path.GetFileName(other.SourcePath));
        SpriteArtProblem Disagree(string rule, string tag, string what, params (string Name, object Value)[] values) =>
            new(rule, other.SourcePath, $"'{otherFile}' and '{firstFile}' are files of one character, and {what}.", [("other", firstFile), .. values]) { Tag = tag };

        // A tag with a problem of its own in either file is not compared: what it plays is not known.
        var unclear = first.Problems.Concat(other.Problems).Select(problem => problem.Tag).ToHashSet();
        IEnumerable<SpriteTag> Clear(AsepriteFile file) => file.Tags.Select(tag => tag.Animation).Where(tag => !unclear.Contains(tag.Name));
        var tags = Clear(other).ToDictionary(tag => tag.Name, StringComparer.Ordinal);
        foreach (var expected in Clear(first))
        {
            if (!tags.Remove(expected.Name, out var tag))
            {
                yield return Disagree("tag-missing", expected.Name, $"tag '{expected.Name}' is only in '{firstFile}': add it to '{otherFile}'");
            }
            else if (tag.Repeat != expected.Repeat)
            {
                yield return Disagree(
                    "tag-repeat-differs", tag.Name, $"tag '{tag.Name}' does not repeat alike in both: give it the same direction and repeat count",
                    ("repeat", tag.Repeat), ("otherRepeat", expected.Repeat));
            }
            else if (tag.Milliseconds != expected.Milliseconds)
            {
                yield return Disagree(
                    "tag-duration-differs", tag.Name,
                    $"tag '{tag.Name}' lasts {tag.Milliseconds} ms in the first and {expected.Milliseconds} ms in the second"
                        + $"{SdkPluginAnimationTimeline.WayBack(tag.Repeat)}: change the durations of its frames until both last the same",
                    ("milliseconds", tag.Milliseconds), ("otherMilliseconds", expected.Milliseconds));
            }
        }

        foreach (var extra in tags.Keys)
        {
            yield return Disagree("tag-extra", extra, $"tag '{extra}' is only in '{otherFile}': add it to '{firstFile}', or remove it");
        }
    }

    /// <summary>
    /// The points of a character's <paramref name="files"/> with the variants they show, each with what keeps a game from
    /// reading it on some console: a file without it, or a frame of one.
    /// </summary>
    public static IEnumerable<(string Name, IReadOnlyList<SpriteArtProblem> Problems)> Points(IReadOnlyList<AsepriteFile> files)
    {
        var points = files.Select(file => (File: file, Points: file.ShownPoints)).ToArray();
        return points.SelectMany(file => file.Points).Select(point => point.Name).Distinct().Select(name =>
        {
            var (having, point) = points.Select(file => (file.File, Point: file.Points.FirstOrDefault(point => point.Name == name))).First(file => file.Point is not null);
            return (name, (IReadOnlyList<SpriteArtProblem>)[.. points.SelectMany(file =>
                file.Points.FirstOrDefault(point => point.Name == name)?.Problems ?? [Lacks(file.File, having, point!)])]);
        });

        static SpriteArtProblem Lacks(AsepriteFile file, AsepriteFile having, AsepritePoint point)
        {
            var (lacking, other) = (Path.GetFileName(file.SourcePath), Path.GetFileName(having.SourcePath));
            return new SpriteArtProblem(
                "point-only-in-other", file.SourcePath,
                $"'{lacking}' and '{other}' are files of one character, and point '{point.Name}' is only in '{other}': add layer '{point.Layer.Path}' to '{lacking}'.",
                ("other", other), ("point", point.Name));
        }
    }

    /// <summary>
    /// The pairs of animations of a character's <paramref name="files"/> in which one plays over the other in some file, how
    /// they do in each, and what keeps a game from playing them so on some console.
    /// </summary>
    public static IEnumerable<(string Over, string Under, IReadOnlyList<(AsepriteFile File, AsepriteOver Over)> Files, IReadOnlyList<SpriteArtProblem> Problems)> Overs(IReadOnlyList<AsepriteFile> files)
    {
        var characters = files.Select(file => (File: file, Points: file.ShownPoints, Tags: file.Tags.ToDictionary(tag => tag.Animation.Name, tag => tag.Animation, StringComparer.Ordinal))).ToArray();
        var points = Points(files).ToDictionary(point => point.Name, point => point.Problems, StringComparer.Ordinal);
        var names = files[0].Tags.Select(tag => tag.Animation.Name).ToArray();
        foreach (var (over, under) in names.SelectMany(over => names.Select(under => (over, under))))
        {
            var played = characters.Select(file => (file.File, Over: AsepriteOver.Of(file.File, file.Points, file.Tags[over], file.Tags[under]))).ToArray();
            if (played.All(file => file.Over.Frames.Count == 0)) continue;
            var parts = played[0].Over.Parts;
            yield return (over, under, played,
            [
                .. played.Skip(1).Where(file => !file.Over.Parts.ToHashSet().SetEquals(parts)).Select(file => Differ(file.File, over, file.Over.Parts, parts)),
                .. played.SelectMany(file => file.Over.Parts).Distinct().SelectMany(part => points.GetValueOrDefault(part) ?? []),
                .. played.SelectMany(file => file.Over.Problems),
            ]);
        }

        SpriteArtProblem Differ(AsepriteFile file, string tag, IReadOnlyList<string> parts, IReadOnlyList<string> expected)
        {
            var (first, other) = (Path.GetFileName(files[0].SourcePath), Path.GetFileName(file.SourcePath));
            static string List(IReadOnlyList<string> parts) => string.Join(", ", parts.Select(part => $"'{part}'"));
            return new SpriteArtProblem(
                "tag-parts-differ", file.SourcePath,
                $"'{other}' and '{first}' are files of one character, and tag '{tag}' draws {List(parts)} in the first and {List(expected)} in the second: draw the same parts in both.",
                ("other", first), ("parts", parts), ("otherParts", expected)) { Tag = tag };
        }
    }

    private static CompilerDiagnosticException Author(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.PluginSourceError, message);
}

/// <summary>
/// The file a sprite loads as a game reads it: its name, the size of its box, how many frames it has, its points, the frames
/// of its tags, the pairs of tags of which one plays over the other, and its variants.
/// </summary>
public sealed record SpriteReading(
    string File, int Width, int Height, int Frames, IReadOnlyList<SpritePoint> Points, IReadOnlyList<SpriteTagFrames> Tags, IReadOnlyList<SpriteOverReading> Overs,
    IReadOnlyList<SpriteVariantReading> Variants);

/// <summary>A point's place in each frame, from the corner of the box, or what keeps a game from reading it.</summary>
public sealed record SpritePoint(string Name, IReadOnlyList<int> X, IReadOnlyList<int> Y, string? Problem);

/// <summary>A tag's first frame and how many it holds.</summary>
public sealed record SpriteTagFrames(string Name, int First, int Count);

/// <summary>
/// A tag that plays over another: the points of the frames the two make, or what keeps a game from playing them so, and
/// those frames with each of the sprite's variants.
/// </summary>
public sealed record SpriteOverReading(string Over, string Under, IReadOnlyList<SpritePoint> Points, string? Problem, IReadOnlyList<SpriteVariantLook> Variants);

/// <summary>A variant of a part, by its path, whether the character starts with it, and the file's frames with it.</summary>
public sealed record SpriteVariantReading(string Name, string Part, bool Initial, SpriteVariantLook Look);

/// <summary>
/// Some frames with a variant: for each, the first variant of its part, by its place in the reading, that looks the same
/// there and has the same points; the points that depend on the part's variant; or what keeps a game from choosing it.
/// </summary>
public sealed record SpriteVariantLook(IReadOnlyList<int> Alike, IReadOnlyList<SpritePoint> Points, string? Problem);

/// <summary>An animation a program plays over another, by their tags' names or their clips' symbols, and the number of their first frame in the sprite's sheet.</summary>
public sealed record SpriteOver(string Over, string Under, int First);

/// <summary>
/// A frame that is <paramref name="Frame"/>, one of the file or of a pair of animations, but for <paramref name="Variants"/>,
/// which it wears instead of those the file shows, by their places in <see cref="AsepriteFile.Variants"/>.
/// </summary>
public sealed record SpriteLook(int Frame, IReadOnlyList<int> Variants);
