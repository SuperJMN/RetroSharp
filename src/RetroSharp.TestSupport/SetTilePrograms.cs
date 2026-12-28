namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.Plugins.Portable2D;

/// <summary>
/// Programs over Tiled worlds whose tiles Scene.SetTile changes (#1502), which every target runs alike: a changed
/// cell collides and reads as its new tile, to the box queries, Scene.TileKindAt and the walk of Scene.TouchTiles; the change
/// list keeps 25 changes and refuses a 26th, while a changed cell takes a new tile in its own entry; a pixel
/// outside the world and a world without the tile change nothing; a changed collectible's cell is no collectible, while
/// a drawn tile of a kind the game collects is one, which Scene.Collect takes into its collected tile (#3710);
/// activation starts a world with no change; and the redraw queue refuses changes past what one vertical blank
/// redraws.
/// </summary>
/// <remarks>
/// The value world is 80x4 tiles of 8x8 (samples/shared/tile-pieces), row 3 solid ground: a wall at column 40 of row
/// 2, Coins at columns 44 and 45, a Spring at column 50 and a one-way ledge at column 52 of row 1. They lie past the
/// columns a world without a camera draws, so the values do not depend on the redraw queue.
/// </remarks>
internal static class SetTilePrograms
{
    public const string MapFileName = "settile.tmj";
    public const string SecondMapFileName = "settile-second.tmj";
    public const string ThirdMapFileName = "settile-third.tmj";

    private const string Kinds = "enum TileKind { None, Coin, Spring }";

    // The value world's tiles: 0 sky ("sky"), 1 ground (solid), 2 wall (solid, "wall"), 3 Coin collected into sky
    // ("coin"), 4 Spring ("spring"), 5 ledge (platform, "ledge"), 6 unnamed.
    private static readonly object[] ValueTiles =
    [
        Tile(0, ("name", "sky")),
        Tile(1, ("retrosharpCollision", "Solid")),
        Tile(2, ("retrosharpCollision", "Solid"), ("name", "wall")),
        Tile(3, ("kind", "Coin"), ("collected", "sky"), ("name", "coin")),
        Tile(4, ("kind", "Spring"), ("name", "spring")),
        Tile(5, ("retrosharpCollision", "Platform"), ("name", "ledge")),
    ];

    private static readonly Lazy<string> ValueDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 80, 4,
        (MapFileName, Enumerable.Range(0, 80 * 4).Select(cell => (Column: cell % 80, Row: cell / 80) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 40 } => 3,
            { Row: 2, Column: 44 or 45 } => 4,
            { Row: 2, Column: 50 } => 5,
            { Row: 1, Column: 52 } => 6,
            _ => 1,
        }).ToArray(), ValueTiles)));

    // A world of 64x4 tiles of the value world's, row 3 solid ground and a ledge at column 52 of row 1, with an empty
    // collision layer, so no cell of the map carries a flag, while the ledge Scene.SetTile draws still is a platform;
    // written twice, as the two worlds a program may activate, narrow enough for the NES to activate unstreamed.
    private static readonly Lazy<string> CollisionLayerDirectory = new(() => CollectiblePrograms.WorldWithCollisionLayer(
        "tile-pieces", 8, 64, 4,
        Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            { Row: 1, Column: 52 } => 6,
            _ => 1,
        }).ToArray(), ValueTiles, new int[64 * 4], MapFileName, SecondMapFileName));

    // Two worlds of 64x4 tiles of 8x8, row 3 solid ground. The first has its wall at column 30 of row 2; the second
    // names no wall.
    private static readonly Lazy<string> TwoWorldsDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 64, 4,
        (MapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 30 } => 3,
            _ => 1,
        }).ToArray(), ValueTiles),
        (SecondMapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"))])));

    // Two worlds of 32x4 tiles of 16x16 (samples/shared/collectibles), row 3 solid ground, narrow enough for the NES to
    // activate unstreamed (#3329). The first has a wall, the coin picture marked remembered, at column 3 of row 2,
    // column 5 of row 1, column 7 of row 2 and column 9 of row 2, where every screen shows them: four remembered cells
    // in two rows, more 16x16 redraws than one vertical blank's queue takes on any target. The wall is a Coin too,
    // collected into ground, as solid (#3480). Its sky and ground are not remembered. The second names no wall, and
    // the third is the second's map again.
    private static readonly Lazy<string> RememberedWorldsDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 32, 4,
        (MapFileName, Enumerable.Range(0, 32 * 4).Select(cell => (Column: cell % 32, Row: cell / 32) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 3 or 7 or 9 } or { Row: 1, Column: 5 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), RememberedTile(2, ("retrosharpCollision", "Solid"), ("name", "wall"), ("kind", "Coin"), ("collected", "ground"))]),
        NoWall(SecondMapFileName),
        NoWall(ThirdMapFileName)));

    private static (string FileName, int[] Data, object[]? Tiles) NoWall(string fileName) =>
        (fileName, Enumerable.Range(0, 32 * 4).Select(cell => cell / 32 == 3 ? 2 : 1).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"))]);

    /// <summary>The directory of the three worlds, the first's wall remembered, written once per test run.</summary>
    public static string RememberedWorldDirectory => RememberedWorldsDirectory.Value;

    // Two worlds of 64x4 tiles of 8x8 (samples/shared/tile-pieces), row 3 solid ground, narrow enough for the NES to
    // activate unstreamed (#3480): the first has a Coin at column 8 of row 1, collected into sky and not remembered;
    // Gems at columns 12 and 13 of row 1, collected into sky and remembered, and one more at column 1 of row 0, the cell
    // that holds the pixels (12, 1) and (13, 1), so a Gem read at a cell's column and row instead of its pixel is still
    // there; a Star at column 28 of row 1, collected into sky and remembered; and, of a kind the program never collects,
    // a Key at column 20, remembered and collected into sky, and a remembered Key tile at column 24 that names no
    // replacement, so no collectible. The second holds none of them.
    private static readonly Lazy<string> RememberedCollectiblesDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 64, 4,
        (MapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            { Row: 1, Column: 8 } => 4,
            { Row: 1, Column: 12 or 13 } or { Row: 0, Column: 1 } => 3,
            { Row: 1, Column: 20 } => 6,
            { Row: 1, Column: 24 } => 5,
            { Row: 1, Column: 28 } => 7,
            _ => 1,
        }).ToArray(), RememberedCollectibleTiles),
        (SecondMapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            _ => 1,
        }).ToArray(), RememberedCollectibleTiles)));

    // 0 sky ("sky"), 1 ground (solid), 2 Gem collected into sky and remembered, 3 Coin collected into sky, 4 Key
    // remembered, 5 Key collected into sky and remembered, 6 Star collected into sky and remembered.
    private static readonly object[] RememberedCollectibleTiles =
    [
        Tile(0, ("name", "sky")),
        Tile(1, ("retrosharpCollision", "Solid")),
        RememberedTile(2, ("kind", "Gem"), ("collected", "sky")),
        Tile(3, ("kind", "Coin"), ("collected", "sky")),
        RememberedTile(4, ("kind", "Key")),
        RememberedTile(5, ("kind", "Key"), ("collected", "sky")),
        RememberedTile(6, ("kind", "Star"), ("collected", "sky")),
    ];

    /// <summary>The directory of the two worlds whose Gems are remembered, written once per test run.</summary>
    public static string RememberedCollectibleDirectory => RememberedCollectiblesDirectory.Value;

    // Two worlds of 512x32 pixels with different tile sizes (16x16 and 8x8), each holding a remembered Coin at a
    // non-zero column and row so Portable2DMemory's variable shiftX and shiftY paths are both exercised (#4074).
    private static readonly Lazy<string> RememberedMixedCellSizesWorlds = new(() => CollectiblePrograms.Worlds(
        (MapFileName, "collectibles", 16, 32, 2, Enumerable.Range(0, 32 * 2).Select(cell => (Column: cell % 32, Row: cell / 32) switch
        {
            { Row: 1, Column: 0 } => 2,
            { Row: 1, Column: 2 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "floor")), Tile(1, ("retrosharpCollision", "Solid")), RememberedTile(2, ("kind", "Coin"), ("collected", "floor"))]),
        (SecondMapFileName, "tile-pieces", 8, 64, 4, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 5 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), RememberedTile(2, ("kind", "Coin"), ("collected", "sky"))])));

    /// <summary>The directory of the two worlds of different tile sizes whose Coins are remembered, written once per test run.</summary>
    public static string RememberedMixedCellSizesDirectory => RememberedMixedCellSizesWorlds.Value;

    // Two maps of tiles of 16x16 (samples/shared/collectibles, #3329): 'settile.tmj', 16x4, whose sky and ground
    // Scene.SetTile draws and whose eight walls along row 1 are remembered; and 'wide.tmj', 300x4, whose tileset names
    // no tile and marks its wall remembered, at column 5 and columns 290 to 296.
    private static readonly Lazy<string> RememberedLimitsMaps = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16,
        (MapFileName, 16, 4, Enumerable.Range(0, 16 * 4).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 3 } => 2,
            { Row: 1, Column: < 8 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), RememberedTile(2)]),
        ("wide.tmj", 300, 4, Enumerable.Range(0, 300 * 4).Select(cell => (Column: cell % 300, Row: cell / 300) switch
        {
            { Row: 3 } => 2,
            { Row: 1, Column: 5 or >= 290 and < 297 } => 3,
            _ => 1,
        }).ToArray(), [Tile(1, ("retrosharpCollision", "Solid")), RememberedTile(2)])));

    /// <summary>The directory of <see cref="RememberedLimitsProgram"/>'s maps, written once per test run.</summary>
    public static string RememberedLimitsDirectory => RememberedLimitsMaps.Value;

    /// <summary>
    /// A program that declares the eight-wall map as <paramref name="rooms"/> scenes and the wide map as one more, and
    /// changes a tile (#3329), or, when it <paramref name="collects"/>, takes a Coin instead (#3480): its scenes mark 8
    /// cells a room and 8 in the wide map, none of them a collectible, so the build need not read the collect's kind,
    /// which is a constant.
    /// </summary>
    public static string RememberedLimitsProgram(int rooms, bool collects = false) => $$"""
        enum TileKind { None, Coin }
        const i16 CoinKind = 1;

        {{string.Concat(Enumerable.Range(0, rooms).Select(room => $"SceneAsset Room{room} = Scene.Load(\"{MapFileName}\");\n"))}}
        SceneAsset Wide = Scene.Load("wide.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(Room0);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            {{(collects ? "u8 took = Scene.Collect(0, 16, 8, 8, CoinKind);" : "bool set = Scene.SetTile(0, 16, \"sky\");")}}
            while (true) { }
        }
        """;

    // 16x4 tiles of 16x16 (samples/shared/collectibles), as wide as every screen, so that a camera that does not
    // scroll shows it from column 0 (#3604): sky ("sky"), ground (solid, "ground"), and the coin picture as a tile of
    // its own ("coin") at column 7 of row 0.
    private static readonly Lazy<string> QueueDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 4,
        (MapFileName, Enumerable.Range(0, 16 * 4).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 3 } => 2,
            { Row: 0, Column: 7 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), Tile(2, ("name", "coin"))])));

    // Two worlds of 64x4 tiles of 8x8, row 3 solid ground, that name a "coin" of the value world's (#3710): the first's
    // tiles are the value world's, its coin collected into sky; the second's coin is collected into a Spring.
    private static readonly Lazy<string> TwoCoinsDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 64, 4,
        (MapFileName, Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : 1).ToArray(), ValueTiles),
        (SecondMapFileName, Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : 1).ToArray(),
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "spring"), ("name", "coin")), Tile(3, ("kind", "Spring"), ("name", "spring"))])));

    // A world of 64x4 tiles of 8x8, row 3 solid ground, whose coin is collected into a Spring the game collects too,
    // into sky (#3710).
    private static readonly Lazy<string> CoinIntoSpringDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 64, 4,
        (MapFileName, Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : 1).ToArray(),
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "spring"), ("name", "coin")), Tile(3, ("kind", "Spring"), ("collected", "sky"), ("name", "spring"))])));

    // Two worlds of 512x32 pixels: the first of 32x2 tiles of 16x16, which places a Coin of its own at column 2 of row 0,
    // collected into its "floor", and names no tile the second does; the second of 64x4 tiles of 8x8, the value world's,
    // whose coin Scene.SetTile draws (#3710). Scene.Collect then probes at the second's 8 pixels, not the first's 16.
    private static readonly Lazy<string> TwoCellSizesDirectory = new(() => CollectiblePrograms.Worlds(
        (MapFileName, "collectibles", 16, 32, 2, Enumerable.Range(0, 32 * 2).Select(cell => (Column: cell % 32, Row: cell / 32) switch
        {
            { Row: 1 } => 2,
            { Row: 0, Column: 2 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "floor")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "floor"))]),
        (SecondMapFileName, "tile-pieces", 8, 64, 4, Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : 1).ToArray(), ValueTiles)));

    // The queue world with its coin a Coin collected into sky (#3710): a coin Scene.SetTile draws is a collectible.
    private static readonly Lazy<string> DropDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 4,
        (MapFileName, Enumerable.Range(0, 16 * 4).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 3 } => 2,
            { Row: 0, Column: 7 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), Tile(2, ("name", "coin"), ("kind", "Coin"), ("collected", "sky"))])));

    /// <summary>The directory of the drop world, written once per test run.</summary>
    public static string DropWorldDirectory => DropDirectory.Value;

    // 48x9 tiles of 16x16 (samples/shared/collectibles), wider than every screen and the NES name tables: sky ("sky"),
    // ground on row 8 (solid, "ground"), and the coin picture as a tile of its own ("coin") at column 47 of row 0.
    private static readonly Lazy<string> ColumnDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 48, 9,
        (MapFileName, Enumerable.Range(0, 48 * 9).Select(cell => (Column: cell % 48, Row: cell / 48) switch
        {
            { Row: 8 } => 2,
            { Row: 0, Column: 47 } => 3,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), Tile(2, ("name", "coin"))])));

    /// <summary>The directory of the wide world of 16x16 tiles the camera streams, written once per test run.</summary>
    public static string ColumnWorldDirectory => ColumnDirectory.Value;

    // 32x4 tiles of 16x16 (512x64 pixels, unstreamed on every target): sky on rows 0-2 and solid ground on row 3, so
    // boxes past X = 256 exercise 16x16 cell-range packing (high byte non-zero), gapped changed cells with an unchanged
    // solid cell between them, adjacent changed cells, and multi-band splits (#4285).
    private static readonly Lazy<string> EastSixteenDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 32, 4,
        (MapFileName, Enumerable.Range(0, 32 * 4).Select(cell => cell / 32 == 3 ? 2 : 1).ToArray(),
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground"))])));

    // 144x4 tiles of 16x16 (samples/shared/collectibles), 2304 pixels wide, so its right end lies past 256 8x8 columns:
    // sky ("sky") and ground on row 3 except at column 2, so losing the high byte at column 130 turns a hit into a miss.
    // Camera queries reach the far end even where a target limits Scene.AabbTiles to a narrower scene.
    private static readonly Lazy<string> FarDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 144, 4,
        (MapFileName, Enumerable.Range(0, 144 * 4).Select(cell => (Column: cell % 144, Row: cell / 144) switch
        {
            { Row: 3, Column: not 2 } => 2,
            _ => 1,
        }).ToArray(), [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"))])));

    // 250x4 tiles of 8x8, all sky: a box at its right end reaches past the 256th column.
    private static readonly Lazy<string> LongRowDirectory = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 250, 4,
        (MapFileName, Enumerable.Repeat(1, 250 * 4).ToArray(),
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "wall"))])));

    // 2x128 tiles of 16x16 (samples/shared/collectibles), 256 8x8 rows tall, the tallest scene whose tiles change
    // (WorldCollectiblePlan.CellRows): sky ("sky") and ground on the last row (solid).
    private static readonly Lazy<string> TallDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 2, 128,
        (MapFileName, Enumerable.Range(0, 2 * 128).Select(cell => cell / 2 == 127 ? 2 : 1).ToArray(),
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"))])));

    // The 16x16 tiles of the collect worlds: sky ("sky"), ground (solid), and the coin picture as a Coin collected
    // into sky.
    private static readonly object[] CollectTiles =
        [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "sky"))];

    // The far world with Coins on row 2 at columns 2 and 3, and at columns 130 and 131, whose 8x8 columns share
    // their low byte with the first two's.
    private static readonly Lazy<string> FarCollectDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 144, 4,
        (MapFileName, Enumerable.Range(0, 144 * 4).Select(cell => (Column: cell % 144, Row: cell / 144) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 2 or 3 or 130 or 131 } => 3,
            _ => 1,
        }).ToArray(), CollectTiles)));

    // The tallest world whose tiles a program collects, 256 8x8 rows (WorldCollectiblePlan.CellRows), with Coins on
    // rows 1 and 127 at both columns, which hold 8x8 rows 2-3 and 254-255.
    private static readonly Lazy<string> TallCollectDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 2, 128,
        (MapFileName, Enumerable.Range(0, 2 * 128).Select(cell => cell / 2 is 1 or 127 ? 3 : 1).ToArray(), CollectTiles)));

    // 2x130 tiles of 16x16, 260 8x8 rows, with a Coin at column 0 of row 129, past the 256th 8x8 row.
    private static readonly Lazy<string> OverTallKindDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 2, 130,
        (MapFileName, Enumerable.Range(0, 2 * 130).Select(cell => cell == 2 * 129 ? 3 : 1).ToArray(), CollectTiles)));

    // A world of 48x15 tiles of 16x16, taller than the Game Boy, Master System and Game Gear screens (#1503): ground
    // on row 14, a "coin" tile at the top right, so a camera that follows a target both ways streams its rows.
    private static readonly Lazy<string> RowDirectory = new(() => RowWorld(48, 15, MapFileName));

    // The row world 144 tiles wide, 2304 pixels, so its right part lies past 256 8x8 columns.
    private static readonly Lazy<string> FarRowDirectory = new(() => RowWorld(144, 15, MapFileName));

    /// <summary>The directory of the tall world of 16x16 tiles whose rows the camera streams, written once per test run.</summary>
    public static string RowWorldDirectory => RowDirectory.Value;

    /// <summary>The directory of the tall row world 144 tiles wide (<see cref="FarRowGame"/>), written once per test run.</summary>
    public static string FarRowWorldDirectory => FarRowDirectory.Value;

    // The row world 16x9 tiles, 32x18 8x8 tiles, no taller than the Game Boy, Master System and Game Gear screens and no
    // wider than the Master System's, whose camera then streams its rows only.
    private static readonly Lazy<string> ShortRowDirectory = new(() => RowWorld(16, 9, MapFileName));

    /// <summary>The directory of the row world no taller than the screen, written once per test run.</summary>
    public static string ShortRowWorldDirectory => ShortRowDirectory.Value;

    // The row world 48 8x8 rows tall, whose ground rows, 46 and 47, share the Master System's name-table rows of
    // rows 18 and 19, past the first 16.
    private static readonly Lazy<string> DeepRowDirectory = new(() => RowWorld(48, 24, MapFileName));

    /// <summary>The directory of the row world 48 8x8 rows tall, written once per test run.</summary>
    public static string DeepRowWorldDirectory => DeepRowDirectory.Value;

    /// <summary>
    /// The directory of two far worlds (<see cref="FarActivatedGame"/>), each 144 tiles of 16x16 wide and
    /// <paramref name="height"/> tall, ground on the last row and a "coin" tile at the top right.
    /// </summary>
    public static string FarActivatedWorldsDirectory(int height) => RowWorld(144, height, MapFileName, SecondMapFileName);

    private static string RowWorld(int width, int height, params string[] fileNames) =>
        RowWorlds(fileNames.Select(fileName => (fileName, width, height)).ToArray());

    // Row worlds, each of its own shape: ground on the last row and a "coin" tile at the top right.
    private static string RowWorlds(params (string FileName, int Width, int Height)[] maps) => CollectiblePrograms.Worlds(
        "collectibles", 16,
        maps.Select(map => (map.FileName, map.Width, map.Height, Enumerable.Range(0, map.Width * map.Height).Select(cell => (Column: cell % map.Width, Row: cell / map.Width) switch
        {
            { Row: var row } when row == map.Height - 1 => 2,
            { Row: 0, Column: var column } when column == map.Width - 1 => 3,
            _ => 1,
        }).ToArray(), (object[]?)[Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid"), ("name", "ground")), Tile(2, ("name", "coin"))])).ToArray());

    /// <summary>The directory of the value world, written once per test run.</summary>
    public static string ValueWorldDirectory => ValueDirectory.Value;

    /// <summary>The directory of the worlds whose collision layer gives no cell a flag, written once per test run.</summary>
    public static string CollisionLayerWorldDirectory => CollisionLayerDirectory.Value;

    /// <summary>The directory of the two worlds <see cref="TwoWorldsProgram"/> activates, written once per test run.</summary>
    public static string TwoWorldDirectory => TwoWorldsDirectory.Value;

    /// <summary>The directory of the queue world, written once per test run.</summary>
    public static string QueueWorldDirectory => QueueDirectory.Value;

    /// <summary>The case that changes a cell of a world wider than 256 8x8 columns, past them.</summary>
    public const string FarChange = "Scene.SetTile changes a cell past 256 8x8 columns, and nothing past the scene's right edge";

    /// <summary>A program and the values it leaves on every target, over the value world unless it names its own.</summary>
    public sealed record Case(string Name, string Source, string Values, Lazy<string>? World = null)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Case> All { get; } =
    [
        new("A tile write preserves immutable locals that share names with the list",
            Program("""
                let list = (i16)480;
                let position = 16;
                bool placed = Scene.SetTile(list, position, "wall");
                i16 solid = Scene.AabbTiles(list, position, 8, 8, 1);
                """), "placed=1 solid=1"),
        new(
            "A changed cell collides and reads as its new tile, and the cells around it do not change",
            Program(
                """
                i16 before = Scene.AabbTiles(480, 16, 8, 8, 1);
                bool set = Scene.SetTile(484, 20, "wall");
                i16 after = Scene.AabbTiles(480, 16, 8, 8, 1);
                i16 unaligned = Scene.AabbTiles(474, 10, 8, 8, 1);
                i16 beside = Scene.AabbTiles(488, 16, 8, 8, 1);
                i16 top = Scene.AabbHitTop(476, 0, 16, 23, 1);
                i16 kind = Scene.TileKindAt(484, 20);
                bool spring = Scene.SetTile(488, 20, "spring");
                i16 springKind = Scene.TileKindAt(490, 22);
                i16 springSolid = Scene.AabbTiles(488, 16, 8, 8, 1);
                bool open = Scene.SetTile(320, 16, "sky");
                i16 opened = Scene.AabbTiles(318, 12, 6, 6, 1);
                i16 ground = Scene.AabbTiles(320, 24, 8, 8, 1);
                bool ledge = Scene.SetTile(496, 8, "ledge");
                i16 ledgeTop = Scene.AabbHitTop(496, 0, 8, 24, 4);
                i16 ledgeSolid = Scene.AabbTiles(496, 8, 8, 8, 1);
                """),
            // The wall at column 60 of row 2 tops at 16; the ledge at column 62 of row 1 at 8.
            "before=0 set=1 after=1 unaligned=1 beside=0 top=16 kind=0 spring=1 springKind=2 springSolid=0 open=1 opened=0 ground=1 ledge=1 ledgeTop=8 ledgeSolid=0"),
        new(
            "A box in one opened column still reaches the ground in the next row",
            Program(
                """
                bool open = Scene.SetTile(320, 16, "sky");
                i16 cell = Scene.AabbTiles(320, 16, 8, 8, 1);
                i16 ground = Scene.AabbTiles(320, 16, 8, 9, 1);
                """), "open=1 cell=0 ground=1"),
        new(
            "A box over a changed cell reads the world's cells beside it on its row, left of the scene too (#4127)",
            Program(
                """
                bool open = Scene.SetTile(528, 24, "sky");
                i16 before = Scene.AabbTiles(520, 24, 16, 8, 1);
                i16 after = Scene.AabbTiles(528, 24, 16, 8, 1);
                i16 opened = Scene.AabbTiles(528, 24, 8, 8, 1);
                i16 bottom = Scene.AabbTiles(528, 24, 8, 9, 1);
                i16 top = Scene.AabbHitTop(528, 8, 16, 24, 1);
                bool edge = Scene.SetTile(8, 24, "sky");
                i16 edgeOpened = Scene.AabbTiles(8, 24, 8, 8, 1);
                i16 leftGround = Scene.AabbTiles(-8, 24, 24, 8, 1);
                """),
            // The ground of column 66 opens to the sky, between the ground of columns 65 and 67, which the boxes over
            // it read from the world; the box over rows 1 to 3 hits on row 3, at 24. The ground of column 1 opens too:
            // the box from pixel -8 covers it and the ground of column 0 before it.
            "open=1 before=1 after=1 opened=0 bottom=0 top=24 edge=1 edgeOpened=0 leftGround=1"),
        new(
            "A walk of Scene.TouchTiles over a changed cell reads the kinds of a row longer than 256 pixels past it (#4127)",
            Program(
                """
                bool cut = Scene.SetTile(8, 16, "sky");
                i16 kinds = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(0, 16, 512, 8);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                }
                """),
            // The box covers columns 0..63 of row 2, whose cell of column 1 changed: past it, more than 256 pixels of
            // the row hold the Coins (1) of columns 44 and 45 and the Spring (2) of column 50.
            "cut=1 touched=3 kinds=22"),
        new(
            "A repeated walk of Scene.TouchTiles meets the kind a changed cell takes between the two walks (#256)",
            Program(
                """
                bool walled = Scene.SetTile(480, 16, "wall");
                u8 before = 0;
                TileTouch first = Scene.TouchTiles(480, 16, 16, 8);
                while (first.Next()) { before += 1; }
                bool sprung = Scene.SetTile(480, 16, "spring");
                u8 after = 0;
                i16 kind = 0;
                TileTouch second = Scene.TouchTiles(480, 16, 16, 8);
                while (second.Next()) { after += 1; kind = second.kind; }
                """),
            // The wall and the sky beside it have no kind. The Spring (2) takes the wall's entry in the change list.
            "walled=1 before=0 sprung=1 after=1 kind=2"),
        new(
            "A box that passes the first or the last column of a scene 250 tiles wide meets the change beside its edge (#256)",
            Program(
                """
                bool west = Scene.SetTile(0, 8, "wall");
                bool east = Scene.SetTile(1992, 16, "wall");
                i16 pastWest = Scene.AabbTiles(-20, 8, 30, 8, 1);
                i16 pastEast = Scene.AabbTiles(1980, 16, 100, 8, 1);
                i16 beside = Scene.AabbTiles(1880, 16, 100, 8, 1);
                """),
            // The second box ends in column 259, whose low byte lies left of the box's first column.
            "west=1 east=1 pastWest=1 pastEast=1 beside=0",
            LongRowDirectory),
        new(
            "The change list keeps 25 changes, refuses a 26th, and a changed cell takes a new tile in its own entry",
            Program(
                """
                i16 kept = 0;
                i16 cell = 0;
                while (cell < 25)
                {
                    if (Scene.SetTile(528 + (cell % 13) * 8, (cell / 13) * 8, "wall")) { kept += 1; }
                    cell += 1;
                }

                bool over = Scene.SetTile(624, 8, "wall");
                i16 overSolid = Scene.AabbTiles(624, 8, 8, 8, 1);
                i16 last = Scene.AabbTiles(616, 8, 8, 8, 1);
                bool again = Scene.SetTile(528, 0, "sky");
                i16 reopened = Scene.AabbTiles(528, 0, 8, 8, 1);
                i16 wall = Scene.AabbTiles(536, 0, 8, 8, 1);
                bool stillFull = Scene.SetTile(624, 8, "wall");
                """),
            "kept=25 over=0 overSolid=0 last=1 again=1 reopened=0 wall=1 stillFull=0"),
        new(
            "Cells changed out of the order of their rows and columns read, collide and change again as their own (#4071)",
            Program(
                """
                bool a = Scene.SetTile(600, 16, "wall");
                bool b = Scene.SetTile(616, 0, "wall");
                bool c = Scene.SetTile(544, 16, "spring");
                bool d = Scene.SetTile(576, 8, "wall");
                bool e = Scene.SetTile(520, 0, "wall");
                bool f = Scene.SetTile(560, 16, "wall");
                i16 kind = Scene.TileKindAt(546, 18);
                i16 solid = Scene.AabbTiles(600, 16, 8, 8, 1) + Scene.AabbTiles(616, 0, 8, 8, 1) + Scene.AabbTiles(576, 8, 8, 8, 1) + Scene.AabbTiles(520, 0, 8, 8, 1) + Scene.AabbTiles(560, 16, 8, 8, 1);
                i16 springSolid = Scene.AabbTiles(544, 16, 8, 8, 1);
                i16 between = Scene.AabbTiles(528, 0, 80, 8, 1);
                i16 lastRow = Scene.AabbTiles(552, 0, 16, 24, 1);
                i16 none = Scene.AabbTiles(584, 0, 8, 24, 1);
                i16 top = Scene.AabbHitTop(568, 0, 16, 24, 1);
                bool again = Scene.SetTile(576, 8, "sky");
                i16 reopened = Scene.AabbTiles(576, 8, 8, 8, 1);
                bool g = Scene.SetTile(512, 8, "wall");
                i16 gSolid = Scene.AabbTiles(512, 8, 8, 8, 1);
                i16 still = Scene.AabbTiles(520, 0, 8, 8, 1) + Scene.AabbTiles(560, 16, 8, 8, 1) + Scene.TileKindAt(544, 16);
                """),
            // Columns 65 to 77 of rows 0 to 2 are sky. The walls at (75, 2), (77, 0), (72, 1), (65, 0) and (70, 2) and
            // the Spring at (68, 2) are made in no order of rows or columns; row 0 has none between columns 66 and 75;
            // the box over columns 69 and 70 meets (70, 2) on its last row, the one over column 73 none, and the one
            // over columns 71 and 72 the wall at (72, 1), whose top is row 8. (72, 1) opened again reads the sky, and
            // (64, 1) joins the list among the changes of rows 0 and 2.
            "a=1 b=1 c=1 d=1 e=1 f=1 kind=2 solid=5 springSolid=0 between=0 lastRow=1 none=0 top=8 again=1 reopened=0 g=1 gSolid=1 still=4"),
        new(
            "Scene.SetTile changes nothing outside the scene",
            Program(
                """
                i16 left = -8;
                bool outside = Scene.SetTile(left, 16, "wall");
                bool below = Scene.SetTile(16, 40, "wall");
                bool right = Scene.SetTile(640, 16, "wall");
                bool inside = Scene.SetTile(632, 16, "wall");
                i16 solid = Scene.AabbTiles(632, 16, 8, 8, 1);
                Scene.SetTile(624, 16, "wall");
                i16 statement = Scene.AabbTiles(624, 16, 8, 8, 1);
                """),
            "outside=0 below=0 right=0 inside=1 solid=1 statement=1"),
        new(
            "A value call standing as a statement keeps its effects, through every kind of helper (#1511)",
            Program(
                """
                static class Doors
                {
                    static inline bool Wall(i16 x) { return Scene.SetTile(x, 16, "wall"); }
                    static bool Sky(i16 x) => Scene.SetTile(x, 16, "sky");
                    static inline bool Shut(i16 x) { return !Scene.SetTile(x, 16, "wall"); }
                    static inline bool Chain(i16 x) { return Doors.Wall(x); }
                    static inline bool Placed(i16 x) { bool placed = Scene.SetTile(x, 16, "wall"); return placed; }
                    static void Go() => Doors.Wall(536);
                    static i16 Take(i16 x) => Scene.Collect(x, 16, 8, 8, TileKind.Coin);
                    static bool Either(i16 x) => Scene.SetTile(x, 16, "sky") || Scene.SetTile(x + 8, 16, "sky");
                    static bool Both(i16 x) => Scene.SetTile(640, 16, "sky") && Scene.SetTile(x, 16, "sky");
                    static bool Pick(bool first, i16 x) => first ? Scene.SetTile(x, 16, "sky") : Scene.SetTile(x + 8, 16, "sky");
                    static bool Swap(i16 k, i16 x) => k switch { 0 => Scene.SetTile(x, 16, "sky"), _ => Scene.SetTile(x + 24, 16, "sky") };
                    static bool Ignore(bool placed) => true;
                }
                """,
                """
                Scene.SetTile(480, 16, "wall");
                i16 direct = Scene.AabbTiles(480, 16, 8, 8, 1);
                Doors.Wall(488);
                i16 block = Scene.AabbTiles(488, 16, 8, 8, 1);
                Doors.Sky(320);
                i16 arrow = Scene.AabbTiles(320, 16, 8, 8, 1);
                Doors.Shut(504);
                i16 negated = Scene.AabbTiles(504, 16, 8, 8, 1);
                Video.WaitVBlank();
                Doors.Chain(512);
                i16 chain = Scene.AabbTiles(512, 16, 8, 8, 1);
                Doors.Placed(520);
                i16 statements = Scene.AabbTiles(520, 16, 8, 8, 1);
                Doors.Go();
                i16 voidBody = Scene.AabbTiles(536, 16, 8, 8, 1);
                Video.WaitVBlank();
                Doors.Either(504);
                i16 either = Scene.AabbTiles(504, 16, 8, 8, 1);
                i16 orSkipped = Scene.AabbTiles(512, 16, 8, 8, 1);
                Doors.Both(520);
                i16 andSkipped = Scene.AabbTiles(520, 16, 8, 8, 1);
                Doors.Pick(direct == 0, 480);
                i16 notPicked = Scene.AabbTiles(480, 16, 8, 8, 1);
                i16 picked = Scene.AabbTiles(488, 16, 8, 8, 1);
                Scene.Collect(352, 16, 8, 8, TileKind.Coin);
                i16 collected = Scene.TileKindAt(352, 16);
                Doors.Take(360);
                i16 taken = Scene.TileKindAt(360, 16);
                Video.WaitVBlank();
                Doors.Swap(0, 512);
                i16 switched = Scene.AabbTiles(512, 16, 8, 8, 1);
                i16 skippedArm = Scene.AabbTiles(536, 16, 8, 8, 1);
                Doors.Swap(1, 496);
                i16 defaultArm = Scene.AabbTiles(520, 16, 8, 8, 1);
                Doors.Ignore(Scene.SetTile(480, 16, "sky"));
                i16 ignored = Scene.AabbTiles(480, 16, 8, 8, 1);
                Video.WaitVBlank();
                bool kept = Doors.Ignore(Scene.SetTile(480, 16, "wall"));
                i16 value = Scene.AabbTiles(480, 16, 8, 8, 1);
                i16 entered = 0;
                if (Doors.Ignore(Scene.SetTile(488, 16, "wall"))) { entered = 1; }
                i16 condition = Scene.AabbTiles(488, 16, 8, 8, 1);
                """),
            // The wall at column 40 opens into sky; the two Coins at columns 44 and 45 read as collected. The vertical
            // blanks empty the queue, which takes four changes a frame on the NES. ||, && and ?: keep their short circuit
            // over walls already changed, whose entries the change list holds already, as a switch keeps its arms; an
            // argument the helper never reads still runs, whether the call stands alone, gives a value or is a
            // condition (#1885).
            "direct=1 block=1 arrow=0 negated=1 chain=1 statements=1 voidBody=1 either=0 orSkipped=1 andSkipped=1 notPicked=1 picked=0 collected=0 taken=0 switched=0 skippedArm=1 defaultArm=0 ignored=0 value=1 entered=1 condition=1"),
        new(
            "An argument with effects runs once and in order beside the scene and input queries of its statement (#1885)",
            Program(
                """
                static class H
                {
                    static i16 Twice(i16 value) => value + value;
                    static i16 Pair(i16 a, i16 b) => a * 16 + b;
                    static i16 Dir(bool left, bool right) => left ? -1 : (right ? 1 : 0);
                    static bool Either(bool b) => b || b;
                }
                """,
                """
                i16 paired = H.Pair(Scene.TileKindAt(352, 16), H.Twice(Scene.Collect(352, 16, 8, 8, TileKind.Coin)));
                i16 summed = Scene.TileKindAt(360, 16) + H.Twice(Scene.Collect(360, 16, 8, 8, TileKind.Coin));
                i16 after = Scene.TileKindAt(352, 16) + Scene.TileKindAt(360, 16);
                while (H.Dir(Input.IsDown(Button.Left), Input.IsDown(Button.Right)) != 0) { Video.WaitVBlank(); Input.Poll(); }
                i16 still = 0;
                if (after == 0 && H.Dir(Input.IsDown(Button.Left), Input.IsDown(Button.Right)) == 0) { still = 1; }
                while (H.Either(Input.IsDown(Button.A))) { Video.WaitVBlank(); Input.Poll(); }
                """),
            // Each Coin reads as a Coin before the call that collects it and as sky after; the queries read what the
            // statement has done so far, so a read-only query in a loop condition is evaluated on each pass.
            "paired=18 summed=3 after=0 still=1"),
        new(
            "An argument with effects runs before the queries its helper reads after it, and a write before it runs first (#1885)",
            Program(
                """
                static class H
                {
                    static i16 Back(i16 a, i16 b) => b * 16 + a;
                    static i16 Left(i16 b) => Scene.TileKindAt(360, 16) * 16 + b;
                    static i16 Add(i16 a, i16 b) => a + b;
                    static i16 Twice(i16 v) => v + v;
                }
                """,
                """
                i16 back = H.Back(Scene.TileKindAt(352, 16), Scene.Collect(352, 16, 8, 8, TileKind.Coin));
                i16 left = H.Left(Scene.Collect(360, 16, 8, 8, TileKind.Coin));
                i16 x = 152;
                i16 moved = (x += 8) + Scene.AabbTiles(x * 2, 16, 8, 8, 1);
                i16 y = 4;
                i16 pair = H.Back(y, y = y + 30);
                i16 c = 0;
                i16 added = H.Add((c = 2) * 3, Scene.AabbTiles(312 + c * 4, 16, 8, 8, 1));
                i16 cast = (i16)(c = 3) + Scene.AabbTiles(320 + (c - 3) * 8, 16, 8, 8, 1);
                i16 twice = H.Twice((c = 4) * 3);
                """),
            // Back reads the Coin before it is collected and Left after; the wall at column 40 is where x * 2 reads
            // once x += 8 has run, and the assignment gives the new x. Back reads y before the write to it. The
            // writes to c, under an operator and a cast, run before the queries that find the wall with the new c,
            // and the one in the argument Twice reads twice runs once.
            "back=17 left=1 x=160 moved=161 pair=548 c=4 added=7 cast=4 twice=24"),
        new(
            "Camera box reads a changed cell and original ground beyond column 255",
            Program(
                """
                Camera.Init(288, 0, 8);
                Camera.SetPosition(2048, 0);
                Video.WaitVBlank();
                Camera.Apply();
                bool set = Scene.SetTile(2064, 48, "sky");
                i16 screen = 2064 - Camera.X();
                bool cleared = Camera.AabbOverlaps(screen, 48, 16, 16, 1);
                i16 neighbor = Camera.AabbHitTop(screen, 48, 24, 16, 1);
                """),
            "set=1 cleared=0 neighbor=48",
            FarDirectory),
        new(
            FarChange,
            Program(
                """
                bool far = Scene.SetTile(2288, 48, "sky");
                bool right = Scene.SetTile(2304, 48, "sky");
                Video.WaitVBlank();
                """),
            "far=1 right=0",
            FarDirectory),
        new(
            "A program that changes tiles and asks no query builds, without the routines that read changed cells",
            Program(
                """
                bool set = Scene.SetTile(320, 16, "sky");
                bool again = Scene.SetTile(320, 16, "wall");
                bool outside = Scene.SetTile(640, 16, "wall");
                """),
            "set=1 again=1 outside=0"),
        new(
            "A changed collectible's cell is no collectible, a collected cell reads as its collected tile, and a collected cell changed shows its new tile's kind",
            Program(
                """
                i16 coinKind = Scene.TileKindAt(352, 16);
                bool set = Scene.SetTile(352, 16, "wall");
                i16 taken = Scene.Collect(352, 16, 8, 8, TileKind.Coin);
                i16 kindAfter = Scene.TileKindAt(352, 16);
                i16 solid = Scene.AabbTiles(352, 16, 8, 8, 1);
                i16 takenNext = Scene.Collect(360, 16, 8, 8, TileKind.Coin);
                i16 collectedKind = Scene.TileKindAt(360, 16);
                bool setTaken = Scene.SetTile(360, 16, "spring");
                i16 springKind = Scene.TileKindAt(360, 16);
                i16 takenAgain = Scene.Collect(360, 16, 8, 8, TileKind.Coin);
                """),
            "coinKind=1 set=1 taken=0 kindAfter=0 solid=1 takenNext=1 collectedKind=0 setTaken=1 springKind=2 takenAgain=0"),
        new(
            "A coin Scene.SetTile draws is a collectible, which Scene.Collect takes once, into its collected tile, beside an authored coin",
            Program(
                """
                bool dropped = Scene.SetTile(336, 16, "coin");
                i16 droppedKind = Scene.TileKindAt(336, 16);
                i16 taken = Scene.Collect(336, 16, 8, 8, TileKind.Coin);
                i16 takenKind = Scene.TileKindAt(336, 16);
                i16 takenAgain = Scene.Collect(336, 16, 8, 8, TileKind.Coin);
                Video.WaitVBlank();
                bool beside = Scene.SetTile(344, 16, "coin");
                i16 both = Scene.Collect(344, 16, 16, 8, TileKind.Coin);
                i16 bothKinds = Scene.TileKindAt(344, 16) + Scene.TileKindAt(352, 16);
                """),
            // Columns 42 and 43 are sky, 44 an authored Coin: the box over 43 and 44 takes the drawn Coin and the authored
            // one, and both then read as sky. The vertical blank empties the queue, which takes four 8x8 writes a frame
            // on the NES.
            "dropped=1 droppedKind=1 taken=1 takenKind=0 takenAgain=0 beside=1 both=2 bothKinds=0"),
        new(
            "A walk of Scene.TouchTiles reads each tile as it is when the walk reaches it: one its handler took is passed, and one it set is met",
            Program(
                """
                i16 kinds = 0;
                i16 rows = 0;
                i16 columns = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(344, 8, 72, 16);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    rows = rows * 4 + touch.contact.row;
                    columns = columns * 16 + (touch.contact.column - 40);
                    if (touch.contact.column == 44)
                    {
                        Scene.Collect(360, 16, 8, 8, TileKind.Coin);
                        Scene.SetTile(376, 16, "spring");
                    }
                }
                """),
            // The box covers columns 43..51 of rows 1..2. Its first row has no kind. At the Coin (1) of column 44 the
            // handler takes the Coin of column 45, which then reads as sky, and sets a Spring (2) at column 47, where
            // the scene has sky: the walk passes the first and meets the second, then the scene's Spring at column 50.
            "touched=3 kinds=26 rows=42 columns=1146"),
        new(
            "A walk of Scene.TouchTiles meets a tile its handler sets further on in the row of the last tile it met there",
            Program(
                """
                i16 kinds = 0;
                i16 columns = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(344, 16, 48, 8);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    columns = columns * 16 + (touch.contact.column - 40);
                    if (touch.contact.column == 45) { Scene.SetTile(376, 16, "spring"); }
                }
                """),
            // The box covers columns 43..48 of row 2, whose Coins (1) of columns 44 and 45 are its only tiles with a
            // kind. At the second, the handler sets a Spring (2) at column 47, which the walk meets before the row
            // ends (#4773).
            "touched=3 kinds=22 columns=1111"),
        new(
            "A walk of Scene.TouchTiles meets a tile its handler sets in a row below that had no tile with a kind",
            Program(
                """
                i16 kinds = 0;
                i16 rows = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(344, 16, 72, 16);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    rows = rows * 4 + touch.contact.row;
                    if (touch.contact.column == 44) { Scene.SetTile(376, 24, "spring"); }
                }
                """),
            // The box covers columns 43..51 of rows 2..3: the Coins (1) of columns 44 and 45 and the Spring (2) of
            // column 50 in row 2, and the ground, without a kind, in row 3. At the first Coin the handler sets a
            // Spring at column 47 of row 3, which the walk meets when it reaches that row.
            "touched=4 kinds=90 rows=171"),
        new(
            "A box reads the changed cells on its first and last rows, above the scene too, and none it only reaches past them (#3933)",
            Program(
                """
                bool wall = Scene.SetTile(480, 8, "wall");
                i16 endsOn = Scene.AabbTiles(480, 1, 8, 8, 1);
                i16 endsBefore = Scene.AabbTiles(480, 0, 8, 8, 1);
                i16 startsOn = Scene.AabbTiles(480, 15, 8, 1, 1);
                i16 startsAfter = Scene.AabbTiles(480, 16, 8, 1, 1);
                bool top = Scene.SetTile(560, 0, "wall");
                i16 aboveScene = Scene.AabbTiles(560, -4, 8, 8, 1);
                i16 farAbove = Scene.AabbTiles(560, -30000, 8, 8, 1);
                i16 between = Scene.AabbTiles(520, 0, 8, 16, 1);
                """),
            // The wall at column 60 of row 1 covers pixel rows 8 to 15: a box ending on row 8 or starting on row 15
            // reads it, one ending on row 7 or starting on row 16 reads the sky. The wall at column 70 of row 0 lies on
            // the last rows of a box from row -4, and none of a box from row -30000. Column 65 has no change on the
            // rows the two changes cover.
            "wall=1 endsOn=1 endsBefore=0 startsOn=1 startsAfter=0 top=1 aboveScene=1 farAbove=0 between=0"),
        new(
            "A walk of Scene.TouchTiles reads a changed cell on the last row it answers, above the scene too (#3933)",
            Program(
                """
                bool spring = Scene.SetTile(240, 24, "spring");
                i16 kinds = 0;
                i16 rows = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(240, -32, 8, 64);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    rows = rows * 4 + touch.contact.row;
                }
                """),
            // The walk from row -32 answers eight rows of 8x8 cells, the last row 3, where the Spring (2), the only
            // change, replaces the ground: its first pixel row, 24, is 56 rows past the walk's first.
            "spring=1 touched=1 kinds=2 rows=3"),
        new(
            "A walk of Scene.TouchTiles meets the changed cells of its first and last columns, from left of the scene too (#3708)",
            Program(
                """
                bool first = Scene.SetTile(528, 0, "spring");
                bool last = Scene.SetTile(560, 8, "spring");
                bool beside = Scene.SetTile(568, 0, "spring");
                bool edge = Scene.SetTile(0, 16, "spring");
                i16 columns = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(528, 0, 40, 16);
                while (touch.Next())
                {
                    touched += 1;
                    columns = columns * 128 + touch.contact.column;
                }

                i16 leftColumn = -1;
                u8 leftTouched = 0;
                TileTouch left = Scene.TouchTiles(-16, 16, 24, 8);
                while (left.Next())
                {
                    leftTouched += 1;
                    leftColumn = left.contact.column;
                }
                """),
            // The box covers columns 66..70 of rows 0..1, of sky: the Spring of column 66 lies on row 0 and the one of
            // column 70 on row 1, so each change alone marks its row, and the one of column 71, beside the box, is not
            // met. The box from pixel -16 covers columns -2..0 of row 2, whose Spring lies in column 0. That a change
            // beside the box marks no row is a matter of cost, which ChangedCellQueryCostTests holds.
            "first=1 last=1 beside=1 edge=1 touched=2 columns=8518 leftTouched=1 leftColumn=0"),
        new(
            "A walk of Scene.TouchTiles passes a collected tile whose collected tile has no kind and meets the kinds after it",
            Program(
                """
                i16 taken = Scene.Collect(352, 16, 8, 8, TileKind.Coin);
                i16 kinds = 0;
                i16 columns = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(344, 8, 72, 16);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    columns = columns * 16 + (touch.contact.column - 40);
                }
                """),
            // The Coin of column 44 is taken before the walk, so it reads as sky: the walk meets the Coin of column 45
            // and the Spring of column 50.
            "taken=1 touched=2 kinds=6 columns=90"),
        new(
            "A walk of Scene.TouchTiles meets the Coin left in a box whose only other tile with a kind is a taken Coin",
            Program(
                """
                i16 taken = Scene.Collect(352, 16, 8, 8, TileKind.Coin);
                i16 kinds = 0;
                i16 columns = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(352, 16, 16, 8);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    columns = columns * 16 + (touch.contact.column - 40);
                }
                """),
            // The box covers the Coins of columns 44 and 45 in row 2: the first is taken, the second is still there.
            "taken=1 touched=1 kinds=1 columns=5"),
        new(
            "A box query finds a flag only a changed cell carries, in a scene whose collision layer gives no cell a flag (#1769)",
            Program(
                """
                i16 authored = Scene.AabbTiles(416, 8, 8, 8, 4);
                i16 before = Scene.AabbTiles(496, 8, 8, 8, 4);
                bool ledge = Scene.SetTile(496, 8, "ledge");
                i16 platform = Scene.AabbTiles(496, 8, 8, 8, 4);
                i16 platformTop = Scene.AabbHitTop(496, 0, 8, 24, 4);
                """),
            // The authored ledge at column 52 is no platform: the collision layer, not its tile, flags the map's cells.
            "authored=0 before=0 ledge=1 platform=1 platformTop=8",
            CollisionLayerDirectory),
        new(
            "Scene.Collect takes a coin Scene.SetTile draws in a scene that places no collectible (#3710)",
            Program(
                """
                bool dropped = Scene.SetTile(336, 16, "coin");
                i16 taken = Scene.Collect(336, 16, 8, 8, TileKind.Coin);
                i16 takenKind = Scene.TileKindAt(336, 16);
                """),
            "dropped=1 taken=1 takenKind=0",
            CollisionLayerDirectory),
        new(
            "A coin Scene.SetTile draws turns into the tile the active scene's tileset collects it into (#3710)",
            $$"""
            {{Kinds}}

            SceneAsset First = Scene.Load("{{MapFileName}}");
            SceneAsset Second = Scene.Load("{{SecondMapFileName}}");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Second);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                bool secondDropped = Scene.SetTile(336, 16, "coin");
                i16 secondTaken = Scene.Collect(336, 16, 8, 8, TileKind.Coin);
                i16 secondKind = Scene.TileKindAt(336, 16);
                u8 done = 1;
                while (true) { }
            }
            """,
            // The first scene collects the coin into sky (None), the second, active, into a Spring (2).
            "secondDropped=1 secondTaken=1 secondKind=2",
            TwoCoinsDirectory),
        new(
            "A coin Scene.SetTile draws is collected into a Spring, which Scene.Collect takes in turn (#3710)",
            Program(
                """
                bool dropped = Scene.SetTile(336, 16, "coin");
                i16 coin = Scene.Collect(336, 16, 8, 8, TileKind.Coin);
                i16 coinKind = Scene.TileKindAt(336, 16);
                i16 spring = Scene.Collect(336, 16, 8, 8, TileKind.Spring);
                i16 springKind = Scene.TileKindAt(336, 16);
                """),
            "dropped=1 coin=1 coinKind=2 spring=1 springKind=0",
            CoinIntoSpringDirectory),
        new(
            "Scene.Collect finds a coin Scene.SetTile draws between the probes of a scene of larger tiles (#3710)",
            $$"""
            {{Kinds}}

            SceneAsset First = Scene.Load("{{MapFileName}}");
            SceneAsset Second = Scene.Load("{{SecondMapFileName}}");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Second);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                bool dropped = Scene.SetTile(336, 16, "coin");
                i16 taken = Scene.Collect(328, 16, 24, 8, TileKind.Coin);
                u8 done = 1;
                while (true) { }
            }
            """,
            // A box from 328 to 351 probed every 16 pixels, the first scene's tiles, reads 328, 344 and 351, and misses
            // the coin at 336 to 343.
            "dropped=1 taken=1",
            TwoCellSizesDirectory),
        new(
            "In an activated scene whose collision layer gives no cell a flag, a box query finds the flag of a changed cell (#1769)",
            $$"""
            SceneAsset First = Scene.Load("{{MapFileName}}");
            SceneAsset Second = Scene.Load("{{SecondMapFileName}}");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Second);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 before = Scene.AabbTiles(496, 8, 8, 8, 4);
                bool ledge = Scene.SetTile(496, 8, "ledge");
                i16 platform = Scene.AabbTiles(496, 8, 8, 8, 4);
                i16 platformTop = Scene.AabbHitTop(496, 0, 8, 24, 4);
                u8 done = 1;
                while (true) { }
            }
            """,
            "before=0 ledge=1 platform=1 platformTop=8",
            CollisionLayerDirectory),
        // The tallest world whose tiles change, of 256 8x8 rows (WorldCollectiblePlan.CellRows): a change takes its last
        // row, and none below the world.
        new(
            "Scene.SetTile changes a cell in the 256th 8x8 row, and none past it",
            Program(
                """
                bool last = Scene.SetTile(0, 2040, "sky");
                bool past = Scene.SetTile(0, 2048, "sky");
                Video.WaitVBlank();
                """),
            "last=1 past=0",
            TallDirectory),
        // Scene.Collect and Scene.SetTile in that tallest world, down to its last row, whose calls leave the Coin at
        // the top to take: one cell, which every target's queue redraws beside nothing else.
        new(
            "Scene.Collect and Scene.SetTile down to the 256th 8x8 row reach their cells and none of the near ones",
            Program(
                """
                i16 last = Scene.Collect(0, 2032, 16, 16, TileKind.Coin);
                bool set = Scene.SetTile(16, 2032, "sky");
                i16 lastAgain = Scene.Collect(0, 2032, 32, 16, TileKind.Coin);
                i16 lastKind = Scene.TileKindAt(0, 2032);
                i16 near = Scene.Collect(0, 16, 16, 16, TileKind.Coin);
                """),
            "last=1 set=1 lastAgain=0 lastKind=0 near=1",
            TallCollectDirectory),
        // Horizontal bounds of changed cells (#4161): a single change at (360, 16) (pixels X 360..367, Y 16..23) is
        // skipped one pixel left and right and hit on its first and last pixels; Scene.TouchTiles keeps reading the
        // unchanged Coin at 352 and Spring at 400 outside its columns while seeing the replaced cell at 360; widening
        // the X bounds left to 0 and right to 520 covers negative boxes overlapping 0, interior boxes falling back to
        // the world (wall at 320, sky at 160), and the new right edge; and runtime-indexed struct array coordinates
        // with zero and non-zero offsets and byte-extended coordinates evaluate cleanly on every guard path.
        new(
            "Box queries and Scene.TouchTiles respect horizontal change bounds and runtime-indexed coordinates",
            $$"""
            {{Kinds}}

            struct Box
            {
                i16 x;
                i16 y;
            }

            void Main()
            {
                Scene.Load("{{MapFileName}}");
                Box boxes[2];
                u8 slot = 1;
                boxes[0].x = 320;
                boxes[0].y = 16;
                boxes[1].x = 344;
                boxes[1].y = 16;

                i16 idxZeroCount = Scene.AabbTiles(boxes[slot].x, boxes[slot].y, 16, 8, 1);
                i16 idxZeroOff = Scene.AabbTiles(boxes[0].x - 1, boxes[0].y, 8, 8, 1);

                bool setMid = Scene.SetTile(360, 16, "wall");
                i16 leftMiss = Scene.AabbTiles(344, 16, 16, 8, 1);
                i16 leftMissTop = Scene.AabbHitTop(344, 16, 16, 8, 1);
                i16 leftHit = Scene.AabbTiles(345, 16, 16, 8, 1);
                i16 leftHitTop = Scene.AabbHitTop(345, 16, 16, 8, 1);
                i16 rightHit = Scene.AabbTiles(367, 16, 16, 8, 1);
                i16 rightMiss = Scene.AabbTiles(368, 16, 16, 8, 1);
                i16 negMiss = Scene.AabbTiles(-16, 16, 16, 8, 1);

                i16 idxYMiss = Scene.AabbTiles(boxes[slot].x, boxes[slot].y - 16, 8, 8, 1);
                i16 idxXMiss = Scene.AabbTiles(boxes[slot].x, boxes[slot].y, 16, 8, 1);
                i16 idxXHit = Scene.AabbTiles(boxes[slot].x + 1, boxes[slot].y, 16, 8, 1);
                i16 idxRight = Scene.AabbTiles(boxes[slot].x + 24, boxes[slot].y, 8, 8, 1);

                TileTouch tLeft = Scene.TouchTiles(352, 16, 8, 8);
                u8 touchLeft = 0;
                while (tLeft.Next()) { touchLeft = (u8)tLeft.kind; }
                TileTouch tMid = Scene.TouchTiles(360, 16, 8, 8);
                u8 touchMid = 0;
                while (tMid.Next()) { touchMid = (u8)tMid.kind; }
                TileTouch tRight = Scene.TouchTiles(400, 16, 8, 8);
                u8 touchRight = 0;
                while (tRight.Next()) { touchRight = (u8)tRight.kind; }
                TileTouch tNegMiss = Scene.TouchTiles(-16, 16, 16, 8);
                u8 touchNegMiss = 0;
                while (tNegMiss.Next()) { touchNegMiss = (u8)tNegMiss.kind; }

                bool setLeft = Scene.SetTile(0, 16, "coin");
                bool setRight = Scene.SetTile(520, 16, "wall");
                TileTouch tNegHit = Scene.TouchTiles(-8, 16, 16, 8);
                u8 touchNegHit = 0;
                while (tNegHit.Next()) { touchNegHit = (u8)tNegHit.kind; }
                bool setLeftWall = Scene.SetTile(0, 16, "wall");
                i16 negOverlap = Scene.AabbTiles(-8, 16, 16, 8, 1);
                i16 negBefore = Scene.AabbTiles(-16, 16, 16, 8, 1);
                i16 midWall = Scene.AabbTiles(320, 16, 8, 8, 1);
                i16 midSky = Scene.AabbTiles(160, 16, 8, 8, 1);
                i16 farHit = Scene.AabbTiles(527, 16, 8, 8, 1);
                i16 farMiss = Scene.AabbTiles(528, 16, 8, 8, 1);

                u8 ux = 0;
                u8 uy = 16;
                i8 sx = -4;
                i8 sxNeg = -8;
                i8 sy = 16;
                i16 byteUnsigned = Scene.AabbTiles(ux, uy, 8, 8, 1);
                i16 byteSigned = Scene.AabbTiles(sx, sy, 8, 8, 1);
                i16 byteSignedMiss = Scene.AabbTiles(sx - 8, sy, 8, 8, 1);
                i16 byteSignedYMiss = Scene.AabbTiles(sxNeg, 24, 8, 8, 1);

                u8 done = 1;
                while (true) { }
            }
            """,
            "idxZeroCount=0 idxZeroOff=1 setMid=1 leftMiss=0 leftMissTop=-1 leftHit=1 leftHitTop=16 rightHit=1 rightMiss=0 negMiss=0 idxYMiss=0 idxXMiss=0 idxXHit=1 idxRight=0 touchLeft=1 touchMid=0 touchRight=2 touchNegMiss=0 setLeft=1 setRight=1 touchNegHit=1 setLeftWall=1 negOverlap=1 negBefore=0 midWall=1 midSky=0 farHit=1 farMiss=0 byteUnsigned=1 byteSigned=1 byteSignedMiss=0 byteSignedYMiss=0"),
        // 16x16 changed cells past X = 256 (#4285): columns 16 (X 256) and 18 (X 288) on solid row 3 open to sky with
        // unchanged solid column 17 (X 272) between them; then column 17 opens too so three adjacent changed cells span
        // the band, followed by unchanged solid column 19; and two-band queries span rows 2 and 3.
        new(
            "A 16x16 box past X 256 reads unchanged gaps, adjacent changed cells and multiple bands",
            Program(
                """
                bool set16 = Scene.SetTile(256, 48, "sky");
                Video.WaitVBlank();
                bool set18 = Scene.SetTile(288, 48, "sky");
                Video.WaitVBlank();
                i16 onlySky = Scene.AabbTiles(256, 48, 16, 16, 1);
                i16 gapHit = Scene.AabbTiles(256, 48, 48, 16, 1);
                bool set17 = Scene.SetTile(272, 48, "sky");
                Video.WaitVBlank();
                i16 adjMiss = Scene.AabbTiles(256, 48, 48, 16, 1);
                i16 adjEdgeHit = Scene.AabbTiles(256, 48, 50, 16, 1);
                i16 twoBandMiss = Scene.AabbTiles(256, 32, 48, 32, 1);
                i16 lowerBandTop = Scene.AabbHitTop(288, 32, 32, 32, 1);
                bool setRow2 = Scene.SetTile(272, 32, "ground");
                i16 upperBandTop = Scene.AabbHitTop(256, 32, 32, 32, 1);
                i16 eastOfWall = Scene.AabbTiles(288, 32, 16, 16, 1);
                """),
            "set16=1 set18=1 onlySky=0 gapHit=1 set17=1 adjMiss=0 adjEdgeHit=1 twoBandMiss=0 lowerBandTop=48 setRow2=1 upperBandTop=32 eastOfWall=0",
            EastSixteenDirectory),
    ];

    /// <summary>
    /// Scene.Collect and Scene.SetTile past 256 8x8 columns take and change the far cells, and none of the near cells
    /// whose columns share their low byte (#1667), on the targets whose queries read such a world.
    /// </summary>
    public static Case FarCollect { get; } = new(
        "Scene.Collect and Scene.SetTile past 256 8x8 columns reach the far cells and none of the near ones",
        Program(
            """
            i16 far = Scene.Collect(2080, 32, 16, 16, TileKind.Coin);
            bool set = Scene.SetTile(2096, 32, "sky");
            i16 farAgain = Scene.Collect(2080, 32, 32, 16, TileKind.Coin);
            i16 farKind = Scene.TileKindAt(2080, 32);
            i16 nearKind = Scene.TileKindAt(48, 32);
            i16 near = Scene.Collect(32, 32, 32, 16, TileKind.Coin);
            """),
        "far=1 set=1 farAgain=0 farKind=0 nearKind=1 near=2",
        FarCollectDirectory);

    /// <summary>
    /// Scene.TileKindAt past the 256th 8x8 row of a scene, on the targets whose kind read takes a word row (the Master
    /// System and the Game Gear): it reads that cell's kind, not the kind of the cell whose row shares its low byte.
    /// </summary>
    public static Case OverTallKind { get; } = new(
        "Scene.TileKindAt reads a cell past the 256th 8x8 row",
        Program(
            """
            i16 pastKind = Scene.TileKindAt(0, 2064);
            i16 nearKind = Scene.TileKindAt(0, 16);
            """),
        "pastKind=1 nearKind=0",
        OverTallKindDirectory);

    public static Xunit.TheoryData<string> Names
    {
        get
        {
            var names = new Xunit.TheoryData<string>();
            foreach (var program in All)
            {
                names.Add(program.Name);
            }

            return names;
        }
    }

    public static Case Named(string name) => All.Single(program => program.Name == name);

    public static void Assert<TMachine>(Case program, Func<string, string, CodegenRun<TMachine>> run) =>
        run(program.Source, (program.World ?? ValueDirectory).Value).AssertValues(program.Values);

    /// <summary>
    /// A program over two worlds it activates in turn: it changes a cell of the first, and none past its right edge,
    /// activates the second, whose tilesets name no wall, then the first again, which starts with no change
    /// (<see cref="TwoWorldValues"/>).
    /// </summary>
    public const string TwoWorldsProgram = """
        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            bool firstSet = Scene.SetTile(320, 16, "wall");
            i16 firstSolid = Scene.AabbTiles(320, 16, 8, 8, 1);
            bool firstPast = Scene.SetTile(512, 16, "wall");
            Video.WaitVBlank();

            Scene.BeginActivate(Second);
            bool pending = Scene.SetTile(240, 24, "sky");
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 secondSolid = Scene.AabbTiles(320, 16, 8, 8, 1);
            i16 secondUnder = Scene.AabbTiles(240, 24, 8, 8, 1);
            bool secondWall = Scene.SetTile(320, 16, "wall");
            bool secondSky = Scene.SetTile(320, 24, "sky");
            i16 secondGround = Scene.AabbTiles(320, 24, 8, 8, 1);
            Video.WaitVBlank();

            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 backSolid = Scene.AabbTiles(320, 16, 8, 8, 1);
            i16 backGround = Scene.AabbTiles(240, 24, 8, 8, 1);
            i16 backWall = Scene.AabbTiles(240, 16, 8, 8, 1);
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// A program over the two worlds that changes tiles and asks no query: it builds without the routines that read
    /// changed cells, which would read flags no query keeps (<see cref="TwoWorldsWithoutQueriesValues"/>).
    /// </summary>
    public const string TwoWorldsWithoutQueriesProgram = """
        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            bool firstSet = Scene.SetTile(320, 16, "wall");
            Video.WaitVBlank();
            Scene.BeginActivate(Second);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            bool secondWall = Scene.SetTile(320, 16, "wall");
            u8 done = 1;
            while (true) { }
        }
        """;

    public const string TwoWorldsWithoutQueriesValues = "firstSet=1 secondWall=0";

    // The first world's change does not reach the second, which has no wall to draw but has sky, nor does a change asked
    // for while the second's activation is pending, which every target refuses (#1694); back in the first, its own
    // wall stands and every changed cell shows its authored tile again.
    public const string TwoWorldValues =
        "firstSet=1 firstSolid=1 firstPast=0 pending=0 secondSolid=0 secondUnder=1 secondWall=0 secondSky=1 secondGround=0 backSolid=0 backWall=1 backGround=1";

    /// <summary>
    /// A program that runs its own loop over the two worlds whose wall is remembered (#3329): it builds ground on a sky
    /// cell, which is not remembered, and opens the first world's three wall cells, remembered, one a frame, goes to the
    /// second and back, and finds the walls open and the sky back; after Scene.Forget, activating the first again brings
    /// the walls back (<see cref="RememberedValues"/>). The ground is the first name it writes, so the sky the walls keep
    /// is a tile number other than 0.
    /// </summary>
    public const string RememberedProgram = $$"""
        enum TileKind { None, Coin }

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        [intrinsic("{{Portable2DPlugin.WorldSetTileOperationId}}")]
        extern u8 raw_set_tile(i16 x, i16 y, i16 tile);

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            bool built = Scene.SetTile(320, 16, "ground");
            Video.WaitVBlank();
            u8 opened = 0;
            if (Scene.SetTile(48, 32, "sky")) { opened += 1; }
            Video.WaitVBlank();
            if (Scene.SetTile(80, 16, "sky")) { opened += 1; }
            Video.WaitVBlank();
            if (Scene.SetTile(112, 32, "sky")) { opened += 1; }
            Video.WaitVBlank();

            Scene.BeginActivate(Second);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 secondOpen = Scene.AabbTiles(48, 16, 80, 32, 1);
            Video.WaitVBlank();

            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 wall = Scene.AabbTiles(48, 16, 80, 32, 1);
            i16 unbuilt = Scene.AabbTiles(320, 16, 16, 16, 1);
            bool closed = Scene.SetTile(48, 32, "wall");
            Video.WaitVBlank();
            bool reopened = Scene.SetTile(48, 32, "sky");
            Video.WaitVBlank();

            Scene.Forget();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 forgotten = Scene.AabbTiles(80, 16, 16, 16, 1);
            u8 unnamed = raw_set_tile(48, 32, (i16)opened + 37);
            u8 done = 1;
            while (true) { }
        }
        """;

    // The walls stay open and the sky comes back; a cell takes new tiles in its own entry after the restore; after
    // Scene.Forget the walls are back.
    // A tile number known only at run time that no name has changes nothing.
    public const string RememberedValues = "built=1 opened=3 secondOpen=0 wall=0 unbuilt=0 closed=1 reopened=1 forgotten=1 unnamed=0";

    /// <summary>
    /// A program that runs its own loop over the two worlds whose Gems are remembered (#3480): it takes the first world's
    /// first Gem, its Coin and its Star, goes to the second and back, and finds the Gem and the Star still taken and the
    /// Coin back; after Scene.Forget a box over the taken Gem and the other takes the other; activating the first again
    /// brings back the Gem taken before Scene.Forget, which it takes again, and keeps the one taken after it; and the
    /// next return keeps the Gem taken again (<see cref="RememberedCollectibleValues"/>). It never collects a Key, so the
    /// remembered Key is not a collectible of its own, and the Key tile needs no replacement.
    /// Its collects pass their kind down through a parameter of an inline function, as a game's helper would.
    /// </summary>
    public const string RememberedCollectibleProgram = """
        enum TileKind { None, Coin, Gem, Key, Star }

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        inline u8 Take(i16 x, i16 width, i16 kind) { return Scene.Collect(x, 8, width, 8, kind); }
        u8 TakeGem(i16 x, i16 width) { return Take(x, width, TileKind.Gem); }
        u8 TakeCoin() { return Take(64, 8, TileKind.Coin); }
        u8 TakeStar() { return Take(224, 8, TileKind.Star); }
        void Activate(SceneAsset scene) { Scene.BeginActivate(scene); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }

        void Main()
        {
            Video.Init();
            Activate(First);
            u8 gem = TakeGem(96, 8);
            u8 coin = TakeCoin();
            u8 star = TakeStar();
            Video.WaitVBlank();

            Activate(Second);
            Activate(First);
            i16 gemKind = Scene.TileKindAt(100, 12);
            u8 gemAgain = TakeGem(96, 8);
            u8 coinAgain = TakeCoin();
            u8 starAgain = TakeStar();
            Video.WaitVBlank();

            Scene.Forget();
            u8 forgetTook = TakeGem(96, 16);
            Video.WaitVBlank();
            Activate(First);
            u8 forgotten = TakeGem(96, 8);
            u8 kept = TakeGem(104, 8);
            Video.WaitVBlank();
            Activate(Second);
            Activate(First);
            u8 retaken = TakeGem(96, 8);
            u8 done = 1;
            while (true) { }
        }
        """;

    // The remembered Gem and Star stay taken, the Gem read as the sky's kind; the Coin is back. After Scene.Forget the
    // Gem taken before it is back and the one taken after it stays taken, and so does the first once taken again.
    public const string RememberedCollectibleValues = "gem=1 coin=1 star=1 gemKind=0 gemAgain=0 coinAgain=1 starAgain=0 forgetTook=1 forgotten=1 kept=0 retaken=0";

    /// <summary>
    /// Remembered collectibles across two worlds of different tile sizes (16x16 and 8x8, no Scene.SetTile): exercises
    /// Portable2DMemory's per-scene shiftX and shiftY locals (#4074).
    /// </summary>
    public const string RememberedMixedCellSizesProgram = """
        enum TileKind { None, Coin }

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        void Activate(SceneAsset scene) { Scene.BeginActivate(scene); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }

        void Main()
        {
            Video.Init();
            Activate(First);
            u8 first = Scene.Collect(32, 16, 16, 16, TileKind.Coin);
            Video.WaitVBlank();
            Activate(Second);
            u8 second = Scene.Collect(40, 16, 8, 8, TileKind.Coin);
            Video.WaitVBlank();
            Activate(First);
            i16 firstKind = Scene.TileKindAt(32, 16);
            u8 firstAgain = Scene.Collect(32, 16, 16, 16, TileKind.Coin);
            Activate(Second);
            i16 secondKind = Scene.TileKindAt(40, 16);
            u8 secondAgain = Scene.Collect(40, 16, 8, 8, TileKind.Coin);
            u8 done = 1;
            while (true) { }
        }
        """;

    public const string RememberedMixedCellSizesValues = "first=1 second=1 firstKind=0 firstAgain=0 secondKind=0 secondAgain=0";

    /// <summary>
    /// A game over the two worlds whose wall is remembered (#3329), with or without a camera that follows a target, at
    /// the world's origin in the first world and at its far end in the second: from its tenth frame it opens three of
    /// the first world's wall cells, one a frame, then builds ground on a sky cell, the first name it writes, so the sky
    /// is a tile number other than 0, collects the fourth wall cell, a Coin (#3480), draws the wall back into the third
    /// and collects it (#4074); on its twentieth frame it goes to
    /// the second world, on its thirtieth to the third, and on its fortieth back to the first, whose picture the follow
    /// settles back to the origin before it shows it (<see cref="AssertRemembered"/>). It goes as a door does, with the
    /// world held in a field (#3750), and records in OnSceneLoaded, in order, which world each load made active (two bits a load).
    /// </summary>
    public static string RememberedGame(bool follows) => $$"""
        import RetroSharp.Portable2D;

        enum TileKind { None, Coin }

        SceneAsset First = Scene.Load("{{MapFileName}}");
        SceneAsset Second = Scene.Load("{{SecondMapFileName}}");
        SceneAsset Third = Scene.Load("{{ThirdMapFileName}}");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct RememberGame : IGame, ISceneLoaded
        {
            Target target;
            u8 frames;
            u8 changed;
            u8 loads;
            u8 loadedWall;
            SceneAsset door;
            u8 order;

            void Start()
            {
                Scene.Activate(First);
                {{(follows ? "Camera.Follow(target);" : "")}}
            }

            // What a scene starts with, read where the game places it: a remembered cell shows its kept tile.
            void OnSceneLoaded()
            {
                bool wall = Scene.AabbTiles(48, 32, 16, 16, 1);
                loadedWall = 0;
                if (wall) { loadedWall = 1; }
                loads += 1;
                u8 id = 0;
                if (Scene.IsActive(First)) { id = 1; }
                if (Scene.IsActive(Second)) { id = 2; }
                if (Scene.IsActive(Third)) { id = 3; }
                order = (u8)(order * 4 + id);
            }

            void Draw() { }

            void Update()
            {
                if (frames == 13)
                {
                    bool built = Scene.SetTile(32, 16, "ground");
                    if (built) { changed += 1; }
                }

                if (frames == 14) { changed += Scene.Collect(144, 32, 16, 16, TileKind.Coin); }
                if (frames == 15) { if (Scene.SetTile(112, 32, "wall")) { changed += 1; } }
                if (frames == 16) { changed += Scene.Collect(112, 32, 16, 16, TileKind.Coin); }

                i16 x = 0;
                i16 y = 32;
                if (frames == 10) { x = 48; }
                if (frames == 11) { x = 80; y = 16; }
                if (frames == 12) { x = 112; }
                if (x != 0)
                {
                    bool opened = Scene.SetTile(x, y, "sky");
                    if (opened) { changed += 1; }
                }

                if (frames == 20) { target.x = 500; door = Second; Scene.Activate(door); }
                if (frames == 30) { target.x = 250; door = Third; Scene.Activate(door); }
                if (frames == 40) { target.x = 0; door = First; Scene.Activate(door); }
                if (frames < 200) { frames += 1; }
            }
        }

        void Main()
        {
            RememberGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The remembered game on a target: once it is back in the first world, the screen shows the sky the two
    /// remembered wall cells were opened to, the ground the authored collectible and the drawn-and-collected wall
    /// show, and the sky cell built on as sky again, where the world puts them, with every frame safe.
    /// </summary>
    public static void AssertRemembered(TileChangeMachine machine)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        // A 16x16 world cell as the screen shows it, pixel by pixel, the camera at its start: the world's origin, or above
        // it where the four rows show centred (#3635).
        string Cell((int Column, int Row) cell)
        {
            var top = machine.ShownCamera("the remembered game").Y;
            return string.Join(",", Enumerable.Range(0, 256).Select(pixel => machine.ScreenPixel((cell.Column * 16) + (pixel % 16), (cell.Row * 16) + (pixel / 16) - top)));
        }
        // Its four 8x8 tiles, which a collected cell takes from its replacement, while the NES keeps its colors.
        string Tiles((int Column, int Row) cell) =>
            string.Join(",", Enumerable.Range(0, 4).Select(tile => machine.ShownTile((cell.Column * 2) + (tile % 2), (cell.Row * 2) + (tile / 2))));
        (int Column, int Row)[] walls = [(3, 2), (5, 1)];
        var drawnCollected = (7, 2);
        var collected = (9, 2);
        var built = (2, 1);
        var (wall, sky, ground) = ("", "", "");
        var start = (0, 0);
        for (var i = 0; i < 120 && machine.Byte("game.frames") < 19; i++)
        {
            if (machine.Byte("game.frames") is > 0 and < 10)
            {
                (wall, sky, ground) = (Cell((3, 2)), Cell((3, 1)), Cell((2, 3)));
                start = machine.ShownCamera("the first world");
            }

            Step("opening and collecting the walls");
        }

        Xunit.Assert.True(wall.Split(',').Distinct().Count() > 1, "The wall's cell shows one color, which a blank screen shows too.");
        Xunit.Assert.True(wall != sky && ground != sky, "The wall or the ground shows as the sky does, so the case no longer tells them apart.");
        Xunit.Assert.Equal(7, machine.Byte("game.changed"));
        Xunit.Assert.All(walls, cell => Xunit.Assert.True(Cell(cell) == sky, $"The opened wall at {cell} does not show the sky."));
        Xunit.Assert.True(Cell(built) == ground, "The sky built on does not show the ground.");
        Xunit.Assert.True(Tiles(drawnCollected) == Tiles((2, 3)), "The drawn-and-collected wall does not show the ground's tiles.");
        Xunit.Assert.True(Tiles(collected) == Tiles((2, 3)), "The collected wall does not show the ground's tiles.");

        // From the request to go back on, no displayed frame shows an authored wall in its cell: the restore draws the
        // cells while the commit holds the display off. Once the first world is loaded again, every displayed frame
        // shows it from the camera's start, as at first: a follow shows the picture only once it has settled the camera
        // there.
        for (var i = 0; i < 400 && machine.Byte("game.frames") < 60; i++)
        {
            Step("going to the second and third worlds and back");
            Xunit.Assert.True(
                machine.Byte("game.frames") <= 40 || !machine.ShowsPicture || walls.Append(drawnCollected).Append(collected).All(cell => Cell(cell) != wall),
                $"On frame {frame} a remembered wall's cell shows the authored wall.");
            var shown = machine.Byte("game.loads") < 4 || !machine.ShowsPicture ? start : machine.ShownCamera($"frame {frame}");
            Xunit.Assert.True(shown == start, $"On frame {frame} the first world shows from {shown}, before the camera is back at its start {start}.");
        }

        Xunit.Assert.True(machine.ShowsPicture, "Back in the first world, the screen shows no picture.");
        Xunit.Assert.All(walls, cell => Xunit.Assert.True(Cell(cell) == sky, $"Back in the first world, the remembered wall at {cell} does not show the sky it was opened to."));
        Xunit.Assert.True(Cell(built) == sky, "Back in the first world, the sky built on does not show the sky.");
        Xunit.Assert.True(Tiles(drawnCollected) == Tiles((2, 3)), "Back in the first world, the drawn-and-collected remembered wall does not show the ground's tiles it was collected into.");
        Xunit.Assert.True(Tiles(collected) == Tiles((2, 3)), "Back in the first world, the remembered wall collected does not show the ground's tiles it was collected into.");
        Xunit.Assert.Equal(4, machine.Byte("game.loads"));
        // First, Second, Third, First: ((1 * 4 + 2) * 4 + 3) * 4 + 1.
        Xunit.Assert.Equal(109, machine.Byte("game.order"));
        Xunit.Assert.True(machine.Byte("game.loadedWall") == 0, "OnSceneLoaded, back in the first world, reads the authored wall at a remembered cell.");
    }

    /// <summary>
    /// The remembered game's build (#3750, #3486): its four activations share one Scene.Activate body, whatever
    /// world its field holds, and the scenes' memory holds the display once inside it.
    /// </summary>
    public static void AssertOneActivationACall(RetroSharp.Sdk.CompilerModel.BuildReportFunctionCosts? functions)
    {
        Xunit.Assert.NotNull(functions);
        int Copies(string function) => Xunit.Assert.Single(functions.Functions, cost => cost.Function == function).Copies;
        Xunit.Assert.Equal(1, Copies("Scene.Activate"));
        Xunit.Assert.Equal(1, Copies("__rs_scene_Hold"));
    }

    /// <summary>
    /// A game over the queue world that changes, on its tenth frame and the next, the four cells of row 1 that the
    /// screen shows at columns 1 to 4 into coins, counting the changes each frame takes and remembering each cell's
    /// (<see cref="AssertQueue"/>).
    /// </summary>
    public const string QueueGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct QueueGame : IGame
        {
            u8 frames;
            u8 first;
            u8 total;
            u8 done;

            void Start() { }

            void Draw() { }

            void Update()
            {
                if (frames >= 10)
                {
                    u8 taken = 0;
                    i16 column = 0;
                    while (column < 4)
                    {
                        u8 bit = (u8)(1 << column);
                        i16 x = 16 + column * 16;
                        if ((done & bit) == 0 && Scene.SetTile(x, 16, "coin"))
                        {
                            done |= bit;
                            taken += 1;
                        }

                        column += 1;
                    }

                    if (frames == 10)
                    {
                        first = taken;
                    }

                    total += taken;
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            QueueGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The queue game on a target: the first frame of its changes takes as many as the target's queue redraws in one
    /// vertical blank, fewer than its four, the next frames take the rest, and every changed cell shows the coin,
    /// with every frame safe.
    /// </summary>
    public static void AssertQueue(TileChangeMachine machine, int changesPerFrame)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 5; i++)
        {
            Step("before the changes");
        }

        var sky = machine.ShownTile(2, 2);
        var coin = machine.ShownTile(14, 0);
        Xunit.Assert.True(coin != sky, "The queue scene's coin is not told from the sky; the test cannot see a cell change.");
        Xunit.Assert.Equal(0, machine.Byte("game.total"));
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 30; i++)
        {
            Step("changing the cells");
        }

        Xunit.Assert.Equal(changesPerFrame, machine.Byte("game.first"));
        Xunit.Assert.Equal(4, machine.Byte("game.total"));
        for (var column = 1; column < 5; column++)
        {
            Xunit.Assert.True(machine.ShownTile(column * 2, 2) == coin, $"The cell at authored column {column}, row 1 shows tile {machine.ShownTile(column * 2, 2)}, not the coin's {coin}, once Scene.SetTile changed it.");
        }
    }

    // The changes ListProgram asks for, by authored cell of the queue world: into the empty list, last, first and between
    // others until 25 are kept, some changed again on the way; then new cells at every place of the full list, the kept
    // ones again, both ways, and cells outside the world.
    private static readonly (int Column, int Row, string Tile)[] ListChanges = CreateListChanges();

    private static (int Column, int Row, string Tile)[] CreateListChanges()
    {
        int[] cells = [14, 29, 1, .. Enumerable.Range(1, 29).Select(step => (14 + (step * 7)) % 30).Except([29, 1])];
        (int, int, string) At(int cell, string tile) => (cell % 10, cell / 10, tile);
        return
        [
            .. cells.Take(3).Select(cell => At(cell, "ground")),
            .. cells.Take(3).Select(cell => At(cell, "coin")),
            .. cells.Take(3).Select(cell => At(cell, "ground")),
            .. cells.Skip(3).Take(22).Select(cell => At(cell, "ground")),
            .. cells.Skip(25).Select(cell => At(cell, "ground")),
            .. cells.Take(25).Select(cell => At(cell, "sky")),
            .. cells.Skip(25).Select(cell => At(cell, "ground")),
            At(cells[0], "ground"),
            At(cells[24], "coin"),
            (16, 1, "ground"),
            (3, 4, "ground"),
        ];
    }

    /// <summary>
    /// A program over the queue world that asks for one change every four frames, first, last and between the ones it
    /// keeps, past the end of its change list and again in the cells it keeps, and reads each cell's collision
    /// (<see cref="AssertList"/>).
    /// </summary>
    public static string ListProgram { get; } = $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            u8 step = 0;
            u8 taken = 0;
            i16 solid = 0;
            Scene.Load("{{MapFileName}}");
            Video.WaitVBlank();
            {{string.Join("\n    ", ListChanges.Select(change => $$"""
                if (Scene.SetTile({{change.Column * 16}}, {{change.Row * 16}}, "{{change.Tile}}")) { taken += 1; }
                solid = Scene.AabbTiles({{change.Column * 16}}, {{change.Row * 16}}, 16, 16, 1);
                step += 1;
                Video.WaitVBlank(); Video.WaitVBlank(); Video.WaitVBlank(); Video.WaitVBlank();
                """))}}
            while (true) { Video.WaitVBlank(); }
        }
        """;

    /// <summary>
    /// The list program on a target, against a model of its own: a map of at most 25 changed cells, which takes a new
    /// tile for a cell it holds even when full. After every change the game has taken as many as the model, the cell
    /// collides as the model's tile, and every cell of the first three rows shows it, with every frame safe.
    /// </summary>
    public static void AssertList(TileChangeMachine machine)
    {
        var frame = 0;
        string Picture(int column, int row) =>
            string.Join(",", Enumerable.Range(0, 4).Select(tile => machine.ShownTile((column * 2) + (tile % 2), (row * 2) + (tile / 2))));
        void RunTo(int step)
        {
            for (var i = 0; i < 60 && machine.Byte("step") < step; i++)
            {
                machine.Frame($"frame {++frame} (change {step})");
            }

            machine.Frame($"frame {++frame} (change {step} redrawn)");
            Xunit.Assert.Equal(step, machine.Byte("step"));
        }

        RunTo(1);
        var pictures = new Dictionary<string, string> { ["sky"] = Picture(0, 0), ["coin"] = Picture(7, 0), ["ground"] = Picture(0, 3) };
        Xunit.Assert.Equal(3, pictures.Values.Distinct().Count());

        var changed = new Dictionary<(int Column, int Row), string>();
        var taken = 0;
        for (var step = 1; step <= ListChanges.Length; step++)
        {
            if (step > 1)
            {
                RunTo(step);
            }

            var (column, row, tile) = ListChanges[step - 1];
            var inside = column < 16 && row < 4;
            if (inside && (changed.ContainsKey((column, row)) || changed.Count < 25))
            {
                changed[(column, row)] = tile;
                taken++;
            }

            var what = $"change {step}, '{tile}' at ({column}, {row}), {changed.Count} kept";
            Xunit.Assert.True(machine.Byte("taken") == taken, $"{what}: the game has taken {machine.Byte("taken")} changes, not {taken}.");
            var solid = changed.GetValueOrDefault((column, row)) == "ground" ? 1 : 0;
            Xunit.Assert.True(!inside || machine.Word("solid") == solid, $"{what}: the cell reads solid {machine.Word("solid")}, not {solid}.");
            for (var cell = 0; cell < 16 * 3; cell++)
            {
                var (x, y) = (cell % 16, cell / 16);
                var expected = pictures[changed.GetValueOrDefault((x, y), (x, y) == (7, 0) ? "coin" : "sky")];
                Xunit.Assert.True(Picture(x, y) == expected, $"{what}: cell ({x}, {y}) shows {Picture(x, y)}, not {expected}.");
            }
        }

        Xunit.Assert.Equal(25, changed.Count);
    }

    /// <summary>
    /// A game over the drop world (#3710) that, on its tenth frame, draws a coin with Scene.SetTile in the sky cell the
    /// screen shows at authored column 1 of row 1, as an enemy leaves a heart, and on its twentieth and the next takes
    /// it with Scene.Collect, reading the cell's kind after each (<see cref="AssertDrop"/>).
    /// </summary>
    public const string DropGame = """
        import RetroSharp.Portable2D;

        enum TileKind { None, Coin }

        SceneAsset Level = Scene.Load("settile.tmj");

        struct DropGame : IGame
        {
            u8 frames;
            u8 dropped;
            i16 droppedKind;
            u8 taken;
            i16 takenKind;
            u8 again;

            void Start() { }

            void Draw() { }

            void Update()
            {
                if (frames == 10)
                {
                    if (Scene.SetTile(16, 16, "coin")) { dropped = 1; }
                    droppedKind = Scene.TileKindAt(16, 16);
                }

                if (frames == 20)
                {
                    taken = Scene.Collect(16, 16, 16, 16, TileKind.Coin);
                    takenKind = Scene.TileKindAt(16, 16);
                }

                if (frames == 21)
                {
                    again = Scene.Collect(16, 16, 16, 16, TileKind.Coin);
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            DropGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The drop game on a target: the sky cell shows the coin's picture once the coin is drawn, which reads as a Coin;
    /// Scene.Collect takes it once, and the cell then shows the sky's picture again and reads as sky; every frame is safe.
    /// </summary>
    public static void AssertDrop(TileChangeMachine machine)
    {
        var frame = 0;
        void RunTo(int frames, string what)
        {
            for (var i = 0; i < 60 && machine.Byte("game.frames") < frames; i++)
            {
                machine.Frame($"frame {++frame} ({what})");
            }
        }

        // The four 8x8 tiles the background shows for a 16x16 cell.
        string Picture(int column, int row) =>
            string.Join(",", Enumerable.Range(0, 4).Select(tile => machine.ShownTile((column * 2) + (tile % 2), (row * 2) + (tile / 2))));
        RunTo(5, "before the drop");
        var sky = Picture(0, 0);
        var coin = Picture(7, 0);
        Xunit.Assert.True(coin != sky, "The drop scene's coin is not told from the sky; the test cannot see the cell change.");
        Xunit.Assert.Equal(sky, Picture(1, 1));
        RunTo(15, "the coin drawn");
        Xunit.Assert.Equal(1, machine.Byte("game.dropped"));
        Xunit.Assert.Equal(1, machine.Word("game.droppedKind"));
        Xunit.Assert.True(Picture(1, 1) == coin, $"The cell shows {Picture(1, 1)}, not the coin's {coin}, once Scene.SetTile drew the coin.");
        RunTo(30, "the coin taken");
        Xunit.Assert.Equal(1, machine.Byte("game.taken"));
        Xunit.Assert.Equal(0, machine.Word("game.takenKind"));
        Xunit.Assert.Equal(0, machine.Byte("game.again"));
        Xunit.Assert.True(Picture(1, 1) == sky, $"The cell shows {Picture(1, 1)}, not the sky's {sky}, once Scene.Collect took the coin drawn there.");
    }

    /// <summary>
    /// A game over the queue world whose camera follows a target near its left: on its tenth frame it asks
    /// Camera.AabbOverlaps and Camera.AabbHitTop, as RetroSharp.Kinematics does, about cells it changes, one a frame, at
    /// the screen X the camera shows them at (<see cref="AssertCamera"/>).
    /// </summary>
    public const string CameraGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct CameraGame : IGame
        {
            Target target;
            u8 frames;
            u8 before;
            u8 after;
            i16 top;
            u8 opened;
            i16 belowOpened;
            u8 ground;

            void Start()
            {
                target.x = 32;
                target.y = 16;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                // One change a frame: the NES redraws one 16x16 tile a vertical blank. The camera boxes take screen X, the
                // world X less the camera's.
                i16 left = 0 - Camera.X();
                if (frames == 10)
                {
                    if (Camera.AabbOverlaps(left + 16, 16, 16, 16, 1)) { before = 1; }
                    Scene.SetTile(16, 16, "ground");
                    if (Camera.AabbOverlaps(left + 20, 12, 16, 16, 1)) { after = 1; }
                    top = Camera.AabbHitTop(left + 16, 0, 16, 32, 1);
                }

                if (frames == 11)
                {
                    Scene.SetTile(32, 48, "sky");
                    if (Camera.AabbOverlaps(left + 36, 48, 8, 16, 1)) { opened = 1; }
                    belowOpened = Camera.AabbHitTop(left + 36, 40, 8, 24, 1);
                    if (Camera.AabbOverlaps(left + 64, 48, 16, 16, 1)) { ground = 1; }
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            CameraGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The camera game on a target: before the change the cell is sky; once it is ground, a camera box over it hits it
    /// and its top is the cell's; the opened ground cell no longer collides and a box over it finds nothing below; the
    /// ground beside it still collides.
    /// </summary>
    public static void AssertCamera(TileChangeMachine machine)
    {
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 20; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Xunit.Assert.Equal(0, machine.Byte("game.before"));
        Xunit.Assert.Equal(1, machine.Byte("game.after"));
        Xunit.Assert.Equal(16, machine.Word("game.top"));
        Xunit.Assert.Equal(0, machine.Byte("game.opened"));
        Xunit.Assert.Equal(-1, machine.Word("game.belowOpened"));
        Xunit.Assert.Equal(1, machine.Byte("game.ground"));
    }

    /// <summary>
    /// What Scene.SetTile costs the queries, in spans the program marks over the value world: a 16x16 box query with no
    /// change kept (span 1), with one kept away from the box (3), over a changed cell (5), a hit top over it (7),
    /// Scene.TileKindAt of a changed cell (9) and of an unchanged one with a change kept (13), and a change of a cell
    /// the background does not show (11). <see cref="CostBaseline"/> marks the same queries in a program without
    /// Scene.SetTile.
    /// </summary>
    public static string CostProgram => Program(
        """
        u8 mark = 0;
        mark = 1;
        i16 none = Scene.AabbTiles(480, 16, 16, 16, 1);
        mark = 2;
        bool far = Scene.SetTile(600, 0, "wall");
        mark = 3;
        i16 away = Scene.AabbTiles(480, 16, 16, 16, 1);
        mark = 4;
        bool near = Scene.SetTile(484, 20, "wall");
        mark = 5;
        i16 over = Scene.AabbTiles(480, 16, 16, 16, 1);
        mark = 6;
        mark = 7;
        i16 top = Scene.AabbHitTop(480, 8, 16, 16, 1);
        mark = 8;
        mark = 9;
        i16 kind = Scene.TileKindAt(484, 20);
        mark = 10;
        mark = 11;
        bool set = Scene.SetTile(504, 20, "spring");
        mark = 12;
        mark = 13;
        i16 plain = Scene.TileKindAt(400, 20);
        mark = 14;
        """);

    /// <summary>The queries of <see cref="CostProgram"/> in a program without Scene.SetTile, in the same spans.</summary>
    public static string CostBaseline => Program(
        """
        u8 mark = 0;
        mark = 1;
        i16 none = Scene.AabbTiles(480, 16, 16, 16, 1);
        mark = 2;
        mark = 7;
        i16 top = Scene.AabbHitTop(480, 8, 16, 16, 1);
        mark = 8;
        mark = 9;
        i16 kind = Scene.TileKindAt(484, 20);
        mark = 10;
        mark = 13;
        i16 plain = Scene.TileKindAt(400, 20);
        mark = 14;
        """);

    /// <summary>The spans of <paramref name="run"/>, for a message: span start and cycles.</summary>
    public static string Spans<TMachine>(CodegenRun<TMachine> run) =>
        string.Join(" ", new[] { 1, 3, 5, 7, 9, 11, 13 }.Where(from => run.MarkWrites.Any(write => write.Value == from)).Select(from => $"{from}:{run.SpanCycles(from)}"));

    /// <summary>
    /// A managed game that changes a tile, or collects, after Scene.Activate in the same Update, which the pending
    /// activation would undo or keep for the wrong world (<see cref="ActivateThenChangeMessage"/>).
    /// </summary>
    public static string ActivateThenChangeGame(string change) => $$"""
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        enum TileKind { None, Coin, Spring }

        struct ActivateGame : IGame
        {
            u8 coins;

            void Start() { }

            void Draw() { }

            void Update()
            {
                if (Input.WasPressed(Button.A))
                {
                    Scene.Activate(Level);
                    {{change}}
                }
            }
        }

        void Main()
        {
            ActivateGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>What the build says of <see cref="ActivateThenChangeGame"/>, naming the call.</summary>
    public static string ActivateThenChangeMessage(string call) =>
        $"{call} depends on the active scene after Scene.Activate. Return from this callback or guard the operation with !Scene.IsActivating().";

    /// <summary>
    /// A game over the tall row world whose camera follows a target at its top (#1503): on its tenth frame it changes four
    /// cells of authored row 13 two columns apart, off the screen, then one of row 12 in a column of its own, and one of
    /// row 13 twenty columns away, which no streamed row shows beside the others (<see cref="AssertRowCap"/>).
    /// </summary>
    public const string RowCapGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct CapGame : IGame
        {
            Target target;
            u8 frames;
            u8 first;
            u8 second;
            u8 third;
            u8 fourth;
            u8 other;
            u8 far;

            void Start()
            {
                target.x = 16;
                target.y = 16;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (frames == 10)
                {
                    if (Scene.SetTile(64, 208, "coin")) { first = 1; }
                    if (Scene.SetTile(96, 208, "coin")) { second = 1; }
                    if (Scene.SetTile(128, 208, "coin")) { third = 1; }
                    if (Scene.SetTile(160, 208, "coin")) { fourth = 1; }
                    if (Scene.SetTile(176, 192, "coin")) { other = 1; }
                    if (Scene.SetTile(384, 208, "coin")) { far = 1; }
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            CapGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// A game over the far row world whose camera follows a target at its top: on its tenth frame it changes the cell
    /// of authored row 13 at 8x8 column 262, off the screen, then moves the target down until that row streams in
    /// beside the camera's left columns, among them column 6, which shares the changed column's low byte.
    /// </summary>
    public const string FarRowGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct FarRowGame : IGame
        {
            Target target;
            u8 frames;
            u8 far;

            void Start()
            {
                target.x = 16;
                target.y = 16;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (frames == 10)
                {
                    if (Scene.SetTile(2096, 208, "coin")) { far = 1; }
                }

                if (frames > 10 && target.y < 200)
                {
                    target.y += 2;
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            FarRowGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// A game over the two far worlds (<see cref="FarActivatedWorldsDirectory"/>) that activates the second, which
    /// starts 288 8x8 columns into the camera's map, and moves the target its camera follows right until the camera
    /// stops at the level's right edge; it then changes the cell at column 136, row 2, whose 8x8 columns 272 and 273
    /// lie past the level's first 256, to the "coin" tile.
    /// </summary>
    public const string FarActivatedGame = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Level = Scene.Load("settile-second.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct FarActivatedGame : IGame
        {
            Target target;
            u8 far;

            void Start()
            {
                target.x = 16;
                target.y = 16;
                Scene.Activate(Level);
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (target.x < 2288)
                {
                    target.x += 2;
                    return;
                }

                if (far == 0 && Scene.SetTile(2176, 32, "coin")) { far = 1; }
            }
        }

        void Main()
        {
            FarActivatedGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The row cap game on a target: a row the camera streams takes <paramref name="cellsPerRow"/> changed 16x16 cells and
    /// refuses one more for as long as they stay changed, while the next row takes its own, and so does the same row far
    /// enough away that no streamed row shows both.
    /// </summary>
    public static void AssertRowCap(TileChangeMachine machine, int cellsPerRow)
    {
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 20; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Xunit.Assert.Equal(20, machine.Byte("game.frames"));
        var taken = string.Join(" ", new[] { "first", "second", "third", "fourth" }.Select((name, index) => $"{name}={(index < cellsPerRow ? 1 : 0)}"));
        Xunit.Assert.Equal(
            $"{taken} other=1 far=1",
            $"first={machine.Byte("game.first")} second={machine.Byte("game.second")} third={machine.Byte("game.third")} fourth={machine.Byte("game.fourth")} other={machine.Byte("game.other")} far={machine.Byte("game.far")}");
    }

    /// <summary>
    /// The directory of two row worlds (<see cref="CrowdedEdgesGame"/>), each 72 tiles of 16x16 wide and 15 tall, ground
    /// on the last row and a "coin" tile at the top right: together wider than 255 8x8 columns, which the Game Boy
    /// streams with its packed camera, and so does the NES.
    /// </summary>
    public static string CrowdedEdgesWorldsDirectory => RowWorld(72, 15, MapFileName, SecondMapFileName);

    /// <summary>
    /// The directory of the two row worlds of <see cref="CrowdedEdgesGame"/> within 255 8x8 columns together, the first
    /// 16 tiles of 16x16 wide and the second 72, which the Game Boy streams with its plain camera.
    /// </summary>
    public static string CrowdedEdgesNarrowWorldsDirectory => RowWorlds((MapFileName, 16, 15), (SecondMapFileName, 72, 15));

    /// <summary>
    /// A game over the two row worlds (<see cref="CrowdedEdgesWorldsDirectory"/>) that activates the second and follows a
    /// target at its top left: it changes nine cells of authored column 64, one below the other, then five of authored
    /// row 13 side by side, all off the screen, one a frame, counting those that took; then its target goes right until
    /// the camera streams column 64 in, back left to where the camera shows the scene's first column at its left, also
    /// over a scene that repeats, and down until it streams row 13 in (<see cref="AssertCrowdedEdges"/>).
    /// </summary>
    public const string CrowdedEdgesGame = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Level = Scene.Load("settile-second.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct CrowdGame : IGame
        {
            Target target;
            u8 taken;
            u8 phase;
            i16 nextX;
            i16 nextY;

            void Start()
            {
                target.x = 16;
                target.y = 16;
                nextX = 64;
                Scene.Activate(Level);
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (taken < 9)
                {
                    if (Scene.SetTile(1024, nextY, "coin")) { taken += 1; nextY += 16; }
                    return;
                }

                if (taken < 14)
                {
                    if (Scene.SetTile(nextX, 208, "coin")) { taken += 1; nextX += 16; }
                    return;
                }

                if (phase == 0)
                {
                    if (target.x < 1100) { target.x += 2; } else { phase = 1; }
                    return;
                }

                if (phase == 1)
                {
                    if (target.x > 80) { target.x -= 2; } else { phase = 2; }
                    return;
                }

                if (phase == 2)
                {
                    if (target.y < 200) { target.y += 2; } else { phase = 3; }
                }
            }
        }

        void Main()
        {
            CrowdGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// <see cref="CrowdedEdgesGame"/> over its level alone, which it shows from the start: one scene, which the NES keeps
    /// whole in ROM and streams through its plain camera, where two it activates in turn stream through the packed one.
    /// </summary>
    public static string CrowdedEdgesLevelGame
    {
        get
        {
            const string first = "SceneAsset First = Scene.Load(\"settile.tmj\");";
            const string activate = "Scene.Activate(Level);";
            Xunit.Assert.Contains(first, CrowdedEdgesGame, StringComparison.Ordinal);
            Xunit.Assert.Contains(activate, CrowdedEdgesGame, StringComparison.Ordinal);
            return CrowdedEdgesGame.Replace(first, "", StringComparison.Ordinal).Replace(activate, "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The crowded edges game on a target whose camera builds a streamed column and row before the vertical blank
    /// (#4712, #4714, #4715): one authored column takes nine changed 16x16 cells, all the screen shows of it and more 8x8 tiles
    /// than the 16 collected ones a column redraws, and one authored row five side by side, and each shows the coin once
    /// the camera streams its column, or its row, in; on the NES, whose screen holds the scene's rows and streams none,
    /// the row's cells show as they change.
    /// </summary>
    public static void AssertCrowdedEdges(TileChangeMachine machine)
    {
        int[] Cell(int column, int row) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
             machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
        void RunUntilPhase(int phase)
        {
            for (var frame = 1; frame <= 800 && machine.Byte("game.phase") < phase; frame++)
            {
                machine.Frame($"frame {frame} before phase {phase}");
            }

            Xunit.Assert.Equal(phase, machine.Byte("game.phase"));
        }

        for (var frame = 1; frame <= 120 && machine.Byte("game.taken") < 14; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Xunit.Assert.Equal(14, machine.Byte("game.taken"));
        RunUntilPhase(1);
        var coin = Cell(71, 0);
        Xunit.Assert.False(coin.SequenceEqual(Cell(65, 0)), "The level's coin is not told from its sky; the test cannot see the changes.");
        Xunit.Assert.Equal(
            Enumerable.Repeat(string.Join(",", coin), 9),
            Enumerable.Range(0, 9).Select(row => string.Join(",", Cell(64, row))));
        RunUntilPhase(3);
        Xunit.Assert.Equal(
            Enumerable.Repeat(string.Join(",", coin), 5),
            Enumerable.Range(4, 5).Select(column => string.Join(",", Cell(column, 13))));
    }

    /// <summary>
    /// A game over the queue world, which no camera streams, that changes the four cells of authored column 2, one a
    /// frame from its tenth, counting the changes that took (<see cref="AssertUnstreamedColumn"/>).
    /// </summary>
    public const string UnstreamedColumnGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct ColumnGame : IGame
        {
            u8 frames;
            u8 taken;

            void Start() { }

            void Draw() { }

            void Update()
            {
                if (frames >= 10 && frames < 14)
                {
                    i16 y = (frames - 10) * 16;
                    if (Scene.SetTile(32, y, "coin")) { taken += 1; }
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            ColumnGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>A world no camera streams takes a change in every cell of one column.</summary>
    public static void AssertUnstreamedColumn(TileChangeMachine machine)
    {
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 20; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Xunit.Assert.Equal(4, machine.Byte("game.taken"));
    }

    /// <summary>
    /// A game whose camera follows a target far into the wide world, so a screen X is not a world X: on its sixtieth
    /// frame and the next it asks Camera.AabbOverlaps and Camera.AabbHitTop, at the screen X Camera.ScreenX gives,
    /// about cells it changes (<see cref="AssertScrolledCamera"/>).
    /// </summary>
    public const string ScrolledCameraGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct ScrolledGame : IGame
        {
            Target target;
            u8 frames;
            i16 cameraX;
            u8 before;
            u8 after;
            i16 top;
            u8 opened;
            u8 ground;

            void Start()
            {
                target.x = 400;
                target.y = 64;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                // One change a frame: the NES redraws one 16x16 tile a vertical blank.
                if (frames == 60)
                {
                    cameraX = Camera.X();
                    if (Camera.AabbOverlaps(Camera.ScreenX(400), 96, 16, 16, 1)) { before = 1; }
                    Scene.SetTile(400, 96, "ground");
                    if (Camera.AabbOverlaps(Camera.ScreenX(404), 92, 16, 16, 1)) { after = 1; }
                    top = Camera.AabbHitTop(Camera.ScreenX(400), 64, 16, 48, 1);
                }

                if (frames == 61)
                {
                    Scene.SetTile(432, 128, "sky");
                    if (Camera.AabbOverlaps(Camera.ScreenX(436), 128, 8, 16, 1)) { opened = 1; }
                    if (Camera.AabbOverlaps(Camera.ScreenX(464), 128, 16, 16, 1)) { ground = 1; }
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            ScrolledGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// A game over the far world whose camera, around its target at x 400, scrolls to the world's left edge after the
    /// target jumps there, queueing each 8x8 column on the way in turn: on its first frame it changes the cell of 8x8
    /// columns 260 and 261, far off the screen, and on every later frame it changes that cell again, while the camera
    /// queues columns 4 and 5, which share their low byte.
    /// </summary>
    public const string FarQueuedGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct FarQueuedGame : IGame
        {
            Target target;
            u8 frames;
            u8 far;
            u8 refused;
            i16 cameraX;

            void Start()
            {
                target.x = 400;
                target.y = 32;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (frames == 0)
                {
                    if (Scene.SetTile(2080, 48, "sky")) { far = 1; }
                }

                if (frames != 0)
                {
                    target.x = 16;
                    if (Scene.SetTile(2080, 48, "sky")) { } else { refused += 1; }
                }

                cameraX = Camera.X();
                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            FarQueuedGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>The far world, whose right end lies past 256 8x8 columns, written once per test run.</summary>
    public static string FarWorldDirectory => FarDirectory.Value;

    /// <summary>
    /// The far queued game on a target whose queued column's edge list lies at <paramref name="list"/>: the camera
    /// reaches the world's left edge, queueing 8x8 column 4 or 5 on the way, and the far cell takes its change every
    /// time, never held back by the queued column 256 8x8 columns to its left.
    /// </summary>
    public static void AssertFarQueued(TileChangeMachine machine, Func<int, int> peek, int list)
    {
        // The camera follows two pixels a frame; the list's header holds its source column's word, then its count.
        var shared = false;
        for (var i = 0; i < 600 && machine.Byte("game.frames") < 200; i++)
        {
            machine.Frame($"frame {i + 1}");
            shared |= peek(list + 3) != 0xFF && peek(list + 1) == 0 && peek(list) is 4 or 5;
        }

        Xunit.Assert.True(shared, "The camera never queued the column that shares the far cell's low byte.");
        Xunit.Assert.Equal(200, machine.Byte("game.frames"));
        Xunit.Assert.Equal(
            "far=1 refused=0 cameraX=0",
            $"far={machine.Byte("game.far")} refused={machine.Byte("game.refused")} cameraX={machine.Word("game.cameraX")}");
    }

    /// <summary>
    /// The scrolled camera game on a target: the camera has left the world's left edge; the sky cell is clear before
    /// its change and solid after it, with the cell's top; the opened ground cell is clear, the ground beside it solid.
    /// </summary>
    public static void AssertScrolledCamera(TileChangeMachine machine)
    {
        // A camera that follows from the world's left settles on its target, two pixels a frame, before the game's
        // first Update.
        for (var i = 0; i < 600 && machine.Byte("game.frames") < 70; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Xunit.Assert.Equal(70, machine.Byte("game.frames"));
        Xunit.Assert.True(machine.Word("game.cameraX") > 64, $"The camera stands at x {machine.Word("game.cameraX")}, at the scene's left; the test no longer reads a scrolled camera.");
        Xunit.Assert.Equal(
            "before=0 after=1 top=96 opened=0 ground=1",
            $"before={machine.Byte("game.before")} after={machine.Byte("game.after")} top={machine.Word("game.top")} opened={machine.Byte("game.opened")} ground={machine.Byte("game.ground")}");
    }

    /// <summary>
    /// A game whose camera stands at the wide world's left, streaming nothing while the test poses a queued column's
    /// edge list: on its thirty-first and thirty-third frames it changes a cell of authored column 2.
    /// </summary>
    public const string RoomGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct RoomGame : IGame
        {
            Target target;
            u8 frames;
            u8 full;
            u8 room;
            u8 again;
            u8 later;

            void Start()
            {
                target.x = 16;
                target.y = 64;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (frames == 31)
                {
                    if (Scene.SetTile(32, 96, "coin")) { full = 1; }
                }

                if (frames == 33)
                {
                    if (Scene.SetTile(32, 112, "coin")) { room = 1; }
                }

                if (frames == 35)
                {
                    if (Scene.SetTile(32, 112, "coin")) { again = 1; }
                }

                if (frames == 37)
                {
                    if (Scene.SetTile(32, 112, "coin")) { later = 1; }
                }

                if (frames < 200)
                {
                    frames += 1;
                }
            }
        }

        void Main()
        {
            RoomGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>
    /// The room game on a target, whose queued column's edge list at <paramref name="list"/> the test poses: a change
    /// that would take the list past <paramref name="writes"/> writes is refused, one that fills it to exactly that
    /// many is taken, a cell changed again while the list holds its tiles waits for the commit, so the list never holds
    /// a cell twice, and the same change is taken once the list is free.
    /// </summary>
    public static void AssertRoom(TileChangeMachine machine, Func<int, int> peek, Action<int, int> poke, int list, int writes)
    {
        void RunTo(int frame)
        {
            for (var i = 0; i < 120 && machine.Byte("game.frames") < frame; i++)
            {
                machine.Frame($"frame {i + 1}");
            }

            Xunit.Assert.Equal(frame, machine.Byte("game.frames"));
        }

        // The list's header: the source column of the changed cell's first 8x8 column, its tilemap column, its count.
        RunTo(31);
        Xunit.Assert.Equal(0xFF, peek(list + 3));
        var empty = Enumerable.Range(0, 4).Select(offset => peek(list + offset)).ToArray();
        poke(list, 4);
        poke(list + 1, 0);
        poke(list + 2, 4);
        poke(list + 3, writes - 1);
        RunTo(33);
        Xunit.Assert.Equal(0, machine.Byte("game.full"));
        Xunit.Assert.Equal(writes - 1, peek(list + 3));
        poke(list + 3, writes - 2);
        RunTo(35);
        Xunit.Assert.Equal(1, machine.Byte("game.room"));
        Xunit.Assert.Equal(writes, peek(list + 3));

        // Otherwise a column's coins could still take the room the change left.
        poke(list + 3, 0);
        RunTo(37);
        Xunit.Assert.Equal(0, machine.Byte("game.again"));
        Xunit.Assert.Equal(0, peek(list + 3));
        for (var offset = 0; offset < 4; offset++)
        {
            poke(list + offset, empty[offset]);
        }

        RunTo(39);
        Xunit.Assert.Equal(1, machine.Byte("game.later"));
    }

    /// <summary>
    /// A program over the queue world, whose tiles carry no kind, that changes a cell and reads its kind: every kind
    /// read answers None (<see cref="NoKindsValues"/>).
    /// </summary>
    public const string NoKindsProgram = """
        void Main()
        {
            Scene.Load("settile.tmj");
            bool set = Scene.SetTile(16, 16, "coin");
            i16 kind = Scene.TileKindAt(16, 16);
            i16 solid = Scene.AabbTiles(16, 48, 8, 8, 1);
            u8 done = 1;
            while (true) { }
        }
        """;

    public const string NoKindsValues = "set=1 kind=0 solid=1";

    private static string Program(string body) => Program("", body);

    private static string Program(string declarations, string body) => $$"""
        {{Kinds}}

        {{declarations}}

        void Main()
        {
            Scene.Load("{{MapFileName}}");
            {{body}}
            u8 done = 1;
            while (true) { }
        }
        """;

    private static object Tile(int id, params (string Name, string Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = "string", value = property.Value }).ToArray() };

    // A tile as Tile writes one, with Tiled's bool property 'remembered' set too (#3329).
    private static object RememberedTile(int id, params (string Name, string Value)[] properties) =>
        new
        {
            id,
            properties = properties.Select(property => (object)new { name = property.Name, type = "string", value = property.Value })
                .Append(new { name = "remembered", type = "bool", value = true }).ToArray(),
        };
}
