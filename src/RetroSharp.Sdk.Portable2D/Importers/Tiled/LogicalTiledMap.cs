using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

// Target-neutral logical model of an imported Tiled map. It holds parsed and
// validated structure: tileset references, raw layer GIDs at source-tile
// granularity, resolved collision flags for the playable world slice, and the
// geometry needed to lower the map to a tile machine. It deliberately holds no
// decoded pixels and no target tile ids; pixel generation, deduplication, and
// per-pixel layer composition stay in each target backend.
public sealed class LogicalTiledMap
{
    public LogicalTiledMap(
        IReadOnlyList<LogicalTileset> tilesets,
        uint[]? backgroundGids,
        uint[] worldGids,
        WorldTileFlags[] worldFlags,
        LogicalTiledMapGeometry geometry,
        IReadOnlyDictionary<string, IReadOnlyList<LogicalActorSpawn>>? actorSpawnLayers = null,
        TiledMapColor? backgroundColor = null)
    {
        ArgumentNullException.ThrowIfNull(tilesets);
        ArgumentNullException.ThrowIfNull(worldGids);
        ArgumentNullException.ThrowIfNull(worldFlags);
        ArgumentNullException.ThrowIfNull(geometry);

        var sourceCells = checked(geometry.SourceWidth * geometry.SourceHeight);
        if (worldGids.Length != sourceCells)
        {
            throw new ArgumentException($"Logical Tiled map expected {sourceCells} scene GID(s), got {worldGids.Length}.", nameof(worldGids));
        }

        if (backgroundGids is not null && backgroundGids.Length != sourceCells)
        {
            throw new ArgumentException($"Logical Tiled map expected {sourceCells} background GID(s), got {backgroundGids.Length}.", nameof(backgroundGids));
        }

        var sliceCells = checked(geometry.Width * geometry.Height);
        if (worldFlags.Length != sliceCells)
        {
            throw new ArgumentException($"Logical Tiled map expected {sliceCells} scene flag(s), got {worldFlags.Length}.", nameof(worldFlags));
        }

        Tilesets = tilesets;
        BackgroundGids = backgroundGids;
        WorldGids = worldGids;
        WorldFlags = worldFlags;
        Geometry = geometry;
        ActorSpawnLayers = actorSpawnLayers ?? new Dictionary<string, IReadOnlyList<LogicalActorSpawn>>(StringComparer.Ordinal);
        BackgroundColor = backgroundColor;
    }

    public IReadOnlyList<LogicalTileset> Tilesets { get; }

    // Background layer GIDs at source-tile granularity (SourceWidth * SourceHeight),
    // or null when the map declares no background layer.
    public uint[]? BackgroundGids { get; }

    // World layer GIDs at source-tile granularity (SourceWidth * SourceHeight).
    public uint[] WorldGids { get; }

    public TiledBackgroundAnimationPlan Animations(string name, IReadOnlyList<WorldSetTileName>? setTileNames = null) =>
        TiledBackgroundAnimationPlan.Create(this, WorldTileChanges.Gids(this, name, setTileNames));

    // Resolved collision flags for the expanded world slice (Width * Height).
    public WorldTileFlags[] WorldFlags { get; }

    public LogicalTiledMapGeometry Geometry { get; }

    public Dictionary<uint, IReadOnlyList<int[]>> Cells(string platform, string name, IEnumerable<uint> gids)
    {
        var images = Tilesets.ToDictionary(set => set, set => new TiledTilesetCells(set, platform));
        return gids.ToDictionary(gid => gid, gid => images[LogicalTileset.FindTileset(Tilesets, gid)]
            .Cells(gid, Geometry.TileScaleX, Geometry.TileScaleY, $"{name} tile gid {gid}"));
    }

    // Only an empty scene cell reveals the corresponding cell of the background layer.
    public int Underlay(bool empty, int x, int y) =>
        empty && BackgroundGids != null ? Geometry.BackgroundOverlayIndex(x, y) : -1;

    public T[] Compose<T>(IReadOnlyDictionary<uint, T[]> tiles) where T : struct
    {
        var g = Geometry;
        var image = new T[g.Width * g.Height];
        for (int y = 0; y < g.WorldHeight; y++)
        for (int x = 0; x < g.SourceWidth; x++)
        {
            var gid = LogicalTileset.CleanTiledGid(WorldGids[(g.WorldY + y) * g.SourceWidth + x]);
            TiledCellExpansion.ForEachSubcell(x, y, g.TileScaleX, g.TileScaleY, g.Width, (part, col, row, index) =>
            {
                var cell = gid == 0 ? default : tiles[gid][part];
                var under = Underlay(EqualityComparer<T>.Default.Equals(cell, default), col, row);
                if (under >= 0)
                {
                    var bx = under % g.BackgroundWidth;
                    var by = under / g.BackgroundWidth;
                    var bg = LogicalTileset.CleanTiledGid(BackgroundGids![(by / g.TileScaleY) * g.SourceWidth + bx / g.TileScaleX]);
                    if (bg != 0) cell = tiles[bg][(by % g.TileScaleY) * g.TileScaleX + bx % g.TileScaleX];
                }
                image[index] = cell;
            });
        }
        return image;
    }

    public IReadOnlyDictionary<string, IReadOnlyList<LogicalActorSpawn>> ActorSpawnLayers { get; }

    // Optional native Tiled map background color. Targets decide how to project
    // this logical RGB value onto their physical palette model.
    public TiledMapColor? BackgroundColor { get; }

    // Where the scene layer lies in the map file, for an error about what the world holds, such as a limit.
    public SourceSpan WorldLayerAt { get; init; }

    // The name of the tile layer the scene is drawn from, as the map writes it.
    public string WorldLayerName { get; init; } = string.Empty;

    // Where the map element lies in the map file, for an error about what the map itself declares, such as a
    // property or its tile size.
    public SourceSpan MapAt { get; init; }

    internal DiagnosticNote LayerNote => new(WorldLayerAt, $"scene layer '{WorldLayerName}' defined here");
    internal DiagnosticNote SizeNote => new(MapAt, "tile size defined here");

    internal CompilerDiagnosticException Limit(SourceSpan use, string message, bool tileSize = false)
    {
        var note = tileSize ? SizeNote : LayerNote;
        var error = Diagnostics.Error(use, DiagnosticCodes.ResourceLimitExceeded, message);
        return note.Location.Document is null ? error : error.WithNotes([note]);
    }

    // The authored cells of the world slice whose tile its tileset marks 'remembered' (#3329), each as its source-tile
    // column and its row counted from the slice's first, row by row from the top, each row from the left, and, for a
    // collectible's tile, one with a 'kind' that names a 'collected' replacement, that kind (#3480) and the name of the
    // replacement (#4307).
    public IReadOnlyList<(int Column, int Row, string? CollectedKind, string? Collected)> RememberedCells => FindRememberedCells();

    private (int Column, int Row, string? CollectedKind, string? Collected)[] FindRememberedCells()
    {
        var cells = new List<(int Column, int Row, string? CollectedKind, string? Collected)>();
        for (var row = 0; row < Geometry.WorldHeight; row++)
        {
            for (var column = 0; column < Geometry.SourceWidth; column++)
            {
                var gid = LogicalTileset.CleanTiledGid(WorldGids[(Geometry.WorldY + row) * Geometry.SourceWidth + column]);
                if (gid != 0 && LogicalTileset.FindTileset(Tilesets, gid) is var tileset
                    && (int)gid - tileset.FirstGid is var localId && tileset.RememberedTiles.Contains(localId))
                {
                    var collected = tileset.CollectedTiles.GetValueOrDefault(localId);
                    cells.Add((column, row, collected is null ? null : tileset.KindForTile(localId), collected));
                }
            }
        }

        return [.. cells];
    }

    // Every tile gid the world slice can show, in ascending order: the world layer's rows of the
    // slice and the background rows under them. Tiles outside the slice take no tile or color.
    public uint[] ShownGids()
    {
        IEnumerable<uint> Rows(uint[] gids, int first, int count) =>
            gids.Skip(Math.Max(0, first) * Geometry.SourceWidth).Take(Math.Max(0, count) * Geometry.SourceWidth);

        var world = Rows(WorldGids, Geometry.WorldY, Geometry.WorldHeight);
        var firstBackgroundRow = Geometry.ExpandedWorldY / Geometry.TileScaleY;
        var lastBackgroundRow = (Geometry.ExpandedWorldY + Geometry.Height - 1) / Geometry.TileScaleY;
        var background = BackgroundGids is { } backgroundGids
            ? Rows(backgroundGids, firstBackgroundRow, lastBackgroundRow - firstBackgroundRow + 1)
            : [];
        return world
            .Concat(background)
            .Select(LogicalTileset.CleanTiledGid)
            .Where(gid => gid != 0)
            .Distinct()
            .Order()
            .ToArray();
    }

    // Every tile gid the map can show or draw: its shown rows, every frame of its animations,
    // runtime-placed tiles, and world tile changes.
    public uint[] DrawnGids(
        TiledBackgroundAnimationPlan animations,
        TilemapPlacedTiles placedTiles,
        string displayName,
        IReadOnlyList<WorldSetTileName>? setTileNames) =>
        ShownGids()
            .Concat(animations.Definitions.SelectMany(definition =>
                definition.Frames.Select(frame => frame.Gid)))
            .Concat(placedTiles.Gids(this))
            .Concat(WorldTileChanges.Gids(this, displayName, setTileNames))
            .Select(LogicalTileset.CleanTiledGid)
            .Where(gid => gid != 0)
            .Distinct()
            .Order()
            .ToArray();

    // How many cells of the map show each tile gid, for weighting palette quantization: background rows,
    // the world slice's visible cells, and every frame of each animation by its placements (at least 1).
    public Dictionary<uint, int> PlacementWeights(TiledBackgroundAnimationPlan animations)
    {
        var result = new Dictionary<uint, int>();
        if (BackgroundGids is { } backgroundGids)
        {
            for (var y = 0; y < Geometry.SourceHeight; y++)
            {
                for (var x = 0; x < Geometry.SourceWidth; x++)
                {
                    var cleanGid = LogicalTileset.CleanTiledGid(backgroundGids[(y * Geometry.SourceWidth) + x]);
                    if (cleanGid != 0)
                    {
                        result[cleanGid] = result.TryGetValue(cleanGid, out var count) ? count + 1 : 1;
                    }
                }
            }
        }

        for (var y = Geometry.WorldY; y < Geometry.WorldY + Geometry.WorldHeight; y++)
        {
            for (var x = 0; x < Geometry.SourceWidth; x++)
            {
                var index = (y * Geometry.SourceWidth) + x;
                var worldGid = LogicalTileset.CleanTiledGid(WorldGids[index]);
                var backgroundGid = BackgroundGids is null
                    ? 0
                    : LogicalTileset.CleanTiledGid(BackgroundGids[index]);
                var visualGid = worldGid == 0 ? backgroundGid : worldGid;
                if (visualGid != 0)
                {
                    result[visualGid] = result.TryGetValue(visualGid, out var count) ? count + 1 : 1;
                }
            }
        }

        // An animated tile the program draws and no cell shows weighs as one placement, as drawnGids do.
        foreach (var definition in animations.Definitions)
        {
            var placementWeight = Math.Max(1, animations.Placements.Count(placement => placement.AnimationId == definition.Id));
            foreach (var frame in definition.Frames)
            {
                var frameGid = frame.Gid;
                result[frameGid] = result.TryGetValue(frameGid, out var count)
                    ? count + placementWeight
                    : placementWeight;
            }
        }

        return result;
    }
}

public readonly record struct TiledMapColor(byte R, byte G, byte B);

public sealed record LogicalActorSpawn(
    string Kind,
    int X,
    int Y)
{
    private static readonly IReadOnlyDictionary<string, string> NoProperties = new Dictionary<string, string>(StringComparer.Ordinal);

    // The Tiled object's id, for diagnostics that name the object.
    public int ObjectId { get; init; }

    // The object's rounded width and height in pixels, 0 for a point, such as a trigger's box.
    public int Width { get; init; }

    public int Height { get; init; }

    // Whether the object is a tile object (it has a gid), whose y Tiled writes at its bottom edge, not
    // its top, and its rotation in degrees clockwise, 0 when it has none.
    public bool IsTile { get; init; }

    public double Rotation { get; init; }

    // The object's Name field in Tiled, empty when it has none: what a door names another object by.
    public string Name { get; init; } = "";

    // The object's own Tiled type or class, empty when it has none: the trigger type it stands for. Kind
    // falls back to the 'kind' property and the Name; this does not.
    public string Class { get; init; } = "";

    // Every custom property of the object but 'kind', as authored text, for the spawns of game-owned
    // actor slots, whose fields the game's own types declare.
    public IReadOnlyDictionary<string, string> Properties { get; init; } = NoProperties;
}

// Geometry of an imported Tiled map. Source dimensions are in Tiled source tiles;
// expanded dimensions are in 8x8 cells, the portable tile unit shared by tile machines.
public sealed class LogicalTiledMapGeometry
{
    public LogicalTiledMapGeometry(
        int sourceWidth,
        int sourceHeight,
        int tileScaleX,
        int tileScaleY,
        int worldY,
        int worldHeight,
        int streamY,
        int width,
        int height,
        int expandedWorldY,
        int backgroundWidth,
        int backgroundHeight,
        int backgroundOffsetY)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        TileScaleX = tileScaleX;
        TileScaleY = tileScaleY;
        WorldY = worldY;
        WorldHeight = worldHeight;
        StreamY = streamY;
        Width = width;
        Height = height;
        ExpandedWorldY = expandedWorldY;
        BackgroundWidth = backgroundWidth;
        BackgroundHeight = backgroundHeight;
        BackgroundOffsetY = backgroundOffsetY;
    }

    // Source-tile dimensions of the full map.
    public int SourceWidth { get; }

    public int SourceHeight { get; }

    // Number of 8x8 cells per source tile on each axis.
    public int TileScaleX { get; }

    public int TileScaleY { get; }

    // Source-tile row where the playable world slice starts, and its source-tile height.
    public int WorldY { get; }

    public int WorldHeight { get; }

    // Expanded (8x8-cell) world slice geometry.
    public int StreamY { get; }

    public int Width { get; }

    public int Height { get; }

    public int ExpandedWorldY { get; }

    // Expanded background layer geometry.
    public int BackgroundWidth { get; }

    public int BackgroundHeight { get; }

    public int BackgroundOffsetY { get; }

    // Resolves the background-layer cell index that a world-slice cell at
    // expanded position (targetX, targetY) overlays, or -1 when that row falls
    // outside the background's vertical extent. Both targets compose a single
    // logical background layer as the visual base, then overlay it with
    // non-empty world cells while empty world cells keep showing the background
    // underneath. This is that shared overlay-index lookup; deciding whether a
    // resolved world cell counts as "empty" stays with each target.
    public int BackgroundOverlayIndex(int targetX, int targetY)
    {
        var backgroundY = checked(ExpandedWorldY + targetY);
        return backgroundY >= 0 && backgroundY < BackgroundHeight
            ? checked(backgroundY * BackgroundWidth + targetX)
            : -1;
    }
}
