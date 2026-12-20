using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Language.Frontend;

namespace RetroSharp.Sdk.Portable2D.NES;

internal sealed record NesTiledWorldPack(
    WorldPack Pack,
    byte[] SerializedBytes,
    byte[] GeneratedTileData,
    byte[] BackgroundPalette,
    NesTiledWorld LoweredWorld,
    NesTiledAnimationPlan Animations,
    IReadOnlyList<TiledAnimationPlacement> AnimationPlacements)
{
    /// <summary>The world's collectibles (#1444), or null when the program collects none of its tiles.</summary>
    public WorldCollectibles? Collectibles { get; init; }

    /// <summary>The tiles SetTile may draw in the world (#1502), or null when it draws none of them.</summary>
    public WorldTileChanges? TileChanges { get; init; }

    /// <summary>
    /// Whether a cell SetTile changes may show another palette than before (#3709): the world's cells and the tiles
    /// SetTile draws take more than one background palette, so a change writes its cell's attribute.
    /// </summary>
    public bool ChangesCellPalettes => TileChanges is not null && TileChangePalettes.Length > 1;

    private byte[] TileChangePalettes =>
        LoweredWorld.WorldPaletteSlots.Concat(LoweredWorld.SetTilePaletteSlots.Values).Distinct().Order().ToArray();

    /// <summary>
    /// Whether a collected cell may show another palette than before (#4002): a kind's replacement tile is drawn with
    /// another background palette than one of its collectibles, so a collect writes its cell's attribute.
    /// </summary>
    public bool CollectsCellPalettes => Recolored is not null;

    private WorldCollectibleRecolor? Recolored =>
        Collectibles is { } collectibles ? WorldCollectibleReplacements.Recolored(collectibles, TileAt, PaletteAt) : null;

    /// <summary>
    /// The background palette the NES shows at an 8x8 <paramref name="column"/> and <paramref name="row"/>: its 16x16
    /// quadrant's, as the one attribute heuristic gives it (<see cref="NesAttributePaletteVote"/>).
    /// </summary>
    public int PaletteAt(int column, int row) =>
        NesAttributePaletteVote.MostCommonSlot(
            column & ~1,
            row & ~1,
            (x, y) => NesBackgroundWorld.PaletteCellAtSourceTile(LoweredWorld, x, y, LoweredWorld.Height));

    // Why a cell whose palette changes, by SetTile or a collect, would not show its new one on the NES, or null when it
    // does: an attribute gives one palette to each 16x16 quadrant, which the world's `width` by `height` cells and its
    // rows from name-table row `bandRow` must be (#3709). Each reason ends with `remedy`.
    private static string? UnshownCellPalette(int width, int height, int bandRow, string remedy)
    {
        const string grid = "a NES attribute gives one palette to each 16x16 quadrant of the screen, and";
        return (width, height) != (2, 2)
            ? $"{grid} the map's {width * 8}x{height * 8} cells lie off that grid, so draw the scene with tiles of 16x16 pixels, or {remedy}"
            : bandRow % 2 != 0
                ? $"{grid} the map's rows start on row {bandRow} of the name tables, off that grid, so start them on an even row (the map's retrosharpStreamY), or {remedy}"
                : null;
    }

    /// <summary>The world's table for tilemap_set and tilemap_fill (#2368), or null when the program places no tile.</summary>
    public SceneTileTable? Tiles => LoweredWorld.Tiles;

    /// <summary>
    /// The world's 8x8 tile at an 8x8 <paramref name="column"/> and <paramref name="row"/>, which Scene.Collect reads its
    /// replacement tiles through (<see cref="WorldCollectibleReplacements.Of"/>).
    /// </summary>
    public int TileAt(int column, int row) => LoweredWorld.WorldTileIds[row * LoweredWorld.Width + column];

    /// <summary>
    /// Rejects a world, named <paramref name="name"/>, whose tiles change that the NES does not redraw: one whose tile
    /// animation rewrites cells, and one drawn with more than one background palette whose changed cells would not show
    /// their tile's palette (#3709): a cell off the 16x16 grid of the attributes, whose rows start at name-table row
    /// <paramref name="bandRow"/>. That error stands at the call that first draws a tile of the world, by the program's
    /// SetTile <paramref name="names"/>.
    /// </summary>
    public void RequireRedrawnTileChanges(string name, IReadOnlyList<WorldSetTileName> names, int bandRow)
    {
        var firstTileIndex = -1;
        if (TileChanges is { } tileChanges)
        {
            for (var index = 0; index < tileChanges.Tiles.Count; index++)
            {
                if (tileChanges.Tiles[index] is not null)
                {
                    firstTileIndex = index;
                    break;
                }
            }
        }

        var firstUse = firstTileIndex >= 0 ? names[firstTileIndex].Use : names.FirstOrDefault()?.Use ?? default;
        if (Animations.RewritesTiles)
        {
            throw WorldTileChanges.Undrawn(
                name,
                "whose background tile animation the NES runs by rewriting the animated cells, which would draw over a changed cell; change tiles in a scene without tile animation, or with an animation the NES runs by switching CHR banks",
                firstUse);
        }

        var slots = TileChangePalettes;
        if (slots.Length <= 1 || TileChanges is not { } changes)
        {
            return;
        }

        var reason = UnshownCellPalette(changes.CellWidth, changes.CellHeight, bandRow, "draw the scene with one background palette");
        if (reason is null)
        {
            return;
        }

        throw Diagnostics.Error(
            names[firstTileIndex].Use,
            DiagnosticCodes.SdkOperationTarget,
            $"{WorldTileChanges.Call} draws '{changes.Tiles[firstTileIndex]!.Name}' in Tiled map '{changes.Map}', which is drawn with background palettes {string.Join(" and ", slots)}; {reason}.");
    }

    /// <summary>
    /// Rejects collectibles, at the first Scene.Collect call in <paramref name="operations"/>, whose cell would not show
    /// its replacement's palette (#4002): a replacement drawn with another palette than its collectible where the cell is
    /// off the attribute grid, whose rows start at name-table row <paramref name="bandRow"/>.
    /// </summary>
    public void RequireRedrawnCollectibles(WorldCollectibles collectibles, int bandRow, IEnumerable<SdkTileChangeOperation> operations)
    {
        if (Recolored is not { } recolored
            || UnshownCellPalette(collectibles.CellWidth, collectibles.CellHeight, bandRow, "draw the replacement with the collectible's colors") is not { } reason)
        {
            return;
        }

        throw WorldCollectibles.UndrawnReplacement(
            recolored.Kind,
            $"is drawn with background palette {string.Join(" and ", recolored.Collectibles)}, and its replacement tile with palette {recolored.Replacement}; {reason}",
            WorldRedrawTarget.CollectCall(operations));
    }

    /// <summary>What the run time reads of this world, whose first row shows at name-table row <paramref name="bandRow"/>.</summary>
    public NesRuntimeMap ForRunTime(int bandRow) => new(
        SerializedBytes,
        LoweredWorld.Width,
        LoweredWorld.Height,
        LoweredWorld.StreamY,
        Pack.Descriptor.HardwareWidth,
        Pack.Descriptor.HardwareHeight,
        Animations,
        bandRow)
    {
        ChangesCellPalettes = ChangesCellPalettes,
        CollectsCellPalettes = CollectsCellPalettes,
    };

    /// <summary>
    /// The collectible cells of <paramref name="plan"/>'s runs in this world,
    /// or null when none of its animated cells is a collectible. A replacement that is itself animated is refused: the commit would draw it still where the
    /// world shows it moving.
    /// </summary>
    public NesAnimatedCollectibles? AnimatedCollectibles(NesTiledAnimationPlan plan)
    {
        if (!plan.RewritesTiles || Collectibles is not { } collectibles)
        {
            return null;
        }

        foreach (var kind in collectibles.Kinds)
        {
            if (AnimationPlacements.Any(placement => placement.SourceX == kind.ReplacementColumn && placement.SourceY == kind.ReplacementRow))
            {
                throw Diagnostics.Error(
                    collectibles.SceneLayerAt,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"Scene.Collect collects tile kind {kind.Kind} into a tile that Tiled animates; a NES cell is drawn with the replacement's first frame once collected, so give the replacement tile no animation.");
            }
        }

        // The replacement tiles as the Scene.Collect plan reads them from the same world, and the collectible the plan
        // finds under each cell of a run, its bit in the NES's collectible bits. The plan is built later, by the
        // lowering, from the camera; the activation's commit budget needs these cells first.
        var replacements = WorldCollectibleReplacements.Of(collectibles, TileAt);
        var runs = plan.Runs.Select(run => (IReadOnlyList<NesAnimatedCollectibleCell?>)Enumerable.Range(0, run.SubcellIndices.Count)
            .Select(offset => collectibles.CellAt(replacements, (run.HardwareX + offset) % plan.MapWidth, run.HardwareY) is { } cell
                ? new NesAnimatedCollectibleCell(cell.StateByte, cell.Mask, cell.ReplacementTile)
                : null)
            .ToArray()).ToArray();
        var animated = new NesAnimatedCollectibles(runs);
        return animated.Cells == 0 ? null : animated;
    }
}

// NES lowering of an imported Tiled map. It consumes the target-neutral
// RetroSharp.Sdk.Portable2D.Tiled.LogicalTiledMap (shared with the Game Boy path) and
// owns the NES specifics: decoding tileset images, generating and deduplicating
// 2bpp planar CHR tiles, and resolving per-tile NES palette slots. The shared
// source-to-hardware expansion walk and background-overlay lookup live in
// RetroSharp.Sdk.Portable2D.Tiled.TiledCellExpansion and
// LogicalTiledMapGeometry.BackgroundOverlayIndex; this stage supplies the
// per-cell resolver and writes its own 2-byte (tile, palette) cells. The current
// NES runtime streams horizontal worlds through a two-nametable 64-column
// buffer, and vertical camera programs
// use the shared four-screen background buffer plus row streaming when needed.
internal static class NesTiledWorldImporter
{
    // tileKinds are the program's tile kinds (LogicalTiledMapImporter.Load), or null to leave kinds out of the flags;
    // collectibleCodes are the codes of the kinds the program collects with Scene.Collect (#1444), and setTileNames
    // the names of the tiles it draws with SetTile (#1502); placedTiles are the tiles its tilemap_set and tilemap_fill
    // may place (#2368), which load after the map's own; noRoom is the error, given the room its tiles pass, for a map
    // whose tiles find no number left, where the tiles before the first are glyphs (#3292).
    public static NesTiledWorldPack CompileWorldPack(
        string path,
        int firstGeneratedTile,
        IReadOnlyList<string>? tileKinds = null,
        IReadOnlyCollection<int>? collectibleCodes = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        TilemapPlacedTiles? placedTiles = null,
        Func<string, Exception>? noRoom = null,
        IReadOnlyList<SdkLoadedFont>? hudFonts = null,
        bool repeatsHorizontally = false,
        int minimumPresentedWidth = NesHardwareGeometry.RingColumns / 2)
    {
        var logical = LogicalTiledMapImporter.Load(path, tileKinds);
        var pack = CompileWorldPack(logical, Path.GetFileName(path), firstGeneratedTile, placedTiles, noRoom, hudFonts, setTileNames, repeatsHorizontally, minimumPresentedWidth);
        if (setTileNames is { Count: > 0 })
        {
            pack = pack with { TileChanges = WorldTileChanges.Create(logical, Path.GetFileName(path), setTileNames, tileKinds, collectibleCodes) };
        }

        return tileKinds is null || collectibleCodes is null
            ? pack
            : pack with { Collectibles = WorldCollectibles.Create(logical, Path.GetFileName(path), tileKinds, collectibleCodes) };
    }

    // Also lowers a logical map composed in memory, such as a Scene.Strip, which places no tileset tile.
    public static NesTiledWorldPack CompileWorldPack(
        LogicalTiledMap logical,
        string displayName,
        int firstGeneratedTile,
        TilemapPlacedTiles? placedTiles = null,
        Func<string, Exception>? noRoom = null,
        IReadOnlyList<SdkLoadedFont>? hudFonts = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        bool repeatsHorizontally = false,
        int minimumPresentedWidth = NesHardwareGeometry.RingColumns / 2)
    {
        var plan = TiledWorldPackPlan.Create(logical);
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical, WorldTileChanges.Gids(logical, displayName, setTileNames));

        // Preserve the current palette plan plus first-encounter CHR dedup order,
        // then remap those target results into lexicographic WorldPack visual IDs.
        var lowering = Lower(logical, displayName, plan, animationPlan, firstGeneratedTile, placedTiles ?? TilemapPlacedTiles.None, hudFonts ?? [], noRoom, setTileNames, repeatsHorizontally, minimumPresentedWidth);
        var lowered = lowering.World;
        var metatileCells = checked(plan.MetatileWidth * plan.MetatileHeight);
        const int targetCellStride = 2;
        var expansions = new byte[checked(plan.VisualMetatiles.Count * metatileCells * targetCellStride)];
        var representatives = plan.FindVisualRepresentatives();
        for (var visualId = 0; visualId < representatives.Length; visualId++)
        {
            var sourceIndex = representatives[visualId];
            var sourceX = sourceIndex % plan.SourceWidth;
            var sourceY = sourceIndex / plan.SourceWidth;
            TiledCellExpansion.ForEachSubcell(sourceX, sourceY, plan.MetatileWidth, plan.MetatileHeight, lowered.Width, (subcellIndex, _, _, targetIndex) =>
            {
                var expansionOffset = (visualId * metatileCells + subcellIndex) * targetCellStride;
                expansions[expansionOffset] = checked((byte)lowered.WorldTileIds[targetIndex]);
                expansions[expansionOffset + 1] = checked((byte)(
                    lowered.WorldPaletteSlots[targetIndex] |
                    (lowered.WorldSourceTiles[targetIndex] << 2)));
            });
        }

        var compiled = plan.Build(expansions, targetCellStride, WorldPackRawPlanes.All);
        return new NesTiledWorldPack(
            compiled.Pack,
            compiled.SerializedBytes,
            lowered.GeneratedTileData,
            lowered.BackgroundPalette,
            lowered,
            lowering.Animations,
            animationPlan.Placements);
    }

    public static NesTiledWorld Load(string path, int firstGeneratedTile)
    {
        var logical = LogicalTiledMapImporter.Load(path);
        var plan = TiledWorldPackPlan.Create(logical);
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical);
        return Lower(logical, Path.GetFileName(path), plan, animationPlan, firstGeneratedTile, TilemapPlacedTiles.None, []).World;
    }

    private static LoweredResult Lower(
        LogicalTiledMap logical,
        string displayName,
        TiledWorldPackPlan worldPackPlan,
        TiledBackgroundAnimationPlan animationPlan,
        int firstGeneratedTile,
        TilemapPlacedTiles placedTiles,
        IReadOnlyList<SdkLoadedFont> hudFonts,
        Func<string, Exception>? noRoom = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        bool repeatsHorizontally = false,
        int minimumPresentedWidth = NesHardwareGeometry.RingColumns / 2)
    {
        var geometry = logical.Geometry;

        var tilesets = logical.Tilesets.Select(tileset => new NesTileset(new TiledTilesetCells(tileset, "nes"))).ToArray();
        var setTileGids = WorldTileChanges.Gids(logical, displayName, setTileNames);
        var palettePlan = NesBackgroundPalettePlan.Derive(logical, animationPlan, tilesets, displayName, placedTiles.Gids(logical).Concat(setTileGids), hudFonts);
        var resolver = new NesTileResolver(tilesets, palettePlan, firstGeneratedTile, logical.WorldLayerAt, noRoom);

        var expandedWidth = geometry.Width;
        var tileScaleX = geometry.TileScaleX;
        var tileScaleY = geometry.TileScaleY;

        var backgroundTiles = logical.BackgroundGids is null
            ? null
            : GenerateBackgroundTiles(logical, animationPlan, geometry, displayName, resolver);

        var worldTileIds = new int[expandedWidth * geometry.Height];
        var worldPaletteSlots = new byte[expandedWidth * geometry.Height];
        var worldSourceTiles = new byte[expandedWidth * geometry.Height];
        for (var y = 0; y < geometry.WorldHeight; y++)
        {
            var sourceY = geometry.WorldY + y;
            for (var x = 0; x < geometry.SourceWidth; x++)
            {
                var sourceIndex = sourceY * geometry.SourceWidth + x;
                var context = $"{displayName} scene layer tile ({x}, {sourceY})";
                var cleanGid = LogicalTileset.CleanTiledGid(logical.WorldGids[sourceIndex]);
                var initialGid = animationPlan.InitialVisualGid(logical, logical.WorldGids[sourceIndex]);
                var sourceTiles = resolver.TilesFromTiledGid(initialGid, tileScaleX, tileScaleY, context);

                TiledCellExpansion.ForEachSubcell(x, y, tileScaleX, tileScaleY, expandedWidth, (subcellIndex, targetX, targetY, targetIndex) =>
                {
                    var tileId = sourceTiles.TileIds[subcellIndex];
                    var paletteSlot = sourceTiles.PaletteSlots[subcellIndex];
                    var fromWorldLayer = cleanGid != 0 && tileId != 0;
                    if (tileId == 0 && backgroundTiles is not null)
                    {
                        var backgroundIndex = geometry.BackgroundOverlayIndex(targetX, targetY);
                        if (backgroundIndex >= 0)
                        {
                            tileId = backgroundTiles.TileIds[backgroundIndex];
                            paletteSlot = backgroundTiles.PaletteSlots[backgroundIndex];
                            fromWorldLayer = false;
                        }
                    }

                    worldTileIds[targetIndex] = tileId;
                    worldPaletteSlots[targetIndex] = paletteSlot;
                    worldSourceTiles[targetIndex] = fromWorldLayer ? (byte)1 : (byte)0;
                });
            }
        }

        // The tiles tilemap_set and tilemap_fill may place, then those SetTile draws, take tiles after the map's own.
        var room = $"the {256 - firstGeneratedTile} background tiles of the NES";
        IReadOnlyList<int>? TilesFor(uint gid) =>
            resolver.PlacedTileIds(animationPlan.InitialVisualGid(logical, gid), geometry.TileScaleX, geometry.TileScaleY, $"{displayName} tile gid {gid}");
        var placed = placedTiles.TableFor(logical, displayName, room, TilesFor);
        var setTilePictures = WorldTileChanges.Pictures(logical, displayName, setTileNames, room, TilesFor);
        var animations = CompileAnimations(logical, worldPackPlan, animationPlan, resolver, displayName, repeatsHorizontally, minimumPresentedWidth);
        string AnimatedTile(int id) =>
            $"tile {animationPlan.Definitions[id].RootLocalTileId} of tileset '{logical.Tilesets[animationPlan.Definitions[id].TilesetIndex].Name}'";

        // The CHR banks animate a tile SetTile draws wherever it shows; rewriting the animated cells would leave it still.
        if (animations.MaximumVisibleTileWrites > NesTarget.Capabilities.MaxBackgroundTileWritesPerFrame
            || setTileGids.Any(gid => animationPlan.AnimationIdOf(logical, gid) is not null))
        {
            animations = BankDenseAnimations(animations, animationPlan.Placements, resolver.GeneratedTileData, firstGeneratedTile,
                worldTileIds, geometry.Width, displayName, logical.MapAt, noRoom,
                $"{placedTiles.Cost}{WorldTileChanges.Cost(logical, displayName, setTileNames)}", AnimatedTile);

            // An animated tile SetTile draws shows its root's fixed tiles, which the CHR banks animate, as its cells do.
            var anchors = BankedAnchors(animations);
            setTilePictures = setTilePictures.ToDictionary(
                picture => picture.Key,
                picture => animationPlan.AnimationIdOf(logical, picture.Key) is { } id
                    ? Enumerable.Range(anchors[id], picture.Value.Count).ToArray()
                    : picture.Value);
        }
        var warnings = new[]
        {
            palettePlan.Warning,
            palettePlan.HudWarning,
            MixedAttributeQuadrantWarning(displayName, geometry.Width, geometry.Height, worldTileIds, worldPaletteSlots),
        }.OfType<string>().ToArray();
        var world = new NesTiledWorld(
            geometry.Width,
            geometry.Height,
            geometry.StreamY,
            geometry.BackgroundWidth,
            geometry.BackgroundHeight,
            geometry.BackgroundOffsetY,
            backgroundTiles?.TileIds,
            backgroundTiles?.PaletteSlots,
            worldTileIds,
            worldPaletteSlots,
            worldSourceTiles,
            logical.WorldFlags,
            resolver.GeneratedTileData,
            palettePlan.PaletteRam)
        {
            PaletteWarning = warnings.Length == 0 ? null : string.Join(" ", warnings),
            Tiles = placed,
            SetTilePictures = setTilePictures,
            SetTilePaletteSlots = setTileGids.Distinct().ToDictionary(gid => gid, gid => (byte)palettePlan.AssignmentFor(animationPlan.InitialVisualGid(logical, gid)).Slot),
        };
        return new LoweredResult(world, animations);
    }

    private static string? MixedAttributeQuadrantWarning(
        string displayName,
        int width,
        int height,
        IReadOnlyList<int> tileIds,
        IReadOnlyList<byte> paletteSlots)
    {
        var conflicts = 0;
        var firstX = 0;
        var firstY = 0;
        for (var y = 0; y < height; y += 2)
        {
            for (var x = 0; x < width; x += 2)
            {
                var slots = new HashSet<byte>();
                for (var dy = 0; dy < 2 && y + dy < height; dy++)
                {
                    for (var dx = 0; dx < 2 && x + dx < width; dx++)
                    {
                        var index = (y + dy) * width + x + dx;
                        if (tileIds[index] != 0) slots.Add(paletteSlots[index]);
                    }
                }
                if (slots.Count <= 1) continue;
                if (conflicts == 0) (firstX, firstY) = (x, y);
                conflicts++;
            }
        }

        return conflicts == 0
            ? null
            : $"NES image-backed scene '{displayName}' has {conflicts} 2x2 attribute quadrants with mixed derived palette slots (first at tile {firstX},{firstY}); hardware displays one palette per quadrant, so author a .nes.png variant for exact colors.";
    }

    private static ResolvedTiles GenerateBackgroundTiles(
        LogicalTiledMap logical,
        TiledBackgroundAnimationPlan animationPlan,
        LogicalTiledMapGeometry geometry,
        string displayName,
        NesTileResolver resolver)
    {
        var width = geometry.SourceWidth;
        var height = geometry.SourceHeight;
        var tileScaleX = geometry.TileScaleX;
        var tileScaleY = geometry.TileScaleY;
        var expandedWidth = geometry.BackgroundWidth;
        var tiles = new int[expandedWidth * geometry.BackgroundHeight];
        var paletteSlots = new byte[expandedWidth * geometry.BackgroundHeight];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = y * width + x;
                var context = $"{displayName} background layer tile ({x}, {y})";
                var initialGid = animationPlan.InitialVisualGid(logical, logical.BackgroundGids![sourceIndex]);
                var sourceTiles = resolver.TilesFromTiledGid(initialGid, tileScaleX, tileScaleY, context);
                TiledCellExpansion.ForEachSubcell(x, y, tileScaleX, tileScaleY, expandedWidth, (subcellIndex, _, _, targetIndex) =>
                {
                    tiles[targetIndex] = sourceTiles.TileIds[subcellIndex];
                    paletteSlots[targetIndex] = sourceTiles.PaletteSlots[subcellIndex];
                });
            }
        }

        return new ResolvedTiles(tiles, paletteSlots);
    }

    private static NesTiledAnimationPlan CompileAnimations(
        LogicalTiledMap logical,
        TiledWorldPackPlan worldPackPlan,
        TiledBackgroundAnimationPlan source,
        NesTileResolver resolver,
        string displayName,
        bool repeatsHorizontally,
        int minimumPresentedWidth)
    {
        var geometry = logical.Geometry;
        var definitions = source.Definitions.Select(definition =>
        {
            var tableLength = checked(definition.Frames.Count * geometry.TileScaleX * geometry.TileScaleY);
            if (tableLength > 256)
            {
                throw Diagnostics.Error(
                    logical.MapAt,
                    DiagnosticCodes.ResourceLimitExceeded,
                    $"Tiled map '{displayName}' animation {definition.Id} requires {tableLength} NES frame-table entries, exceeding the v1 indexed-table limit of 256.");
            }

            var tileset = logical.Tilesets[definition.TilesetIndex];
            var visualIds = worldPackPlan.VisualMetatiles
                .Select((metatile, visualId) => (visualId, animationId: source.AnimationIdFor(metatile)))
                .Where(item => item.animationId == definition.Id)
                .Select(item => item.visualId)
                .ToArray();
            var resolvedFrames = definition.Frames.Select(frame =>
            {
                var gid = checked((uint)(tileset.FirstGid + frame.LocalTileId));
                var resolved = resolver.TilesFromTiledGid(
                    gid,
                    geometry.TileScaleX,
                    geometry.TileScaleY,
                    $"{displayName} animation {definition.Id} frame tile {frame.LocalTileId}");
                return (Frame: frame, Resolved: resolved);
            }).ToArray();
            var paletteSlots = resolvedFrames
                .SelectMany(item => item.Resolved.PaletteSlots)
                .Distinct()
                .ToArray();
            if (paletteSlots.Length != 1)
            {
                throw Diagnostics.Error(
                    logical.MapAt,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"Tiled map '{displayName}' animation {definition.Id} frames must all use the same NES background palette slot; resolved slots were {string.Join(", ", paletteSlots)}.");
            }

            var frames = resolvedFrames.Select(item => new NesTiledAnimationFrame(
                item.Frame.DurationTicks,
                item.Resolved.TileIds.Select(tileId => checked((byte)tileId)).ToArray())).ToArray();
            return new NesTiledAnimationDefinition(definition.Id, visualIds, paletteSlots[0], frames);
        }).ToArray();
        // A scene that does not declare Scene.RepeatHorizontally shows once, so a cell of its own shows once too; a
        // cell of its background layer repeats across the screen with that layer (#3522, #3902).
        bool Repeats(TiledAnimationPlacement placement) =>
            repeatsHorizontally || placement.OfBackgroundLayer;
        var presentedWidth = Math.Max(geometry.Width, minimumPresentedWidth);
        var repeatsInRing = repeatsHorizontally
                            && minimumPresentedWidth == NesHardwareGeometry.RingColumns
                            && presentedWidth == NesHardwareGeometry.RingColumns
                            && NesHardwareGeometry.RingColumns % geometry.Width == 0;
        var maxRunLength = repeatsHorizontally && !repeatsInRing && geometry.Width < NesHardwareGeometry.RingColumns
            ? Math.Max(1, geometry.Width - NesTarget.Capabilities.ScreenTiles.Width)
            : NesTarget.Capabilities.ScreenTiles.Width;
        var runs = BuildAnimationRuns(
            source.Placements,
            geometry.TileScaleX,
            geometry.TileScaleY,
            geometry.Width,
            presentedWidth,
            Repeats,
            maxRunLength);
        var maximumVisibleWrites = MaximumVisibleRunCells(
            runs,
            presentedWidth,
            geometry.Height,
            geometry.StreamY,
            NesTarget.Capabilities.ScreenTiles.Width,
            NesTarget.Capabilities.ScreenTiles.Height,
            repeatsInRing);
        return new NesTiledAnimationPlan(
            geometry.Width,
            geometry.Height,
            geometry.StreamY,
            geometry.TileScaleX,
            geometry.TileScaleY,
            definitions,
            runs,
            maximumVisibleWrites)
        {
            PresentedWidth = presentedWidth,
            RepeatsInRing = repeatsInRing,
            RepeatsHorizontally = repeatsHorizontally,
        };
    }

    // One spare 1 KiB background slot holds fixed tile IDs for every animated
    // root. Its physical page changes; the nametable and WorldPack do not.
    private const int FirstBankedAnchor = 192;

    // The first fixed tile of each animated root in that slot, by animation id, the roots one after another.
    private static Dictionary<int, int> BankedAnchors(NesTiledAnimationPlan plan)
    {
        var anchors = new Dictionary<int, int>();
        var nextAnchor = FirstBankedAnchor;
        foreach (var definition in plan.Definitions)
        {
            anchors.Add(definition.Id, nextAnchor);
            nextAnchor += definition.Frames[0].TileIds.Length;
        }

        return anchors;
    }

    private static NesTiledAnimationPlan BankDenseAnimations(
        NesTiledAnimationPlan plan,
        IReadOnlyList<TiledAnimationPlacement> placements,
        byte[] generatedTiles,
        int firstGeneratedTile,
        int[] worldTileIds,
        int worldWidth,
        string displayName,
        SourceSpan mapAt,
        Func<string, Exception>? noRoom,
        string cost,
        Func<int, string> animation)
    {
        const int firstAnchor = FirstBankedAnchor;
        var staticTileEnd = firstGeneratedTile + generatedTiles.Length / 16;
        if (staticTileEnd > firstAnchor && noRoom is not null)
        {
            throw noRoom($"the {firstAnchor - NesBackgroundPatternTable.FirstTile} background tiles the NES numbers for a scene that animates through CHR banks");
        }

        var anchorCount = plan.Definitions.Sum(definition => definition.Frames[0].TileIds.Length);
        long combinations = 1;
        foreach (var definition in plan.Definitions)
        {
            combinations *= definition.Frames.Count;
        }

        if (staticTileEnd > firstAnchor)
        {
            throw Diagnostics.Error(
                mapAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{displayName}' needs more than the {firstAnchor - NesBackgroundPatternTable.FirstTile} background tiles the NES numbers for a scene that animates through CHR banks.{cost}");
        }

        if (plan.Definitions.FirstOrDefault(definition => !int.IsPow2(definition.Frames.Count)) is { } uneven)
        {
            var more = System.Numerics.BitOperations.RoundUpToPowerOf2((uint)uneven.Frames.Count);
            throw Diagnostics.Error(
                mapAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{displayName}' animates {animation(uneven.Id)} through {uneven.Frames.Count} frames; the NES animates a scene through CHR banks with a power of two of frames to a tile, so give the animation {more / 2} or {more} frames.");
        }

        if (anchorCount > 64 || combinations > 248 || placements.Any(placement => placement.SourceY < 0))
        {
            throw Diagnostics.Error(
                mapAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{displayName}' exposes {plan.MaximumVisibleTileWrites} animated NES background cells; its CHR patterns or frame combinations cannot fit the MMC3 banked-animation profile.");
        }

        var anchors = BankedAnchors(plan);

        foreach (var placement in placements)
        {
            var first = anchors[placement.AnimationId];
            var initialFrame = plan.Definitions[placement.AnimationId].Frames[0];
            for (var subY = 0; subY < plan.MetatileHeight; subY++)
            for (var subX = 0; subX < plan.MetatileWidth; subX++)
            {
                var index = (placement.SourceY * plan.MetatileHeight + subY) * worldWidth
                            + placement.SourceX * plan.MetatileWidth + subX;
                var subcell = subY * plan.MetatileWidth + subX;
                if (worldTileIds[index] != initialFrame.TileIds[subcell])
                {
                    throw Diagnostics.Error(
                        mapAt,
                        DiagnosticCodes.ResourceContentInvalid,
                        $"Tiled map '{displayName}' cannot bank dense NES animation over a background overlay at ({placement.SourceX},{placement.SourceY}); an animated transparent subcell exposes the underlying background.");
                }
                worldTileIds[index] = first + subcell;
            }
        }

        // One page for each combination of frames the timers show: they restart and tick together, so the frames
        // shown are a function of the ticks since the restart, and a lap of the timeline reaches only some of the
        // combinations when their frames change together (#2268). The pages keep the order of their combinations.
        var timing = SdkTileAnimationPlan.Create("nes", plan.Definitions.Select(definition => definition.Frames.Select(frame => frame.DurationTicks)));
        var stored = (timing.ShownFrames(MaximumTimelineSwitches)?.Select(frames => Combination(plan, frames))
                      ?? Enumerable.Range(0, (int)combinations))
            .Distinct()
            .Order()
            .ToArray();
        var pagesByCombination = new byte[combinations];
        for (var page = 0; page < stored.Length; page++)
        {
            pagesByCombination[stored[page]] = (byte)page;
        }

        var pages = new byte[checked(stored.Length * 1_024)];
        for (var page = 0; page < stored.Length; page++)
        {
            var remaining = stored[page];
            for (var definitionIndex = plan.Definitions.Count - 1; definitionIndex >= 0; definitionIndex--)
            {
                var definition = plan.Definitions[definitionIndex];
                var frame = definition.Frames[remaining % definition.Frames.Count];
                remaining /= definition.Frames.Count;
                var first = anchors[definition.Id];
                for (var subcell = 0; subcell < frame.TileIds.Length; subcell++)
                {
                    var tileId = frame.TileIds[subcell];
                    if (tileId == 0) continue;
                    var source = (tileId - firstGeneratedTile) * 16;
                    Buffer.BlockCopy(generatedTiles, source, pages,
                        page * 1_024 + (first - firstAnchor + subcell) * 16, 16);
                }
            }
        }

        return plan with { BankedChrPages = pages, BankedPagesByCombination = pagesByCombination };
    }

    // The switches of frame a lap of a dense animation's timeline may take before every combination counts as shown.
    private const int MaximumTimelineSwitches = 1 << 16;

    // The index of a combination of frames, definition 0's frame the most significant digit.
    private static int Combination(NesTiledAnimationPlan plan, IReadOnlyList<int> frames) =>
        plan.Definitions.Select((definition, index) => (definition.Frames.Count, Frame: frames[index]))
            .Aggregate(0, (combination, digit) => (combination * digit.Count) + digit.Frame);

    private static IReadOnlyList<NesTiledAnimationRun> BuildAnimationRuns(
        IReadOnlyList<TiledAnimationPlacement> placements,
        int metatileWidth,
        int metatileHeight,
        int authoredWidth,
        int presentedWidth,
        Func<TiledAnimationPlacement, bool> repeats,
        int maxRunLength = 32)
    {
        var cells = placements
            .SelectMany(placement =>
                from subY in Enumerable.Range(0, metatileHeight)
                from subX in Enumerable.Range(0, metatileWidth)
                let authoredX = placement.SourceX * metatileWidth + subX
                from aliasX in HorizontalAliases(authoredX, authoredWidth, repeats(placement) ? presentedWidth : authoredWidth)
                select new
                {
                    placement.AnimationId,
                    X = aliasX,
                    Y = placement.SourceY * metatileHeight + subY,
                    Subcell = subY * metatileWidth + subX,
                    ShowsOnce = !repeats(placement),
                })
            .OrderBy(cell => cell.AnimationId)
            .ThenBy(cell => cell.Y)
            .ThenBy(cell => cell.X)
            .ToArray();
        var runs = new List<NesTiledAnimationRun>();
        // A cell that shows once and one that repeats never share a run: the image may show the first from its start.
        foreach (var row in cells.GroupBy(cell => (cell.AnimationId, cell.Y, cell.ShowsOnce)))
        {
            var startX = -1;
            var previousX = -2;
            var subcells = new List<int>();
            foreach (var cell in row)
            {
                if (subcells.Count != 0
                    && (cell.X != previousX + 1 || cell.X / 32 != previousX / 32 || subcells.Count >= maxRunLength))
                {
                    Close();
                }

                if (subcells.Count == 0)
                {
                    startX = cell.X;
                }

                subcells.Add(cell.Subcell);
                previousX = cell.X;
            }

            if (subcells.Count != 0)
            {
                Close();
            }

            // Ends the run the subcells gather, from startX.
            void Close()
            {
                runs.Add(new NesTiledAnimationRun(row.Key.AnimationId, startX, row.Key.Y, subcells.ToArray()) { ShowsOnce = row.Key.ShowsOnce });
                subcells.Clear();
            }
        }

        return runs;
    }

    private static IEnumerable<int> HorizontalAliases(int authoredX, int authoredWidth, int presentedWidth)
    {
        for (var x = authoredX; x < presentedWidth; x += authoredWidth)
        {
            yield return x;
        }
    }

    private static int MaximumVisibleRunCells(
        IReadOnlyList<NesTiledAnimationRun> runs,
        int presentedWidth,
        int mapHeight,
        int streamY,
        int screenWidth,
        int screenHeight,
        bool repeatsInRing)
    {
        if (runs.Count == 0)
        {
            return 0;
        }

        var visualTop = -Math.Max(0, streamY);
        var visualHeight = checked(mapHeight - visualTop);
        var occupied = new int[checked(presentedWidth * visualHeight)];
        foreach (var run in runs)
        {
            if (run.HardwareY < visualTop || run.HardwareY >= mapHeight)
            {
                continue;
            }

            for (var offset = 0; offset < run.SubcellIndices.Count; offset++)
            {
                occupied[(run.HardwareY - visualTop) * presentedWidth + run.HardwareX + offset] = 1;
            }
        }

        var prefixWidth = presentedWidth + 1;
        var prefix = new int[checked(prefixWidth * (visualHeight + 1))];
        for (var y = 0; y < visualHeight; y++)
        {
            var rowTotal = 0;
            for (var x = 0; x < presentedWidth; x++)
            {
                rowTotal += occupied[y * presentedWidth + x];
                prefix[(y + 1) * prefixWidth + x + 1] = prefix[y * prefixWidth + x + 1] + rowTotal;
            }
        }

        var viewportWidth = MaximumFineScrolledCellSpan(presentedWidth, screenWidth);
        var viewportHeight = MaximumFineScrolledCellSpan(visualHeight, screenHeight);
        var maximum = 0;
        var maxLeft = repeatsInRing ? presentedWidth - 1 : presentedWidth - viewportWidth;
        for (var top = 0; top <= visualHeight - viewportHeight; top++)
        {
            var bottom = top + viewportHeight;
            for (var left = 0; left <= maxLeft; left++)
            {
                var right = left + viewportWidth;
                var count = right <= presentedWidth
                    ? RectSum(left, right)
                    : RectSum(left, presentedWidth) + RectSum(0, right - presentedWidth);
                maximum = Math.Max(maximum, count);
            }

            int RectSum(int x0, int x1) =>
                prefix[bottom * prefixWidth + x1]
                - prefix[top * prefixWidth + x1]
                - prefix[bottom * prefixWidth + x0]
                + prefix[top * prefixWidth + x0];
        }

        return maximum;
    }

    private static int MaximumFineScrolledCellSpan(int domainCells, int alignedViewportCells) =>
        domainCells > alignedViewportCells
            ? checked(alignedViewportCells + 1)
            : domainCells;

    private sealed record LoweredResult(NesTiledWorld World, NesTiledAnimationPlan Animations);

    private sealed record ResolvedTiles(int[] TileIds, byte[] PaletteSlots);

    // Encodes a canonical 8x8 four-tone pattern into the NES 2bpp planar tile
    // layout (bit plane 0 in bytes 0..7, bit plane 1 in bytes 8..15).
    internal static byte[] EncodeNesTile(byte[] pattern)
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

            tile[row] = (byte)plane0;
            tile[row + 8] = (byte)plane1;
        }

        return tile;
    }

    private sealed class NesBackgroundPalettePlan
    {
        private readonly Dictionary<uint, TilePaletteAssignment> assignments;
        private readonly TilePaletteAssignment fallbackAssignment;

        private NesBackgroundPalettePlan(byte[] paletteRam, Dictionary<uint, TilePaletteAssignment> assignments, TilePaletteAssignment fallbackAssignment)
        {
            PaletteRam = paletteRam;
            this.assignments = assignments;
            this.fallbackAssignment = fallbackAssignment;
        }

        public byte[] PaletteRam { get; }

        public string? Warning { get; private init; }

        // The shades the scene merged to keep the HUD's colors (#3478).
        public string? HudWarning { get; private init; }

        public TilePaletteAssignment AssignmentFor(uint cleanGid)
        {
            return assignments.TryGetValue(cleanGid, out var assignment)
                ? assignment
                : fallbackAssignment;
        }

        // NES projection of the neutral palette plan (ADR 0005): four background palettes of three
        // colors that share entry 0, using the shared perceptual rule and NES master palette.
        private static readonly PalettePlanProfile Profile = PalettePlanProfile.From(
            NesTarget.Capabilities.Color,
            NesPalette.HardwarePalette) with
        {
            CountDistinctRgbColors = true,
        };

        private const string FallbackSetId = "fallback";

        private const string HudSetId = "hud";

        // drawnGids, the tiles tilemap_set and tilemap_fill may place and those SetTile draws, weigh as one placement each
        // beside the map's, and the frames of animations, those of the scene's plan. hudFonts, those whose prints the
        // HUD's split shows (#3478), keep their colors in palette 0, which its cells show.
        public static NesBackgroundPalettePlan Derive(LogicalTiledMap logical, TiledBackgroundAnimationPlan animations, IReadOnlyList<NesTileset> tilesets, string displayName, IEnumerable<uint> drawnGids, IReadOnlyList<SdkLoadedFont> hudFonts)
        {
            var placementWeights = logical.PlacementWeights(animations);
            foreach (var gid in drawnGids)
            {
                placementWeights.TryAdd(gid, 1);
            }

            var profiles = new Dictionary<uint, Dictionary<int, ColorCount>>();
            foreach (var cleanGid in placementWeights.Keys)
            {
                profiles.Add(cleanGid, CountTileColors(tilesets, cleanGid, $"{displayName} palette tile gid {cleanGid}"));
            }

            if (profiles.Values.All(profile => profile.Count == 0) && logical.BackgroundColor is null)
            {
                // A world without opaque art keeps the default gray palettes; every pixel is entry 0.
                return new NesBackgroundPalettePlan(
                    [0x30, 0x10, 0x00, 0x0F, 0x30, 0x10, 0x00, 0x0F, 0x30, 0x10, 0x00, 0x0F, 0x30, 0x10, 0x00, 0x0F],
                    [],
                    new TilePaletteAssignment(0, _ => 0));
            }

            PaletteRgb? forcedUniversal = logical.BackgroundColor is { } backgroundColor
                ? new PaletteRgb(backgroundColor.R, backgroundColor.G, backgroundColor.B)
                : null;
            // Every frame of one NES background animation renders under the same static attribute slot,
            // so group animated frames into one PaletteColorSet (connected components if animations share a frame).
            var groupRoot = GroupAnimationFrameGids(profiles.Keys, logical, animations);
            var animationsBySetId = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var definition in animations.Definitions)
            {
                var tileset = logical.Tilesets[definition.TilesetIndex];
                var groupIds = definition.Frames
                    .Select(frame => checked((uint)(tileset.FirstGid + frame.LocalTileId)))
                    .Where(groupRoot.ContainsKey)
                    .Select(gid => SetId(groupRoot[gid]))
                    .Distinct(StringComparer.Ordinal);
                foreach (var id in groupIds)
                {
                    if (!animationsBySetId.TryGetValue(id, out var ids))
                    {
                        ids = [];
                        animationsBySetId.Add(id, ids);
                    }

                    ids.Add(definition.Id);
                }
            }

            var sets = profiles.Keys
                .GroupBy(gid => groupRoot[gid])
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    var gids = group.Order().ToArray();
                    if (gids.Length == 1)
                    {
                        var gid = gids[0];
                        return new PaletteColorSet(
                            SetId(gid),
                            PaletteKind.Background,
                            profiles[gid].Values.ToDictionary(count => Rgb(count.Color), count => count.Count),
                            placementWeights[gid]);
                    }

                    var combined = new Dictionary<PaletteRgb, int>();
                    foreach (var gid in gids)
                    {
                        var weight = placementWeights[gid];
                        foreach (var count in profiles[gid].Values)
                        {
                            var rgb = Rgb(count.Color);
                            var weighted = checked(count.Count * weight);
                            combined[rgb] = combined.TryGetValue(rgb, out var existing)
                                ? checked(existing + weighted)
                                : weighted;
                        }
                    }

                    return new PaletteColorSet(SetId(group.Key), PaletteKind.Background, combined);
                })
                // Gids outside the placements, which no current path resolves, use palette 0 like an
                // all-universal tile.
                .Append(new PaletteColorSet(FallbackSetId, PaletteKind.Background, new Dictionary<PaletteRgb, int>()))
                .ToArray();
            // The plan of the scene's art alone, which its own warnings and error judge, and the one that keeps the HUD's
            // colors in palette 0 (#3478), which the split shows: the merges the first does not make are the HUD's cost.
            var cells = placementWeights.Keys
                .Where(gid => FindTileset(tilesets, gid, displayName).Image is not null)
                .ToDictionary(
                    gid => gid,
                    gid => FindTileset(tilesets, gid, displayName).Source.Cells(gid, logical.Geometry.TileScaleX, logical.Geometry.TileScaleY, $"{displayName} tile gid {gid}"));
            var contacts = TiledPaletteContacts.Of(logical, cells, forcedUniversal);
            var own = PalettePlan.Create(Profile, sets, forcedUniversal, contacts: contacts);
            var hudColors = hudFonts.SelectMany(font => font.OpaquePixels).GroupBy(color => color).ToDictionary(group => group.Key, group => group.Count());
            var plan = PalettePlan.Create(Profile, [.. sets, new PaletteColorSet(HudSetId, PaletteKind.Background, hudColors) { Palette = 0 }], forcedUniversal, contacts: contacts);

            var tilesetNames = string.Join(", ", tilesets.Select(tileset => $"'{tileset.Name}'"));
            var quantizedDiagnostics = own.Diagnostics
                .Where(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.SetColorsQuantized)
                .ToArray();
            var quantizedAnimations = quantizedDiagnostics
                .SelectMany(diagnostic => diagnostic.SetId is { } id && animationsBySetId.TryGetValue(id, out var ids) ? ids : [])
                .Distinct()
                .Order()
                .ToArray();
            var tilesQuantized = quantizedDiagnostics.Any(diagnostic => diagnostic.SetId is null || !animationsBySetId.ContainsKey(diagnostic.SetId));
            var anySetQuantized = quantizedDiagnostics.Length > 0;
            var palettesExceeded = own.Diagnostics.Any(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.PalettesExceeded);
            var packingAbandoned = own.Diagnostics.Any(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.PackingAbandoned);
            var usedTilesets = profiles.Keys
                .Select(cleanGid => FindTileset(tilesets, cleanGid, $"{displayName} palette tile gid {cleanGid}"))
                .Distinct()
                .ToArray();
            var allNesVariants = usedTilesets.Length > 0 && usedTilesets.All(tileset => tileset.IsNesVariant);
            if (palettesExceeded && !anySetQuantized && allNesVariants)
            {
                throw Diagnostics.Error(
                    logical.WorldLayerAt,
                    DiagnosticCodes.ResourceLimitExceeded,
                    $"NES image-backed scene '{displayName}' with tilesets {tilesetNames} needs more than four compatible background palette slots. Reduce colors or supply a .nes.png variant.");
            }

            var warning = tilesQuantized
                ? $"NES image-backed scene '{displayName}' with tilesets {tilesetNames} has tiles exceeding four colors per background palette; colors are quantized to four slots. Supply a .nes.png variant for exact art."
                : quantizedAnimations.Length > 0
                    ? $"NES image-backed scene '{displayName}' with tilesets {tilesetNames} has animation(s) {string.Join(", ", quantizedAnimations)} whose frames together exceed four colors for one background palette slot (including any static placement of those frame tiles); colors are quantized to four slots. Supply a .nes.png variant for exact art."
                    : palettesExceeded
                        ? $"NES image-backed scene '{displayName}' with tilesets {tilesetNames} needs more than four compatible background palette slots; colors are quantized to four slots. Supply a .nes.png variant for exact art."
                        : packingAbandoned
                            ? $"NES image-backed scene '{displayName}' with tilesets {tilesetNames} could not be packed into four background palette slots within the search budget; colors are quantized to four slots. Supply a .nes.png variant for exact art."
                            : null;
            var merges = Merges(plan, sets).Except(Merges(own, sets)).ToArray();
            var assignments = profiles.Keys.ToDictionary(cleanGid => cleanGid, cleanGid => Assignment(plan.AssignmentFor(SetId(groupRoot[cleanGid]))));
            return new NesBackgroundPalettePlan(BuildPaletteRam(plan), assignments, Assignment(plan.AssignmentFor(FallbackSetId)))
            {
                Warning = warning,
                HudWarning = merges.Length == 0
                    ? null
                    : $"NES image-backed scene '{displayName}' keeps the colors of {SdkGlyphTiles.Listed([.. hudFonts.Select(font => $"font '{font.Name}'")])}, which the HUD prints, in background palette 0, so its art shows {SdkGlyphTiles.Listed([.. merges.Select(merge => $"{merge.From} as {merge.Into}")])}; draw the scene in fewer colors, or supply a .nes.png variant of it.",
            };
        }

        private static string SetId(uint cleanGid) => cleanGid.ToString("D10");

        private static Dictionary<uint, uint> GroupAnimationFrameGids(
            IEnumerable<uint> gids,
            LogicalTiledMap logical,
            TiledBackgroundAnimationPlan animations)
        {
            var parent = gids.ToDictionary(gid => gid, gid => gid);
            uint Find(uint gid)
            {
                while (parent[gid] != gid)
                {
                    parent[gid] = parent[parent[gid]];
                    gid = parent[gid];
                }

                return gid;
            }

            void Union(uint left, uint right)
            {
                var rootLeft = Find(left);
                var rootRight = Find(right);
                if (rootLeft == rootRight)
                {
                    return;
                }

                if (rootLeft < rootRight)
                {
                    parent[rootRight] = rootLeft;
                }
                else
                {
                    parent[rootLeft] = rootRight;
                }
            }

            foreach (var definition in animations.Definitions)
            {
                var tileset = logical.Tilesets[definition.TilesetIndex];
                uint? previous = null;
                foreach (var frame in definition.Frames)
                {
                    var frameGid = checked((uint)(tileset.FirstGid + frame.LocalTileId));
                    if (!parent.ContainsKey(frameGid))
                    {
                        continue;
                    }

                    if (previous is { } prev)
                    {
                        Union(prev, frameGid);
                    }

                    previous = frameGid;
                }
            }

            return parent.Keys.ToDictionary(gid => gid, Find);
        }

        // The art colors of sets that show as another color of the plan, in the sets' order: the entry each takes holds
        // another identity.
        private static IEnumerable<(PaletteRgb From, PaletteRgb Into)> Merges(PalettePlan plan, IEnumerable<PaletteColorSet> sets) =>
            sets
                .SelectMany(set => set.Colors.Keys.Select(color => (From: color, Entry: plan.AssignmentFor(set.Id).EntryFor(color))))
                .Select(item => (item.From, Into: plan.Palettes[item.Entry.Palette].Entries[item.Entry.Entry]))
                .Where(item => item.Into is { } into && Profile.HardwarePalette.Identity(into) != Profile.HardwarePalette.Identity(item.From))
                .Select(item => (item.From, Into: item.Into!.Value))
                .Distinct();

        private static PaletteRgb Rgb(SourceColor color) => new(color.R, color.G, color.B);

        private static TilePaletteAssignment Assignment(PaletteSetAssignment assignment) =>
            new(assignment.Palettes[0], color => assignment.EntryFor(Rgb(color)).Entry);

        // Palette RAM: the shared color at each palette's entry 0, then the hardware colors chosen by
        // PalettePlan (including ramp separations); unused entries are black.
        private static byte[] BuildPaletteRam(PalettePlan plan)
        {
            var result = new byte[16];
            // Derive returned earlier when there is neither art nor a forced color, so a shared color exists.
            var universal = plan.Palettes[0].HardwareColors![0]
                            ?? throw new InternalCompilerError("The NES background plan has no shared background color.");
            var universalIndex = checked((byte)universal.Id);
            for (var slot = 0; slot < 4; slot++)
            {
                var hardware = plan.Palettes[slot].HardwareColors!;
                result[slot * 4] = universalIndex;
                for (var entry = 1; entry < 4; entry++)
                {
                    result[slot * 4 + entry] = hardware[entry] is { } color
                        ? checked((byte)color.Id)
                        : (byte)0x0F;
                }
            }

            return result;
        }

        private static Dictionary<int, ColorCount> CountTileColors(IReadOnlyList<NesTileset> tilesets, uint cleanGid, string context)
        {
            var tileset = FindTileset(tilesets, cleanGid, context);
            return tileset.CountColors(cleanGid, context);
        }

        private static NesTileset FindTileset(IReadOnlyList<NesTileset> tilesets, uint cleanGid, string context)
        {
            for (var i = tilesets.Count - 1; i >= 0; i--)
            {
                var tileset = tilesets[i];
                var gid = checked((int)cleanGid);
                if (gid >= tileset.FirstGid && gid < tileset.FirstGid + tileset.TileCount)
                {
                    return tileset;
                }
            }

            throw new InternalCompilerError($"Tile gid {cleanGid} of an imported Tiled map is outside every tileset.");
        }
    }

    // A tile's background palette slot and the entry each of its (averaged) colors uses.
    private sealed record TilePaletteAssignment(int Slot, Func<SourceColor, int> EntryOf);

    private sealed class NesTileResolver(IReadOnlyList<NesTileset> tilesets, NesBackgroundPalettePlan palettePlan, int firstGeneratedTile, SourceSpan worldLayerAt, Func<string, Exception>? noRoom)
    {
        private readonly GeneratedBackgroundTiles generatedTiles = new(firstGeneratedTile);

        public byte[] GeneratedTileData => generatedTiles.Data;

        public ResolvedTiles TilesFromTiledGid(uint gid, int tilesWide, int tilesHigh, string context)
        {
            if (tilesWide <= 0 || tilesHigh <= 0)
            {
                throw new InternalCompilerError($"{context} must expand to at least one NES tile.");
            }

            var cleanGid = LogicalTileset.CleanTiledGid(gid);
            if (cleanGid == 0)
            {
                return new ResolvedTiles(new int[tilesWide * tilesHigh], new byte[tilesWide * tilesHigh]);
            }

            var assignment = palettePlan.AssignmentFor(cleanGid);
            var tileIds = FindTileset(cleanGid, context).BuildNesTiles(cleanGid, tilesWide, tilesHigh, assignment, context)
                .Select(pattern => TileIdForPattern(pattern, context))
                .ToArray();
            return new ResolvedTiles(tileIds, Enumerable.Repeat((byte)assignment.Slot, tileIds.Length).ToArray());
        }

        // The tiles of a gid as tilemap_set places them, drawn with their own palette's entries, which take new tiles
        // when no tile shows them yet; null when no tile is left for one.
        public IReadOnlyList<int>? PlacedTileIds(uint cleanGid, int tilesWide, int tilesHigh, string context)
        {
            var tiles = FindTileset(cleanGid, context).BuildNesTiles(cleanGid, tilesWide, tilesHigh, palettePlan.AssignmentFor(cleanGid), context)
                .Select(generatedTiles.TileFor)
                .ToArray();
            return tiles.All(tile => tile is not null) ? tiles.Select(tile => tile!.Value).ToArray() : null;
        }

        private int TileIdForPattern(byte[] pattern, string context) =>
            generatedTiles.TileFor(pattern)
            ?? throw noRoom?.Invoke($"the {NesBackgroundPatternTable.Tiles - NesBackgroundPatternTable.FirstTile} background tiles the NES numbers for a scene")
            ?? Diagnostics.Error(worldLayerAt, DiagnosticCodes.ResourceLimitExceeded, $"{context} exceeds the NES 256 background tile index range.");

        private NesTileset FindTileset(uint cleanGid, string context)
        {
            for (var i = tilesets.Count - 1; i >= 0; i--)
            {
                var tileset = tilesets[i];
                var gid = checked((int)cleanGid);
                if (gid >= tileset.FirstGid && gid < tileset.FirstGid + tileset.TileCount)
                {
                    return tileset;
                }
            }

            throw new InternalCompilerError($"Tile gid {cleanGid} of an imported Tiled map is outside every tileset.");
        }
    }

    // A map's tileset: its cells (TiledTilesetCells), the source colors of each of its tiles, and the NES tiles they encode to.
    private sealed class NesTileset(TiledTilesetCells source)
    {
        public TiledTilesetCells Source { get; } = source;

        public int FirstGid => Logical.FirstGid;

        public string Name => Logical.Name;

        public int TileWidth => Logical.TileWidth;

        public int TileHeight => Logical.TileHeight;

        public int TileCount => Logical.TileCount;

        public int Columns => Logical.Columns;

        public PngImage? Image => Source.Image;

        public bool IsNesVariant => Source.IsPlatformVariant;

        private LogicalTileset Logical => Source.Logical;

        // A cell pixel with no opaque source pixel shows the shared background color.
        public IReadOnlyList<byte[]> BuildNesTiles(uint cleanGid, int tilesWide, int tilesHigh, TilePaletteAssignment assignment, string context) =>
            Source.Cells(cleanGid, tilesWide, tilesHigh, context)
                .Select(cell => EncodeNesTile(cell
                    .Select(pixel => pixel == CanonicalTileGenerator.Transparent
                        ? (byte)0
                        : (byte)assignment.EntryOf(new SourceColor((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel)))
                    .ToArray()))
                .ToArray();

        public Dictionary<int, ColorCount> CountColors(uint cleanGid, string context)
        {
            if (Image is null)
            {
                return [];
            }

            var localId = checked((int)cleanGid - FirstGid);
            ValidateLocalId(localId, context);
            var colorCounts = new Dictionary<int, ColorCount>();
            var sourceX = localId % Columns * TileWidth;
            var sourceY = localId / Columns * TileHeight;
            for (var y = 0; y < TileHeight; y++)
            {
                for (var x = 0; x < TileWidth; x++)
                {
                    CountPixel(sourceX + x, sourceY + y, colorCounts);
                }
            }

            return colorCounts;
        }

        private void ValidateLocalId(int localId, string context)
        {
            if (localId < 0 || localId >= TileCount)
            {
                throw new InternalCompilerError($"{context} references tile id {localId}, which is outside a tileset of {TileCount} tiles that the importer has checked.");
            }

            var sourceX = localId % Columns * TileWidth;
            var sourceY = localId / Columns * TileHeight;
            if (sourceX + TileWidth > Image!.Width || sourceY + TileHeight > Image.Height)
            {
                throw Logical.Error(Logical.Location, DiagnosticCodes.ResourceContentInvalid, $"{context} references tile id {localId}, which exceeds the tileset image.");
            }
        }

        private void CountPixel(int x, int y, Dictionary<int, ColorCount> colorCounts)
        {
            var offset = Image!.PixelOffset(x, y);
            if (Image.RgbaPixels[offset + 3] < 128)
            {
                return;
            }
            var color = new SourceColor(
                Image.RgbaPixels[offset],
                Image.RgbaPixels[offset + 1],
                Image.RgbaPixels[offset + 2]);
            var key = color.ToRgbKey();
            colorCounts[key] = colorCounts.TryGetValue(key, out var count)
                ? count.Increment()
                : new ColorCount(color, 1);
        }
    }

    private readonly record struct SourceColor(byte R, byte G, byte B)
    {
        public int ToRgbKey() => (R << 16) | (G << 8) | B;
    }

    private readonly record struct ColorCount(SourceColor Color, int Count)
    {
        public ColorCount Increment() => this with { Count = Count + 1 };
    }

    private readonly record struct WeightedColorCount(SourceColor Color, long Count)
    {
        public WeightedColorCount Add(long count) => this with { Count = Count + count };
    }
}
