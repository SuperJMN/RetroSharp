namespace RetroSharp.Art;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>The part of a character a command works on: the file a console reads, the frames of a tag and some layers.</summary>
internal sealed class Selection
{
    public const string LayerFilter = "--layer";
    public static readonly string[] Filters = ["--console", "--tag", "--frame", LayerFilter];

    private readonly IReadOnlyList<string> layers;

    private Selection(AsepriteFile file, string? console, AsepriteTag? tag, IReadOnlyList<int> frames, IReadOnlyList<string> layers)
    {
        this.layers = layers;
        File = file;
        Console = console;
        Tag = tag;
        Frames = frames;
        Sheet = file.Sheet("", "", Shows);
    }

    public AsepriteFile File { get; }

    public string? Console { get; }

    public AsepriteTag? Tag { get; }

    /// <summary>The frames chosen, counted from 0, in the order the tag plays them.</summary>
    public IReadOnlyList<int> Frames { get; }

    /// <summary>The file's frames as a target receives them, with the layers the selection shows.</summary>
    public SpriteSheet Sheet { get; }

    public static Selection Of(Arguments arguments, string named)
    {
        var path = CharacterPath(named);
        var console = arguments.One("--console");
        if (console is not null)
        {
            if (!PlatformAssetPathResolver.Platforms.Contains(console))
            {
                throw new RefusedException($"there is no console '{console}'; the consoles are {string.Join(", ", PlatformAssetPathResolver.Platforms)}");
            }

            path = ConsoleFile(path, console) ?? throw new RefusedException($"no file of '{Path.GetFileName(path)}' is for the console '{console}'");
        }

        var file = AsepriteFile.Read(path);
        var tag = arguments.One("--tag") is { } name ? TagOf(file, name) : null;
        IReadOnlyList<int> frames = tag?.Animation.Poses ?? [.. Enumerable.Range(0, file.Frames.Count)];
        if (arguments.Number("--frame", 1) is { } frame)
        {
            if (!frames.Contains(frame - 1))
            {
                throw new RefusedException($"frame {frame} is not in {(tag is null ? $"'{Path.GetFileName(path)}', which has {file.Frames.Count}" : $"tag '{tag.Animation.Name}'")}");
            }

            frames = [frame - 1];
        }

        var layers = arguments.All(LayerFilter);
        if (layers.FirstOrDefault(layer => file.Layers.All(known => known.Path != layer)) is { } missing)
        {
            throw new RefusedException($"'{Path.GetFileName(path)}' has no layer '{missing}'; its layers are {string.Join(", ", file.Layers.Select(layer => $"'{layer.Path}'"))}");
        }

        if (layers.FirstOrDefault(layer => file.Layers.Count(known => known.Path == layer) > 1) is { } repeated)
        {
            throw new RefusedException($"'{Path.GetFileName(path)}' has more than one layer '{repeated}'; give each a name of its own");
        }

        return new Selection(file, console, tag, frames, layers);
    }

    /// <summary>The full path of a file of a character, which exists.</summary>
    public static string CharacterPath(string named)
    {
        if (!Path.GetExtension(named).Equals(PlatformAssetPathResolver.AsepriteExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new RefusedException($"'{named}' is not an {PlatformAssetPathResolver.AsepriteExtension} file, which is what holds a character's layers and animations");
        }

        var path = Path.GetFullPath(named);
        return System.IO.File.Exists(path) ? path : throw new RefusedException($"there is no file '{named}'");
    }

    /// <summary>The file <paramref name="console"/> reads of the character <paramref name="path"/> belongs to, if any.</summary>
    public static string? ConsoleFile(string path, string console) =>
        PlatformAssetPathResolver.ResolveImageVariant(PlatformAssetPathResolver.Unsuffixed(path), console) is var file && System.IO.File.Exists(file) ? file : null;

    /// <summary>Whether the selection takes <paramref name="layer"/>, visible or not.</summary>
    public bool Takes(AsepriteLayer layer) => layers.Count == 0 || layers.Contains(layer.Path) || (layer.Parent is { } parent && Takes(parent));

    /// <summary>
    /// Whether a picture of the selection shows <paramref name="layer"/>: as in the file, except that a layer asked for by its
    /// path shows even when it, or its group, is hidden.
    /// </summary>
    public bool Shows(AsepriteLayer layer) =>
        layers.Count == 0
            ? layer.Shown
            : layers.Contains(layer.Path) || (layer.Visible && !layer.IsReference && layer.Parent is { } parent && Shows(parent));

    private static AsepriteTag TagOf(AsepriteFile file, string name)
    {
        var named = Path.GetFileName(file.SourcePath);
        if (file.Problems.FirstOrDefault(problem => problem.Tag == name) is { } problem) throw problem.Error();
        return file.Tags.FirstOrDefault(tag => tag.Animation.Name == name)
            ?? throw new RefusedException(file.Tags.Count == 0
                ? $"'{named}' has no tags"
                : $"'{named}' has no tag '{name}'; its tags are {string.Join(", ", file.Tags.Select(tag => $"'{tag.Animation.Name}'"))}");
    }
}
