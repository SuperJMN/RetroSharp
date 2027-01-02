namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Language.Frontend;

/// <summary>
/// The program's background: the four nametables the boot code uploads, the world the program
/// loads or declares column by column, its attribute bytes, the generated background CHR working
/// sets, and the warnings their import raised. <paramref name="shownColumns"/> are the four-screen name-table columns
/// the camera may show, which the seed of a scene loaded from a file or composed as a strip fills: all 64, or the left name tables' 32 in a program whose HUD split may
/// take the right ones because its camera never moves horizontally (#3361). <paramref name="camera"/> is the program's
/// camera, whose description says where it starts over a world and where each image shows its world from
/// (<see cref="SdkCameraStreamingFeatures.StartOver"/>, #3631): from the camera's start column (#3611) and start row
/// (#3666) on the axes the image holds the start on.
/// </summary>
internal sealed class NesBackgroundWorld(Func<string, string> pathOf, bool useFourScreenNametables, NesPalettes palettes, SdkCameraStreamingFeatures camera, int shownColumns)
{
    private readonly List<NesBackgroundPatternSet> generatedBackgroundTiles = [];
    private readonly List<Diagnostic> assetWarnings = [];

    public byte[] NameTable { get; } = new byte[4096];

    public bool UsesFourScreenNametables => useFourScreenNametables;

    public WorldMap2D? WorldMap { get; internal set; }

    /// <summary>The world's stream row, which the program gives it: Scene.Map's, or that of the world loaded last.</summary>
    public int WorldStreamY { get; internal set; }

    /// <summary>The name-table row the world's first row shows at (<see cref="BandRow(NesTiledWorld)"/>).</summary>
    public int WorldBandRow => WorldStreamY - WorldImageStartRow;

    /// <summary>
    /// The world row name-table row 0 shows where the image holds the camera's vertical start (#3666): the row the
    /// camera starts at, above a world shorter than the playfield; else 0.
    /// </summary>
    public int WorldImageStartRow => WorldMap is { } map ? ImageStart(map.Width, map.Height, WorldStreamY).ImageRow : 0;

    public WorldTileGrid? WorldTileGrid { get; internal set; }

    public NesTiledWorldPack? PackedWorld { get; internal set; }

    /// <summary>Scene.RepeatVertically: the world repeats every height rows, so the camera Y runs past it.</summary>
    public bool RepeatsWorldVertically { get; private set; }

    /// <summary>Scene.RepeatHorizontally: the single scene repeats every width columns (#3902).</summary>
    public bool RepeatsHorizontally { get; private set; }

    public NesColumnAttributeStream? WorldColumnAttributes { get; internal set; }

    /// <summary>The background working set the last loaded world uses.</summary>
    internal NesBackgroundPatternSet? CurrentBackgroundTileSet { get; private set; }

    public IReadOnlyList<Diagnostic> AssetWarnings => assetWarnings;

    // The background palette the attributes give each 16x16 quadrant of the name tables, by quadrant row and column, as
    // the last loaded world's attributes vote it.
    private readonly byte[] quadrantPalettes = new byte[32 * 30];

    /// <summary>
    /// The background palette the last loaded world's attributes give the name table cell at <paramref name="column"/>
    /// and <paramref name="row"/> (#3324), as a tile there shows it.
    /// </summary>
    internal int PaletteAt(int column, int row) => quadrantPalettes[(row / 2 * 32) + (column / 2)];

    internal IReadOnlyList<NesBackgroundPatternSet> PatternSets => generatedBackgroundTiles;

    // The frontend refuses a second declaration (SdkVerticalRepeat.Require).
    internal void RepeatWorldVertically()
    {
        RepeatsWorldVertically = true;
        if (declaredWorldMap is { } world)
        {
            SeedWorldMap(world.Tiles, world.StreamY, RepeatsHorizontally);
        }
        else if (PackedWorld is { } packed)
        {
            SeedWorld(packed.LoweredWorld, RepeatsHorizontally);
        }
    }

    // The program's tile kinds (#1442), which every Tiled world it loads resolves its cells' kinds against.
    internal IReadOnlyList<string> TileKinds { get; set; } = [];

    /// <summary>The codes of the kinds the program collects with Scene.Collect.</summary>
    internal IReadOnlyDictionary<int, SourceSpan> CollectCalls { get; set; } = new Dictionary<int, SourceSpan>();

    // The names of the tiles the program draws with SetTile (#1502), in the numbering its calls carry.
    internal IReadOnlyList<WorldSetTileName> SetTileNames { get; set; } = [];

    // The tiles the program's tilemap_set and tilemap_fill may place (#2368), which each scene loads.
    internal TilemapPlacedTiles PlacedTiles { get; set; } = TilemapPlacedTiles.None;

    // The glyphs that take the first tiles of every scene's CHR set (#3292), from NesBackgroundPatternTable.FirstTile.
    internal SdkSceneGlyphs SceneGlyphs { get; set; } = SdkSceneGlyphs.None;

    // The fonts whose prints the HUD's split shows (#3478), whose colors every scene keeps in palette 0, which its cells show.
    internal IReadOnlyList<SdkLoadedFont> HudFonts { get; set; } = [];

    /// <summary>The first tile a scene numbers its own tiles from: after the glyphs, when the program has any (#3292).</summary>
    internal int FirstSceneTile => NesBackgroundPatternTable.FirstTile + SceneGlyphs.Count;

    // A scene loaded in setup, or a declared one, named by its declaration or else its file.
    internal void ApplyWorldLoad(string relativePath, SourceSpan at, LayerPlan? layers, string? name = null, string? sceneSymbol = null)
    {
        var repeats = camera.RepeatsHorizontally(sceneSymbol);
        RepeatsHorizontally = repeats;
        var path = pathOf(relativePath);
        ApplyWorldPack(
            NesTiledWorldImporter.CompileWorldPack(
                path,
                FirstSceneTile,
                TileKinds,
                CollectCalls,
                SetTileNames,
                PlacedTiles,
                NoRoomBesideGlyphs(name ?? SdkSceneGlyphs.SceneName(relativePath)),
                HudFonts,
                repeatsHorizontally: repeats,
                minimumPresentedWidth: SeedsWholeRing ? shownColumns : NesTarget.Capabilities.ScreenTiles.Width,
                layers: layers),
            relativePath,
            repeats,
            at);
    }

    // The error for a scene whose tiles find no number left beside the glyphs, given the room the tiles pass; none
    // without glyphs, where the importer's own errors stand.
    private Func<string, Exception>? NoRoomBesideGlyphs(string scene) =>
        SceneGlyphs.Count == 0 ? null : room => SceneGlyphs.NoRoom([scene], NesBackgroundPatternTable.FirstTile, room);

    // The width, height and stream row of the world at relativePath, read without lowering it.
    internal (int Width, int Height, int StreamY) ReadWorldShape(string relativePath)
    {
        var geometry = LogicalTiledMapImporter.Load(pathOf(relativePath), TileKinds).Geometry;
        return (geometry.Width, geometry.Height, geometry.StreamY);
    }

    // A Scene.Strip: the world the screen's width, composed from the image, that repeats vertically.
    internal void ApplyWorldStrip(string relativePath, int border, int fill, int end, SourceSpan at)
    {
        var path = pathOf(relativePath);
        var imagePath = SdkWorldStrip.ResolveImage(path, "nes", at);
        var image = PngImage.Read(imagePath);
        var logical = SdkWorldStrip.Compose(
            "nes",
            imagePath,
            image.Width,
            image.Height,
            border,
            fill,
            end,
            NesTarget.Capabilities.ScreenTiles.Width,
            NesTarget.Capabilities.ScrollingLeftInset / 8,
            at);
        var repeats = camera.RepeatsHorizontally();
        RepeatsHorizontally = repeats;
        ApplyWorldPack(NesTiledWorldImporter.CompileWorldPack(logical, Path.GetFileName(path), FirstSceneTile, noRoom: NoRoomBesideGlyphs(SdkSceneGlyphs.SceneName(path)), hudFonts: HudFonts, repeatsHorizontally: repeats), relativePath, repeats, at);
        RepeatWorldVertically();
    }

    /// <summary>
    /// A world declared column by column, shown from nametable row <paramref name="streamY"/>: the nametables hold
    /// its first columns and rows, repeating across them only when the scene declares <c>Scene.RepeatHorizontally()</c>.
    /// </summary>
    internal void UseWorldMap(WorldMap2D worldMap, WorldTileGrid tileGrid, int streamY)
    {
        var repeats = camera.RepeatsHorizontally();
        RepeatsHorizontally = repeats;
        WorldMap = worldMap;
        WorldStreamY = streamY;
        WorldTileGrid = tileGrid;
        declaredWorldMap = (tileGrid, streamY);
        SeedWorldMap(tileGrid, streamY, repeats);
    }

    // The Scene.Map the nametables were seeded from, which Scene.RepeatVertically seeds again.
    private (WorldTileGrid Tiles, int StreamY)? declaredWorldMap;

    private void SeedWorldMap(WorldTileGrid tileGrid, int streamY, bool repeatsHorizontally)
    {
        var nameTableColumns = UsesFourScreenNametables || repeatsHorizontally ? shownColumns : InitialWorldSurfaceWidth(tileGrid.Width);
        SeedRows(ImageStart(tileGrid.Width, tileGrid.Height, streamY), streamY, tileGrid.Width, tileGrid.Height, nameTableColumns, tileGrid.TileIdAt, repeatsHorizontally);
    }

    // Seeds the world's rows from its band row down, the stream row moved down by the rows its image starts above it
    // (ImageStart). The rows below a world shorter than the nametables repeat it only when it repeats vertically;
    // otherwise they keep the empty tile (#1800). The columns past a world that does not declare horizontal repeat keep
    // the empty tile, or its background layer's (#3522, #3902). Scene.RepeatVertically may come before or after
    // Scene.Map, so whichever comes second seeds.
    private int SeedRows(SdkCameraStart image, int streamY, int width, int height, int presentedColumns, Func<int, int, int> tileAt, bool repeatsHorizontally)
    {
        streamY -= image.ImageRow;
        var seededRows = SdkCameraStreamPlan.SeededRows(NesCameraConfig.FourScreenRows, height, streamY, RepeatsWorldVertically);
        // The camera shows the presented columns, the blank ones past a scene shown once too, and a scene wider than
        // the seed still names its columns past it in run-time writes (collect, SetTile, redraws).
        ColumnsTaken = Math.Max(ColumnsTaken, Math.Max(presentedColumns, Math.Min(width, 64)));
        for (var y = 0; y < seededRows; y++)
        {
            for (var x = 0; x < presentedColumns; x++)
            {
                if (ImageColumn(x, width, image, repeatsHorizontally) is { } column)
                {
                    SetTile(x, streamY + y, tileAt(column, y % height));
                }
            }
        }

        return seededRows;
    }

    /// <summary>
    /// Where a camera starts over a world of <paramref name="width"/> by <paramref name="height"/> cells from
    /// <paramref name="streamY"/>, as its description gives it (<see cref="SdkCameraStreamingFeatures.StartOver"/>):
    /// left of one the screen shows once (#3524) and above one shorter than the playfield (#3666), which then shows
    /// centred, whether the scroll (#3602, #3637) or the image (#3611) shows the start. The start is at an even cell
    /// (<see cref="Target2DCapabilities.CentredStartCells"/>), since the attributes give a 16-pixel cell one palette
    /// only where its columns stay in their pairs, which the importer votes in the world's own pairs.
    /// </summary>
    internal SdkCameraStart StartOver(int width, int height, int streamY) => camera.StartOver(new Size2D(width, height), streamY);

    /// <summary>
    /// The rows of the shape the camera streams the program's worlds as (<see cref="SdkWorldSetShape"/>, #2267), in a
    /// program that packs them: their one band shows them all from that shape's start row (<see cref="ImageStart(int, int, int)"/>).
    /// </summary>
    internal int? StreamedShapeRows { get; set; }

    /// <summary>
    /// Where the image of such a world starts: name-table column 0 and the band's first row show the world's
    /// <see cref="SdkCameraStart.ImageColumn"/> and <see cref="SdkCameraStart.ImageRow"/>, its camera's start where the
    /// image holds it, under a camera no call moves on that axis or none, else 0, from which the camera scrolls. Worlds
    /// a camera streams as one shape share one band (NesCompiledWorlds), so they show from that shape's start row,
    /// the tallest world's (#3670).
    /// </summary>
    internal SdkCameraStart ImageStart(int width, int height, int streamY) => StartOver(width, StreamedShapeRows ?? height, streamY);

    internal SdkCameraStart ImageStart(NesTiledWorld world) => ImageStart(world.Width, world.Height, world.StreamY);

    /// <summary>
    /// The name-table row the first row of a world shows at: its stream row, moved down by the rows its image starts
    /// above it (<see cref="ImageStart(int, int, int)"/>). What turns a world row into a name-table row counts from it.
    /// </summary>
    internal int BandRow(NesTiledWorld world) => world.StreamY - ImageStart(world).ImageRow;

    // The pack as the name tables show it: its animations rewrite the cells where the image shows them.
    private NesTiledWorldPack Shown(NesTiledWorldPack packed) => packed with
    {
        Animations = packed.Animations with
        {
            ImageStart = ImageStart(packed.LoweredWorld).ImageColumn,
            StreamY = BandRow(packed.LoweredWorld),
        },
    };

    // The world column name-table column x of the image shows, from the image's start column.
    private static int? ImageColumn(int x, int width, SdkCameraStart image, bool repeatsHorizontally) =>
        SdkCameraStreamPlan.ImageColumn(x, image.ImageColumn, width, blanksPast: !repeatsHorizontally);

    internal void SetTile(int x, int y, int tile)
    {
        NameTable[NameTableTileOffset(x, y)] = (byte)tile;
        RowsTaken = Math.Max(RowsTaken, y + 1);
        ColumnsTaken = Math.Max(ColumnsTaken, x + 1);
    }

    /// <summary>
    /// The name-table rows, from the first, that the images of the program's scenes write, their tiles or their colors
    /// (#1226): every scene's seed, its background layer and the setup's writes. A camera's columns write only rows
    /// the seed wrote (SdkCameraStreamPlan.FixedColumnRows); the rows past them hold tile 0 and palette 0.
    /// </summary>
    internal int RowsTaken { get; private set; }

    /// <summary>
    /// The name-table columns, from the first, that the program's scenes write, in their images or at run time (#3361):
    /// their maps' seeds, their background layers' 64 and the widest scene's columns.
    /// </summary>
    internal int ColumnsTaken { get; private set; }

    private void ApplyWorldPack(NesTiledWorldPack packed, string relativePath, bool repeatsHorizontally, SourceSpan at)
    {
        PackedWorld = Shown(packed);
        var world = PackedWorld.LoweredWorld;
        if (world.PaletteWarning is { } message && Diagnostics.Warning(DiagnosticCodes.AssetLimitation, message) is var warning && !assetWarnings.Contains(warning))
        {
            assetWarnings.Add(warning);
        }

        // The importer numbers the scene's tiles within the 256 a cell numbers (PatternSets).
        var bankedPages = PackedWorld.Animations.BankedChrPages;
        CurrentBackgroundTileSet = generatedBackgroundTiles.FirstOrDefault(
            set => set.Patterns.AsSpan().SequenceEqual(world.GeneratedTileData)
                   && ((set.BankedPages is null && bankedPages is null) ||
                       (set.BankedPages is not null && bankedPages is not null &&
                        set.BankedPages.AsSpan().SequenceEqual(bankedPages))));
        if (CurrentBackgroundTileSet is null)
        {
            var pageBase = generatedBackgroundTiles.Count == 0
                ? NesBackgroundPatternTable.FirstChrPage
                : generatedBackgroundTiles[^1].ChrPageBase + generatedBackgroundTiles[^1].PageCount;
            CurrentBackgroundTileSet = new NesBackgroundPatternSet(
                pageBase,
                FirstSceneTile,
                world.GeneratedTileData,
                bankedPages);
            generatedBackgroundTiles.Add(CurrentBackgroundTileSet);
        }
        if (bankedPages is not null)
        {
            PackedWorld.Animations.BankedChrPageBase = CurrentBackgroundTileSet.ChrPageBase + 3;
            if (CurrentBackgroundTileSet.ChrPageBase + CurrentBackgroundTileSet.PageCount > 256)
            {
                throw Diagnostics.Error(at, DiagnosticCodes.TargetCapacityExceeded,
                    $"NES scene '{relativePath}' animates its background by switching 1 KiB CHR pages: it needs {CurrentBackgroundTileSet.PageCount}, 3 for its tiles and one for each of the {bankedPages.Length / 1_024} combinations of frames its animations show, and the MMC3 addresses 256 pages, of which {256 - CurrentBackgroundTileSet.ChrPageBase} are left for it. Give its animations fewer frames, or frame durations whose changes fall together so that fewer combinations show, or animate fewer cells so that their tiles are rewritten in the name tables.")
                    .WithNotes([new DiagnosticNote(packed.WorldLayerAt, "animated scene layer defined here")]);
            }
        }

        palettes.ApplyDerivedBackground(world.BackgroundPalette);
        ApplyBackgroundTiles(world);

        SeedWorld(world, repeatsHorizontally);
        WorldMap = new WorldMap2D(world.Width, world.Height, world.WorldFlags);
        WorldStreamY = world.StreamY;
        WorldTileGrid = new WorldTileGrid(world.Width, world.Height, world.WorldTileIds);
    }

    // The loaded world's tiles and palettes in the nametables from its band row, and the attribute bytes of its
    // streamed columns. Four-screen nametables hold 64 columns, repeating across them only when the scene declares
    // horizontal repeat. The rows below a short world keep what was there, the empty tile or the background layer
    // (#1363), unless it repeats vertically.
    private void SeedWorld(NesTiledWorld world, bool repeatsHorizontally) =>
        SeedWorld(world, useFourScreenNametables || SeedsWholeRing || repeatsHorizontally ? shownColumns : InitialWorldSurfaceWidth(world.Width), repeatsHorizontally);

    /// <summary>
    /// Seeds every world with all 64 columns of the camera's ring, as a program that streams worlds of different shapes
    /// needs (#2267): its camera shows the ring's columns past a narrow world's right edge, and only the seed writes
    /// them.
    /// </summary>
    internal bool SeedsWholeRing { get; set; }

    private void SeedWorld(NesTiledWorld world, int presentedWidth, bool repeatsHorizontally)
    {
        var seededRows = SeedRows(
            ImageStart(world),
            world.StreamY,
            world.Width,
            world.Height,
            presentedWidth,
            (x, y) => world.WorldTileIds[y * world.Width + x],
            repeatsHorizontally);
        ApplyWorldAttributes(world, presentedWidth, seededRows, repeatsHorizontally);
        WorldColumnAttributes = BuildColumnAttributes(world, BandRow(world), seededRows);
    }

    private void ApplyBackgroundTiles(NesTiledWorld world)
    {
        if (world.BackgroundTileIds is null)
        {
            return;
        }

        // Its palettes reach the attributes of every row it covers (PaletteCellAtScreenTile), its tiles the first 30, all
        // 64 columns of them, which leaves a HUD split no right name tables (ColumnsTaken). Its rows move down with the
        // scene's where the image starts above the scene (#3666).
        var below = BandRow(world) - world.StreamY;
        RowsTaken = Math.Max(RowsTaken, Math.Min(world.BackgroundHeight - world.BackgroundOffsetY + below, NesCameraConfig.FourScreenRows));
        for (var y = 0; y < world.BackgroundHeight; y++)
        {
            var targetY = y - world.BackgroundOffsetY + below;
            if (targetY is < 0 or >= 30)
            {
                continue;
            }

            for (var x = 0; x < 64; x++)
            {
                SetTile(x, targetY, world.BackgroundTileIds[y * world.BackgroundWidth + x % world.BackgroundWidth]);
            }
        }
    }

    private void ApplyWorldAttributes(NesTiledWorld world, int presentedWidth, int seededRows, bool repeatsHorizontally)
    {
        for (var nameTableY = 0; nameTableY < 2; nameTableY++)
        {
            for (var nameTableX = 0; nameTableX < 2; nameTableX++)
            {
                var nameTable = nameTableY * 2 + nameTableX;
                for (var attributeY = 0; attributeY < 8; attributeY++)
                {
                    for (var attributeX = 0; attributeX < 8; attributeX++)
                    {
                        var attributeByte = 0;
                        for (var quadrantY = 0; quadrantY < 2; quadrantY++)
                        {
                            for (var quadrantX = 0; quadrantX < 2; quadrantX++)
                            {
                                var baseX = nameTableX * 32 + attributeX * 4 + quadrantX * 2;
                                var baseY = nameTableY * 30 + attributeY * 4 + quadrantY * 2;
                                var slot = NesAttributePaletteVote.MostCommonSlot(
                                    baseX,
                                    baseY,
                                    (x, y) => PaletteCellAtScreenTile(world, x, y, presentedWidth, seededRows, repeatsHorizontally));
                                var shift = (quadrantY * 2 + quadrantX) * 2;
                                if (attributeY * 4 + quadrantY * 2 < 30)
                                {
                                    // The last attribute row's lower quadrants lie past the name table's 30 rows.
                                    quadrantPalettes[(baseY / 2 * 32) + (baseX / 2)] = (byte)(slot & 0x03);
                                }

                                attributeByte |= (slot & 0x03) << shift;
                            }
                        }

                        NameTable[nameTable * 1024 + 960 + attributeY * 8 + attributeX] = (byte)attributeByte;
                    }
                }
            }
        }
    }

    private NesPaletteCell PaletteCellAtScreenTile(NesTiledWorld world, int x, int y, int presentedWidth, int seededRows, bool repeatsHorizontally)
    {
        var worldY = y - BandRow(world);
        if (worldY >= 0 && worldY < seededRows && x >= 0 && x < presentedWidth && world.Width > 0
            && ImageColumn(x, world.Width, ImageStart(world), repeatsHorizontally) is { } column)
        {
            var index = worldY % world.Height * world.Width + column;
            return new NesPaletteCell(world.WorldPaletteSlots[index], world.WorldSourceTiles[index] != 0);
        }

        if (world.BackgroundPaletteSlots is null || x < 0 || world.BackgroundWidth <= 0)
        {
            return new NesPaletteCell(0, false);
        }

        var backgroundY = y + world.BackgroundOffsetY - (BandRow(world) - world.StreamY);
        if (backgroundY < 0 || backgroundY >= world.BackgroundHeight)
        {
            return new NesPaletteCell(0, false);
        }

        return new NesPaletteCell(world.BackgroundPaletteSlots[backgroundY * world.BackgroundWidth + x % world.BackgroundWidth], false);
    }

    // The name-table columns a seed fills for a world of width columns: the screen's at least, which a narrow world's
    // image may show from a start left of its column 0 (#3611), and at most the four-screen ring's.
    private static int InitialWorldSurfaceWidth(int width) =>
        Math.Min(
            NesTarget.Capabilities.BackgroundBufferTiles.Width,
            Math.Max(width, NesTarget.Capabilities.ScreenTiles.Width));

    // Reads a background palette cell straight from the imported world grid in source coordinates
    // (source column + source row), mirroring the row wrap of PaletteCellAtScreenTile so the
    // precomputed streamed-column attributes match the initial upload exactly.
    internal static NesPaletteCell PaletteCellAtSourceTile(NesTiledWorld world, int sourceX, int sourceRow, int seededRows)
    {
        if (world.Width <= 0 || sourceX < 0 || sourceX >= world.Width || sourceRow < 0 || sourceRow >= seededRows)
        {
            return new NesPaletteCell(0, false);
        }

        var index = sourceRow % world.Height * world.Width + sourceX;
        return new NesPaletteCell(world.WorldPaletteSlots[index], world.WorldSourceTiles[index] != 0);
    }

    // The attribute byte of a streamed column block, from the source-space cells, so it takes the
    // slot the initial upload would have given the same cells.
    private static byte SourceAttributeByte(NesTiledWorld world, int columnBlockX, int rowTop, int seededRows)
    {
        var attributeByte = 0;
        for (var quadrantY = 0; quadrantY < 2; quadrantY++)
        {
            for (var quadrantX = 0; quadrantX < 2; quadrantX++)
            {
                var slot = NesAttributePaletteVote.MostCommonSlot(
                    columnBlockX + quadrantX * 2,
                    rowTop + quadrantY * 2,
                    (x, y) => PaletteCellAtSourceTile(world, x, y, seededRows));
                var shift = (quadrantY * 2 + quadrantX) * 2;
                attributeByte |= (slot & 0x03) << shift;
            }
        }

        return (byte)attributeByte;
    }

    // Precomputes the attribute bytes for every source column of a wide (streamed) world so runtime
    // horizontal column streaming can refresh the NES attribute table instead of leaving stale palette
    // slots behind newly streamed tiles. One byte table per visible attribute row, indexed by source
    // column and filled per 4-column attribute block; the runtime picks the byte for the streamed source
    // column and writes it at the attribute address derived from the target buffer column.
    private static NesColumnAttributeStream? BuildColumnAttributes(NesTiledWorld world, int streamY, int seededRows)
    {
        if (world.Width <= 64)
        {
            return null;
        }

        // A nametable's attribute blocks start again at its row 0, so in four-screen nametables a band that goes
        // past row 30 takes its next block from row 30, in the attribute table of the nametable below (#1585).
        var bandEnd = streamY + world.Height;
        var blockCount = (world.Width + 3) / 4;
        var rows = new List<NesColumnAttributeRow>();
        for (var row = streamY; row < bandEnd;)
        {
            var nameTableTop = row / NesHardwareGeometry.NameTableRows * NesHardwareGeometry.NameTableRows;
            var blockTop = nameTableTop + ((row - nameTableTop) / 4 * 4);
            row = Math.Min(blockTop + 4, nameTableTop + NesHardwareGeometry.NameTableRows);
            var lowOffset = (blockTop - nameTableTop) / 4 * 8;
            var highOffset = nameTableTop / NesHardwareGeometry.NameTableRows * 0x08;
            var sourceRowTop = blockTop - streamY;
            var bytes = new byte[blockCount];
            for (var block = 0; block < blockCount; block++)
            {
                bytes[block] = SourceAttributeByte(world, block * 4, sourceRowTop, seededRows);
            }

            rows.Add(new NesColumnAttributeRow(lowOffset, highOffset, bytes));
        }

        return rows.Count == 0 ? null : new NesColumnAttributeStream(rows);
    }

    private static int NameTableTileOffset(int x, int y)
    {
        if (x is < 0 or > 63)
        {
            throw new InternalCompilerError("NES nametable tile X must be between 0 and 63.");
        }

        if (y is < 0 or > 59)
        {
            throw new InternalCompilerError("NES nametable tile Y must be between 0 and 59.");
        }

        var nameTableX = x / 32;
        var nameTableY = y / 30;
        var nameTableBase = (nameTableY * 2 + nameTableX) * 1024;
        return nameTableBase + (y % 30 * 32) + (x % 32);
    }
}
