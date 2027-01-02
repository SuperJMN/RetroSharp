using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

// A visual tile layer of a Tiled map: its gids at source-tile granularity, one per cell of the map, and what it
// inherits from the groups around it. Id is Tiled's layer id, which stays when the layer is renamed or moved.
public sealed record LogicalTileLayer(int Id, string Name, uint[] Gids)
{
    // Whether Tiled shows the layer: false when it or a group around it is hidden. A hidden layer is not drawn.
    public bool Visible { get; init; } = true;

    // Where the layer's first cell lies from the map's, in pixels, with the offsets of the groups around it added:
    // whole tiles of the map in a layer the map draws.
    public double OffsetX { get; init; }

    public double OffsetY { get; init; }

    // How far the layer moves for each pixel the camera does, with the factors of the groups around it multiplied in.
    public double ParallaxX { get; init; } = 1;

    public double ParallaxY { get; init; } = 1;

    // Where the layer lies in the map file.
    public SourceSpan At { get; init; }
}

// The tile a cell of the map shows: the layer it comes from, its gid without flip flags, and which 8x8 part of the
// tile, row by row.
public readonly record struct LogicalShownTile(LogicalTileLayer Layer, uint Gid, int Part);

// Target-neutral logical model of an imported Tiled map. It holds parsed and
// validated structure: tileset references, raw layer GIDs at source-tile
// granularity, resolved collision flags for the playable world slice, and the
// geometry needed to lower the map to a tile machine. It deliberately holds no
// decoded pixels and no target tile ids; pixel generation and deduplication stay
// in each target backend, which asks Front which layer each cell shows.
public sealed class LogicalTiledMap
{
    // layers are the map's visual tile layers from the back to the front, and scene the position among them of the
    // one the world is anchored to.
    public LogicalTiledMap(
        IReadOnlyList<LogicalTileset> tilesets,
        IReadOnlyList<LogicalTileLayer> layers,
        int scene,
        WorldTileFlags[] worldFlags,
        LogicalTiledMapGeometry geometry,
        IReadOnlyDictionary<string, IReadOnlyList<LogicalActorSpawn>>? actorSpawnLayers = null,
        TiledMapColor? backgroundColor = null)
    {
        ArgumentNullException.ThrowIfNull(tilesets);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(worldFlags);
        ArgumentNullException.ThrowIfNull(geometry);

        var sourceCells = checked(geometry.SourceWidth * geometry.SourceHeight);
        foreach (var layer in layers)
        {
            if (layer.Gids.Length != sourceCells)
            {
                throw new ArgumentException($"Logical Tiled map expected {sourceCells} GID(s) in layer '{layer.Name}', got {layer.Gids.Length}.", nameof(layers));
            }
        }

        var sliceCells = checked(geometry.Width * geometry.Height);
        if (worldFlags.Length != sliceCells)
        {
            throw new ArgumentException($"Logical Tiled map expected {sliceCells} scene flag(s), got {worldFlags.Length}.", nameof(worldFlags));
        }

        Tilesets = tilesets;
        Layers = layers;
        Scene = layers[scene];
        WorldFlags = worldFlags;
        Geometry = geometry;
        ActorSpawnLayers = actorSpawnLayers ?? new Dictionary<string, IReadOnlyList<LogicalActorSpawn>>(StringComparer.Ordinal);
        BackgroundColor = backgroundColor;
    }

    public IReadOnlyList<LogicalTileset> Tilesets { get; }

    // Every visual tile layer, from the back to the front as Tiled draws them, hidden ones included.
    public IReadOnlyList<LogicalTileLayer> Layers { get; }

    // The layer of Layers the world is anchored to: collision, tile kinds, tile changes and spawns read it, and it
    // exists only inside the world slice. The other layers cover the whole map.
    public LogicalTileLayer Scene { get; }

    // The map's parallax origin in pixels: where the centre of the view shows every layer at its own place.
    public (double X, double Y) ParallaxOrigin { get; init; }

    // The scene's GIDs at source-tile granularity (SourceWidth * SourceHeight).
    public uint[] WorldGids => Scene.Gids;

    // Whether the map draws a layer besides its scene, which shows around the world slice too.
    public bool HasOtherLayers => VisibleLayers.Any(layer => !ReferenceEquals(layer, Scene));

    // The animations of the tiles the map shows or the program draws. A layer at another speed than the scene counts with
    // all its art, as what lies in front of it here may not once it moves.
    public TiledBackgroundAnimationPlan Animations(string name, IReadOnlyList<WorldSetTileName>? setTileNames = null) =>
        TiledBackgroundAnimationPlan.Create(this, WorldTileChanges.Gids(this, name, setTileNames).Concat(VisibleLayers
            .Where(layer => layer.ParallaxX != Scene.ParallaxX || layer.ParallaxY != Scene.ParallaxY)
            .SelectMany(OwnGids)));

    // Every tile gid, without flip flags, that a layer holds, in ascending order.
    public static uint[] OwnGids(LogicalTileLayer layer) =>
        [.. layer.Gids.Select(LogicalTileset.CleanTiledGid).Where(gid => gid != 0).Distinct().Order()];

    // Resolved collision flags for the expanded world slice (Width * Height).
    public WorldTileFlags[] WorldFlags { get; }

    public LogicalTiledMapGeometry Geometry { get; }

    public Dictionary<uint, IReadOnlyList<int[]>> Cells(string platform, string name, IEnumerable<uint> gids)
    {
        var images = Tilesets.ToDictionary(set => set, set => new TiledTilesetCells(set, platform));
        return gids.ToDictionary(gid => gid, gid => images[LogicalTileset.FindTileset(Tilesets, gid)]
            .Cells(gid, Geometry.TileScaleX, Geometry.TileScaleY, $"{name} tile gid {gid}"));
    }

    // The tile an 8x8 cell of the whole map shows, for layers that move together: that of the front visible layer
    // that has one there which the caller does not call blank, or null when none has. The scene takes part only
    // inside the world slice, and not at all without withScene, which gives what shows around the slice. The layers of
    // without take none: they show apart from the others (LayerPlan).
    public LogicalShownTile? Front(
        int column, int row, Func<uint, int, bool>? blank = null, bool withScene = true, IReadOnlySet<LogicalTileLayer>? without = null)
    {
        var g = Geometry;
        var part = (row % g.TileScaleY) * g.TileScaleX + column % g.TileScaleX;
        var (sourceX, sourceY) = (column / g.TileScaleX, row / g.TileScaleY);
        for (var index = Layers.Count - 1; index >= 0; index--)
        {
            var layer = Layers[index];
            if (!layer.Visible || without?.Contains(layer) == true || (ReferenceEquals(layer, Scene) && (!withScene || sourceY < g.WorldY || sourceY >= g.WorldY + g.WorldHeight)))
            {
                continue;
            }

            var gid = GidAt(layer, sourceX, sourceY);
            if (gid != 0 && blank?.Invoke(gid, part) != true)
            {
                return new LogicalShownTile(layer, gid, part);
            }
        }

        return null;
    }

    // The gid, without flip flags, a layer puts at a source cell of the map, which its offset moves by whole tiles;
    // 0 where it has none.
    public uint GidAt(LogicalTileLayer layer, int sourceX, int sourceY) => OwnGidAt(
        layer,
        sourceX - (int)layer.OffsetX / (Geometry.TileScaleX * 8),
        sourceY - (int)layer.OffsetY / (Geometry.TileScaleY * 8));

    // The gid, without flip flags, of a source cell of the layer itself, wherever the layer lies; 0 past its edges, as
    // its art neither repeats nor ends in its last tile.
    public uint OwnGidAt(LogicalTileLayer layer, int x, int y) =>
        x >= 0 && x < Geometry.SourceWidth && y >= 0 && y < Geometry.SourceHeight
            ? LogicalTileset.CleanTiledGid(layer.Gids[y * Geometry.SourceWidth + x])
            : 0;

    // How a layer moves across and down with the camera on a screen of view pixels. The camera is in pixels of the scene
    // as targets hold it, and each position in pixels of the layer (OwnGidAt), which the offset moves too.
    public (LayerMotion X, LayerMotion Y) Motion(LogicalTileLayer layer, (int Width, int Height) view)
    {
        var x = LayerMotion.Create(layer.ParallaxX, layer.OffsetX, ParallaxOrigin.X, view.Width, 0, Geometry.Width * 8);
        var y = LayerMotion.Create(
            layer.ParallaxY, layer.OffsetY, ParallaxOrigin.Y, view.Height, Geometry.FirstShownRow * 8, Geometry.Height * 8);
        return x is { } across && y is { } down
            ? (across, down)
            : throw Diagnostics.Error(layer.At, DiagnosticCodes.ResourceContentInvalid, FormattableString.Invariant(
                $"Tiled layer '{layer.Name}' has parallax factor ({layer.ParallaxX}, {layer.ParallaxY}) and offset ({layer.OffsetX}, {layer.OffsetY}), its groups' included, with the map's parallax origin at ({ParallaxOrigin.X}, {ParallaxOrigin.Y}), which take it more than {short.MaxValue} pixels away over the scene; bring them closer to 1, 0 and the map."));
    }

    // The layers the map draws, from the back to the front.
    public IEnumerable<LogicalTileLayer> VisibleLayers => Layers.Where(layer => layer.Visible);

    // What each 8x8 cell shows, row by row (Front): the cells of the world slice, or, with around, those of the whole
    // map without the scene, which is what a screen shows around the slice.
    public LogicalShownTile?[] Shown(Func<uint, int, bool>? blank = null, bool around = false, IReadOnlySet<LogicalTileLayer>? without = null)
    {
        var g = Geometry;
        var (firstRow, rows) = around ? (0, g.MapHeight) : (g.ExpandedWorldY, g.Height);
        var shown = new LogicalShownTile?[g.Width * rows];
        for (var index = 0; index < shown.Length; index++)
        {
            shown[index] = Front(index % g.Width, firstRow + index / g.Width, blank, withScene: !around, without);
        }

        return shown;
    }

    // Shown as each cell's tile, looked up in tiles by gid and part; a tile's default value is blank.
    public T[] Compose<T>(IReadOnlyDictionary<uint, T[]> tiles, bool around = false, IReadOnlySet<LogicalTileLayer>? without = null) where T : struct =>
        [.. Shown((gid, part) => EqualityComparer<T>.Default.Equals(tiles[gid][part], default), around, without)
            .Select(shown => shown is { } tile ? tiles[tile.Gid][tile.Part] : default)];

    // The tiles the map draws, in the order a target numbers them: each visible layer from the back, its cells row by
    // row, the scene's only those of the world slice.
    public IEnumerable<(LogicalTileLayer Layer, int X, int Y, uint Gid)> DrawnTiles()
    {
        foreach (var layer in VisibleLayers)
        {
            var (firstRow, rows) = ReferenceEquals(layer, Scene) ? (Geometry.WorldY, Geometry.WorldHeight) : (0, Geometry.SourceHeight);
            for (var y = firstRow; y < firstRow + rows; y++)
            {
                for (var x = 0; x < Geometry.SourceWidth; x++)
                {
                    if (GidAt(layer, x, y) is not 0 and var gid)
                    {
                        yield return (layer, x, y, gid);
                    }
                }
            }
        }
    }

    public IReadOnlyDictionary<string, IReadOnlyList<LogicalActorSpawn>> ActorSpawnLayers { get; }

    // Optional native Tiled map background color. Targets decide how to project
    // this logical RGB value onto their physical palette model.
    public TiledMapColor? BackgroundColor { get; }

    // Where the scene layer lies in the map file, for an error about what the world holds, such as a limit.
    public SourceSpan WorldLayerAt => Scene.At;

    // The name of the tile layer the scene is drawn from, as the map writes it.
    public string WorldLayerName => Scene.Name;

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

    // Every tile gid the world slice can show, in ascending order: what each visible layer puts in the slice's cells,
    // also behind another layer's tile. Tiles outside the slice take no tile or color.
    public uint[] ShownGids() =>
        [.. SliceCells()
            .SelectMany(cell => VisibleLayers.Select(layer => GidAt(layer, cell.X, cell.Y)))
            .Where(gid => gid != 0)
            .Distinct()
            .Order()];

    // The source cells of the world slice, row by row.
    private IEnumerable<(int X, int Y)> SliceCells() =>
        from y in Enumerable.Range(Geometry.WorldY, Geometry.WorldHeight)
        from x in Enumerable.Range(0, Geometry.SourceWidth)
        select (x, y);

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

    // How many cells of the map show each tile gid, for weighting palette quantization: every cell of the visible
    // layers besides the scene, the front tile of each cell of the world slice, and every frame of each animation by
    // its placements (at least 1).
    public Dictionary<uint, int> PlacementWeights(TiledBackgroundAnimationPlan animations)
    {
        var result = new Dictionary<uint, int>();
        var around = DrawnTiles().Where(tile => !ReferenceEquals(tile.Layer, Scene)).Select(tile => tile.Gid);
        var slice = SliceCells().Select(cell => Front(cell.X * Geometry.TileScaleX, cell.Y * Geometry.TileScaleY)?.Gid ?? 0);
        foreach (var gid in around.Concat(slice.Where(gid => gid != 0)))
        {
            result[gid] = result.GetValueOrDefault(gid) + 1;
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
        int expandedWorldY)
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

    // The whole map's height in 8x8 cells, which the layers besides the scene cover.
    public int MapHeight => SourceHeight * TileScaleY;

    // The row of the whole map, in 8x8 cells, that the screen's first row shows: StreamY rows above the world slice.
    public int FirstShownRow => ExpandedWorldY - StreamY;
}
