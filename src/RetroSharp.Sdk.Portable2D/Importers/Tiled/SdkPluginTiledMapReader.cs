namespace RetroSharp.Sdk.Portable2D;

using System.Text.Json;
using RetroSharp.Core;
using System.Text.Json.Serialization;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// What an analyzer of the plugin reads of a Tiled map (<see cref="SdkPluginResourceReadings.Resource"/>), read by the
/// same importer that loads the world, as the JSON document the plugin's <c>Portable2DTiledMap</c> deserializes: the
/// path its resource names it by, the size of its scene slice in 8-pixel tiles, the stream row, the objects of each
/// object layer by layer name, the size of its tiles in pixels, its remembered cells, the tile layer the scene is drawn
/// from (<c>SceneLayer</c>), the map row its slice starts at (<c>FirstRow</c>), from which the scene's authored rows
/// count, the global id of each tile its tilesets name, by that name (<c>NamedTiles</c>; a name two tiles carry
/// names neither, as the tile changes draw none by it), and the tileset files it names, each by the path it names it by
/// (<c>Source</c>) and the full path of the file the importer read (<c>File</c>), in the map's order (<c>Tilesets</c>),
/// and the image each tileset draws from, embedded tilesets' included, by the path its tileset names it by
/// (<c>Source</c>), its full path (<c>Path</c>) and the full path of the file the target's importer reads for it
/// (<c>File</c>), its variant for the target when it has one (<c>Images</c>), and each animation of the plan the targets
/// import (<see cref="TiledBackgroundAnimationPlan"/>), as its frames' durations in 60 Hz ticks, in the plan's order
/// (<c>Animations</c>, #4945). That plan animates, beside the tiles the map shows at rest,
/// those the program draws ([tile_name] arguments, collected tiles; <see cref="SdkStaticSetupPlan.WorldSetTileNames"/>)
/// and those of the layers a scene shows in a form of their own (<see cref="SdkStaticSetupPlan.GidsApart"/>), which the
/// preparation decides after the analyses: one reader reads with the setup it is given (<c>setup</c>) and keeps each map
/// it read, so the preparation can ask whether the setup it decides keeps those readings (<see cref="Keeps"/>).
/// </summary>
/// <param name="targetId">The target whose variants of a map's images the reading names.</param>
/// <param name="setup">The setup an earlier run of the preparation decided, or null for the first.</param>
internal sealed class SdkPluginTiledMapReader(string targetId, SdkStaticSetupPlan? setup)
{
    // A .tmx map may write a rotation JSON has no number for (NaN), which reaches the plugin as the importer read it.
    private static readonly JsonSerializerOptions Options = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    // Each map read, by its resolved path, with the animations its reading wrote.
    private readonly Dictionary<string, (LogicalTiledMap Map, TiledBackgroundAnimationPlan Animations)> read = new(StringComparer.Ordinal);

    /// <summary>
    /// The map at <paramref name="resolvedPath"/>, which its source names <paramref name="path"/>, for a resource of id
    /// <paramref name="resourceId"/>: a scene's, a font's characters, or what a game reads of a sprite
    /// (<see cref="SpriteArt.ReadForGame"/>, null for a file the build refuses); any other resource's file is not read for analyzers.
    /// </summary>
    public JsonElement Read(string resourceId, string path, string resolvedPath, string? text)
    {
        if (resourceId == Portable2DIds.FontAssetResourceId)
        {
            return JsonSerializer.SerializeToElement(new
            {
                Path = path,
                Characters = text!,
                PrintableCharacters = Portable2DResources.PrintableCharacters(text!),
            }, Options);
        }

        if (resourceId == Portable2DIds.SpriteAssetResourceId)
            return JsonSerializer.SerializeToElement(SpriteArt.ReadForGame(resolvedPath, targetId), Options);
        if (resourceId != Portable2DIds.WorldAssetResourceId)
            throw new SdkPluginContractException($"Portable2D reads the file of a scene, font or sprite, not of a '{resourceId}' resource.");
        var map = LogicalTiledMapImporter.Load(resolvedPath);
        var animations = Animations(map, resolvedPath, setup);
        read[resolvedPath] = (map, animations);
        return JsonSerializer.SerializeToElement(new
        {
            Path = path,
            map.Geometry.Width,
            map.Geometry.Height,
            StreamRow = map.Geometry.StreamY,
            ObjectLayers = map.ActorSpawnLayers.ToDictionary(
                layer => layer.Key,
                layer => layer.Value.Select(spawn => new
                {
                    Id = spawn.ObjectId, spawn.Kind, spawn.X, spawn.Y, spawn.Width, spawn.Height, spawn.IsTile, spawn.Rotation,
                    spawn.Properties, spawn.Name, spawn.Class,
                }),
                StringComparer.Ordinal),
            TileWidth = map.Geometry.TileScaleX * 8,
            TileHeight = map.Geometry.TileScaleY * 8,
            Remembered = map.RememberedCells.Select(cell => new { cell.Column, cell.Row, cell.CollectedKind, cell.Collected }),
            SceneLayer = map.WorldLayerName,
            FirstRow = map.Geometry.WorldY,
            NamedTiles = map.Tilesets
                .SelectMany(tileset => tileset.TileNames.Select(entry => (Name: entry.Value, Gid: tileset.FirstGid + entry.Key)))
                .GroupBy(tile => tile.Name, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single().Gid, StringComparer.Ordinal),
            Tilesets = map.Tilesets.Select(tileset => tileset.External).OfType<LogicalTilesetFile>(),
            Images = map.Tilesets.Where(tileset => tileset.ImagePath is not null).DistinctBy(tileset => tileset.ImagePath, StringComparer.Ordinal)
                .Select(tileset => new { Source = tileset.ImageSource, Path = tileset.ImagePath, File = PlatformAssetPathResolver.ResolveImage(tileset.ImagePath!, targetId).Path }),
            Animations = animations.Definitions.Select(animation => animation.Frames.Select(frame => frame.DurationTicks)),
        }, Options);
    }

    /// <summary>
    /// Whether every map this reader read animates the same tiles with the setup <paramref name="decided"/> as with the
    /// one it read with: a preparation that decides one a reading does not keep reads again with it. A setup whose
    /// animations cannot be built keeps no reading, so that the reading again with it reports why, at the map's declaration.
    /// </summary>
    public bool Keeps(SdkStaticSetupPlan decided) =>
        read.All(entry => Roots(entry.Value.Map, entry.Key, decided)?
            .SequenceEqual(entry.Value.Animations.Definitions.Select(animation => (animation.TilesetIndex, animation.RootLocalTileId))) ?? false);

    private static TiledBackgroundAnimationPlan Animations(LogicalTiledMap map, string resolvedPath, SdkStaticSetupPlan? setup) =>
        map.Animations(Path.GetFileName(resolvedPath), setup?.WorldSetTileNames, setup?.GidsApart(resolvedPath));

    // The roots of the animations the targets' imports build for the map with the setup, none when they cannot build it.
    private static IEnumerable<(int TilesetIndex, int RootLocalTileId)>? Roots(LogicalTiledMap map, string resolvedPath, SdkStaticSetupPlan decided)
    {
        try
        {
            return Animations(map, resolvedPath, decided).Definitions.Select(animation => (animation.TilesetIndex, animation.RootLocalTileId)).ToList();
        }
        catch (CompilerDiagnosticException)
        {
            return null;
        }
    }
}
