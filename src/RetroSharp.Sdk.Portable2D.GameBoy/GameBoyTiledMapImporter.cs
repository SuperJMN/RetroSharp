using RetroSharp.GameBoy;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

namespace RetroSharp.Sdk.Portable2D.GameBoy;

internal sealed record GameBoyTiledMap(
    int Width,
    int Height,
    int StreamY,
    int BackgroundWidth,
    int BackgroundHeight,
    int BackgroundOffsetY,
    byte[]? BackgroundTileIds,
    int[] WorldTileIds,
    WorldTileFlags[] WorldFlags,
    byte[] GeneratedTileData)
{
    /// <summary>
    /// The tone (0 lightest) of the map's backgroundcolor, the scene's backdrop; 0 without one. The art is cut so that
    /// this tone takes color index 0 and tone 0 takes its index, and BGP exchanges the two (GameBoyPalettes.WithBackdropTone).
    /// </summary>
    public int BackdropTone { get; init; }

    /// <summary>The map's table for tilemap_set and tilemap_fill (#2368), or null when the program places no tile.</summary>
    public SceneTileTable? Tiles { get; init; }

    /// <summary>The tiles of each tile SetTile draws in the map, by gid, whether the map places it or not (#3332).</summary>
    public IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures { get; init; } = new Dictionary<uint, IReadOnlyList<int>>();
}

internal sealed record GameBoyTiledWorldPack(
    WorldPack Pack,
    byte[] SerializedBytes,
    byte[] GeneratedTileData,
    GameBoyTiledMap LoweredMap,
    GameBoyTiledAnimationPlan Animations)
{
    /// <summary>The world's collectibles (#1444), or null when the program collects none of its tiles.</summary>
    public WorldCollectibles? Collectibles { get; init; }

    /// <summary>The tiles SetTile may draw in the world (#1502), or null when it draws none of them.</summary>
    public WorldTileChanges? TileChanges { get; init; }

    /// <summary>The tone of the scene's backdrop (see <see cref="GameBoyTiledMap.BackdropTone"/>).</summary>
    public int BackdropTone => LoweredMap.BackdropTone;

    /// <summary>The scene's table for tilemap_set and tilemap_fill (#2368), or null when the program places no tile.</summary>
    public SceneTileTable? Tiles => LoweredMap.Tiles;
}

internal sealed record GameBoyTiledAnimationDefinition(
    int Id,
    IReadOnlyList<int> VisualIds,
    IReadOnlyList<byte> StableTileIds,
    IReadOnlyList<GameBoyTileAnimationFrame> Frames);

internal sealed record GameBoyTiledAnimationPlan(
    int MapWidth,
    int MapHeight,
    int StreamY,
    int MetatileWidth,
    int MetatileHeight,
    IReadOnlyList<GameBoyTiledAnimationDefinition> Definitions,
    IReadOnlyList<TiledAnimationPlacement> Placements)
{
    public bool IsEmpty => Definitions.Count == 0;

    /// <summary>The animated tiles as the run time reads them.</summary>
    public GameBoyTileAnimation[] Tiles() => [.. Definitions.Select(definition => new GameBoyTileAnimation(definition.StableTileIds, definition.Frames))];

    /// <summary>Each animation's tiles and each of its frames' source tiles, the tile numbers the upload uses.</summary>
    public GameBoyAnimationTileIds[] TileIds() => [.. Tiles().Select(animation => animation.TileIds())];
}

// Game Boy lowering of an imported Tiled map. The target-neutral structure
// (parsing, tilesets, geometry, world slice, and collision flags) is produced by
// RetroSharp.Sdk.Portable2D.Tiled.LogicalTiledMapImporter. This stage owns only the
// Game Boy specifics: decoding tileset images, generating and deduplicating 2bpp
// tile patterns, and resolving each source tile to a single visual tile id. The
// shared source-to-hardware expansion walk and background-overlay lookup live in
// RetroSharp.Sdk.Portable2D.Tiled.TiledCellExpansion and
// LogicalTiledMapGeometry.BackgroundOverlayIndex; this stage supplies the
// per-cell resolver and writes its own single-byte cells.
internal static class GameBoyTiledMapImporter
{
    // tileKinds are the program's tile kinds (LogicalTiledMapImporter.Load), or null to leave kinds out of the flags;
    // collectibleCodes are the codes of the kinds the program collects with Scene.Collect (#1444), and setTileNames
    // the names of the tiles it draws with SetTile (#1502); placedTiles are the tiles its tilemap_set and tilemap_fill
    // may place (#2368), which load after the map's own; noRoom is the error for a map whose tiles find no number left
    // after the glyphs before them (#3234); numbers turns the tiles' slots into the background's numbers (#4485),
    // highSlot is the slot that takes tile 128 of a split background, which no animated tile's group then spans, or
    // null where the background does not split, and room names the tiles the placed tiles and the pictures of SetTile
    // pass.
    public static GameBoyTiledWorldPack CompileWorldPack(
        string path,
        int firstGeneratedTileId = GameBoyBackgroundImage.FirstTile,
        IReadOnlyList<string>? tileKinds = null,
        IReadOnlyCollection<int>? collectibleCodes = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        TilemapPlacedTiles? placedTiles = null,
        Func<Exception>? noRoom = null,
        GameBoyBackgroundTiles numbers = default,
        int? highSlot = null,
        string? room = null)
    {
        var logical = LogicalTiledMapImporter.Load(path, tileKinds);
        var plan = TiledWorldPackPlan.Create(logical);
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical, WorldTileChanges.Gids(logical, Path.GetFileName(path), setTileNames));

        // Load through the historical lowering first. Its traversal (complete
        // background, then playable world) owns pattern deduplication and tile IDs.
        // WorldPack visual IDs are independently ordered by authoring identity.
        var lowering = Lower(logical, Path.GetFileName(path), plan, animationPlan, firstGeneratedTileId, placedTiles ?? TilemapPlacedTiles.None, noRoom, setTileNames, numbers, highSlot, room);
        var lowered = lowering.Map;
        var metatileCells = checked(plan.MetatileWidth * plan.MetatileHeight);
        var expansions = new byte[checked(plan.VisualMetatiles.Count * metatileCells)];
        var representatives = plan.FindVisualRepresentatives();
        for (var visualId = 0; visualId < representatives.Length; visualId++)
        {
            var sourceIndex = representatives[visualId];
            var sourceX = sourceIndex % plan.SourceWidth;
            var sourceY = sourceIndex / plan.SourceWidth;
            TiledCellExpansion.ForEachSubcell(sourceX, sourceY, plan.MetatileWidth, plan.MetatileHeight, lowered.Width, (subcellIndex, _, _, targetIndex) =>
            {
                var tileId = lowered.WorldTileIds[targetIndex];
                expansions[visualId * metatileCells + subcellIndex] = checked((byte)tileId);
            });
        }

        var compiled = plan.Build(
            expansions,
            targetCellStride: 1,
            rawPlanes: WorldPackRawPlanes.Collision);
        return new GameBoyTiledWorldPack(
            compiled.Pack,
            compiled.SerializedBytes,
            lowered.GeneratedTileData,
            lowered,
            lowering.Animations)
        {
            Collectibles = tileKinds is null || collectibleCodes is null
                ? null
                : WorldCollectibles.Create(logical, Path.GetFileName(path), tileKinds, collectibleCodes),
            TileChanges = setTileNames is null
                ? null
                : WorldTileChanges.Create(logical, Path.GetFileName(path), setTileNames, tileKinds, collectibleCodes),
        };
    }

    public static GameBoyTiledMap Load(string path, int firstGeneratedTileId = GameBoyBackgroundImage.FirstTile)
    {
        var logical = LogicalTiledMapImporter.Load(path);
        var plan = TiledWorldPackPlan.Create(logical);
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical);
        return Lower(logical, Path.GetFileName(path), plan, animationPlan, firstGeneratedTileId, TilemapPlacedTiles.None).Map;
    }

    // Lowers a logical map composed in memory, such as a Scene.Strip, without a WorldPack.
    public static GameBoyTiledMap Lower(
        LogicalTiledMap logical,
        string displayName,
        int firstGeneratedTileId,
        Func<Exception>? noRoom = null,
        GameBoyBackgroundTiles numbers = default,
        string? room = null)
    {
        var plan = TiledWorldPackPlan.Create(logical);
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical);
        return Lower(logical, displayName, plan, animationPlan, firstGeneratedTileId, TilemapPlacedTiles.None, noRoom, numbers: numbers, room: room).Map;
    }

    // noRoom is the error for a map whose tiles find no number left, where the tiles before the first are glyphs (#3234);
    // setTileNames are the names of the tiles the program draws with SetTile, which load after the placed tiles (#3332).
    private static LoweredResult Lower(
        LogicalTiledMap logical,
        string displayName,
        TiledWorldPackPlan worldPackPlan,
        TiledBackgroundAnimationPlan animationPlan,
        int firstGeneratedTileId,
        TilemapPlacedTiles placedTiles,
        Func<Exception>? noRoom = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        GameBoyBackgroundTiles numbers = default,
        int? highSlot = null,
        string? room = null)
    {
        var geometry = logical.Geometry;

        if (geometry.StreamY is < 0 or > 31)
        {
            throw Diagnostics.Error(logical.MapAt, DiagnosticCodes.ResourceContentInvalid, $"Tiled map '{displayName}' property 'retrosharpStreamY' must be between 0 and 31.");
        }

        // A map without a background color shows shade 0, white, where it draws nothing.
        var backdropColor = logical.BackgroundColor is { } color
            ? new PaletteRgb(color.R, color.G, color.B)
            : new PaletteRgb(0xFF, 0xFF, 0xFF);
        var backdropTone = TargetColorPalette.Grayscale4.Identity(backdropColor);
        var tilesets = logical.Tilesets.Select(tileset => new GameBoyTileset(new TiledTilesetCells(tileset, "gb"), backdropTone)).ToArray();
        PlanMapTones(logical, animationPlan, tilesets, displayName, placedTiles, setTileNames, backdropColor);
        var resolver = new GameBoyTileResolver(tilesets, firstGeneratedTileId, numbers, highSlot, logical.WorldLayerAt, noRoom);

        var expandedWidth = geometry.Width;
        var tileScaleX = geometry.TileScaleX;
        var tileScaleY = geometry.TileScaleY;
        foreach (var definition in animationPlan.Definitions)
        {
            var tileset = logical.Tilesets[definition.TilesetIndex];
            resolver.ReserveAnimationTiles(
                checked((uint)(tileset.FirstGid + definition.RootLocalTileId)),
                checked((uint)(tileset.FirstGid + definition.Frames[0].LocalTileId)),
                tileScaleX,
                tileScaleY,
                $"{displayName} animation {definition.Id} initial frame");
        }

        var backgroundTiles = logical.BackgroundGids is null
            ? null
            : GenerateBackgroundTiles(logical, geometry, displayName, resolver);

        var worldTileIds = new int[expandedWidth * geometry.Height];
        for (var y = 0; y < geometry.WorldHeight; y++)
        {
            var sourceY = geometry.WorldY + y;
            for (var x = 0; x < geometry.SourceWidth; x++)
            {
                var sourceIndex = sourceY * geometry.SourceWidth + x;
                var context = $"{displayName} scene layer tile ({x}, {sourceY})";
                var tileIds = resolver.TileIdsFromTiledGid(logical.WorldGids[sourceIndex], tileScaleX, tileScaleY, context);

                TiledCellExpansion.ForEachSubcell(x, y, tileScaleX, tileScaleY, expandedWidth, (subcellIndex, targetX, targetY, targetIndex) =>
                {
                    var tileId = tileIds[subcellIndex];
                    if (tileId == 0 && backgroundTiles is not null)
                    {
                        var backgroundIndex = geometry.BackgroundOverlayIndex(targetX, targetY);
                        if (backgroundIndex >= 0)
                        {
                            tileId = backgroundTiles[backgroundIndex];
                        }
                    }

                    worldTileIds[targetIndex] = tileId;
                });
            }
        }

        // The tiles tilemap_set and tilemap_fill may place, then those SetTile draws, take tiles after the map's own.
        room ??= "the 255 background tiles of the Game Boy";
        IReadOnlyList<int>? TilesFor(uint gid) => resolver.PlacedTileIds(gid, tileScaleX, tileScaleY, $"{displayName} tile gid {gid}");
        var placed = placedTiles.TableFor(logical, displayName, room, TilesFor);
        var setTilePictures = WorldTileChanges.Pictures(logical, displayName, setTileNames, room, TilesFor);
        var animations = CompileAnimations(logical, worldPackPlan, animationPlan, resolver, displayName);
        var map = new GameBoyTiledMap(
            geometry.Width,
            geometry.Height,
            geometry.StreamY,
            geometry.BackgroundWidth,
            geometry.BackgroundHeight,
            geometry.BackgroundOffsetY,
            backgroundTiles,
            worldTileIds,
            logical.WorldFlags,
            resolver.GeneratedTileData)
        {
            BackdropTone = backdropTone,
            Tiles = placed,
            SetTilePictures = setTilePictures,
        };
        return new LoweredResult(map, animations);
    }

    private static byte[] GenerateBackgroundTiles(
        LogicalTiledMap logical,
        LogicalTiledMapGeometry geometry,
        string displayName,
        GameBoyTileResolver resolver)
    {
        var width = geometry.SourceWidth;
        var height = geometry.SourceHeight;
        var tileScaleX = geometry.TileScaleX;
        var tileScaleY = geometry.TileScaleY;
        var expandedWidth = geometry.BackgroundWidth;
        var tiles = new byte[expandedWidth * geometry.BackgroundHeight];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = y * width + x;
                var context = $"{displayName} background layer tile ({x}, {y})";
                var tileIds = resolver.TileIdsFromTiledGid(logical.BackgroundGids![sourceIndex], tileScaleX, tileScaleY, context);
                TiledCellExpansion.ForEachSubcell(x, y, tileScaleX, tileScaleY, expandedWidth, (subcellIndex, _, _, targetIndex) =>
                {
                    tiles[targetIndex] = (byte)tileIds[subcellIndex];
                });
            }
        }

        return tiles;
    }

    private static GameBoyTiledAnimationPlan CompileAnimations(
        LogicalTiledMap logical,
        TiledWorldPackPlan worldPackPlan,
        TiledBackgroundAnimationPlan source,
        GameBoyTileResolver resolver,
        string displayName)
    {
        var geometry = logical.Geometry;
        // One vertical blank uploads an animated tile's patterns, so the limit binds a map only when it animates a
        // tile; every tile of a map has its size.
        const int maximumPatternBytesPerFrame = 96;
        var patternBytesPerDefinition = checked(geometry.TileScaleX * geometry.TileScaleY * 16);
        if (source.Definitions.Count > 0 && patternBytesPerDefinition > maximumPatternBytesPerFrame)
        {
            throw Diagnostics.Error(
                logical.MapAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{displayName}' requires {patternBytesPerDefinition} animated Game Boy pattern bytes for one tile, exceeding the v1 VBlank limit of {maximumPatternBytesPerFrame}.");
        }

        var definitions = source.Definitions.Select(definition =>
        {
            var tileset = logical.Tilesets[definition.TilesetIndex];
            var visualIds = worldPackPlan.VisualMetatiles
                .Select((metatile, visualId) => (visualId, animationId: source.AnimationIdFor(metatile)))
                .Where(item => item.animationId == definition.Id)
                .Select(item => item.visualId)
                .ToArray();
            var rootGid = checked((uint)(tileset.FirstGid + definition.RootLocalTileId));
            var stableTileIds = resolver.AnimationTileIds(rootGid);
            var frames = definition.Frames.Select(frame =>
            {
                var gid = checked((uint)(tileset.FirstGid + frame.LocalTileId));
                var sourceTileIds = resolver.StaticTileIdsFromTiledGid(
                    gid,
                    geometry.TileScaleX,
                    geometry.TileScaleY,
                    $"{displayName} animation {definition.Id} frame tile {frame.LocalTileId}");
                return new GameBoyTileAnimationFrame(
                    frame.DurationTicks,
                    sourceTileIds.Select(tileId => checked((byte)tileId)).ToArray());
            }).ToArray();
            return new GameBoyTiledAnimationDefinition(definition.Id, visualIds, stableTileIds, frames);
        }).ToArray();

        return new GameBoyTiledAnimationPlan(
            geometry.Width,
            geometry.Height,
            geometry.StreamY,
            geometry.TileScaleX,
            geometry.TileScaleY,
            definitions,
            source.Placements);
    }

    private sealed record LoweredResult(GameBoyTiledMap Map, GameBoyTiledAnimationPlan Animations);

    // Encodes a canonical 8x8 four-tone pattern into the Game Boy 2bpp tile byte
    // layout (two interleaved bit planes per row).
    internal static byte[] EncodeGameBoyTile(byte[] pattern)
    {
        var tile = new byte[16];
        for (var row = 0; row < 8; row++)
        {
            var plane0 = 0;
            var plane1 = 0;
            for (var col = 0; col < 8; col++)
            {
                var tone = pattern[row * 8 + col];
                var bit = 7 - col;
                if ((tone & 1) != 0) plane0 |= 1 << bit;
                if ((tone & 2) != 0) plane1 |= 1 << bit;
            }

            tile[row * 2] = (byte)plane0;
            tile[row * 2 + 1] = (byte)plane1;
        }

        return tile;
    }

    // The tiles take slots in order from firstGeneratedTileId, numbered as numbers says.
    private sealed class GameBoyTileResolver(
        IReadOnlyList<GameBoyTileset> tilesets,
        int firstGeneratedTileId,
        GameBoyBackgroundTiles numbers,
        int? highSlot,
        SourceSpan worldLayerAt,
        Func<Exception>? noRoom)
    {
        private readonly GeneratedBackgroundTiles generatedTiles = new(firstGeneratedTileId, numbers.End);
        private readonly Dictionary<uint, byte[]> animationTileIds = [];

        public byte[] GeneratedTileData => generatedTiles.Data;

        public int[] TileIdsFromTiledGid(uint gid, int tilesWide, int tilesHigh, string context)
        {
            if (tilesWide <= 0 || tilesHigh <= 0)
            {
                throw new InternalCompilerError($"{context} must expand to at least one Game Boy tile.");
            }

            var cleanGid = LogicalTileset.CleanTiledGid(gid);
            if (cleanGid == 0)
            {
                return new int[tilesWide * tilesHigh];
            }

            if (animationTileIds.TryGetValue(cleanGid, out var animatedIds))
            {
                return animatedIds.Select(tileId => (int)tileId).ToArray();
            }

            return FindTileset(cleanGid, context).BuildGameBoyTiles(cleanGid, tilesWide, tilesHigh, context)
                .Select(pattern => TileIdForPattern(pattern, context))
                .ToArray();
        }

        // The tiles of a gid as tilemap_set places it: an animated tile's own, or its picture's, which take new tiles
        // when no tile shows them yet; null when no tile is left for one.
        public IReadOnlyList<int>? PlacedTileIds(uint gid, int tilesWide, int tilesHigh, string context)
        {
            if (animationTileIds.TryGetValue(gid, out var animatedIds))
            {
                return animatedIds.Select(tileId => (int)tileId).ToArray();
            }

            var tiles = PatternsFromCleanGid(gid, tilesWide, tilesHigh, context).Select(generatedTiles.TileFor).ToArray();
            return tiles.All(tile => tile is not null) ? tiles.Select(tile => numbers.Number(tile!.Value)).ToArray() : null;
        }

        public int[] StaticTileIdsFromTiledGid(
            uint gid,
            int tilesWide,
            int tilesHigh,
            string context)
        {
            var cleanGid = LogicalTileset.CleanTiledGid(gid);
            if (cleanGid == 0)
            {
                return new int[tilesWide * tilesHigh];
            }

            return PatternsFromCleanGid(cleanGid, tilesWide, tilesHigh, context)
                .Select(pattern => TileIdForPattern(pattern, context))
                .ToArray();
        }

        public void ReserveAnimationTiles(
            uint rootGid,
            uint firstFrameGid,
            int tilesWide,
            int tilesHigh,
            string context)
        {
            if (animationTileIds.ContainsKey(rootGid))
            {
                throw new InternalCompilerError($"{context} reserves animated tile gid {rootGid} more than once.");
            }

            // An animated tile's stable tiles are consecutive in video memory (vblank_tile_upload), which a
            // split background's tiles 127 and 128 are not (#4485): a group that would span them starts at tile 128,
            // after blank tiles.
            var patterns = PatternsFromCleanGid(firstFrameGid, tilesWide, tilesHigh, context);
            var next = generatedTiles.LowerNext;
            if (highSlot is { } high && next < high && next + patterns.Count > high)
            {
                for (var blank = next; blank < high; blank++)
                {
                    AllocateDedicatedTile(new byte[16], context);
                }
            }

            var ids = patterns.Select(pattern => AllocateDedicatedTile(pattern, context)).ToArray();
            animationTileIds.Add(rootGid, ids);
        }

        public byte[] AnimationTileIds(uint rootGid) =>
            animationTileIds.TryGetValue(rootGid, out var ids)
                ? ids.ToArray()
                : throw new InternalCompilerError($"Animated Game Boy tile gid {rootGid} was not reserved.");

        private IReadOnlyList<byte[]> PatternsFromCleanGid(uint cleanGid, int tilesWide, int tilesHigh, string context) =>
            FindTileset(cleanGid, context).BuildGameBoyTiles(cleanGid, tilesWide, tilesHigh, context);

        private byte AllocateDedicatedTile(byte[] pattern, string context) =>
            checked((byte)numbers.Number(generatedTiles.Reserve(pattern) ?? throw Full(context)));

        private int TileIdForPattern(byte[] pattern, string context) =>
            numbers.Number(generatedTiles.TileFor(pattern) ?? throw Full(context));

        private Exception Full(string context) =>
            noRoom?.Invoke() ?? Diagnostics.Error(worldLayerAt, DiagnosticCodes.ResourceLimitExceeded, $"{context} exceeds the Game Boy 256 tile index range.");

        private GameBoyTileset FindTileset(uint cleanGid, string context)
        {
            for (var i = tilesets.Count - 1; i >= 0; i--)
            {
                var tileset = tilesets[i];
                var gid = checked((int)cleanGid);
                if (gid >= tileset.Source.Logical.FirstGid && gid < tileset.Source.Logical.FirstGid + tileset.Source.Logical.TileCount)
                {
                    return tileset;
                }
            }

            throw new InternalCompilerError($"Tile gid {cleanGid} of an imported Tiled map is outside every tileset.");
        }
    }

    // Plans all background tile colors of the map in one PalettePlan so every tile of the map shares
    // one consistent tone mapping, which keeps apart the colors that touch (TileContacts).
    private static void PlanMapTones(
        LogicalTiledMap logical,
        TiledBackgroundAnimationPlan animationPlan,
        IReadOnlyList<GameBoyTileset> tilesets,
        string displayName,
        TilemapPlacedTiles placedTiles,
        IReadOnlyList<WorldSetTileName>? setTileNames,
        PaletteRgb backdropColor)
    {
        var geometry = logical.Geometry;
        var tilesetsByLogical = logical.Tilesets
            .Zip(tilesets)
            .ToDictionary(pair => pair.First, pair => pair.Second);
        var gids = logical.DrawnGids(animationPlan, placedTiles, displayName, setTileNames);

        var sets = new List<PaletteColorSet>();
        var cellsByGid = new Dictionary<uint, IReadOnlyList<int[]>>();
        foreach (var cleanGid in gids)
        {
            if (LogicalTileset.TryFindTileset(logical.Tilesets, cleanGid) is not { } logicalTileset
                || !tilesetsByLogical.TryGetValue(logicalTileset, out var tileset)
                || tileset.Source.Image is null)
            {
                continue;
            }

            var cells = tileset.Source.Cells(cleanGid, geometry.TileScaleX, geometry.TileScaleY, $"{displayName} tile gid {cleanGid}");
            cellsByGid.Add(cleanGid, cells);
            var pixels = cells.SelectMany(cell => cell).Where(color => color != CanonicalTileGenerator.Transparent);
            sets.Add(GameBoyPalettePlan.ColorSet($"gid {cleanGid}", PaletteKind.Background, pixels));
        }

        if (sets.Count == 0)
        {
            return;
        }

        var plan = PalettePlan.Create(
            GameBoyPalettePlan.Profile,
            sets,
            forcedSharedBackgroundColor: backdropColor,
            contacts: TiledPaletteContacts.Of(logical, cellsByGid, backdropColor));
        var mapTones = new Dictionary<PaletteRgb, byte>();
        foreach (var assignment in plan.Assignments.Values)
        {
            foreach (var (color, entry) in assignment.Colors)
            {
                mapTones[color] = checked((byte)entry.Entry);
            }
        }

        foreach (var tileset in tilesets)
        {
            tileset.SetMapTones(mapTones);
        }
    }

    // A map's tileset: its cells (TiledTilesetCells) and the Game Boy tiles they encode to.
    private sealed class GameBoyTileset(TiledTilesetCells source, int backdropTone)
    {
        private readonly Dictionary<(uint Gid, int TilesWide, int TilesHigh), IReadOnlyList<byte[]>> builtTiles = [];
        private IReadOnlyDictionary<PaletteRgb, byte>? mapTones;

        public TiledTilesetCells Source { get; } = source;

        // The tone of the map's backdrop: a tileset belongs to one lowered map, so its cached tiles are cut for it.
        private int BackdropTone { get; } = backdropTone;

        public void SetMapTones(IReadOnlyDictionary<PaletteRgb, byte> tones) => mapTones = tones;

        public IReadOnlyList<byte[]> BuildGameBoyTiles(uint cleanGid, int tilesWide, int tilesHigh, string context)
        {
            var key = (cleanGid, tilesWide, tilesHigh);
            if (builtTiles.TryGetValue(key, out var built))
            {
                return built;
            }

            var canonical = Source.Cells(cleanGid, tilesWide, tilesHigh, context);
            built = ToTones(canonical, BackdropTone, mapTones).Select(EncodeGameBoyTile).ToArray();
            builtTiles.Add(key, built);
            return built;
        }

        // Background has no transparency: a cell pixel with no opaque source pixel takes color index 0,
        // which shows the scene's backdrop.
        private static IEnumerable<byte[]> ToTones(IReadOnlyList<int[]> cells, int backdropTone, IReadOnlyDictionary<PaletteRgb, byte>? mapTones) =>
            cells.Select(colors => colors
                .Select(color => color == CanonicalTileGenerator.Transparent
                    ? (byte)0
                    : ExchangeBackdrop(
                        mapTones is not null && mapTones.TryGetValue(PaletteRgb.FromKey(color), out var tone)
                            ? tone
                            : checked((byte)TargetColorPalette.Grayscale4.Identity(PaletteRgb.FromKey(color))),
                        backdropTone))
                .ToArray());

        // Index 0 shows the backdrop, so the art's tone of that shade moves to index 0's old place and back.
        private static byte ExchangeBackdrop(byte tone, int backdropTone) =>
            tone == backdropTone ? (byte)0 : tone == 0 ? (byte)backdropTone : tone;
    }
}
