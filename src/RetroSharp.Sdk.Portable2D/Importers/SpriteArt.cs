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
    /// Reads the art <paramref name="resources"/> declare, in their order, from the files that <paramref name="platform"/>
    /// loads. <paramref name="targetName"/> names the target in an error at a declaration.
    /// </summary>
    public static SpriteArt Read(IReadOnlyList<SdkTypedResourceDeclaration> resources, string targetName, string platform, string? baseDirectory)
    {
        var sprites = resources.OfType<SdkPluginSpriteAssetResourceDeclaration>()
            .Select(sprite => (Declaration: sprite, Sheet: ReadSheet(sprite, targetName, platform, baseDirectory)))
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

    private static SpriteSheet ReadSheet(SdkPluginSpriteAssetResourceDeclaration declaration, string targetName, string platform, string? baseDirectory)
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

        return isAseprite ? ReadAseprite(declaration, path) : ReadPng(declaration, path);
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
    private static SpriteSheet ReadAseprite(SdkPluginSpriteAssetResourceDeclaration declaration, string path)
    {
        var sprite = declaration.Descriptor;
        if (sprite.SourceFrameWidth.HasValue)
        {
            throw Author(declaration.Span,
                $"Sprite asset '{declaration.Handle.Name}' takes its sizes from '{sprite.DeclaredPath}': leave them out here. The canvas is the box; mark a smaller one in Aseprite with a slice named 'box'.");
        }

        var files = ReadCharacter(path);
        var loaded = files.Single(file => file.SourcePath == path).Sheet(declaration.Handle.Symbol, declaration.Handle.Name);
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
    /// What a game may read of the points of the sprite at <paramref name="declared"/>, from the file <paramref name="platform"/>
    /// loads; null for a path whose declaration the build refuses. A PNG has none.
    /// </summary>
    public static SpritePoints? ReadPoints(string declared, string platform)
    {
        var path = PlatformAssetPathResolver.ResolveImageVariant(declared, platform);
        if (!File.Exists(path)) return null;
        var name = Path.GetFileName(path);
        if (!Path.GetExtension(path).Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase)) return new SpritePoints(name, 0, 0, 0, []);
        var files = ReadCharacter(path);
        var loaded = files.Single(file => file.SourcePath == path);
        var places = loaded.Points.ToDictionary(point => point.Name, point => point.Places, StringComparer.Ordinal);
        return new SpritePoints(
            name, loaded.Box?.Width ?? loaded.Width, loaded.Box?.Height ?? loaded.Height, loaded.Frames.Count,
            [.. Points(files).Select(point => point.Problems.Count > 0
                ? new SpritePoint(point.Name, [], [], point.Problems[0].Message)
                : new SpritePoint(point.Name, [.. places[point.Name].Select(place => place!.Value.X)], [.. places[point.Name].Select(place => place!.Value.Y)], null))]);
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

    private static CompilerDiagnosticException Author(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.PluginSourceError, message);
}

/// <summary>The points of the file a sprite loads, with its name, the size of its box and how many frames it has.</summary>
public sealed record SpritePoints(string File, int Width, int Height, int Frames, IReadOnlyList<SpritePoint> Points);

/// <summary>A point's place in each frame, from the corner of the box, or what keeps a game from reading it.</summary>
public sealed record SpritePoint(string Name, IReadOnlyList<int> X, IReadOnlyList<int> Y, string? Problem);
