namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The program's scenes as Portable2D's run-time code reads them on the NES (ADR 0019): their maps, Tiled worlds,
/// collectibles, tile changes, camera starts and glyphs, which the static setup keeps for the library, beside the plain
/// data it leaves the target (<see cref="RetroSharp.NES.NesRuntimeBackground"/>).
/// </summary>
internal sealed record Portable2DNesScenes(
    WorldMap2D? Map,
    WorldTileGrid? MapTiles,
    SdkCameraStart MapStart,
    NesTiledWorldPack? PackedMap,
    IReadOnlyList<Portable2DNesActivatedScene>? Activated,
    SdkGlyphTiles Glyphs)
{
    /// <summary>The flags of each scene the collision and tile-change code reads: each activated scene's, or the one map's.</summary>
    internal IReadOnlyList<SdkCollisionWorld> FlagMaps { get; } =
        Activated is { } scenes
            ? [.. scenes.Select(scene => SdkCollisionWorld.Of(scene.Map, scene.Name, scene.Packed.TileChanges))]
            : Map is { } map ? [SdkCollisionWorld.Of(map, changes: PackedMap?.TileChanges)] : [];

    /// <summary>
    /// The scenes whose tiles the program may change, each by its index in the activation plan, or -1 for the only
    /// scene of a program that activates none.
    /// </summary>
    internal IReadOnlyList<NesCompiledChangeMapData> ChangedMaps { get; } =
        Activated is { } scenes
            ? [.. scenes.Select(scene => ChangeMap(scene.Index, $"scene {scene.Index}", scene.Map.Width, scene.Map.Height, scene.Packed))]
            : PackedMap is { } packed
                ? [ChangeMap(-1, "scene", packed.LoweredWorld.Width, Map?.Height ?? packed.LoweredWorld.Height, packed)]
                : [];

    /// <summary>
    /// The program's scenes, each its index in the activation plan, its SceneAsset's name (null for the only scene of a
    /// program that activates none, index 0) and its collectibles (#1444), none in a program that never collects.
    /// </summary>
    internal IReadOnlyList<(int Id, string? Name, WorldCollectibles? Collectibles)> CollectibleScenes { get; } =
        Activated is { } scenes
            ? [.. scenes.Select(scene => ((int)scene.Index, (string?)scene.Name, scene.Packed.Collectibles))]
            : [(0, null, PackedMap?.Collectibles)];

    /// <summary>
    /// The tables of the scenes that number tilemap_set's tiles by their tilesets (#2368), by their index in the
    /// activation plan, or -1 for the only scene of a program that activates none.
    /// </summary>
    internal IReadOnlyList<(int Index, SceneTileTable Table)> TileTables { get; } =
        Activated is { } scenes
            ? [.. scenes.Where(scene => scene.Packed.Tiles is not null).Select(scene => ((int)scene.Index, scene.Packed.Tiles!))]
            : PackedMap is { Tiles: { } tiles } ? [(-1, tiles)] : [];

    /// <summary>
    /// Where the camera starts over the scenes it shows, as its description says (NesBackgroundWorld.StartOver): the
    /// activated scenes', or the one map's; none in a program without a scene.
    /// </summary>
    internal IReadOnlyList<SdkCameraStart> Starts { get; } =
        Activated is { } scenes ? [.. scenes.Select(scene => scene.Start)]
        : Map is not null ? [MapStart]
        : [];

    private static NesCompiledChangeMapData ChangeMap(int index, string name, int width, int height, NesTiledWorldPack pack) =>
        new(
            index,
            name,
            width,
            height,
            pack.TileAt,
            pack.PaletteAt,
            pack.LoweredWorld.SetTilePictures,
            pack.LoweredWorld.SetTilePaletteSlots,
            pack.TileChanges,
            pack.Collectibles,
            pack.ChangesCellPalettes,
            pack.CollectsCellPalettes,
            pack.RequireRedrawnTileChanges,
            pack.RequireRedrawnCollectibles);
}

/// <summary>
/// A scene the program activates as Portable2D's run-time code reads it: its index in the activation plan, its
/// SceneAsset's name, its Tiled world, its map and tiles, and where the camera starts over it.
/// </summary>
internal sealed record Portable2DNesActivatedScene(
    byte Index,
    string Name,
    NesTiledWorldPack Packed,
    WorldMap2D Map,
    WorldTileGrid Tiles,
    SdkCameraStart Start);

/// <summary>A scene whose tiles the program may change, as the cell redraws, collects and tile changes read it.</summary>
internal sealed record NesCompiledChangeMapData(
    int Index,
    string Name,
    int Width,
    int Height,
    Func<int, int, int> TileAt,
    Func<int, int, int> PaletteAt,
    IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures,
    IReadOnlyDictionary<uint, byte> SetTilePaletteSlots,
    WorldTileChanges? TileChanges,
    WorldCollectibles? Items,
    bool ChangesCellPalettes,
    bool CollectsCellPalettes,
    Action<string, IReadOnlyList<WorldSetTileName>, int> RequireRedrawnTileChanges,
    Action<WorldCollectibles, int, IEnumerable<SdkTileChangeOperation>> RequireRedrawnItems);
