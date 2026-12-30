namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text.Json;
using System.Text.Json.Serialization;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// A Tiled map as Portable2D's importer loads it for the world, which its compile-time assembly's reader gives the
/// analyzers (<see cref="SdkPluginProgramAnalysis.ReadResource"/>): the path its resource names it by, the size of its
/// scene slice in 8-pixel tiles, the stream row (its <c>retrosharpStreamY</c> property), the objects of each object layer
/// by layer name, in authored order, the size of its tiles in pixels, and its remembered cells (#3329), those whose tile
/// its tileset marks with the bool property <c>remembered</c>, each its tile column and its row from the scene slice's
/// first, row by row from the top; the tile layer the scene is drawn from, the map row its slice starts at, and the global
/// id of each tile its tilesets name once, by name (#4280), and the tileset files it names, which a game's AI bundle
/// copies beside the map (#4437), and the images its tilesets draw from, as the target's build reads them, which the
/// bundle copies too (#4464), and its animated tiles (#4945), the animations the target's import animates for this
/// program, those of the tiles its cells place and of those it draws (Scene.SetTile, collected tiles), each as its frames'
/// durations in 60 Hz ticks, in the order of the import's plan. The importer refuses an infinite map, so every map read is finite.
/// </summary>
internal sealed record Portable2DTiledMap(
    string Path,
    int Width,
    int Height,
    int StreamRow,
    IReadOnlyDictionary<string, IReadOnlyList<Portable2DTiledObject>> ObjectLayers,
    int TileWidth,
    int TileHeight,
    IReadOnlyList<Portable2DTiledCell> Remembered,
    string SceneLayer,
    int FirstRow,
    IReadOnlyDictionary<string, int> NamedTiles,
    IReadOnlyList<Portable2DTilesetFile> Tilesets,
    IReadOnlyList<Portable2DTilesetImage> Images,
    IReadOnlyList<IReadOnlyList<int>> Animations)
{
    /// <summary>The map a resource of the analysis's view loads.</summary>
    public static Portable2DTiledMap Read(SdkPluginProgramAnalysis analysis, SdkPluginSymbol resource) =>
        Portable2DReadings.Read<Portable2DTiledMap>(analysis, resource)!;
}

/// <summary>What the library's reader makes of a resource's file, as the record the plugin has for it, or null when it gives none.</summary>
internal static class Portable2DReadings
{
    // Every field the reader writes is one the record has, and every field of the record one the reader writes: a field they
    // disagree on fails the first file a build reads, never a default. A rotation may be NaN, as the reader writes it.
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static T? Read<T>(SdkPluginProgramAnalysis analysis, SdkPluginSymbol resource) where T : class =>
        analysis.ReadResource(resource).Deserialize<T>(Strict);
}

/// <summary>
/// An authored cell of a Tiled map's scene layer: its tile column and its row from the scene slice's first, and, when its
/// tile is a collectible's, one whose 'kind' names a 'collected' replacement, that kind's name (#3480) and the name of the
/// replacement, the tile the cell shows once collected (#4307); null otherwise.
/// </summary>
internal sealed record Portable2DTiledCell(int Column, int Row, string? CollectedKind, string? Collected);

/// <summary>A tileset file a map names: by the path the map names it by, and by the full path of the file the importer read.</summary>
internal sealed record Portable2DTilesetFile(string Source, string File);

/// <summary>
/// An image a tileset of a map draws from: by the path its tileset names it by, by its full path, and by the full path of
/// the file the target's build reads for it, its variant for the target when it has one.
/// </summary>
internal sealed record Portable2DTilesetImage(string Source, string Path, string File);

/// <summary>
/// An object of a Tiled object layer as the map importer reads it: its id, the kind it names (its 'kind' property, else
/// its type or class, else its name), its rounded position as Tiled writes it and size (0 by 0 for a point), whether it
/// is a tile object, whose y is its bottom edge, its rotation in degrees, every other custom property as authored text
/// ("3", "-1", "True"), its Name field, empty when it has none, and its own type or class, empty when it has none.
/// </summary>
internal sealed record Portable2DTiledObject(int Id, string Kind, int X, int Y, int Width, int Height, bool IsTile, double Rotation, IReadOnlyDictionary<string, string> Properties, string Name, string Class);
