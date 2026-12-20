namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

public sealed record TiledWorldSummary(IReadOnlyList<TiledSceneSummary> Scenes)
{
    /// <summary>The terrain classes the tilesets of the world's maps declare, whether a map draws them or not.</summary>
    public IReadOnlyList<string> DeclaredTerrain { get; } =
        Scenes.SelectMany(scene => scene.DeclaredTerrain).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
}

/// <summary>
/// One Tiled map: its size, properties and object layers, and its terrain: the Tiled class (<c>type</c>, or
/// <c>class</c>) each tileset gives its tiles, counted over the map's tile layers, most tiles first. A tile without a
/// class, such as grass or a floor, is no terrain.
/// </summary>
public sealed record TiledSceneSummary(
    string Name,
    string Path,
    int WidthTiles,
    int HeightTiles,
    int TileWidth,
    int TileHeight,
    int WidthPixels,
    int HeightPixels,
    IReadOnlyDictionary<string, object?> Properties,
    IReadOnlyList<TiledObjectLayerSummary> ObjectLayers,
    IReadOnlyDictionary<string, int> Terrain,
    IReadOnlyList<string> DeclaredTerrain)
{
    /// <summary>
    /// The value a <c>SceneAsset</c> field of the live state, such as a room, holds for this scene; null for a map read
    /// without the manifest that names it.
    /// </summary>
    public int? Value { get; init; }

    // The classes of each cell, row by row, over every tile layer; not serialized.
    internal IReadOnlyList<IReadOnlyList<TiledTileClass>> Cells { get; init; } = [];

    // The classes of each cell over every tile layer but the scene's, which a tile change replaces; not serialized.
    internal IReadOnlyList<IReadOnlyList<TiledTileClass>> UnderCells { get; init; } = [];

    // The tiles each cell shows over every tile layer, and over every one but the scene's, as Cells and UnderCells hold
    // their classes: each the identity of a tile of a tileset (TiledWorldSummarizer.TileKey); not serialized.
    internal IReadOnlyList<IReadOnlyList<string>> Tiles { get; init; } = [];

    internal IReadOnlyList<IReadOnlyList<string>> UnderTiles { get; init; } = [];

    // The identity of each tile the build's importer named, by name; not serialized.
    internal IReadOnlyDictionary<string, string> NamedTileKeys { get; init; } = new Dictionary<string, string>();

    // The map row the scene's rows count from (AISceneTiles.FirstRow); not serialized.
    internal int FirstRow { get; init; }

    // The class of each tile the build's importer named, none for a tile without one, by name; not serialized.
    internal IReadOnlyDictionary<string, IReadOnlyList<TiledTileClass>> NamedTiles { get; init; } = new Dictionary<string, IReadOnlyList<TiledTileClass>>();

    // The global id of each tile the build's importer named, by name (AISceneTiles.Named); not serialized.
    internal IReadOnlyDictionary<string, int> NamedGids { get; init; } = new Dictionary<string, int>();

    // The global id of the tile each cell of the scene's layer (AISceneTiles.Layer) shows, row by row, without Tiled's flip
    // bits, which the build's importer refuses; empty for a map read without that layer; not serialized.
    internal IReadOnlyList<int> SceneGids { get; init; } = [];

    // The pictures of the map's tilesets, by first global id (AISceneView draws the scene with them); not serialized.
    internal IReadOnlyList<TiledTilesetArt> Art { get; init; } = [];

    // The map's background colour, 0xRRGGBB, which a tile's transparent pixels show; null when it sets none; not serialized.
    internal uint? Background { get; init; }

    /// <summary>
    /// The cells the game has changed since the scene was activated (#4280), as it shows them now: empty for a scene as
    /// Tiled drew it. <see cref="Terrain"/> and <see cref="TerrainNear"/> count them as they are.
    /// </summary>
    public IReadOnlyList<TiledCellChange> Changes { get; init; } = [];

    /// <summary>
    /// This scene with <paramref name="changes"/>, the tiles the game drew over cells of its scene layer, each a column and
    /// a row of the scene, counted from its <see cref="AISceneTiles.FirstRow"/>: the cell takes the class of the tile it
    /// shows now beside those of the map's other layers, and is notable as that tile is (<see cref="ThingsNear"/>), shows
    /// that tile (<see cref="TilesNear"/>) and its picture (<see cref="AISceneView"/>); its <see cref="TiledCellChange"/>
    /// gives the map's row. A change outside the map, or of a tile the build's importer did not name in this map, is left out.
    /// </summary>
    public TiledSceneSummary WithChanges(IEnumerable<AITileChange> changes)
    {
        var cells = Cells.ToArray();
        var tiles = Tiles.ToArray();
        var gids = SceneGids.ToArray();
        var changed = new List<TiledCellChange>();
        foreach (var change in changes)
        {
            var row = FirstRow + change.Row;
            if (change.Column >= WidthTiles || row >= HeightTiles || cells.Length == 0 || !NamedTiles.TryGetValue(change.Tile, out var terrain))
            {
                continue;
            }

            var index = (row * WidthTiles) + change.Column;
            cells[index] = [.. UnderCells[index].Union(terrain)];
            tiles[index] = NamedTileKeys.TryGetValue(change.Tile, out var tile) ? [.. UnderTiles[index].Append(tile).Distinct(StringComparer.Ordinal)] : UnderTiles[index];
            if (gids.Length != 0)
            {
                gids[index] = NamedGids[change.Tile];
            }

            changed.Add(new TiledCellChange(change.Column, row, change.Tile, [.. terrain.Select(tileClass => tileClass.Name)]));
        }

        return changed.Count == 0 ? this : this with { Cells = cells, Tiles = tiles, SceneGids = gids, Changes = changed, Terrain = TiledWorldSummarizer.Count(cells) };
    }

    /// <summary>The terrain of the map cell that holds the point (<paramref name="x"/>, <paramref name="y"/>); none off the map.</summary>
    public IReadOnlyList<string> TerrainAt(int x, int y) => ColumnAndRowAt(x, y) is { } cell
        ? Cells[(cell.Row * WidthTiles) + cell.Column].Select(tileClass => tileClass.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
        : [];

    /// <summary>
    /// The map cell that holds the point (<paramref name="x"/>, <paramref name="y"/>): its top-left pixel and its size, in
    /// the map's pixels; null off the map.
    /// </summary>
    public (int X, int Y, int Width, int Height)? CellAt(int x, int y) => ColumnAndRowAt(x, y) is { } cell
        ? (cell.Column * TileWidth, cell.Row * TileHeight, TileWidth, TileHeight)
        : null;

    // The column and the row of the cell that holds a point of the map; null off it.
    private (int Column, int Row)? ColumnAndRowAt(int x, int y)
    {
        if (Cells.Count == 0 || TileWidth <= 0 || TileHeight <= 0 || x < 0 || y < 0)
        {
            return null;
        }

        var (column, row) = (x / TileWidth, y / TileHeight);
        return column >= WidthTiles || row >= HeightTiles ? null : (column, row);
    }

    /// <summary>
    /// The terrain within <paramref name="distance"/> pixels of the point (<paramref name="x"/>, <paramref name="y"/>) of
    /// the map, each class once, nearest first: a cell's distance is the point's to the nearest point of the cell.
    /// </summary>
    public IReadOnlyList<string> TerrainNear(int x, int y, int distance)
    {
        var nearest = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (index, away) in CellsNear(x, y, distance))
        {
            foreach (var terrain in Cells[index])
            {
                if (!nearest.TryGetValue(terrain.Name, out var known) || away < known)
                {
                    nearest[terrain.Name] = away;
                }
            }
        }

        return nearest.OrderBy(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Key).ToList();
    }

    /// <summary>
    /// The tiles within <paramref name="distance"/> pixels of the point (<paramref name="x"/>, <paramref name="y"/>) of the
    /// map, measured as <see cref="TerrainNear"/> measures, each once, over every tile layer, classed or not: each the
    /// identity of a tile of a tileset, its file (or the map and the tileset's first global id, for a tileset the map holds)
    /// and its id, so two cells that show one tile, in this map or another of its tileset, show the same.
    /// </summary>
    public IReadOnlyCollection<string> TilesNear(int x, int y, int distance) =>
        CellsNear(x, y, distance).SelectMany(cell => Tiles[cell.Index]).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The notable things within <paramref name="distance"/> pixels of the point (<paramref name="x"/>, <paramref name="y"/>),
    /// nearest first, measured as <see cref="TerrainNear"/> measures: a cell is notable for the class of a tile it shows
    /// that its tileset marks with the bool property <c>notable</c>, and the cells notable for one class that touch, by a
    /// side or a corner, are one thing.
    /// </summary>
    public IReadOnlyList<TiledThing> ThingsNear(int x, int y, int distance)
    {
        var nearest = new Dictionary<TiledThing, double>();
        foreach (var (index, away) in CellsNear(x, y, distance))
        {
            foreach (var notable in Cells[index].Where(tileClass => tileClass.Notable))
            {
                var thing = ThingAt(index, notable);
                if (!nearest.TryGetValue(thing, out var known) || away < known)
                {
                    nearest[thing] = away;
                }
            }
        }

        return nearest
            .OrderBy(entry => entry.Value)
            .ThenBy(entry => entry.Key.Class, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.Row)
            .ThenBy(entry => entry.Key.Column)
            .Select(entry => entry.Key)
            .ToList();
    }

    /// <summary>
    /// The terrain within the area of <paramref name="width"/> by <paramref name="height"/> pixels of the map whose
    /// top-left pixel is (<paramref name="x"/>, <paramref name="y"/>), with where it lies: for each class, by name, the box
    /// of each group of its cells in the area that touch, by a side or a corner, as <see cref="ThingsNear"/> groups
    /// notable cells, clipped to the area; by class, then in row order.
    /// </summary>
    public IReadOnlyList<TiledTerrainBox> TerrainIn(int x, int y, int width, int height)
    {
        if (Cells.Count == 0 || TileWidth <= 0 || TileHeight <= 0 || width <= 0 || height <= 0)
        {
            return [];
        }

        var (left, top) = (Math.Max(0, x / TileWidth), Math.Max(0, y / TileHeight));
        var right = Math.Min(WidthTiles - 1, (x + width - 1) / TileWidth);
        var bottom = Math.Min(HeightTiles - 1, (y + height - 1) / TileHeight);
        bool InArea(int index) => index % WidthTiles >= left && index % WidthTiles <= right && index / WidthTiles >= top && index / WidthTiles <= bottom;
        var boxes = new List<TiledTerrainBox>();
        var grouped = new HashSet<(string Class, int Index)>();
        for (var row = top; row <= bottom; row++)
        {
            for (var column = left; column <= right; column++)
            {
                var start = (row * WidthTiles) + column;
                foreach (var terrain in Cells[start].Select(tileClass => tileClass.Name).Distinct(StringComparer.Ordinal))
                {
                    if (!grouped.Contains((terrain, start)))
                    {
                        var group = Group(start, terrain, InArea);
                        grouped.UnionWith(group.Select(index => (terrain, index)));
                        var (first, last) = (group.Min(index => index % WidthTiles), group.Max(index => index % WidthTiles));
                        var (upper, lower) = (group.Min(index => index / WidthTiles), group.Max(index => index / WidthTiles));
                        var boxLeft = Math.Max(x, first * TileWidth);
                        var boxTop = Math.Max(y, upper * TileHeight);
                        boxes.Add(new TiledTerrainBox(
                            terrain,
                            boxLeft,
                            boxTop,
                            Math.Min(x + width, (last + 1) * TileWidth) - boxLeft,
                            Math.Min(y + height, (lower + 1) * TileHeight) - boxTop));
                    }
                }
            }
        }

        return [.. boxes.OrderBy(box => box.Class, StringComparer.Ordinal)];
    }

    // The thing a notable cell belongs to: the touching cells notable for its class, named by the first in row order.
    private TiledThing ThingAt(int start, TiledTileClass notable)
    {
        var first = Group(start, notable.Name, _ => true, tileClass => tileClass == notable).Min();
        return new TiledThing(notable.Name, first % WidthTiles, first / WidthTiles);
    }

    // The cells that touch the start's, by a side or a corner, through cells of the class, among those `within` keeps, the
    // start's included: of the class by its name, or as `matches` says.
    private HashSet<int> Group(int start, string terrain, Func<int, bool> within, Func<TiledTileClass, bool>? matches = null)
    {
        matches ??= tileClass => tileClass.Name == terrain;
        var seen = new HashSet<int> { start };
        var pending = new Stack<int>([start]);
        while (pending.TryPop(out var index))
        {
            var (row, column) = Math.DivRem(index, WidthTiles);
            for (var r = Math.Max(0, row - 1); r <= Math.Min(HeightTiles - 1, row + 1); r++)
            {
                for (var c = Math.Max(0, column - 1); c <= Math.Min(WidthTiles - 1, column + 1); c++)
                {
                    var next = (r * WidthTiles) + c;
                    if (within(next) && Cells[next].Any(matches) && seen.Add(next))
                    {
                        pending.Push(next);
                    }
                }
            }
        }

        return seen;
    }

    // Each cell within distance of the point, by its index, with the point's distance to the nearest point of the cell.
    private IEnumerable<(int Index, double Away)> CellsNear(int x, int y, int distance)
    {
        if (Cells.Count == 0 || TileWidth <= 0 || TileHeight <= 0)
        {
            yield break;
        }

        // A cell ends where the next begins: the one before the cell that holds x - distance may end exactly there.
        var left = Math.Max(0, (x - distance - 1) / TileWidth);
        var right = Math.Min(WidthTiles - 1, (x + distance) / TileWidth);
        var top = Math.Max(0, (y - distance - 1) / TileHeight);
        var bottom = Math.Min(HeightTiles - 1, (y + distance) / TileHeight);
        for (var row = top; row <= bottom; row++)
        {
            for (var column = left; column <= right; column++)
            {
                var dx = x - Math.Clamp(x, column * TileWidth, (column + 1) * TileWidth);
                var dy = y - Math.Clamp(y, row * TileHeight, (row + 1) * TileHeight);
                var away = Math.Sqrt(((double)dx * dx) + ((double)dy * dy));
                if (away <= distance)
                {
                    yield return ((row * WidthTiles) + column, away);
                }
            }
        }
    }
}

/// <summary>
/// A notable thing of a map, such as a cave mouth or a signpost: the touching cells notable for one class
/// (<see cref="TiledSceneSummary.ThingsNear"/>), named by that class and by the column and row of the first of them in row
/// order.
/// </summary>
public sealed record TiledThing(string Class, int Column, int Row);

/// <summary>
/// Where a class of terrain lies in an area of a map (<see cref="TiledSceneSummary.TerrainIn"/>): the box, in the map's
/// pixels, of a group of its cells that touch, clipped to the area. It says where a class is, not what thing it is.
/// </summary>
public sealed record TiledTerrainBox(string Class, int X, int Y, int Width, int Height);

/// <summary>The class a tileset gives a tile, and whether it marks the tile <c>notable</c>.</summary>
internal sealed record TiledTileClass(string Name, bool Notable);

/// <summary>
/// The picture of a tileset: its first global id, its columns and the size of its tiles, and the full path of its image,
/// resolved as Tiled resolves it, against the tileset's file, or the map's for a tileset the map holds; null for a tileset
/// with no image, or one a map read without its directory names by a relative path.
/// </summary>
internal sealed record TiledTilesetArt(int FirstGid, int Columns, int TileWidth, int TileHeight, string? Image);

/// <summary>A changed cell: its column and row in the map, the name of the tile it shows and that tile's terrain.</summary>
public sealed record TiledCellChange(int Column, int Row, string Tile, IReadOnlyList<string> Terrain);

public sealed record TiledObjectLayerSummary(
    string Name,
    IReadOnlyList<TiledObjectSummary> Objects);

public sealed record TiledObjectSummary(
    int Id,
    string Name,
    string Type,
    double X,
    double Y,
    double Width,
    double Height,
    bool IsPoint,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>
/// Generic Tiled <c>.tmj</c> map summarizer reading all scene paths listed in <see cref="AIManifest.Assets"/>.
/// Manifest scene paths are authored relative to the project source directory, so callers pass
/// <c>assetBaseDirectory</c> explicitly rather than guessing from the ROM output directory.
/// </summary>
public static class TiledWorldSummarizer
{
    public static TiledWorldSummary Summarize(AIManifest manifest, string assetBaseDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(assetBaseDirectory) && manifest.Assets.Scenes.Any(scene => !Path.IsPathRooted(scene.Path)))
        {
            throw new ArgumentException(
                "An explicit assetBaseDirectory (project source root) is required to resolve relative scene paths in the manifest.",
                nameof(assetBaseDirectory));
        }

        var scenes = new List<TiledSceneSummary>(manifest.Assets.Scenes.Count);
        foreach (var scene in manifest.Assets.Scenes)
        {
            var resolvedPath = Path.IsPathRooted(scene.Path)
                ? scene.Path
                : Path.GetFullPath(Path.Combine(assetBaseDirectory, scene.Path));
            scenes.Add(SummarizeFile(scene.Name, resolvedPath, scene.Path, scene.Tiles) with { Value = scene.Value });
        }

        return new TiledWorldSummary(scenes);
    }

    /// <summary>Reads the map at <paramref name="filePath"/>, its external tilesets resolved next to it.</summary>
    public static TiledSceneSummary SummarizeFile(string sceneName, string filePath, string? manifestPath = null, AISceneTiles? tiles = null) =>
        SummarizeJson(sceneName, ReadMap(sceneName, filePath), manifestPath ?? filePath, MapDirectory(filePath), tiles);

    private static string ReadMap(string sceneName, string filePath)
    {
        try
        {
            return File.ReadAllText(filePath);
        }
        catch (IOException ex)
        {
            throw new AIManifestException($"Failed to read Tiled map '{filePath}' for scene '{sceneName}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AIManifestException($"Access denied reading Tiled map '{filePath}' for scene '{sceneName}': {ex.Message}", ex);
        }
    }

    private static string MapDirectory(string filePath) => Path.GetDirectoryName(Path.GetFullPath(filePath))!;

    // A map's JSON, whose root is an object.
    private static JsonDocument ParseMap(string sceneName, string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new AIManifestException($"Malformed Tiled .tmj JSON for scene '{sceneName}': {ex.Message}", ex);
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new AIManifestException($"Tiled map '{sceneName}' root must be a JSON object.");
        }

        return document;
    }

    /// <summary>
    /// Reads a map's JSON; an external tileset (<c>source</c>) is read relative to <paramref name="mapDirectory"/>,
    /// which a map with one needs. With <paramref name="tiles"/>, the summary can take the scene's tile changes
    /// (<see cref="TiledSceneSummary.WithChanges"/>).
    /// </summary>
    public static TiledSceneSummary SummarizeJson(string sceneName, string json, string path = "", string? mapDirectory = null, AISceneTiles? tiles = null)
    {
        using (var document = ParseMap(sceneName, json))
        {
            var root = document.RootElement;
            var widthTiles = ReadRequiredInt(root, "width", sceneName);
            var heightTiles = ReadRequiredInt(root, "height", sceneName);
            var tileWidth = ReadRequiredInt(root, "tilewidth", sceneName);
            var tileHeight = ReadRequiredInt(root, "tileheight", sceneName);
            var mapProperties = ReadProperties(root);
            var objectLayers = new List<TiledObjectLayerSummary>();
            var tilesets = ReadTilesets(root, sceneName, mapDirectory);
            var cells = new List<TiledTileClass>[widthTiles * heightTiles];
            var sceneGids = new int[cells.Length];
            var sceneRead = false;
            var underCells = new List<TiledTileClass>[cells.Length];
            var cellTiles = new List<string>[cells.Length];
            var underCellTiles = new List<string>[cells.Length];
            for (var index = 0; index < cells.Length; index++)
            {
                cells[index] = [];
                underCells[index] = [];
                cellTiles[index] = [];
                underCellTiles[index] = [];
            }

            if (root.TryGetProperty("layers", out var layersEl) && layersEl.ValueKind == JsonValueKind.Array)
            {
                CollectObjectLayers(layersEl, objectLayers);
                sceneRead = CollectTerrain(layersEl, tilesets, new LayerCells(cells, underCells, cellTiles, underCellTiles, sceneGids), tiles?.Layer, sceneName) is null && tiles is not null;
            }

            var terrain = Count(cells);
            var declared = tilesets.SelectMany(tileset => tileset.Classes.Values.Select(tileClass => tileClass.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            return new TiledSceneSummary(
                Name: sceneName,
                Path: path,
                WidthTiles: widthTiles,
                HeightTiles: heightTiles,
                TileWidth: tileWidth,
                TileHeight: tileHeight,
                WidthPixels: widthTiles * tileWidth,
                HeightPixels: heightTiles * tileHeight,
                Properties: mapProperties,
                ObjectLayers: objectLayers,
                Terrain: terrain,
                DeclaredTerrain: declared)
            {
                Cells = cells,
                UnderCells = underCells,
                Tiles = cellTiles,
                UnderTiles = underCellTiles,
                FirstRow = tiles?.FirstRow ?? 0,
                NamedTiles = (tiles?.Named ?? new Dictionary<string, int>()).ToDictionary(
                    tile => tile.Key,
                    tile => ClassOf(tilesets, tile.Value) is { } tileClass ? (IReadOnlyList<TiledTileClass>)[tileClass] : [],
                    StringComparer.Ordinal),
                NamedTileKeys = (tiles?.Named ?? new Dictionary<string, int>())
                    .Where(tile => TileKey(tilesets, tile.Value) is not null)
                    .ToDictionary(tile => tile.Key, tile => TileKey(tilesets, tile.Value)!, StringComparer.Ordinal),
                NamedGids = tiles?.Named ?? new Dictionary<string, int>(),
                SceneGids = sceneRead ? sceneGids : [],
                Art = [.. tilesets.Select(tileset => tileset.Art)],
                Background = ReadBackground(root, sceneName),
            };
        }
    }

    // The terrain of cells, each class with the cells that have it, most first.
    internal static IReadOnlyDictionary<string, int> Count(IEnumerable<IReadOnlyList<TiledTileClass>> cells) =>
        cells.SelectMany(classes => classes.Select(tileClass => tileClass.Name).Distinct(StringComparer.Ordinal))
            .GroupBy(terrainClass => terrainClass, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    // Tiled keeps a tile's flips and rotation in the top bits of its global id.
    private const uint TileIdMask = 0x0FFFFFFF;

    // One tileset of a map: its first global id, what tells it from every other tileset (its file's full path, or the map's
    // name and its first global id for a tileset the map holds), the class of each of its tiles that has one, by local id,
    // and its picture.
    private sealed record TilesetClasses(int FirstGid, string Source, IReadOnlyDictionary<int, TiledTileClass> Classes, TiledTilesetArt Art);

    private static IReadOnlyList<TilesetClasses> ReadTilesets(JsonElement root, string sceneName, string? mapDirectory)
    {
        var tilesets = new List<TilesetClasses>();
        foreach (var (firstGid, reference, file) in TilesetReferences(root, sceneName, mapDirectory))
        {
            if (file is { } tilesetPath)
            {
                string tilesetText;
                try
                {
                    tilesetText = File.ReadAllText(tilesetPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new AIManifestException($"Failed to read tileset '{tilesetPath}' of Tiled map '{sceneName}': {ex.Message}", ex);
                }

                try
                {
                    var (classes, art) = ReadTileset(tilesetText, $"tileset '{tilesetPath}' of Tiled map '{sceneName}'", firstGid, Path.GetDirectoryName(tilesetPath));
                    tilesets.Add(new TilesetClasses(firstGid, tilesetPath, classes, art));
                }
                catch (Exception ex) when (ex is JsonException or XmlException)
                {
                    throw new AIManifestException($"Malformed tileset '{tilesetPath}' of Tiled map '{sceneName}': {ex.Message}", ex);
                }
            }
            else
            {
                tilesets.Add(new TilesetClasses(firstGid, $"{sceneName}@{firstGid}", ReadTileClasses(reference, $"a tileset of Tiled map '{sceneName}'"), ReadArt(reference, firstGid, mapDirectory)));
            }
        }

        return tilesets.OrderBy(tileset => tileset.FirstGid).ToList();
    }

    // One tileset reference of a map: its first global id, its JSON and, for an external tileset, the file its 'source'
    // names, resolved against the map's directory.
    private sealed record TilesetReference(int FirstGid, JsonElement Reference, string? File);

    // A map's tileset references; an external one needs the directory of the map, read from its file.
    private static IEnumerable<TilesetReference> TilesetReferences(JsonElement root, string sceneName, string? mapDirectory)
    {
        if (!root.TryGetProperty("tilesets", out var tilesetsEl) || tilesetsEl.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var reference in tilesetsEl.EnumerateArray())
        {
            if (reference.ValueKind != JsonValueKind.Object || !reference.TryGetProperty("firstgid", out var gidEl) || !gidEl.TryGetInt32(out var firstGid))
            {
                throw new AIManifestException($"Tiled map '{sceneName}' has a tileset without an integer 'firstgid'.");
            }

            if (!reference.TryGetProperty("source", out var sourceEl) || sourceEl.ValueKind != JsonValueKind.String)
            {
                yield return new TilesetReference(firstGid, reference, null);
                continue;
            }

            var source = sourceEl.GetString() ?? string.Empty;
            if (mapDirectory is null)
            {
                throw new AIManifestException($"Tiled map '{sceneName}' uses the external tileset '{source}', which only a map read from its file can resolve.");
            }

            yield return new TilesetReference(firstGid, reference, Path.GetFullPath(Path.Combine(mapDirectory, source)));
        }
    }

    // An external tileset file is JSON (.tsj, .json) or Tiled's XML (.tsx), as the compiler's importer accepts: its classes
    // and its picture, whose image it names relative to its own directory.
    private static (IReadOnlyDictionary<int, TiledTileClass> Classes, TiledTilesetArt Art) ReadTileset(string tilesetText, string source, int firstGid, string? directory)
    {
        if (tilesetText.TrimStart().StartsWith('<'))
        {
            var root = XDocument.Parse(tilesetText).Root;
            static int Number(XElement? element, string name) => int.TryParse((string?)element?.Attribute(name), out var value) ? value : 0;
            var image = (string?)root?.Element("image")?.Attribute("source");
            var art = new TiledTilesetArt(firstGid, Number(root, "columns"), Number(root, "tilewidth"), Number(root, "tileheight"), ImagePath(image, directory));
            var classes = new Dictionary<int, TiledTileClass>();
            foreach (var tile in root?.Elements("tile") ?? [])
            {
                var tileClass = (string?)tile.Attribute("class") ?? (string?)tile.Attribute("type");
                if (int.TryParse((string?)tile.Attribute("id"), out var id) && tileClass is { Length: > 0 })
                {
                    var notable = tile.Element("properties")?.Elements("property")
                        .FirstOrDefault(property => (string?)property.Attribute("name") == NotableProperty);
                    var value = (string?)notable?.Attribute("value");
                    classes[id] = new TiledTileClass(tileClass, notable is not null && Notable(
                        (string?)notable.Attribute("type") == "bool" && bool.TryParse(value, out var marked) ? marked : null, value, id, source));
                }
            }

            return (classes, art);
        }

        using var tileset = JsonDocument.Parse(tilesetText);
        return (ReadTileClasses(tileset.RootElement, source), ReadArt(tileset.RootElement, firstGid, directory));
    }

    // The picture of a tileset written as JSON, whose image is relative to `directory`.
    private static TiledTilesetArt ReadArt(JsonElement tileset, int firstGid, string? directory)
    {
        int Number(string name) => tileset.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
        var image = tileset.TryGetProperty("image", out var imageEl) && imageEl.ValueKind == JsonValueKind.String ? imageEl.GetString() : null;
        return new TiledTilesetArt(firstGid, Number("columns"), Number("tilewidth"), Number("tileheight"), ImagePath(image, directory));
    }

    // The full path of the image a tileset names, against the directory it is relative to; null for none, or for a
    // relative one with no directory.
    private static string? ImagePath(string? image, string? directory) =>
        string.IsNullOrEmpty(image) ? null
        : Path.IsPathRooted(image) ? image
        : directory is null ? null
        : Path.GetFullPath(Path.Combine(directory, image));

    // The map's background colour, Tiled's #RRGGBB or #AARRGGBB, as 0xRRGGBB; null when it sets none.
    private static uint? ReadBackground(JsonElement root, string sceneName)
    {
        if (!root.TryGetProperty("backgroundcolor", out var colorEl) || colorEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var color = colorEl.GetString() ?? string.Empty;
        return color.Length is 7 or 9 && color[0] == '#'
            && uint.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed)
                ? packed & 0xFFFFFF
                : throw new AIManifestException($"Tiled map '{sceneName}' has the background colour '{color}': Tiled writes #RRGGBB or #AARRGGBB.");
    }

    // The class of each tile of a tileset that has one: Tiled writes it as 'type', or 'class' (Tiled 1.9).
    private static IReadOnlyDictionary<int, TiledTileClass> ReadTileClasses(JsonElement tileset, string source)
    {
        var classes = new Dictionary<int, TiledTileClass>();
        if (tileset.ValueKind != JsonValueKind.Object || !tileset.TryGetProperty("tiles", out var tilesEl) || tilesEl.ValueKind != JsonValueKind.Array)
        {
            return classes;
        }

        foreach (var tile in tilesEl.EnumerateArray())
        {
            if (tile.ValueKind == JsonValueKind.Object
                && tile.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id)
                && ReadObjectType(tile) is { Length: > 0 } tileClass)
            {
                var notable = ReadProperties(tile).TryGetValue(NotableProperty, out var value);
                classes[id] = new TiledTileClass(tileClass, notable && Notable(value as bool?, value?.ToString(), id, source));
            }
        }

        return classes;
    }

    // The bool tile property by which a tileset marks a tile a notable thing (TiledSceneSummary.ThingsNear).
    private const string NotableProperty = "notable";

    // A tile's notable property, which must be a bool: anything else is a mistake of the tileset, not a tile left plain.
    private static bool Notable(bool? value, string? written, int id, string source) =>
        value ?? throw new AIManifestException(
            $"Tile {id} of {source} sets the property '{NotableProperty}' to '{written}': it must be a bool (true or false), true to make the tile a notable thing the hero comes upon.");

    // The class the tilesets give the tile of a global id, or none.
    private static TiledTileClass? ClassOf(IReadOnlyList<TilesetClasses> tilesets, int gid) =>
        TilesetOf(tilesets, gid) is { } tileset && tileset.Classes.TryGetValue(gid - tileset.FirstGid, out var tileClass)
            ? tileClass
            : null;

    // The identity of the tile of a global id (TiledSceneSummary.TilesNear): its tileset's and its local id; none for an
    // empty cell.
    private static string? TileKey(IReadOnlyList<TilesetClasses> tilesets, int gid) =>
        TilesetOf(tilesets, gid) is { } tileset ? $"{tileset.Source}#{gid - tileset.FirstGid}" : null;

    private static TilesetClasses? TilesetOf(IReadOnlyList<TilesetClasses> tilesets, int gid) =>
        gid == 0 ? null : tilesets.LastOrDefault(tileset => tileset.FirstGid <= gid);

    // What CollectTerrain fills for each cell: its classes and its tiles over every tile layer, and over every one but the
    // scene's, and the global id of the scene layer's tile.
    private sealed record LayerCells(
        List<TiledTileClass>[] Classes,
        List<TiledTileClass>[] UnderClasses,
        List<string>[] Tiles,
        List<string>[] UnderTiles,
        int[] SceneGids);

    // The classes and the tiles of each cell over every tile layer, and over every one but the first named sceneLayer, whose
    // tiles' global ids go in SceneGids. Returns sceneLayer, or null once that layer is read.
    private static string? CollectTerrain(JsonElement layersArray, IReadOnlyList<TilesetClasses> tilesets, LayerCells cells, string? sceneLayer, string sceneName)
    {
        foreach (var layer in layersArray.EnumerateArray())
        {
            if (layer.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var layerType = layer.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() : null;
            if (string.Equals(layerType, "group", StringComparison.Ordinal)
                && layer.TryGetProperty("layers", out var nested)
                && nested.ValueKind == JsonValueKind.Array)
            {
                sceneLayer = CollectTerrain(nested, tilesets, cells, sceneLayer, sceneName);
                continue;
            }

            if (!string.Equals(layerType, "tilelayer", StringComparison.Ordinal))
            {
                continue;
            }

            if (!layer.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
            {
                var layerName = layer.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() : string.Empty;
                throw new AIManifestException($"Tiled map '{sceneName}' layer '{layerName}' must store its tiles as a JSON array (CSV layer format).");
            }

            var name = layer.TryGetProperty("name", out var layerNameEl) && layerNameEl.ValueKind == JsonValueKind.String ? layerNameEl.GetString() : null;
            var isScene = sceneLayer is not null && string.Equals(name, sceneLayer, StringComparison.Ordinal);
            if (isScene)
            {
                sceneLayer = null;
            }

            var index = 0;
            foreach (var gidEl in dataEl.EnumerateArray())
            {
                if (index >= cells.Classes.Length)
                {
                    break;
                }

                var gid = (int)(gidEl.GetUInt32() & TileIdMask);
                if (isScene)
                {
                    cells.SceneGids[index] = gid;
                }

                if (ClassOf(tilesets, gid) is { } tileClass)
                {
                    AddOnce(cells.Classes[index], tileClass);
                    if (!isScene)
                    {
                        AddOnce(cells.UnderClasses[index], tileClass);
                    }
                }

                if (TileKey(tilesets, gid) is { } tile)
                {
                    AddOnce(cells.Tiles[index], tile);
                    if (!isScene)
                    {
                        AddOnce(cells.UnderTiles[index], tile);
                    }
                }

                index++;
            }
        }

        return sceneLayer;
    }

    private static void AddOnce<T>(List<T> list, T item)
    {
        if (!list.Contains(item))
        {
            list.Add(item);
        }
    }

    private static void CollectObjectLayers(JsonElement layersArray, List<TiledObjectLayerSummary> output)
    {
        foreach (var layer in layersArray.EnumerateArray())
        {
            if (layer.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var layerType = layer.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString()
                : null;

            if (string.Equals(layerType, "group", StringComparison.Ordinal)
                && layer.TryGetProperty("layers", out var nested)
                && nested.ValueKind == JsonValueKind.Array)
            {
                CollectObjectLayers(nested, output);
                continue;
            }

            if (!string.Equals(layerType, "objectgroup", StringComparison.Ordinal))
            {
                continue;
            }

            var layerName = layer.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString() ?? string.Empty
                : string.Empty;

            var objects = new List<TiledObjectSummary>();
            if (layer.TryGetProperty("objects", out var objectsEl) && objectsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var obj in objectsEl.EnumerateArray())
                {
                    if (obj.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var id = obj.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var parsedId) ? parsedId : 0;
                    var name = obj.TryGetProperty("name", out var objNameEl) && objNameEl.ValueKind == JsonValueKind.String
                        ? objNameEl.GetString() ?? string.Empty
                        : string.Empty;
                    var objType = ReadObjectType(obj);
                    var x = ReadDouble(obj, "x");
                    var y = ReadDouble(obj, "y");
                    var width = ReadDouble(obj, "width");
                    var height = ReadDouble(obj, "height");
                    var isPoint = obj.TryGetProperty("point", out var ptEl) && ptEl.ValueKind == JsonValueKind.True;
                    var props = ReadProperties(obj);

                    objects.Add(new TiledObjectSummary(id, name, objType, x, y, width, height, isPoint, props));
                }
            }

            output.Add(new TiledObjectLayerSummary(layerName, objects));
        }
    }

    private static string ReadObjectType(JsonElement obj)
    {
        if (obj.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var value = typeEl.GetString();
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        if (obj.TryGetProperty("class", out var classEl) && classEl.ValueKind == JsonValueKind.String)
        {
            return classEl.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static IReadOnlyDictionary<string, object?> ReadProperties(JsonElement element)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!element.TryGetProperty("properties", out var propsEl) || propsEl.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var prop in propsEl.EnumerateArray())
        {
            if (prop.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!prop.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = nameEl.GetString();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            object? value = null;
            if (prop.TryGetProperty("value", out var valEl))
            {
                value = valEl.ValueKind switch
                {
                    JsonValueKind.String => valEl.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when valEl.TryGetInt64(out var i) => i,
                    JsonValueKind.Number => valEl.GetDouble(),
                    JsonValueKind.Null => null,
                    _ => valEl.GetRawText(),
                };
            }

            result[name] = value;
        }

        return result;
    }

    private static int ReadRequiredInt(JsonElement element, string propertyName, string sceneName)
    {
        if (!element.TryGetProperty(propertyName, out var child) || !child.TryGetInt32(out var value))
        {
            throw new AIManifestException($"Tiled map '{sceneName}' is missing integer property '{propertyName}'.");
        }

        return value;
    }

    private static double ReadDouble(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var child) && child.TryGetDouble(out var value) ? value : 0.0;
}
