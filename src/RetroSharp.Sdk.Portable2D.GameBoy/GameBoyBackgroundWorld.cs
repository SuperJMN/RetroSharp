namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The program's background: the background and window tilemaps the boot code uploads, and the
/// world the program loads or declares column by column, with the column tables the map streams
/// read. The background tile patterns the world uses are allocated by <see cref="Portable2DGameBoyBackgroundSetup"/>.
/// <paramref name="camera"/>: the program's camera, whose description says where it starts over a scene and where each
/// image shows its scene from (<see cref="SdkCameraStreamingFeatures.StartOver"/>, #3631): from the start column (#3626)
/// and the start row (#3636, #3662) where the image holds them, the program's one scene and each scene it activates.
/// </summary>
internal sealed class GameBoyBackgroundWorld(SdkCameraStreamingFeatures camera)
{
    private int worldMapStreamY;

    public byte[] TileMap { get; } = new byte[1024];

    public SortedDictionary<int, byte[]> MapColumns { get; } = [];

    public int MapColumnHeight { get; private set; }

    public SortedDictionary<int, byte[]> MapFlagColumns { get; } = [];

    public int MapFlagColumnHeight { get; private set; }

    public SortedDictionary<int, byte[]> BackgroundColumns { get; } = [];

    /// <summary>
    /// Rows the map data holds above the world: the world starts at background row <c>streamY</c>, so the data the
    /// camera streams by background row starts that many rows above it, with the static background in them. A world
    /// that repeats vertically starts at row 0.
    /// </summary>
    public int MapRowPadding => RepeatsWorldVertically ? 0 : worldMapStreamY;

    public WorldMap2D? WorldMap { get; private set; }

    public WorldTileGrid? WorldTileGrid { get; private set; }

    public GameBoyTiledWorldPack? PackedWorld { get; private set; }

    /// <summary>
    /// The backdrop tone (GameBoyTiledMap.BackdropTone) BGP at boot takes, and the glyphs are painted for: the loaded or
    /// startup scene's; with several scenes and no startup one, the tone most of them share, the first declared one's on
    /// a tie, so a run-time print shows unexchanged over the most scenes (#3293).
    /// </summary>
    public int BackdropTone { get; private set; }

    /// <summary>Scene.RepeatVertically: the world repeats every height rows, so the camera Y runs past it.</summary>
    public bool RepeatsWorldVertically { get; private set; }

    /// <summary>Scene.RepeatHorizontally: whether the program's one scene repeats every width columns (#3901, #4016).</summary>
    public bool RepeatsHorizontally { get; private set; }

    /// <summary>
    /// Whether the program shows one scene, not scenes it activates, whose camera reads the active scene's bounds at
    /// run time (GameBoySceneShownOnce.Active, #3596).
    /// </summary>
    public bool ShowsOneScene { get; set; } = true;

    /// <summary>
    /// The program shows one scene that does not declare horizontal repeat, so it shows once with the blank tile in the
    /// columns beside it, never its columns again (#3523, #3901).
    /// </summary>
    public bool ShowsSceneOnce => ShowsOneScene && WorldMap is not null && !RepeatsHorizontally;

    /// <summary>
    /// Where the camera and the image start over a scene of <paramref name="width"/> by <paramref name="height"/> cells
    /// whose band starts at background row <paramref name="streamY"/>, as the program's camera says
    /// (<see cref="SdkCameraStreamingFeatures.StartOver"/>): left of a scene narrower than the screen (#3626) and above
    /// one shorter than the playfield (#3636), so the screen shows it centred. Where the image holds the start, tilemap
    /// column 0 and tilemap row <paramref name="streamY"/> show the scene from it, so that SCX and SCY stay 0 and the
    /// cells a program writes at screen positions stay there.
    /// </summary>
    public SdkCameraStart StartOver(int width, int height, int streamY) => camera.StartOver(new Size2D(width, height), streamY);

    /// <summary>
    /// Where the camera and the image start over the program's one scene (<see cref="StartOver"/>); the origin in a
    /// program that activates scenes, whose start each activation keeps in RAM (GameBoyCameraStart, #3662).
    /// </summary>
    public SdkCameraStart Start => ShowsOneScene && WorldMap is { } map ? StartOver(map.Width, map.Height, worldMapStreamY) : default;

    // The world column tilemap column x of a scene of `width` columns shows, from the image's start.
    private int? ImageColumn(int x, int width, SdkCameraStart start) => SdkCameraStreamPlan.ImageColumn(x, start.ImageColumn, width, blanksPast: !RepeatsHorizontally);

    /// <summary>A loaded world: its backdrop, background stream rows, collision and tiles.</summary>
    internal void ApplyPackedWorld(GameBoyTiledWorldPack packed, string? sceneSymbol)
    {
        RepeatsHorizontally = camera.RepeatsHorizontally(sceneSymbol);
        PackedWorld = packed;
        BackdropTone = packed.BackdropTone;
        var map = packed.LoweredMap;
        if (packed.Bands.Count == 0)
        {
            ApplyBackgroundTiles(map); // the rows above a scene with bands are blank, as where the camera streams them
        }

        PopulateBackgroundStreamRows(map);
        var worldMap = new WorldMap2D(map.Width, map.Height, map.WorldFlags);
        var tileGrid = new WorldTileGrid(map.Width, map.Height, map.WorldTileIds);
        UseWorldMap(worldMap, tileGrid, map.StreamY, sceneSymbol, packed.Bands);
    }

    /// <summary>A Scene.Strip: the composed world, which repeats vertically.</summary>
    internal void ApplyWorldStrip(GameBoyTiledMap map)
    {
        var worldMap = new WorldMap2D(map.Width, map.Height, map.WorldFlags);
        var tileGrid = new WorldTileGrid(map.Width, map.Height, map.WorldTileIds);
        UseWorldMap(worldMap, tileGrid, map.StreamY, sceneSymbol: null);
        RepeatWorldVertically();
    }

    /// <summary>The composite world of several maps, showing the startup map.</summary>
    internal void ApplyCompositeWorld(GameBoyCompositeWorld plan)
    {
        PackedWorld = plan.CompositeWorld;
        var map = plan.CompositeWorld.LoweredMap;
        BackgroundColumns.Clear();
        var worldMap = new WorldMap2D(map.Width, map.Height, map.WorldFlags);
        var tileGrid = new WorldTileGrid(map.Width, map.Height, map.WorldTileIds);
        UseWorldMap(worldMap, tileGrid, streamY: 0, sceneSymbol: null);
        Array.Clear(TileMap);
        if (plan.StartupMapId != 0)
        {
            var startup = plan.Maps.Single(world => world.RuntimeId == plan.StartupMapId);
            startup.TileMap.CopyTo(TileMap, 0);
            BackdropTone = startup.World.BackdropTone;
        }
        else
        {
            BackdropTone = plan.Maps.GroupBy(world => world.World.BackdropTone).MaxBy(tone => tone.Count())!.Key;
        }
    }

    // The frontend refuses a second declaration (SdkVerticalRepeat.Require).
    internal void RepeatWorldVertically()
    {
        RepeatsWorldVertically = true;
        if (WorldMap is { } worldMap && WorldTileGrid is { } tileGrid)
        {
            ApplyWorldMapToTileMap(worldMap, tileGrid, worldMapStreamY, []);
        }
    }

    internal void UseWorldMap(WorldMap2D worldMap, WorldTileGrid tileGrid, int streamY, string? sceneSymbol, IReadOnlyList<LayerGroup>? bands = null)
    {
        RepeatsHorizontally = camera.RepeatsHorizontally(sceneSymbol);
        WorldMap = worldMap;
        WorldTileGrid = tileGrid;
        worldMapStreamY = streamY;
        GenerateMapColumnsFromWorldMap(worldMap, tileGrid);
        GenerateMapFlagColumnsFromWorldMap(worldMap);
        ApplyWorldMapToTileMap(worldMap, tileGrid, streamY, bands ?? []);
    }

    internal void SetTile(int x, int y, int tile)
    {
        TileMap[y * 32 + x] = (byte)tile;
    }

    private void ApplyBackgroundTiles(GameBoyTiledMap map)
    {
        if (map.BackgroundTileIds is null)
        {
            return;
        }

        var start = StartOver(map.Width, map.Height, map.StreamY);
        for (var y = 0; y < map.BackgroundHeight; y++)
        {
            var targetY = y - map.BackgroundOffsetY - start.ImageRow;
            if (targetY is < 0 or >= 32)
            {
                continue;
            }

            // The rows above the world are the scene's too, from the image's start: outside a scene that shows once, the
            // blank tile.
            for (var x = 0; x < 32; x++)
            {
                SetTile(
                    x,
                    targetY,
                    ImageColumn(x, map.Width, start) is null
                        ? 0
                        : map.BackgroundTileIds[y * map.BackgroundWidth + (x + start.ImageColumn) % map.BackgroundWidth]);
            }
        }
    }

    private void PopulateBackgroundStreamRows(GameBoyTiledMap map)
    {
        BackgroundColumns.Clear();

        if (map.BackgroundTileIds is null || map.StreamY <= 0)
        {
            return;
        }

        var height = map.StreamY;
        for (var x = 0; x < map.BackgroundWidth; x++)
        {
            var tiles = new byte[height];
            for (var row = 0; row < height; row++)
            {
                var backgroundY = row + map.BackgroundOffsetY;
                tiles[row] = backgroundY >= 0 && backgroundY < map.BackgroundHeight
                    ? map.BackgroundTileIds[backgroundY * map.BackgroundWidth + x]
                    : (byte)0;
            }

            BackgroundColumns[x] = tiles;
        }
    }

    private void GenerateMapColumnsFromWorldMap(WorldMap2D worldMap, WorldTileGrid tileGrid)
    {
        MapColumns.Clear();
        MapColumnHeight = worldMap.Height;
        for (var x = 0; x < worldMap.Width; x++)
        {
            var tiles = new byte[worldMap.Height];
            for (var y = 0; y < worldMap.Height; y++)
            {
                tiles[y] = CheckedByteTileId(tileGrid.TileIdAt(x, y), x, y);
            }

            MapColumns[x] = tiles;
        }
    }

    private void GenerateMapFlagColumnsFromWorldMap(WorldMap2D worldMap)
    {
        MapFlagColumns.Clear();
        MapFlagColumnHeight = worldMap.Height;
        for (var x = 0; x < worldMap.Width; x++)
        {
            var flags = new byte[worldMap.Height];
            for (var y = 0; y < worldMap.Height; y++)
            {
                flags[y] = CheckedByteFlags(worldMap.FlagsAt(x, y), x, y);
            }

            MapFlagColumns[x] = flags;
        }
    }

    private static byte CheckedByteTileId(int tileId, int x, int y)
    {
        if (tileId is < 0 or > 255)
        {
            throw new InternalCompilerError($"Game Boy scene tile ({x}, {y}) has invalid index {tileId} after lowering.");
        }

        return (byte)tileId;
    }

    private static byte CheckedByteFlags(WorldTileFlags flags, int x, int y)
    {
        var value = (int)flags;
        var allowedFlags = (int)(WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform) | WorldTileKinds.Mask;
        if (value < 0 || (value & ~allowedFlags) != 0)
        {
            throw new InternalCompilerError($"Game Boy scene tile ({x}, {y}) has invalid flags {value} after lowering.");
        }

        return (byte)value;
    }

    // A world that repeats vertically fills every tilemap row below the band with its rows in turn. Each tilemap column
    // shows the world column ImageColumn gives it: its columns in turn from the image's start, or, beside a world the
    // screen shows once, the blank tile: a loaded scene's boot image, or a scene's activation snapshot (#3596, #3626).
    // The world's rows start the image's start row below the band row, the blank tile above them (#3636). A band's rows
    // hold its columns from the one it is at with the camera at its start.
    private void ApplyWorldMapToTileMap(WorldMap2D worldMap, WorldTileGrid tileGrid, int streamY, IReadOnlyList<LayerGroup> bands)
    {
        var rowsToPreload = SdkCameraStreamPlan.SeededRows(32, worldMap.Height, streamY, RepeatsWorldVertically);
        var start = StartOver(worldMap.Width, worldMap.Height, streamY);
        var firstRow = streamY - start.ImageRow;
        var strips = LayerStrip.Of(bands);
        int? BandColumn(LayerGroup band, int x)
        {
            var first = (int)(band.X.At(start.Column * 8) >> 3);
            var column = first + ((x - first) & 31);
            return column >= 0 && column < worldMap.Width ? column : null;
        }

        for (var y = 0; y < rowsToPreload; y++)
        {
            var mover = LayerStrip.At(strips, y % worldMap.Height).Band;
            for (var x = 0; x < 32; x++)
            {
                SetTile(
                    x,
                    firstRow + y,
                    (mover is null ? ImageColumn(x, worldMap.Width, start) : BandColumn(mover, x)) is { } column
                        ? tileGrid.TileIdAt(column, y % worldMap.Height)
                        : 0);
            }
        }
    }
}
