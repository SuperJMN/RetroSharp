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

        // The declaration may name a file whose suffix no platform's own file has.
        var files = PlatformAssetPathResolver.ImageFiles(path).Append(path).Distinct()
            .Select(file => AsepriteReader.Read(declaration.Handle.Symbol, declaration.Handle.Name, file))
            .ToArray();
        foreach (var other in files.Skip(1))
        {
            RequireSameTags(files[0], other);
        }

        var loaded = files.Single(file => file.SourcePath == path);
        return loaded with
        {
            Tags = [.. loaded.Tags.Select(tag => tag with
            {
                Files = [.. files.Select(file => (Path.GetFileName(file.SourcePath), file.Tags.Single(same => same.Name == tag.Name).Poses.Count))],
            })],
        };
    }

    private static void RequireSameTags(SpriteSheet first, SpriteSheet other)
    {
        var (firstFile, otherFile) = (Path.GetFileName(first.SourcePath), Path.GetFileName(other.SourcePath));
        CompilerDiagnosticException Disagree(string what) =>
            ResourceFiles.Error(other.SourcePath, DiagnosticCodes.ResourceContentInvalid, $"'{otherFile}' and '{firstFile}' are files of one character, and {what}.");

        var tags = other.Tags.ToDictionary(tag => tag.Name, StringComparer.Ordinal);
        foreach (var expected in first.Tags)
        {
            if (!tags.Remove(expected.Name, out var tag))
            {
                throw Disagree($"tag '{expected.Name}' is only in '{firstFile}': add it to '{otherFile}'");
            }

            if (tag.Repeat != expected.Repeat)
            {
                throw Disagree($"tag '{tag.Name}' does not repeat alike in both: give it the same direction and repeat count");
            }

            if (tag.Milliseconds != expected.Milliseconds)
            {
                throw Disagree($"tag '{tag.Name}' lasts {tag.Milliseconds} ms in the first and {expected.Milliseconds} ms in the second"
                    + $"{SdkPluginAnimationTimeline.WayBack(tag.Repeat)}: change the durations of its frames until both last the same");
            }
        }

        if (tags.Keys.FirstOrDefault() is { } extra)
        {
            throw Disagree($"tag '{extra}' is only in '{otherFile}': add it to '{firstFile}', or remove it");
        }
    }

    private static CompilerDiagnosticException Author(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.PluginSourceError, message);
}
