namespace RetroSharp.Sdk.Plugins.AI;

using System.Text.Json;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The files of a game's bundle, as the analyzer finds them: each file the manifest names (its file prompts, scene maps
/// and fonts), by the path the program names it by, the external tilesets its maps read, by the files the build's
/// importer read, and the images those tilesets draw from, each the file the target's build reads, its variant when it
/// has one, kept at the place of the image its tileset names (#4464). A path whose file is not there, or a tileset a map
/// names, or an image a tileset names, by a rooted path, which a bundle's copy of the map or tileset would still name, is
/// the author's error where the program names it.
/// </summary>
internal sealed class AIGameBundleFiles(SdkPluginProgramAnalysis analysis, Action<SdkPluginSourceSpan, string> report)
{
    private readonly Dictionary<string, string> named = new(StringComparer.Ordinal);
    // Each file by its place, the path whose layout the bundle keeps, and the file copied there.
    private readonly List<(string Place, string File, SdkPluginSourceSpan At)> files = [];

    /// <summary>A file the manifest names by <paramref name="path"/>, which <paramref name="at"/> names: <paramref name="what"/> says how.</summary>
    public void Name(string path, SdkPluginSourceSpan at, string what)
    {
        if (named.ContainsKey(path))
        {
            return;
        }

        if (analysis.ProjectFile(path) is not { } file)
        {
            report(at, $"{what} '{path}', which does not exist: name a file of the project, by its path from the project's directory.");
            return;
        }

        named.Add(path, file);
        files.Add((file, file, at));
    }

    /// <summary>
    /// The external tilesets of the map at <paramref name="mapPath"/> and the images its tilesets draw from, as
    /// Portable2D's reading of it gives them: each image the target's file, at the place its tileset names.
    /// </summary>
    public void Tilesets(string mapPath, JsonElement reading, SdkPluginSourceSpan at)
    {
        foreach (var tileset in reading.GetProperty("Tilesets").EnumerateArray())
        {
            var source = tileset.GetProperty("Source").GetString()!;
            if (Path.IsPathRooted(source))
            {
                report(at, $"Map '{mapPath}' names its tileset by the rooted path '{source}', which the game's bundle cannot carry: name it relative to the map.");
                continue;
            }

            var file = tileset.GetProperty("File").GetString()!;
            files.Add((file, file, at));
        }

        foreach (var image in reading.GetProperty("Images").EnumerateArray())
        {
            var source = image.GetProperty("Source").GetString()!;
            if (Path.IsPathRooted(source))
            {
                report(at, $"A tileset of map '{mapPath}' names its image by the rooted path '{source}', which the game's bundle cannot carry: name it relative to the tileset.");
                continue;
            }

            files.Add((image.GetProperty("Path").GetString()!, image.GetProperty("File").GetString()!, at));
        }
    }

    /// <summary>
    /// Where each file goes in the bundle: the files keep their layout under their deepest common directory, so a map's
    /// relative tileset references stay valid; null, after reporting it, when two files share no directory.
    /// </summary>
    public AIGameBundlePlan? Plan()
    {
        string? root = null;
        foreach (var (place, _, at) in files)
        {
            var directory = Path.GetDirectoryName(place)!;
            root ??= directory;
            while (!IsInside(root, directory))
            {
                if (Path.GetDirectoryName(root) is not { } parent)
                {
                    report(at, $"'{place}' shares no directory with the game's other files, which its bundle keeps in their layout.");
                    return null;
                }

                root = parent;
            }
        }

        string InBundle(string file) => Path.GetRelativePath(root!, file).Replace(Path.DirectorySeparatorChar, '/');
        return new AIGameBundlePlan(
            named.ToDictionary(entry => entry.Key, entry => InBundle(entry.Value), StringComparer.Ordinal),
            [.. files.Select(entry => (InBundle(entry.Place), entry.File)).Distinct().OrderBy(copy => copy.Item1, StringComparer.Ordinal)]);
    }

    private static bool IsInside(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

/// <summary>
/// The game bundle the plugin writes beside each ROM, in the sidecar directory <c>&lt;rom-file-name&gt;.ai-catalog</c>
/// (<see cref="AIPlugin.CatalogSuffix"/>): a catalog of that one game, which a host reads with <c>--catalog</c>, holding the bundle
/// <c>&lt;rom-file-name&gt;/</c>, which needs no source checkout: <see cref="ManifestFileName"/>, the manifest with each
/// path it names rewritten to the bundle's layout (<paramref name="InBundle"/>, by the path the program names), and the
/// files it copies (<paramref name="Copies"/>, each by its path in the bundle and its full path). One catalog per ROM: the
/// builds of a game for several targets share its <c>buildId</c>, and a catalog holds one build of a game.
/// </summary>
internal sealed record AIGameBundlePlan(IReadOnlyDictionary<string, string> InBundle, IReadOnlyList<(string Path, string File)> Copies)
{
    public const string ManifestFileName = "game.ai.json";

    /// <summary>The catalog of the game whose manifest <paramref name="plan"/> plans, once linked.</summary>
    public SdkPluginSidecar Render(AIManifestPlan plan, SdkPluginLinkedOutput linked)
    {
        var bundled = plan with
        {
            Prompts = [.. plan.Prompts.Select(prompt => prompt.Path is { } path ? prompt with { Path = InBundle[path] } : prompt)],
            Scenes = [.. plan.Scenes.Select(scene => scene with { Path = InBundle[scene.Path] })],
            Fonts = [.. plan.Fonts.Select(font => font with { Path = InBundle[font.Path] })],
        };
        var bundle = linked.RomFileName + "/";
        return SdkPluginSidecar.OfFiles(
        [
            SdkPluginSidecarFile.OfText(bundle + ManifestFileName, AIManifestRenderer.Render(bundled, linked)),
            .. Copies.Select(copy => SdkPluginSidecarFile.CopyOf(bundle + copy.Path, copy.File)),
        ]);
    }
}
