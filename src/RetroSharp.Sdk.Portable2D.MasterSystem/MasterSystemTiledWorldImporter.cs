namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A Scene.Load world lowered by the raw route: the world the camera and the collision queries read,
/// the 4bpp background patterns its tiles use from tile <see cref="FirstTile"/>, and the background
/// palette the neutral palette plan derived from the tileset art, its first entries.
/// </summary>
internal sealed record MasterSystemTiledWorld(
    MasterSystemWorld World,
    byte[] Patterns,
    IReadOnlyList<ushort?> BackgroundColors,
    IReadOnlyList<Diagnostic> Warnings,
    IReadOnlyList<MasterSystemAnimatedTile> AnimatedTiles)
{
    /// <summary>
    /// The background palette entry the border and the column a scrolling camera blanks copy, so
    /// they read as the world's background whatever color that entry ends up with: entry 0 when the
    /// map declares its background color, the entry its tiles show most otherwise.
    /// </summary>
    internal int BorderSource { get; init; }

    /// <summary>The first tile the generated patterns take, after the built-in tiles and any glyphs (#3291).</summary>
    internal int FirstTile { get; init; } = MasterSystemBackgroundImage.FirstTile;

    /// <summary>The world's collectibles (#1444), or null when the program collects none of its tiles.</summary>
    internal WorldCollectibles? Collectibles { get; init; }

    /// <summary>The tiles Scene.SetTile may draw in the world (#1502), or null when it draws none of them.</summary>
    internal WorldTileChanges? TileChanges { get; init; }

    /// <summary>Where the world layer lies in the map file, for an error about what the world declares.</summary>
    internal SourceSpan WorldLayerAt { get; init; }

    /// <summary>The world's table for Tilemap.Set and Tilemap.Fill (#2368), or null when the program places no tile.</summary>
    internal SceneTileTable? Tiles { get; init; }

    /// <summary>
    /// The tiles whose art shows in the sprite palette (#4157), from <see cref="SpritePaletteFirstTile"/> to the 256th:
    /// their patterns, in tile order; empty when every tile shows in the background palette.
    /// </summary>
    internal byte[] SpritePalettePatterns { get; init; } = [];

    /// <summary>The first tile whose art shows in the sprite palette: the 256th when none does.</summary>
    internal int SpritePaletteFirstTile { get; init; } = 256;

    /// <summary>The colors the scene gives the sprite palette's free entries, by entry (1-15), which its tiles show.</summary>
    internal IReadOnlyDictionary<int, ushort> SpritePaletteColors { get; init; } = new Dictionary<int, ushort>();

    /// <summary>The scene's tiles that show in the sprite palette, by tileset and id, for the build report.</summary>
    internal IReadOnlyList<string> SpritePaletteTileNames { get; init; } = [];

    /// <summary>The tile after the scene's tiles that show in the background palette.</summary>
    internal int BackgroundPaletteEnd => FirstTile + (Patterns.Length / MasterSystemVram.TileBytes);
}

/// <summary>
/// The sprite palette's entries a scene's tiles may show (#4157): <paramref name="Fixed"/> keep the colors the sprites or
/// the program's palette writes give them, which a tile may show as they are, and <paramref name="Free"/> take the colors
/// the scene gives them. Each is an entry of the sprite palette, 1-15, by its color in CRAM for a fixed one.
/// </summary>
internal sealed record MasterSystemSpriteRoom(IReadOnlyDictionary<int, ushort> Fixed, IReadOnlyList<int> Free);

/// <summary>
/// What a scene's own art takes (#3291): its tiles from <paramref name="FirstTile"/> to the 256th, and the first
/// <paramref name="Colors"/> entries of the background palette. The glyphs of a program whose scenes number their own
/// tiles take the tiles before and the entries after, the same in every scene; <paramref name="NoRoom"/> is then the
/// error for a scene, by its name, whose tiles find no number left beside them.
/// </summary>
internal sealed record MasterSystemSceneRoom(int FirstTile, int Colors, Func<string, Exception>? NoRoom)
{
    /// <summary>
    /// The ink of each of the glyphs' fonts whose characters show one color identity (#3992), which their text shows
    /// against nothing of that identity: the scene's entry 0, which a glyph's transparent pixels show, takes none of
    /// them while its art offers another color. A font of several identities shows over any entry 0.
    /// </summary>
    internal IReadOnlyList<(string Font, PaletteRgb Color)> Inks { get; init; } = [];

    /// <summary>The sprite palette's entries the scene's tiles may show (#4157), or null when they show none.</summary>
    internal MasterSystemSpriteRoom? Sprites { get; init; }

    /// <summary>A scene beside no glyphs: every tile after the built-in ones, and the whole palette.</summary>
    internal static MasterSystemSceneRoom Whole { get; } = new(MasterSystemBackgroundImage.FirstTile, MasterSystemObjectPatternWindow.CramBase, null);
}

/// <summary>
/// The Master System lowering of an imported Tiled map. The neutral importer
/// (<see cref="LogicalTiledMapImporter"/>) owns the parsing, the tilesets, the geometry, the world
/// slice and its collision flags; this stage only cuts the tileset art into 8x8 cells, plans one
/// background palette for them, encodes 4bpp patterns with the planned entries, and composes the
/// background layer under the world's empty cells, as Game Boy and NES do.
/// </summary>
/// <remarks>
/// The background uses palette 0, and when its entries lose colors of the art, the sprite palette's entries the sprites
/// leave free and the sprite colors there (#4157): a tile whose art the sprite palette shows numbers from the 256th down,
/// so its cells select that palette. A transparent pixel shows entry 0, which holds the map's background color in both
/// palettes (the border entry copies it then). Background tiles stay below the
/// sprite patterns at tile 256, so a world takes at most 250 distinct tiles. Its tile columns and
/// flag rows are stored uncompressed and may span several data banks (<see cref="MasterSystemLineTable"/>).
/// </remarks>
internal static class MasterSystemTiledWorldImporter
{
    private const int MaxTiles = 256;

    // One palette of the scene's entries with a common entry 0 and no sprites: the background half of the Master System
    // colors, less the glyphs' entries after them.
    private static PalettePlanProfile BackgroundProfile(MasterSystemProfile profile, MasterSystemSceneRoom room) => new(
        ColorsPerPalette: room.Colors,
        TransparentIndex: 0,
        BackgroundPalettes: 1,
        SpritePalettes: 0,
        SpritesShareBackgroundPalettes: false,
        BackgroundPalettesShareFirstColor: true,
        HardwarePalette: profile.ColorPalette);

    // tileKinds are the program's tile kinds (LogicalTiledMapImporter.Load), or null to leave kinds out of the flags;
    // collectibleCodes are the codes of the kinds the program collects with Scene.Collect (#1444), and setTileNames
    // the names of the tiles it draws with Scene.SetTile (#1502); placedTiles are the tiles its Tilemap.Set and
    // Tilemap.Fill may place (#2368), which load after the map's own; room is what the scene's art takes beside the
    // glyphs (#3291), and sceneName the scene's name in their error.
    internal static MasterSystemTiledWorld Import(
        MasterSystemProfile profile,
        string path,
        IReadOnlyList<string>? tileKinds = null,
        IReadOnlyCollection<int>? collectibleCodes = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null,
        TilemapPlacedTiles? placedTiles = null,
        MasterSystemSceneRoom? room = null,
        string? sceneName = null)
    {
        var logical = LogicalTiledMapImporter.Load(path, tileKinds);
        var world = Import(profile, logical, Path.GetFileName(path), placedTiles, room, sceneName, setTileNames);
        if (setTileNames is { Count: > 0 })
        {
            world = world with { TileChanges = WorldTileChanges.Create(logical, Path.GetFileName(path), setTileNames, tileKinds, collectibleCodes) };
        }

        return tileKinds is null || collectibleCodes is null
            ? world
            : world with { Collectibles = WorldCollectibles.Create(logical, Path.GetFileName(path), tileKinds, collectibleCodes) };
    }

    // Also lowers a logical map composed in memory, such as a Scene.Strip, which places no tileset tile.
    internal static MasterSystemTiledWorld Import(
        MasterSystemProfile profile,
        LogicalTiledMap logical,
        string name,
        TilemapPlacedTiles? placedTiles = null,
        MasterSystemSceneRoom? room = null,
        string? sceneName = null,
        IReadOnlyList<WorldSetTileName>? setTileNames = null)
    {
        placedTiles ??= TilemapPlacedTiles.None;
        room ??= MasterSystemSceneRoom.Whole;
        var geometry = logical.Geometry;
        var animationPlan = TiledBackgroundAnimationPlan.Create(logical, WorldTileChanges.Gids(logical, name, setTileNames));

        if (geometry.StreamY is < 0 or >= MasterSystemVram.NameTableRows)
        {
            throw Diagnostics.Error(
                logical.MapAt,
                DiagnosticCodes.ResourceContentInvalid,
                $"Tiled map '{name}' property 'retrosharpStreamY' must be between 0 and {MasterSystemVram.NameTableRows - 1} on the Master System.");
        }

        var tilesets = logical.Tilesets.ToDictionary(tileset => tileset, tileset => new TiledTilesetCells(tileset, profile.Id));
        // An animated tile's frames take colors from the same palette as the tiles on screen.
        var animatedGids = animationPlan.Definitions
            .Select(definition => (Root: Gid(logical, definition, definition.RootLocalTileId), Frames: definition.Frames.Select(frame => Gid(logical, definition, frame.LocalTileId)).ToArray()))
            .ToArray();
        var shownGids = logical.ShownGids();
        // The tiles Tilemap.Set and Tilemap.Fill may place, and those Scene.SetTile draws, take colors from the same palette.
        var gids = logical.DrawnGids(animationPlan, placedTiles, name, setTileNames);
        var cells = gids.ToDictionary(
            gid => gid,
            gid => tilesets[LogicalTileset.FindTileset(logical.Tilesets, gid)]
                .Cells(gid, geometry.TileScaleX, geometry.TileScaleY, $"{name} tile gid {gid}"));
        var paletteProfile = BackgroundProfile(profile, room);
        var placementWeights = logical.PlacementWeights(animationPlan);
        var colorSets = gids.Select(gid => new PaletteColorSet(SetId(gid), PaletteKind.Background, ColorCounts(cells[gid]), placementWeights.GetValueOrDefault(gid, 1))).ToArray();
        var backdrop = logical.BackgroundColor is { } color ? new PaletteRgb(color.R, color.G, color.B) : (PaletteRgb?)null;
        var inks = room.Inks.Select(ink => paletteProfile.HardwarePalette.Identity(ink.Color)).ToHashSet();
        var contacts = TiledPaletteContacts.Of(logical, cells, backdrop);
        var palettes = new ScenePalettes(PalettePlan.Create(paletteProfile, colorSets, backdrop, inks, contacts), colorSets, SetId, new Dictionary<int, int>());

        // Art palette 0 shows with a loss may take the sprite palette's entries too (#4157), when that shows it closer.
        if ((palettes.Plan.Diagnostics.Count != 0 || palettes.Plan.Merges(colorSets).Count != 0)
            && room.Sprites is { } sprites
            && WithSprites(profile, room, sprites, gids, cells, placementWeights, animatedGids, backdrop, inks, contacts) is { } withSprites
            && withSprites.ShowsCloser(palettes))
        {
            palettes = withSprites;
        }

        var plan = palettes.Plan;
        bool ShowsInSprites(uint gid) => plan.AssignmentFor(palettes.SetOf(gid)).Palettes.Single() == 1;

        byte[][] EncodeCells(uint gid)
        {
            var assignment = plan.AssignmentFor(palettes.SetOf(gid));
            return cells[gid].Select(cell => Encode(cell, assignment, palettes.SpriteEntries)).ToArray();
        }

        // Each animated tile takes tiles of its own, which every placement shows and each frame
        // rewrites; they start with the first frame. Its frames need no tiles of their own.
        var patterns = new GeneratedBackgroundTiles(room.FirstTile, MaxTiles);
        byte Taken(int? tile) => checked((byte)(tile ?? throw room.NoRoom?.Invoke(sceneName ?? name) ?? Diagnostics.Error(
            logical.WorldLayerAt,
            DiagnosticCodes.ResourceLimitExceeded,
            $"Tiled map '{name}' needs more than the {MaxTiles - room.FirstTile} background tiles the Master System name table can address below the sprite patterns.")));
        var animations = new List<MasterSystemAnimatedTile>();
        var tilesByGid = new Dictionary<uint, byte[]>();
        foreach (var (definition, animated) in animationPlan.Definitions.Zip(animatedGids))
        {
            var frames = definition.Frames
                .Zip(animated.Frames)
                .Select(frame => new MasterSystemAnimatedTileFrame(frame.First.DurationTicks, EncodeCells(frame.Second).SelectMany(cell => cell).ToArray()))
                .ToArray();
            var cellPatterns = EncodeCells(animated.Frames[0]);
            var first = Taken(patterns.Reserve(cellPatterns, ShowsInSprites(animated.Frames[0])));
            var stable = Enumerable.Range(first, cellPatterns.Length).Select(tile => (byte)tile).ToArray();
            tilesByGid[animated.Root] = stable;
            animations.Add(new MasterSystemAnimatedTile(stable[0], stable.Length, frames));
        }

        foreach (var gid in shownGids.Where(gid => !tilesByGid.ContainsKey(gid)))
        {
            tilesByGid[gid] = EncodeCells(gid).Select(pattern => Taken(patterns.TileFor(pattern, ShowsInSprites(gid)))).ToArray();
        }

        // The tiles Tilemap.Set and Tilemap.Fill may place, then those Scene.SetTile draws, take tiles after the map's own.
        IReadOnlyList<int>? PlacedTiles(uint gid)
        {
            if (tilesByGid.TryGetValue(gid, out var shown))
            {
                return shown.Select(tile => (int)tile).ToArray();
            }

            var ids = EncodeCells(gid).Select(pattern => patterns.TileFor(pattern, ShowsInSprites(gid))).ToArray();
            return ids.All(id => id is not null) ? ids.Select(id => id!.Value).ToArray() : null;
        }

        var tileRoom = $"the {MaxTiles - room.FirstTile} background tiles of the {profile.DisplayName}";
        var placed = placedTiles.TableFor(logical, name, tileRoom, PlacedTiles);
        var setTilePictures = WorldTileChanges.Pictures(logical, name, setTileNames, tileRoom, PlacedTiles);

        var background = logical.BackgroundGids is { } backgroundGids
            ? Expand(backgroundGids, geometry.SourceWidth, geometry.SourceHeight, geometry.BackgroundWidth, 0, geometry, tilesByGid, name)
            : null;
        var world = Expand(logical.WorldGids, geometry.SourceWidth, geometry.WorldHeight, geometry.Width, geometry.WorldY, geometry, tilesByGid, name);
        var tiles = new byte[geometry.Width * geometry.Height];
        var flags = new byte[geometry.Width * geometry.Height];
        for (var y = 0; y < geometry.Height; y++)
        {
            for (var x = 0; x < geometry.Width; x++)
            {
                var tile = world[(y * geometry.Width) + x];
                if (tile == 0 && background is not null && geometry.BackgroundOverlayIndex(x, y) is >= 0 and var overlay)
                {
                    tile = background[overlay];
                }

                tiles[(x * geometry.Height) + y] = tile;
                flags[(x * geometry.Height) + y] = (byte)logical.WorldFlags[(y * geometry.Width) + x];
            }
        }

        // The world's tile columns and its flag rows may each span several banks, but a bank must
        // hold a table entry per line and one line.
        var map = new MasterSystemWorld(geometry.Width, geometry.StreamY, geometry.Height, tiles, flags) { SetTilePictures = setTilePictures };
        if (!MasterSystemLineTable.Fits(map.Width, map.Height) || !MasterSystemLineTable.Fits(map.Height, map.Width))
        {
            throw Diagnostics.Error(
                logical.WorldLayerAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{name}' is {map.Width}x{map.Height} tiles; a 16 KiB Master System bank cannot hold a table entry per column and one column, or a table entry per row and one row.");
        }

        var palette = plan.Palettes[0].HardwareColors.Select(entry => entry is { } hw ? profile.CramFromIdentity(hw.Id) : (ushort?)null).ToArray();
        var warnings = new List<Diagnostic>();
        if (plan.Diagnostics.Count != 0)
        {
            var spriteRoom = room.Sprites is { Free.Count: > 0 } offered ? $" and the {offered.Free.Count} the sprites leave free in the sprite palette" : "";
            warnings.Add(Diagnostics.Warning(
                DiagnosticCodes.AssetLimitation,
                $"Tiled map '{name}' uses more colors than the {room.Colors} the {profile.DisplayName} background palette holds for a scene's art{spriteRoom}; colors are quantized. Supply a .{profile.Id}.png tileset variant for exact art."));
        }

        // The tones of one tile (#4156), or of tiles side by side (#4160), the plan shows as one color.
        if (plan.Merges(palettes.Sets) is { Count: > 0 } merges)
        {
            warnings.Add(Diagnostics.Warning(
                DiagnosticCodes.AssetLimitation,
                $"Tiled map '{name}' shows tones of one tile, or of tiles side by side, as one {profile.DisplayName} color: {string.Join("; ", merges.Select(merge => $"{SdkGlyphTiles.Listed(merge.Colors)} as {merge.Shown}"))}. Draw them further apart in a .{profile.Id}.png tileset variant."));
        }

        // The scene's entry 0 keeps a font's ink only when the map forces it or its art has no other color (#3992).
        if (plan.SharedBackgroundColor is { } shared
            && plan.Palettes[0].HardwareColors[0] is { } sharedHardware
            && room.Inks.FirstOrDefault(ink => paletteProfile.HardwarePalette.Identity(ink.Color) == sharedHardware.Id) is { Font: { } font } ink)
        {
            var scene = sceneName ?? name;
            warnings.Add(Diagnostics.ResourceWarning(
                scene,
                DiagnosticCodes.AssetLimitation,
                $"Scene '{scene}' shows #{shared.Key:X6} where nothing is drawn, which on the {profile.DisplayName} is the color of font '{font}''s ink, #{ink.Color.Key:X6}, so that font's text over the scene does not show in it; give the map another backgroundcolor, or draw the font in another color."));
        }

        // The sprite palette's free entries the scene fills, and its tiles that show in it, by tileset and id.
        var showsSprites = patterns.UpperData.Length != 0;
        var spriteColors = palettes.SpriteEntries
            .Where(pair => room.Sprites!.Free.Contains(pair.Value))
            .ToDictionary(pair => pair.Value, pair => profile.CramFromIdentity(plan.Palettes[1].HardwareColors[pair.Key]!.Value.Id));
        var spriteTileNames = tilesByGid.Keys
            .Where(gid => ShowsInSprites(animatedGids.FirstOrDefault(animated => animated.Root == gid).Frames?[0] ?? gid))
            .Order()
            .Select(gid => TileName(logical, gid))
            .ToArray();

        // Tiles of the sprite palette show its entry 0 where the art shows entry 0's color, so the border copies entry 0.
        return new MasterSystemTiledWorld(
            map,
            patterns.Data,
            palette,
            warnings,
            animations)
        {
            BorderSource = logical.BackgroundColor is null && !showsSprites ? MostShownEntry(tiles, patterns.Data, room.FirstTile) : 0,
            FirstTile = room.FirstTile,
            Tiles = placed,
            WorldLayerAt = logical.WorldLayerAt,
            SpritePalettePatterns = patterns.UpperData,
            SpritePaletteFirstTile = patterns.UpperFirst,
            SpritePaletteColors = showsSprites ? spriteColors : new Dictionary<int, ushort>(),
            SpritePaletteTileNames = showsSprites ? spriteTileNames : [],
        };
    }

    // The palette entry the world's cells show most: each distinct tile's pixels, weighted by how
    // many cells show it. A cell without a generated pattern (the blank built-in tile) shows entry 0.
    private static int MostShownEntry(byte[] tiles, byte[] patterns, int firstTile)
    {
        var counts = new long[16];
        foreach (var (tile, cells) in tiles.GroupBy(tile => tile).Select(group => (group.Key, (long)group.Count())))
        {
            var offset = (tile - firstTile) * MasterSystemVram.TileBytes;
            if (offset < 0 || offset + MasterSystemVram.TileBytes > patterns.Length)
            {
                counts[0] += cells * 64;
                continue;
            }

            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var entry = 0;
                    for (var plane = 0; plane < 4; plane++)
                    {
                        entry |= ((patterns[offset + (y * 4) + plane] >> (7 - x)) & 1) << plane;
                    }

                    counts[entry] += cells;
                }
            }
        }

        return Array.IndexOf(counts, counts.Max());
    }

    private static uint Gid(LogicalTiledMap logical, TiledAnimationDefinitionPlan definition, int localTileId) =>
        checked((uint)(logical.Tilesets[definition.TilesetIndex].FirstGid + localTileId));

    // The tiles of a layer's source rows, expanded into 8x8 cells row by row; an empty gid is tile 0.
    private static byte[] Expand(
        uint[] gids,
        int sourceWidth,
        int rows,
        int expandedWidth,
        int firstRow,
        LogicalTiledMapGeometry geometry,
        IReadOnlyDictionary<uint, byte[]> tilesByGid,
        string name)
    {
        var tiles = new byte[expandedWidth * rows * geometry.TileScaleY];
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < sourceWidth; x++)
            {
                var gid = LogicalTileset.CleanTiledGid(gids[((firstRow + y) * sourceWidth) + x]);
                // Background rows outside the slice are never shown, so their gids took no tiles.
                var cellTiles = gid == 0 ? null : tilesByGid.GetValueOrDefault(gid);
                TiledCellExpansion.ForEachSubcell(x, y, geometry.TileScaleX, geometry.TileScaleY, expandedWidth, (subcell, _, _, index) =>
                {
                    tiles[index] = cellTiles?[subcell] ?? 0;
                });
            }
        }

        return tiles;
    }

    private static Dictionary<PaletteRgb, int> ColorCounts(IReadOnlyList<int[]> cells)
    {
        var counts = new Dictionary<PaletteRgb, int>();
        foreach (var color in cells.SelectMany(cell => cell).Where(color => color != CanonicalTileGenerator.Transparent))
        {
            var rgb = PaletteRgb.FromKey(color);
            counts[rgb] = counts.GetValueOrDefault(rgb) + 1;
        }

        return counts;
    }

    // A 4bpp tile; a transparent pixel takes entry 0, the background color. A color of the sprite palette takes the
    // sprite entry its plan entry is (#4157).
    private static byte[] Encode(int[] cell, PaletteSetAssignment assignment, IReadOnlyDictionary<int, int> spriteEntries)
    {
        var tile = new byte[MasterSystemVram.TileBytes];
        for (var pixel = 0; pixel < cell.Length; pixel++)
        {
            var entry = 0;
            if (cell[pixel] != CanonicalTileGenerator.Transparent)
            {
                var planned = assignment.EntryFor(PaletteRgb.FromKey(cell[pixel]));
                entry = planned.Palette == 0 || planned.Entry == 0 ? planned.Entry : spriteEntries[planned.Entry];
            }

            MasterSystemPixels.SetPixel(tile, 0, pixel % 8, pixel / 8, entry);
        }

        return tile;
    }

    private static string SetId(uint gid) => gid.ToString("D10");

    private static string TileName(LogicalTiledMap logical, uint gid)
    {
        var tileset = LogicalTileset.FindTileset(logical.Tilesets, gid);
        return $"{tileset.Name}:{gid - tileset.FirstGid}";
    }

    /// <summary>
    /// A scene's palette plan, the color sets it planned and the set each tile takes its colors from; with the sprite
    /// palette (#4157), the sprite entry (1-15) each of the plan's palette 1 entries is.
    /// </summary>
    private sealed record ScenePalettes(PalettePlan Plan, IReadOnlyList<PaletteColorSet> Sets, Func<uint, string> SetOf, IReadOnlyDictionary<int, int> SpriteEntries)
    {
        // Fewer merged tones first (#4156), then the art shown closer.
        internal bool ShowsCloser(ScenePalettes other) =>
            (Plan.Merges(Sets).Count, Plan.Error(Sets)).CompareTo((other.Plan.Merges(other.Sets).Count, other.Plan.Error(other.Sets))) < 0;
    }

    // The plan of a scene's tiles over two palettes that share entry 0 (#4157): the background palette's entries the
    // scene takes, and the sprite palette, which keeps the colors of its fixed entries, as a set kept there (#3478), and
    // takes as many colors again as it has free entries. Each entry of palette 1 is then the fixed entry of its hardware
    // color, or the next free one; a fixed color that entry 0 shows takes no entry, so the plan is made again with one
    // entry fewer for each color past the free entries. The frames of an animated tile, which show in its tiles in turn,
    // form one set, so they show in one palette. Null when the sprite palette has no room for the plan.
    private static ScenePalettes? WithSprites(
        MasterSystemProfile profile,
        MasterSystemSceneRoom room,
        MasterSystemSpriteRoom sprites,
        IReadOnlyCollection<uint> gids,
        IReadOnlyDictionary<uint, IReadOnlyList<int[]>> cells,
        IReadOnlyDictionary<uint, int> placementWeights,
        IReadOnlyList<(uint Root, uint[] Frames)> animatedGids,
        PaletteRgb? backdrop,
        IReadOnlySet<int> inks,
        IReadOnlyCollection<PaletteContact> contacts)
    {
        var group = gids.ToDictionary(gid => gid, gid => gid);
        foreach (var frames in animatedGids.Select(animated => animated.Frames))
        {
            var joined = frames.Select(frame => group[frame]).ToHashSet();
            var into = joined.Min();
            foreach (var gid in group.Keys.Where(gid => joined.Contains(group[gid])).ToArray())
            {
                group[gid] = into;
            }
        }

        var sets = group.GroupBy(pair => pair.Value, pair => pair.Key)
            .Select(members => members.Count() == 1
                ? new PaletteColorSet(SetId(members.Key), PaletteKind.Background, ColorCounts(cells[members.Key]), placementWeights.GetValueOrDefault(members.Key, 1))
                : new PaletteColorSet(
                    SetId(members.Key),
                    PaletteKind.Background,
                    members.SelectMany(gid => ColorCounts(cells[gid]).Select(pair => (Color: pair.Key, Count: pair.Value * placementWeights.GetValueOrDefault(gid, 1))))
                        .GroupBy(pair => pair.Color)
                        .ToDictionary(colors => colors.Key, colors => colors.Sum(pair => pair.Count))))
            .ToArray();

        var hardware = profile.ColorPalette;
        var fixedByIdentity = sprites.Fixed
            .GroupBy(pair => hardware.Identity(profile.CramRgb(pair.Value)))
            .ToDictionary(colors => colors.Key, colors => colors.Min(pair => pair.Key));
        var kept = fixedByIdentity.Values.ToDictionary(entry => profile.CramRgb(sprites.Fixed[entry]), _ => 1);
        IReadOnlyList<PaletteColorSet> planned = kept.Count == 0 ? sets : [.. sets, new PaletteColorSet("sprites", PaletteKind.Background, kept) { Palette = 1 }];
        for (var entries = 1 + kept.Count + sprites.Free.Count; entries >= 2;)
        {
            var plan = PalettePlan.Create(
                BackgroundProfile(profile, room) with
                {
                    ColorsPerPalette = MasterSystemObjectPatternWindow.CramBase,
                    BackgroundPalettes = 2,
                    PaletteEntries = [room.Colors, entries],
                },
                planned,
                backdrop,
                inks,
                contacts);
            var spriteEntries = new Dictionary<int, int>();
            var free = 0;
            var unplaced = 0;
            for (var entry = 1; entry < entries; entry++)
            {
                if (plan.Palettes[1].HardwareColors[entry] is not { } color)
                {
                    continue;
                }

                if (fixedByIdentity.TryGetValue(color.Id, out var fixedEntry))
                {
                    spriteEntries[entry] = fixedEntry;
                }
                else if (free < sprites.Free.Count)
                {
                    spriteEntries[entry] = sprites.Free[free++];
                }
                else
                {
                    unplaced++;
                }
            }

            if (unplaced == 0)
            {
                return new ScenePalettes(plan, sets, gid => SetId(group[gid]), spriteEntries);
            }

            entries -= unplaced;
        }

        return null;
    }
}

/// <summary>
/// An animated Tiled tile: the consecutive tiles from <see cref="StableTile"/> that every placement
/// of it shows, one per 8x8 cell, and its frames, each the 4bpp patterns of those cells and how many
/// 60 Hz ticks it lasts. The stable tiles start with the first frame's patterns.
/// </summary>
public sealed record MasterSystemAnimatedTile(int StableTile, int Cells, IReadOnlyList<MasterSystemAnimatedTileFrame> Frames)
{
    internal int PatternBytes => Cells * MasterSystemVram.TileBytes;
}

public sealed record MasterSystemAnimatedTileFrame(int DurationTicks, byte[] Patterns);
