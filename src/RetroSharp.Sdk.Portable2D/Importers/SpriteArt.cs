namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The sprite assets and animation clips of a program on one target, the only way a target gets them: the sheet of each
/// asset, read from the file its console loads, and the timeline of each clip by its handle's symbol.
/// </summary>
public sealed record SpriteArt(
    IReadOnlyList<(SdkPluginSpriteAssetResourceDeclaration Declaration, SpriteSheet Sheet)> Sprites,
    IReadOnlyDictionary<string, SpriteAnimationClip> Clips)
{
    /// <summary>
    /// Reads the art the resources of <paramref name="setup"/> declare, in their order, from the files that
    /// <paramref name="platform"/> loads, with the frames of the animations the program plays over another.
    /// <paramref name="targetName"/> names the target in an error at a declaration.
    /// </summary>
    public static SpriteArt Read(SdkStaticSetupPlan setup, string targetName, string platform, string? baseDirectory)
    {
        var resources = setup.TypedResources;
        var tags = resources.OfType<SdkPluginTagClipResourceDeclaration>().ToDictionary(clip => clip.Handle.Symbol, StringComparer.Ordinal);
        var sprites = resources.OfType<SdkPluginSpriteAssetResourceDeclaration>()
            .Select(sprite => (Declaration: sprite, Sheet: ReadSheet(sprite,
                [.. setup.AnimationOvers.Where(pair => tags[pair.Over].Sprite.Symbol == sprite.Handle.Symbol).Select(pair => new SpriteOver(tags[pair.Over].Tag, tags[pair.Under].Tag, pair.First))],
                targetName, platform, baseDirectory)))
            .ToArray();
        var sheets = sprites.ToDictionary(sprite => sprite.Sheet.Symbol, sprite => sprite.Sheet, StringComparer.Ordinal);
        var clips = new Dictionary<string, SpriteAnimationClip>(StringComparer.Ordinal);
        foreach (var resource in resources)
        {
            switch (resource)
            {
                case SdkPluginAnimationClipResourceDeclaration clip:
                    clips.Add(clip.Handle.Symbol, SpriteAnimationClip.From(clip.Descriptor));
                    break;
                case SdkPluginTagClipResourceDeclaration clip:
                    clips.Add(clip.Handle.Symbol, SpriteAnimationClip.From(clip, sheets[clip.Sprite.Symbol]));
                    break;
            }
        }

        return new SpriteArt(sprites, clips);
    }

    private static SpriteSheet ReadSheet(SdkPluginSpriteAssetResourceDeclaration declaration, IReadOnlyList<SpriteOver> overs, string targetName, string platform, string? baseDirectory)
    {
        var sprite = declaration.Descriptor;
        var declared = SdkCallReader.ResolveHostPath(sprite.DeclaredPath, baseDirectory);
        var extension = Path.GetExtension(declared);
        var isAseprite = extension.Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase);
        if (!isAseprite && !extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset '{sprite.DeclaredPath}' must be an .aseprite or a .png file.");
        }

        var path = PlatformAssetPathResolver.ResolveImageVariant(declared, platform);
        if (!File.Exists(path))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset file '{sprite.DeclaredPath}' does not exist.");
        }

        return isAseprite ? ReadAseprite(declaration, overs, path) : ReadPng(declaration, path);
    }

    private static SpriteSheet ReadPng(SdkPluginSpriteAssetResourceDeclaration declaration, string path)
    {
        var sprite = declaration.Descriptor;
        var image = PngImage.Read(path);
        var width = sprite.SourceFrameWidth ?? image.Width;
        var height = sprite.SourceFrameHeight ?? image.Height;
        if (width <= 0 || height <= 0 || image.Width < width || image.Width % width != 0 || image.Height != height)
        {
            throw Author(declaration.Span, $"PNG sprite asset '{sprite.DeclaredPath}' requires matching positive frame width and height; omit both for one full-image frame.");
        }

        var sheet = SpriteSheet.Cut(declaration.Handle.Symbol, declaration.Handle.Name, path, image, width, height);
        return sprite.HasExplicitLayout
            ? sheet with
            {
                Box = new SpriteSheetBox(sprite.LogicalWidth!.Value, sprite.LogicalHeight!.Value, sprite.LogicalOriginX!.Value, sprite.LogicalOriginY!.Value),
                HasExplicitLayout = true,
            }
            : sheet;
    }

    // Every file of the character is read, whichever this target loads, so what is wrong between them, or in one, is
    // reported on any target's build.
    private static SpriteSheet ReadAseprite(SdkPluginSpriteAssetResourceDeclaration declaration, IReadOnlyList<SpriteOver> overs, string path)
    {
        var sprite = declaration.Descriptor;
        if (sprite.SourceFrameWidth.HasValue)
        {
            throw Author(declaration.Span,
                $"Sprite asset '{declaration.Handle.Name}' takes its sizes from '{sprite.DeclaredPath}': leave them out here. The canvas is the box; mark a smaller one in Aseprite with a slice named 'box'.");
        }

        var files = ReadCharacter(path);
        var loaded = files.Single(file => file.SourcePath == path).With(overs).Sheet(declaration.Handle.Symbol, declaration.Handle.Name);
        return loaded with
        {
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
    /// points, its tags and those that play over another; null for a path whose declaration the build refuses. A PNG has none.
    /// </summary>
    public static SpriteReading? ReadForGame(string declared, string platform)
    {
        var path = PlatformAssetPathResolver.ResolveImageVariant(declared, platform);
        if (!File.Exists(path)) return null;
        var name = Path.GetFileName(path);
        if (!Path.GetExtension(path).Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase)) return new SpriteReading(name, 0, 0, 0, [], [], []);
        var files = ReadCharacter(path);
        var loaded = files.Single(file => file.SourcePath == path);
        var problems = Points(files).ToDictionary(point => point.Name, point => point.Problems.Count > 0 ? point.Problems[0].Message : null, StringComparer.Ordinal);
        return new SpriteReading(
            name, loaded.Box?.Width ?? loaded.Width, loaded.Box?.Height ?? loaded.Height, loaded.Frames.Count,
            Places(loaded.Points),
            [.. loaded.Tags.Select(tag => new SpriteTagFrames(tag.Animation.Name, tag.Animation.Poses.Min(), tag.Animation.Poses.Count))],
            [.. Overs(files).Select(pair => (pair.Over, pair.Under, Loaded: pair.Files.Single(file => file.File == loaded).Over, pair.Problems))
                .Where(pair => pair.Loaded.Frames.Count > 0)
                .Select(pair => new SpriteOverReading(pair.Over, pair.Under, Places((loaded with { Frames = pair.Loaded.Frames }).Points), pair.Problems.FirstOrDefault()?.Message))]);

        // A point of the character that some game cannot read has no places.
        IReadOnlyList<SpritePoint> Places(IReadOnlyList<AsepritePoint> read)
        {
            var known = read.ToDictionary(point => point.Name, point => point.Places, StringComparer.Ordinal);
            return [.. problems.Select(point => point.Value is null
                ? new SpritePoint(point.Key, [.. known[point.Key].Select(place => place!.Value.X)], [.. known[point.Key].Select(place => place!.Value.Y)], null)
                : new SpritePoint(point.Key, [], [], point.Value))];
        }
    }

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
    /// The points of a character's <paramref name="files"/>, each with what keeps a game from reading it on some console: a
    /// file without it, or a frame of one.
    /// </summary>
    public static IEnumerable<(string Name, IReadOnlyList<SpriteArtProblem> Problems)> Points(IReadOnlyList<AsepriteFile> files)
    {
        var points = files.Select(file => (File: file, Points: file.Points)).ToArray();
        return points.SelectMany(file => file.Points).Select(point => point.Name).Distinct().Select(name =>
        {
            var having = points.First(file => file.Points.Any(point => point.Name == name)).File;
            return (name, (IReadOnlyList<SpriteArtProblem>)[.. points.SelectMany(file =>
                file.Points.FirstOrDefault(point => point.Name == name)?.Problems ?? [Lacks(file.File, having, name)])]);
        });

        static SpriteArtProblem Lacks(AsepriteFile file, AsepriteFile having, string name)
        {
            var (lacking, other) = (Path.GetFileName(file.SourcePath), Path.GetFileName(having.SourcePath));
            return new SpriteArtProblem(
                "point-only-in-other", file.SourcePath,
                $"'{lacking}' and '{other}' are files of one character, and point '{name}' is only in '{other}': add layer 'points/{name}' to '{lacking}'.",
                ("other", other), ("point", name));
        }
    }

    /// <summary>
    /// The pairs of animations of a character's <paramref name="files"/> in which one plays over the other in some file, how
    /// they do in each, and what keeps a game from playing them so on some console.
    /// </summary>
    public static IEnumerable<(string Over, string Under, IReadOnlyList<(AsepriteFile File, AsepriteOver Over)> Files, IReadOnlyList<SpriteArtProblem> Problems)> Overs(IReadOnlyList<AsepriteFile> files)
    {
        var characters = files.Select(file => (File: file, Points: file.Points, Tags: file.Tags.ToDictionary(tag => tag.Animation.Name, tag => tag.Animation, StringComparer.Ordinal))).ToArray();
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
/// of its tags, and the pairs of tags of which one plays over the other.
/// </summary>
public sealed record SpriteReading(
    string File, int Width, int Height, int Frames, IReadOnlyList<SpritePoint> Points, IReadOnlyList<SpriteTagFrames> Tags, IReadOnlyList<SpriteOverReading> Overs);

/// <summary>A point's place in each frame, from the corner of the box, or what keeps a game from reading it.</summary>
public sealed record SpritePoint(string Name, IReadOnlyList<int> X, IReadOnlyList<int> Y, string? Problem);

/// <summary>A tag's first frame and how many it holds.</summary>
public sealed record SpriteTagFrames(string Name, int First, int Count);

/// <summary>A tag that plays over another: the points of the frames the two make, or what keeps a game from playing them so.</summary>
public sealed record SpriteOverReading(string Over, string Under, IReadOnlyList<SpritePoint> Points, string? Problem);

/// <summary>An animation a program plays over another, by their tags' names or their clips' symbols, and the number of their first frame in the sprite's sheet.</summary>
public sealed record SpriteOver(string Over, string Under, int First);
