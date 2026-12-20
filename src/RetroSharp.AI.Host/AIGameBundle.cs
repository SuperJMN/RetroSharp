namespace RetroSharp.AI.Host;

using System.Text.Json.Nodes;

/// <summary>
/// A built game's AI description that needs no source checkout: a directory, <see cref="Root"/>, holding the game's
/// manifest as <see cref="ManifestFileName"/> and every file the manifest names (its file prompts, scene maps and fonts),
/// with the external tilesets its maps read and the images their tilesets draw from, the target's art, each path of the
/// manifest relative to the directory. <see cref="Root"/> is
/// the asset root of the game's <see cref="AIHostRuntime"/>. The build of a game writes its bundle in the catalog
/// <c>&lt;rom&gt;.ai-catalog</c> beside the ROM (<see cref="CatalogSuffix"/>, <see cref="BesideRom"/>).
/// </summary>
public sealed record AIGameBundle(string Root, AIManifest Manifest)
{
    /// <summary>The name of a bundle's manifest, which <see cref="Load"/> reads without looking for it.</summary>
    public const string ManifestFileName = "game.ai.json";

    /// <summary>The suffix of the catalog the build of a game writes beside each ROM, <c>&lt;rom&gt;.ai-catalog</c>.</summary>
    public const string CatalogSuffix = ".ai-catalog";

    /// <summary>The name of the bundle's directory, by which a catalog's messages and a game's memory file name it.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root));

    /// <summary>
    /// Reads the bundle at <paramref name="directory"/>; every path its manifest names, and every image its scenes'
    /// tilesets name, must be a file inside it.
    /// </summary>
    public static AIGameBundle Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        var manifestPath = Path.Combine(root, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new AIConfigurationException(
                $"'{root}' is not a game bundle: it holds no {ManifestFileName}. The build of a game writes its bundle in the catalog <rom>.ai-catalog beside the ROM.");
        }

        var (manifest, json) = ReadManifest(manifestPath);
        foreach (var path in NamedFiles(json))
        {
            var file = Path.GetFullPath(Path.Combine(root, path));
            if (!IsInside(root, file))
            {
                throw new AIManifestException(
                    $"Game bundle '{root}' names '{path}', which is outside it. Build the game again for a whole bundle.");
            }

            if (!File.Exists(file))
            {
                throw new AIManifestException(
                    $"Game bundle '{root}' names '{path}', which it does not hold. Build the game again for a whole bundle.");
            }
        }

        // The art each scene is drawn with (AISceneView), which its tilesets name. The host reads a Tiled map in JSON only: a
        // TMX scene, which the build reads too, is drawn by none, and its art is not checked.
        var drawn = manifest.Assets.Scenes
            .Where(scene => !string.Equals(Path.GetExtension(scene.Path), ".tmx", StringComparison.OrdinalIgnoreCase))
            .Select(scene => TiledWorldSummarizer.SummarizeFile(scene.Name, Path.GetFullPath(Path.Combine(root, scene.Path)), scene.Path, scene.Tiles));
        foreach (var scene in drawn)
        {
            foreach (var image in scene.Art.Select(art => art.Image).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                var path = Path.GetRelativePath(root, image);
                if (!IsInside(root, image))
                {
                    throw new AIManifestException(
                        $"Game bundle '{root}' draws scene '{scene.Name}' with '{path}', which is outside it. Build the game again for a whole bundle.");
                }

                if (!File.Exists(image))
                {
                    throw new AIManifestException(
                        $"Game bundle '{root}' draws scene '{scene.Name}' with '{path}', which it does not hold. Build the game again for a whole bundle.");
                }
            }
        }

        return new AIGameBundle(root, manifest);
    }

    /// <summary>
    /// Reads the bundle the build of a game wrote beside the ROM at <paramref name="rom"/>: the one its catalog
    /// <c>&lt;rom&gt;.ai-catalog</c> holds under the ROM's file name.
    /// </summary>
    public static AIGameBundle BesideRom(string rom)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rom);
        return Load(Path.Combine(rom + CatalogSuffix, Path.GetFileName(rom)));
    }

    // The manifest, validated, and its JSON, whose file entries the bundle holds.
    private static (AIManifest Manifest, JsonNode Json) ReadManifest(string manifestPath)
    {
        var manifest = AIManifestLoader.LoadFromFile(manifestPath);
        return (manifest, JsonNode.Parse(File.ReadAllText(manifestPath))!);
    }

    // The paths the manifest's file entries name, relative to its asset root.
    private static IEnumerable<string> NamedFiles(JsonNode manifest) =>
        FileEntries(manifest).Select(entry => (string)entry["path"]!).Distinct(StringComparer.Ordinal);

    // The manifest's entries that name a file, each by its 'path': its file prompts, its scenes and its fonts.
    private static IEnumerable<JsonObject> FileEntries(JsonNode manifest) =>
        Objects(manifest["prompts"]).Where(prompt => (string?)prompt["kind"] == "file")
            .Concat(Objects(manifest["assets"]?["scenes"]))
            .Concat(Objects(manifest["assets"]?["fonts"]));

    private static IEnumerable<JsonObject> Objects(JsonNode? array) => array is JsonArray items ? items.OfType<JsonObject>() : [];

    /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> or inside it.</summary>
    public static bool IsInside(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
