namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// The box queries (Scene.Aabb* and Camera.Aabb*) answer alike on every target: the
/// Game Boy, NES and Master System test projects each run every case, so a target that decides a hit,
/// a miss or a diagnostic differently fails here (#1391). The neutral decisions live in
/// <c>SdkAabbQueryPlan</c>; a column differs only where a target's limit does.
/// </summary>
internal static class AabbQueryConformanceCases
{
    // A 4x4 world: a solid floor on row 3, a solid block at column 0 row 2 and a hazard at column 1
    // row 1. No tile is a platform (flag 4), so a query for it misses whatever its box. A case whose camera boxes expect
    // the camera at X 0 maps it in a scene 32 columns wide, as wide as every screen, where the camera starts there on
    // every target (#3524); its other columns are blank.
    private const string World = """
        Scene.Column(0, 1, 1, 1, 1);
        Scene.Column(1, 1, 1, 1, 1);
        Scene.Column(2, 1, 1, 1, 1);
        Scene.Column(3, 1, 1, 1, 1);
        Scene.Flags(0, 0, 0, 1, 1);
        Scene.Flags(1, 0, 2, 0, 1);
        Scene.Flags(2, 0, 0, 0, 1);
        Scene.Flags(3, 0, 0, 0, 1);
        """;

    // World as tall as every target's screen, its rows past 3 blank, so that the camera starts at its first row on every
    // target (#3635).
    private static readonly string TallWorld = string.Join(
        "\n",
        World.Split('\n').Select(line => line.EndsWith(");", StringComparison.Ordinal) ? line[..^2] + ", " + string.Join(", ", Enumerable.Repeat(0, 26)) + ");" : line));

    // A 4x4 world whose every tile is solid, so a read past its edges that lands on another tile hits.
    private const string Solid = """
        Scene.Column(0, 1, 1, 1, 1);
        Scene.Column(1, 1, 1, 1, 1);
        Scene.Column(2, 1, 1, 1, 1);
        Scene.Column(3, 1, 1, 1, 1);
        Scene.Flags(0, 1, 1, 1, 1);
        Scene.Flags(1, 1, 1, 1, 1);
        Scene.Flags(2, 1, 1, 1, 1);
        Scene.Flags(3, 1, 1, 1, 1);
        """;

    // A world of 300 rows whose column 0 is solid from row 260, past the 256 rows a byte row holds.
    private static readonly string Tall =
        $"Scene.Column(0, {string.Join(", ", Enumerable.Repeat(1, 300))}); Scene.Flags(0, {string.Join(", ", Enumerable.Repeat(0, 260).Concat(Enumerable.Repeat(1, 40)))});";

    // Two worlds of 16x16 tiles whose every tile is solid, both activated by the program: Small is 16x6 tiles
    // (32x12 8x8 tiles, 256x96 pixels) and Large 24x10 (48x20, 384x160 pixels), so a box past Small's right or
    // bottom edge lies inside Large. Their sizes differ, so the NES streams them. Large's first tile is a hazard,
    // so a box that reads it is told from one that reads Small's.
    private static readonly Lazy<string> TwoSizes = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16,
        ("small.tmj", 16, 6, SolidWorld(16, 6, firstTile: 2), SolidTiles),
        ("large.tmj", 24, 10, SolidWorld(24, 10, firstTile: 3), SolidTiles)));

    /// <summary>
    /// A world narrower than the screen, Narrow, 8x6 tiles (16x12 8x8 tiles, 128x96 pixels), and Large, 24x10 (48x20,
    /// 384x160 pixels), both striped (StripedWorld), so a box or a screen that reads a column of the other world, or
    /// another column of its own, reads another tile.
    /// </summary>
    internal static readonly Lazy<string> NarrowAndLarge = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16,
        ("narrow.tmj", 8, 6, StripedWorld(8, 6), SolidTiles),
        ("large.tmj", 24, 10, StripedWorld(24, 10), SolidTiles)));

    /// <summary>
    /// Narrow, 6 tiles wide, so its 12 columns end inside a packed chunk of 8, and Large, <paramref name="largeWidth"/>, both <paramref name="rows"/> tiles high and
    /// striped (StripedWorld), so a screen that shows a column of the other world, or another column of its own, shows
    /// another tile; written per call.
    /// </summary>
    internal static string StripedNarrowAndLarge(int largeWidth, int rows) => CollectiblePrograms.Worlds(
        "collectibles", 16,
        ("narrow.tmj", 6, rows, StripedWorld(6, rows), SolidTiles),
        ("large.tmj", largeWidth, rows, StripedWorld(largeWidth, rows), SolidTiles));

    // Columns sky, solid and hazard, then sky and solid, in a run of five.

    internal static int[] StripedWorld(int width, int height) =>
        Enumerable.Range(0, width * height).Select(cell => 1 + cell % width % 5 % 3).ToArray();

    // Small and a world of its size, Twin, which a target may lay out beside it, its first tile a hazard.
    private static readonly Lazy<string> OneSize = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 6,
        ("small.tmj", SolidWorld(16, 6, firstTile: 2), SolidTiles),
        ("twin.tmj", SolidWorld(16, 6, firstTile: 3), SolidTiles)));

    // The same two worlds 15 tiles tall, as tall as the NES's screen, the tallest, so that the camera starts at their
    // first row on every target (#3635, #3666).
    private static readonly Lazy<string> TallOneSize = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 15,
        ("small.tmj", SolidWorld(16, 15, firstTile: 2), SolidTiles),
        ("twin.tmj", SolidWorld(16, 15, firstTile: 3), SolidTiles)));

    // TallOneSize with its solid tiles of the kind Mud, the first of the program's TileKind, so a kind read finds one
    // where a solid box does.
    private static readonly Lazy<string> TallOneSizeMud = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 15,
        ("small.tmj", SolidWorld(16, 15, firstTile: 2), MudTiles),
        ("twin.tmj", SolidWorld(16, 15, firstTile: 3), MudTiles)));

    private static int[] SolidWorld(int width, int height, int firstTile) =>
        [firstTile, .. Enumerable.Repeat(2, width * height - 1)];

    private static readonly Lazy<string> SignedScreenWorld = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 40, 30,
        ("level.tmj", Enumerable.Range(0, 40 * 30).Select(cell => (Column: cell % 40, Row: cell / 40) switch
        {
            { Column: 2, Row: 4 } => 2,
            { Column: 3, Row: 2 } => 2,
            { Column: 4, Row: 3 } => 3,
            _ => 1,
        }).ToArray(), NamedSolidTiles)));

    private static readonly Lazy<string> RepeatingChangedWorld = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 40, 30,
        ("level.tmj", Enumerable.Range(0, 40 * 30).Select(cell => (Column: cell % 40, Row: cell / 40) switch
        {
            { Column: 39, Row: 3 } => 2,
            { Column: 0, Row: 2 } => 2,
            { Column: 1, Row: 4 } => 3,
            { Column: 38, Row: 1 } => 2,
            _ => 1,
        }).ToArray(), NamedSolidTiles)));

    private static readonly Lazy<string> MixedRepeatChangedWorlds = new(() => CollectiblePrograms.Worlds(
        "tile-pieces", 8, 40, 30,
        ("once.tmj", Enumerable.Range(0, 40 * 30).Select(cell => (Column: cell % 40, Row: cell / 40) switch
        {
            { Column: 0, Row: 2 } => 2,
            { Column: 39, Row: 3 } => 2,
            _ => 1,
        }).ToArray(), NamedSolidTiles),
        ("loop.tmj", Enumerable.Range(0, 40 * 30).Select(cell => (Column: cell % 40, Row: cell / 40) switch
        {
            { Column: 0, Row: 2 } => 2,
            { Column: 39, Row: 3 } => 2,
            _ => 1,
        }).ToArray(), NamedSolidTiles)));

    private static readonly object[] NamedSolidTiles =
    [
        new { id = 0, properties = new[] { new { name = "name", type = "string", value = "sky" } } },
        new
        {
            id = 1,
            properties = new[]
            {
                new { name = "retrosharpCollision", type = "string", value = "Solid" },
                new { name = "name", type = "string", value = "wall" },
            },
        },
        new
        {
            id = 2,
            properties = new[]
            {
                new { name = "retrosharpCollision", type = "string", value = "Hazard" },
                new { name = "name", type = "string", value = "spike" },
            },
        },
    ];

    // Tiled's gids 1 sky, 2 solid and 3 hazard.
    internal static readonly object[] SolidTiles =
    [
        new { id = 0, properties = new[] { new { name = "name", type = "string", value = "sky" } } },
        new { id = 1, properties = new[] { new { name = "retrosharpCollision", type = "string", value = "Solid" } } },
        new { id = 2, properties = new[] { new { name = "retrosharpCollision", type = "string", value = "Hazard" } } },
    ];

    // SolidTiles with the solid tile of the kind Mud.
    private static readonly object[] MudTiles =
    [
        SolidTiles[0],
        new
        {
            id = 1,
            properties = new[]
            {
                new { name = "retrosharpCollision", type = "string", value = "Solid" },
                new { name = "kind", type = "string", value = "Mud" },
            },
        },
        SolidTiles[2],
    ];

    // The boxes the activated-worlds cases ask with each world active: inside Small, just past its right edge a
    // 16x16 tile down, below Large's first tile, a hazard, and just below Small (inside Large), and just past Large's
    // right edge and below it. Then, with the camera at the
    // active world's right edge or past it (`edgeX`), boxes at screen X `screenX`, past the edge, which count round
    // to the world. The camera gets there in 70 frames: 520 pixels on a Master System, which steps 8 a frame.
    private static string ActiveWorldBoxes(string world, int edgeX, int screenX) => $$"""
        Scene.BeginActivate({{world}});
        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
        Camera.SetPosition(0, 0);
        Video.WaitVBlank();
        Camera.Apply();
        i16 {{world}}Inside = Scene.AabbTiles(248, 88, 8, 8, 1);
        i16 {{world}}Right = Scene.AabbTiles(256, 16, 8, 8, 1);
        i16 {{world}}Below = Scene.AabbTiles(0, 96, 8, 8, 1);
        i16 {{world}}BelowTop = Scene.AabbHitTop(0, 96, 8, 8, 1);
        i16 {{world}}CameraBelow = Camera.AabbTiles(0, 96, 8, 8, 1);
        i16 {{world}}PastRight = Scene.AabbTiles(384, 0, 8, 8, 1);
        i16 {{world}}PastBelow = Scene.AabbTiles(0, 160, 8, 8, 1);
        u8 {{world}}Frames = 0;
        while ({{world}}Frames < 70) { Camera.SetPosition({{edgeX}}, 0); Video.WaitVBlank(); Camera.Apply(); {{world}}Frames += 1; }
        sx = {{screenX}};
        i16 {{world}}EdgeSolid = Camera.AabbTiles(sx, 0, 8, 8, 1);
        i16 {{world}}EdgeHazard = Camera.AabbTiles(sx, 0, 8, 8, 2);
        """;

    // Each world bounds the boxes while it is active: a box past Small's edges finds nothing while Small is active
    // and Large's tiles while Large is.
    private static readonly ConformanceOutcome ActiveWorldBounds = ConformanceOutcome.Leaves(
        "SmallInside=1 SmallRight=0 SmallBelow=0 SmallBelowTop=-1 SmallCameraBelow=0 SmallPastRight=0 SmallPastBelow=0 " +
        "SmallEdgeSolid=1 SmallEdgeHazard=0 " +
        "LargeInside=1 LargeRight=1 LargeBelow=1 LargeBelowTop=96 LargeCameraBelow=1 LargePastRight=0 LargePastBelow=0 " +
        "LargeEdgeSolid=0 LargeEdgeHazard=1");

    // A world narrower than the screen shows once, so a camera box past its right edge finds nothing there, as the
    // screen shows nothing; past the right edge of a world at least as wide, which repeats, it reads that world's
    // tiles again, a hazard column; the other boxes bound each world as ActiveWorldBounds does (#3330, #3522, #3596).
    private static readonly ConformanceOutcome NarrowWorldShowsOnce = ConformanceOutcome.Leaves(
        "NarrowInside=0 NarrowRight=0 NarrowBelow=0 NarrowBelowTop=-1 NarrowCameraBelow=0 NarrowPastRight=0 NarrowPastBelow=0 " +
        "NarrowEdgeSolid=0 NarrowEdgeHazard=0 " +
        "LargeInside=0 LargeRight=1 LargeBelow=0 LargeBelowTop=-1 LargeCameraBelow=0 LargePastRight=0 LargePastBelow=0 " +
        "LargeEdgeSolid=0 LargeEdgeHazard=1");

    // NarrowWorldShowsOnce where no scene repeats, the program not declaring Scene.RepeatHorizontally (#3900): a camera
    // box past Large's right edge finds nothing either.
    private static readonly ConformanceOutcome EveryWorldShowsOnce = ConformanceOutcome.Leaves(
        "NarrowInside=0 NarrowRight=0 NarrowBelow=0 NarrowBelowTop=-1 NarrowCameraBelow=0 NarrowPastRight=0 NarrowPastBelow=0 " +
        "NarrowEdgeSolid=0 NarrowEdgeHazard=0 " +
        "LargeInside=0 LargeRight=1 LargeBelow=0 LargeBelowTop=-1 LargeCameraBelow=0 LargePastRight=0 LargePastBelow=0 " +
        "LargeEdgeSolid=0 LargeEdgeHazard=0");

    // A program that loads the worlds, named after their files, inits a camera over the largest (columns by rows
    // tiles) and asks the boxes with each active in turn, the camera at `EdgeX` and the edge boxes at screen X
    // `ScreenX`. Each world repeats horizontally where its `Repeats` flag is set (#4016).
    private static string ActivatesWorlds(int columns, int rows, params (string Name, int EdgeX, int ScreenX, bool Repeats)[] worlds) => $$"""
        {{string.Concat(worlds.Select(world => $"SceneAsset {world.Name} = Scene.Load(\"{world.Name.ToLowerInvariant()}.tmj\");\n"))}}
        void Main()
        {
            Video.Init();
            {{string.Concat(worlds.Where(world => world.Repeats).Select(world => $"Scene.RepeatHorizontally({world.Name});\n            "))}}Camera.Init({{columns}}, 0, {{rows}});
            u8 sx = 0;
            {{string.Concat(worlds.Select(world => ActiveWorldBoxes(world.Name, world.EdgeX, world.ScreenX)))}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // A game over Twin, declared after any other scenes given, whose Start and Update are given; Update ends the
    // run on its eighth frame, setting the game's done. Twin's first 16 pixels hold its hazard, so a hazard box at
    // screen X 0 tells a camera at X 0 from one at X 16.
    private static string GameOverTwin(string fields, string start, string update, string scenes = "") => $$"""
        {{scenes}}
        SceneAsset Twin = Scene.Load("twin.tmj");
        struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
        struct TwinGame : IGame
        {
            u8 frames;
            u8 done;
            {{fields}}
            void Start() { {{start}} }
            void Update()
            {
                {{update}}
                frames += 1;
                if (frames == 8) { done = 1; }
            }
            void Draw() { }
        }

        void Main() { TwinGame game; Game.Run(ref game); }
        """;

    private static string Program(string world, string body) => $$"""
        void Main()
        {
            {{world}}
            {{body}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // A world of `height` rows, as wide as every screen so that the camera starts at X 0 on every target (#3524), whose
    // column 0 is solid only on `solidRow`, with the camera one pixel down; a hit-top in it is a word once the world is
    // taller than 32 rows.
    private static string HitContract(int height, int solidRow, string body) => Program(
        $"""
        Scene.Column(0, {string.Join(", ", Enumerable.Repeat(0, height))});
        Scene.Flags(0, {string.Join(", ", Enumerable.Range(0, height).Select(row => row == solidRow ? 1 : 0))});
        Scene.Map(32, 0, {height});
        Camera.Init(32, 0, {height});
        Camera.SetPosition(0, 1);
        Video.WaitVBlank();
        Camera.Apply();
        """,
        body);

    // A hit-top narrowed to a byte over a world of 33 rows.
    private static ConformanceCase ByteHitTopRefused(string name, string body, string helper = "") => new(
        name,
        helper + HitContract(33, 31, body),
        ConformanceOutcome.Rejects(ByteHitTopRejection),
        ConformanceOutcome.Rejects(ByteHitTopRejection),
        ConformanceOutcome.Rejects(ByteHitTopRejection));

    private const string ByteHitTopRejection =
        "Scene hit-top cannot be stored in byte destination type 'u8' because the active scene is 33 rows tall; use an i16 local and compare it with -1.";

    public static IReadOnlyList<ConformanceCase> All { get; } =
    [
        new(
            "scene boxes hit, miss past the edges and miss what no tile carries",
            Program(
                World + "Scene.Map(4, 0, 4);",
                """
                i16 left = -8;
                i16 solid = Scene.AabbTiles(0, 16, 8, 8, 1);
                i16 hazard = Scene.AabbTiles(8, 8, 8, 8, 2);
                i16 empty = Scene.AabbTiles(8, 0, 8, 8, 1);
                i16 right = Scene.AabbTiles(32, 24, 8, 8, 1);
                i16 leftOut = Scene.AabbTiles(left, 24, 8, 8, 1);
                i16 platform = Scene.AabbTiles(0, 0, 32, 32, 4);
                i16 noFlags = Scene.AabbTiles(0, 16, 8, 8, 0);
                i16 flat = Scene.AabbTiles(0, 16, 8, 0, 1);
                i16 top = Scene.AabbHitTop(8, 0, 8, 32, 1);
                i16 highest = Scene.AabbHitTop(0, 0, 16, 32, 1);
                i16 noTop = Scene.AabbHitTop(8, 0, 8, 8, 1);
                i16 platformTop = Scene.AabbHitTop(0, 0, 32, 32, 4);
                i16 flatTop = Scene.AabbHitTop(0, 0, 8, 0, 1);
                """),
            ConformanceOutcome.Leaves(
                "solid=1 hazard=1 empty=0 right=0 leftOut=0 platform=0 noFlags=0 flat=0 top=24 highest=16 noTop=-1 platformTop=-1 flatTop=-1")),
        // A scene 40 columns wide whose only solid tiles are at column 3 of row 1 and column 32 of row 0: a wide, flat
        // box finds the first in its last column and misses it one column short, and a box 255 pixels wide, the widest, 7
        // pixels off the grid covers 33 columns, the last of them 32, where one 6 pixels narrower ends at column 31.
        new(
            "a wide flat box reads every column it covers, 33 of them 255 pixels wide off the grid",
            Program(
                """
                Scene.Column(3, 0, 0, 0, 0);
                Scene.Flags(3, 0, 1, 0, 0);
                Scene.Column(32, 0, 0, 0, 0);
                Scene.Flags(32, 1, 0, 0, 0);
                Scene.Map(40, 0, 4);
                """,
                """
                i16 wide = Scene.AabbTiles(0, 8, 32, 8, 1);
                i16 short = Scene.AabbTiles(0, 8, 24, 8, 1);
                i16 across = Scene.AabbTiles(7, 0, 255, 8, 1);
                i16 shy = Scene.AabbTiles(7, 0, 249, 8, 1);
                """),
            ConformanceOutcome.Leaves("wide=1 short=0 across=1 shy=0")),
        // Boxes at sums over parameters their helper writes, so the query's plan reads them as run-time ones, and each
        // helper is called once, so the compiler works them out afterwards (#412).
        new(
            "a scene box the compiler works out from a helper's parameters answers as one the program computes",
            $$"""
            bool Hit(i16 x, i16 y) { x = x + 4; y = y - 4; return Scene.AabbTiles(x + 4, y - 4, 8, 8, 1); }

            bool Miss(i16 x, i16 y) { x = x + 4; y = y - 4; return Scene.AabbTiles(x + 4, y - 4, 8, 8, 1); }

            bool Out(i16 x, i16 y) { x = x + 4; y = y - 4; return Scene.AabbTiles(x + 4, y - 4, 8, 8, 1); }

            void Main()
            {
                {{World}}
                Scene.Map(4, 0, 4);
                bool solid = Hit(-8, 24);
                bool empty = Miss(0, 8);
                bool leftOut = Out(-16, 32);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("solid=1 empty=0 leftOut=0")),
        // A query is pure, so a helper's body evaluates it where it reads the parameter, and a body that never reads it
        // never does (#1381).
        new(
            "a scene box passed to a helper's bool parameter answers where the helper reads it",
            $$"""
            struct Tally { u8 hits; u8 misses; }

            inline void Note(bool hit, ref Tally tally) { if (hit) { tally.hits += 1; } else { tally.misses += 1; } }

            inline void Ignore(bool hit, ref Tally tally) { tally.misses += 2; }

            void Main()
            {
                {{World}}
                Scene.Map(4, 0, 4);
                Tally tally;
                tally.hits = 0;
                tally.misses = 0;
                Note(Scene.AabbTiles(0, 16, 8, 8, 1), ref tally);
                Note(Scene.AabbTiles(8, 0, 8, 8, 1), ref tally);
                Ignore(Scene.AabbTiles(0, 16, 8, 8, 1), ref tally);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("tally.hits=1 tally.misses=3")),
        new(
            "camera boxes hit, miss, and answer a world top as a word",
            Program(
                TallWorld + "Scene.Map(32, 0, 30);",
                """
                Camera.Init(32, 0, 30);
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                i16 solid = Camera.AabbTiles(0, 16, 8, 8, 1);
                i16 empty = Camera.AabbTiles(8, 0, 8, 8, 1);
                i16 platform = Camera.AabbTiles(0, 0, 32, 32, 4);
                i16 top = Camera.AabbHitTop(8, 0, 8, 32, 1);
                i16 platformTop = Camera.AabbHitTop(0, 0, 32, 32, 4);
                i16 hazard = Camera.AabbTiles(8, 8, 8, 8, 2);
                """),
            ConformanceOutcome.Leaves("solid=1 empty=0 platform=0 top=24 platformTop=-1 hazard=1")),
        new(
            "camera boxes in a program with no Camera.Init read the scene where the camera starts",
            Program(World + "Scene.Map(32, 0, 4);", "i16 solid = Camera.AabbTiles(0, 16, 8, 8, 1); i16 empty = Camera.AabbTiles(8, 0, 8, 8, 1);"),
            ConformanceOutcome.Leaves("solid=1 empty=0")),
        new(
            "camera boxes before Camera.Init read the scene where it starts",
            Program(
                TallWorld + "Scene.Map(32, 0, 30);",
                """
                i16 solid = Camera.AabbTiles(0, 16, 8, 8, 1);
                i16 empty = Camera.AabbTiles(8, 0, 8, 8, 1);
                i16 hazard = Camera.AabbTiles(8, 8, 8, 8, 2);
                Camera.Init(32, 0, 30);
                """),
            ConformanceOutcome.Leaves("solid=1 empty=0 hazard=1")),
        new(
            "camera boxes after Camera.Init alone read the scene where it starts",
            Program(
                TallWorld + "Scene.Map(32, 0, 30);",
                """
                Camera.Init(32, 0, 30);
                i16 solid = Camera.AabbTiles(0, 16, 8, 8, 1);
                i16 empty = Camera.AabbTiles(8, 0, 8, 8, 1);
                i16 top = Camera.AabbHitTop(8, 0, 8, 32, 1);
                i16 hazard = Camera.AabbTiles(8, 8, 8, 8, 2);
                """),
            ConformanceOutcome.Leaves("solid=1 empty=0 top=24 hazard=1")),
        new(
            "a box reaches into the scene from outside it, and a pixel past the scene has no tile",
            Program(
                Solid + "Scene.Map(32, 0, 4);",
                """
                Camera.Init(32, 0, 4);
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                i16 left = -4;
                i16 up = -4;
                i16 below = 2048;
                i16 above = -2048;
                i16 worldLeft = Scene.AabbTiles(left, 0, 8, 8, 1);
                i16 worldUp = Scene.AabbHitTop(0, up, 8, 8, 1);
                i16 worldBelow = Scene.AabbTiles(0, below, 8, 8, 1);
                i16 worldAbove = Scene.AabbTiles(0, above, 8, 8, 1);
                i16 worldRight = Scene.AabbTiles(32, 0, 8, 8, 1);
                i16 worldDown = Scene.AabbTiles(0, 32, 8, 8, 1);
                i16 cameraUp = Camera.AabbHitTop(0, up, 8, 8, 1);
                i16 cameraBelow = Camera.AabbTiles(0, below, 8, 8, 1);
                i16 cameraAbove = Camera.AabbTiles(0, above, 8, 8, 1);
                i16 cameraDown = Camera.AabbTiles(0, 32, 8, 8, 1);
                """),
            ConformanceOutcome.Leaves(
                "worldLeft=1 worldUp=0 worldBelow=0 worldAbove=0 worldRight=0 worldDown=0 cameraUp=0 cameraBelow=0 cameraAbove=0 cameraDown=0")),
        new(
            "a scene box over a scene wider than 256 tiles",
            Program(World + "Scene.Map(300, 0, 4);", "i16 solid = Scene.AabbTiles(0, 16, 8, 8, 1);"),
            // Scene.Aabb reads a byte tile coordinate on Game Boy and NES; the Master System reads a word.
            ConformanceOutcome.Rejects("Scene.Aabb needs a scene no larger than 256 tiles per axis; the scene is 300x4 tiles."),
            ConformanceOutcome.Rejects("Scene.Aabb needs a scene no larger than 256 tiles per axis; the scene is 300x4 tiles."),
            ConformanceOutcome.Leaves("solid=1")),
        new(
            "a camera box over a scene taller than 256 tiles",
            Program(
                Tall + "Scene.Map(32, 0, 300);",
                """
                Camera.Init(32, 0, 18);
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                i16 below = 2080;
                i16 solid = Camera.AabbTiles(0, below, 8, 8, 1);
                i16 constant = Camera.AabbTiles(0, 2080, 8, 8, 1);
                """),
            // A camera query over a world that does not repeat vertically reads a byte world row on Game Boy and
            // NES, as Scene.Aabb does; the Master System reads a word.
            ConformanceOutcome.Rejects("Camera.Aabb needs a scene no taller than 256 tiles; the scene is 32x300 tiles."),
            ConformanceOutcome.Rejects("Camera.Aabb needs a scene no taller than 256 tiles; the scene is 32x300 tiles."),
            ConformanceOutcome.Leaves("solid=1 constant=1")),
        new(
            "a box past the active scene's edges finds no tile, though another activatable scene has one there",
            ActivatesWorlds(48, 20, ("Small", 96, 160, true), ("Large", 224, 160, true)),
            ActiveWorldBounds,
            ActiveWorldBounds,
            ActiveWorldBounds)
        {
            Worlds = TwoSizes,
        },
        new(
            "a box past the active scene's edges finds no tile, though an activatable scene of its size lies there",
            ActivatesWorlds(32, 12, ("Small", 96, 160, true), ("Twin", 96, 160, true)),
            ConformanceOutcome.Leaves(
                "SmallInside=1 SmallRight=0 SmallBelow=0 SmallBelowTop=-1 SmallCameraBelow=0 SmallPastRight=0 SmallPastBelow=0 " +
                "SmallEdgeSolid=1 SmallEdgeHazard=0 " +
                "TwinInside=1 TwinRight=0 TwinBelow=0 TwinBelowTop=-1 TwinCameraBelow=0 TwinPastRight=0 TwinPastBelow=0 " +
                "TwinEdgeSolid=0 TwinEdgeHazard=1"))
        {
            Worlds = OneSize,
        },
        // Narrow, 128 pixels wide, with the camera at X 100 and the boxes at screen X 192, and Large, 384 pixels wide,
        // with the camera at X 224 and the boxes at screen X 200: world X 292 and 424, past each world's right edge,
        // where Narrow, 16 columns, narrower than the screen, shows no copy and the boxes find nothing, while Large, 48
        // columns, declares Scene.RepeatHorizontally(Large) (#4016), so its boxes count round once to a hazard column
        // of its own, never to the columns beside it in a map that holds both (#1786), nor to a column of the camera's
        // (#1909). Activating Narrow beside Large puts both on the NES's 64-column still ring (packed < 64 horizontal
        // wrap is tracked in #4207, blocked by #4035), so Large's camera stays within 256 (#3330, #3522, #3596).
        new(
            "a box past the active scene's right edge counts round to that scene unless it is narrower than the screen",
            ActivatesWorlds(48, 20, ("Narrow", 100, 192, false), ("Large", 224, 200, true)),
            NarrowWorldShowsOnce,
            NarrowWorldShowsOnce,
            NarrowWorldShowsOnce)
        {
            Worlds = NarrowAndLarge,
        },
        // Without Scene.RepeatHorizontally on Large either, Large shows once on every target so boxes past its right
        // edge find nothing (#3900, #3901, #3902, #4016).
        new(
            "a box past the active scene's right edge finds nothing when no scene declares horizontal repeat",
            ActivatesWorlds(48, 20, ("Narrow", 100, 192, false), ("Large", 224, 200, false)),
            EveryWorldShowsOnce,
            EveryWorldShowsOnce,
            EveryWorldShowsOnce)
        {
            Worlds = NarrowAndLarge,
        },
        // Narrow, 96 pixels wide, and Large, 160, with the camera at X 255 and the boxes at screen X 200: world X 455,
        // past both edges. Narrow, narrower than the screen on every target, shows once, so the boxes find nothing
        // however far past its edge, and Large finds neither its solid nor its hazard column there: on the Game Boy,
        // whose screen is as wide, it repeats and 455 counts round to a column of neither; on the NES and the Master
        // System, narrower than their screens, it shows once. Narrow is taller than wide, so a box on its solid column
        // below its 12th row finds it (#3330, #3522, #3596).
        new(
            "a box far past the active scene's right edge finds nothing when that scene is narrower than the screen",
            """
            SceneAsset Large = Scene.Load("large.tmj");
            SceneAsset Narrow = Scene.Load("narrow.tmj");
            void Main()
            {
                Video.Init();
                Camera.Init(20, 0, 16);
                u8 sx = 200;
                Scene.BeginActivate(Large);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                while (frames < 70) { Camera.SetPosition(255, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 LargeEdgeSolid = Camera.AabbTiles(sx, 0, 8, 8, 1);
                i16 LargeEdgeHazard = Camera.AabbTiles(sx, 0, 8, 8, 2);
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                frames = 0;
                while (frames < 70) { Camera.SetPosition(255, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 NarrowEdgeSolid = Camera.AabbTiles(sx, 0, 8, 8, 1);
                i16 NarrowEdgeHazard = Camera.AabbTiles(sx, 0, 8, 8, 2);
                i16 NarrowLow = Scene.AabbTiles(16, 112, 8, 8, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves(
                "LargeEdgeSolid=0 LargeEdgeHazard=0 NarrowEdgeSolid=0 NarrowEdgeHazard=0 NarrowLow=1"),
            ConformanceOutcome.Leaves(
                "LargeEdgeSolid=0 LargeEdgeHazard=0 NarrowEdgeSolid=0 NarrowEdgeHazard=0 NarrowLow=1"),
            ConformanceOutcome.Leaves(
                "LargeEdgeSolid=0 LargeEdgeHazard=0 NarrowEdgeSolid=0 NarrowEdgeHazard=0 NarrowLow=1"))
        {
            Worlds = new(() => StripedNarrowAndLarge(10, 8)),
        },
        // Before either of two scenes of one size is active, a world or camera box over a solid tile of both finds nothing
        // (#3475). The scenes are as tall as the NES's screen, so the camera starts at their first row on every target.
        new(
            "a box finds nothing before either of two scenes of one size is active",
            """
            SceneAsset Small = Scene.Load("small.tmj");
            SceneAsset Twin = Scene.Load("twin.tmj");
            void Main()
            {
                Video.Init();
                Camera.Init(32, 0, 12);
                Camera.SetPosition(0, 0);
                i16 before = Scene.AabbTiles(16, 16, 8, 8, 1);
                i16 beforeTop = Scene.AabbHitTop(16, 16, 8, 8, 1);
                i16 beforeCamera = Camera.AabbTiles(16, 16, 8, 8, 1);
                Scene.BeginActivate(Small);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 after = Scene.AabbTiles(16, 16, 8, 8, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("before=0 beforeTop=-1 beforeCamera=0 after=1"))
        {
            Worlds = TallOneSize,
        },
        // Scene.TileKindAt reads a one-pixel world box through the same plan: before either scene is active it finds no
        // kind either (#3475). Kinds take another path on the NES, so this case is apart from the one above.
        new(
            "a kind read finds none before either of two scenes of one size is active",
            """
            enum TileKind { None, Mud }
            SceneAsset Small = Scene.Load("small.tmj");
            SceneAsset Twin = Scene.Load("twin.tmj");
            void Main()
            {
                Video.Init();
                i16 kindBefore = Scene.TileKindAt(16, 16);
                Scene.BeginActivate(Small);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 kindAfter = Scene.TileKindAt(16, 16);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("kindBefore=0 kindAfter=1"))
        {
            Worlds = TallOneSizeMud,
        },
        // Before either of two scenes of different sizes is active, a box over a solid column of both finds nothing
        // (#1786, #3475). With Wide active, 256 tiles wide, the most a box query reads, a box finds its last solid
        // column, one from its last tile 4 tiles past its edge stops at that edge, short of Beside's solid column, and one
        // 2,048 pixels down, past the rows a byte holds, finds nothing.
        // With Beside active, past column 256 of the map that holds both, a box on its first tile finds its hazard.
        new(
            "a box finds nothing before any scene is active, reads to the edge of a scene 256 tiles wide, and past it",
            """
            SceneAsset Wide = Scene.Load("wide.tmj");
            SceneAsset Beside = Scene.Load("beside.tmj");
            void Main()
            {
                Video.Init();
                Camera.Init(256, 0, 12);
                Camera.SetPosition(0, 0);
                i16 before = Scene.AabbTiles(16, 0, 8, 8, 1);
                i16 beforeTop = Scene.AabbHitTop(16, 0, 8, 8, 1);
                i16 beforeCamera = Camera.AabbTiles(16, 0, 8, 8, 1);
                Scene.BeginActivate(Wide);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                i16 lastSolid = Scene.AabbTiles(2016, 0, 8, 8, 1);
                i16 pastEdge = Scene.AabbTiles(2040, 0, 40, 8, 1);
                i16 farBelow = Scene.AabbTiles(2016, 2048, 8, 8, 1);
                Scene.BeginActivate(Beside);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                i16 besideFirst = Scene.AabbTiles(0, 0, 8, 8, 2);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("before=0 beforeTop=-1 beforeCamera=0 lastSolid=1 pastEdge=0 farBelow=0 besideFirst=1"))
        {
            // Wide is striped (StripedWorld): its last column a hazard, the one before solid. Beside is a hazard tile
            // and then solid.
            Worlds = new(() => CollectiblePrograms.Worlds(
                "collectibles", 16,
                ("wide.tmj", 128, 6, StripedWorld(128, 6), SolidTiles),
                ("beside.tmj", 6, 6, SolidWorld(6, 6, firstTile: 3), SolidTiles))),
        },
        // The camera the follow sets up starts at the active world's origin, not the first world's, and reaches the
        // spot on Twin's hazard (#1510). The follow starts while Twin's activation is pending, so it takes Twin's
        // bounds when the scene commits: the case proves the camera of the scene active when the follow starts.
        new(
            "a camera that follows a spot after the second scene activates reads that scene's boxes",
            GameOverTwin(
                "Spot spot; i16 cameraX; i16 hazard;",
                "spot.x = 8; spot.y = 8; Scene.Activate(Twin); Camera.Follow(spot);",
                "cameraX = Camera.X(); hazard = Camera.AabbTiles(0, 0, 8, 8, 2);",
                scenes: "SceneAsset Small = Scene.Load(\"small.tmj\");"),
            ConformanceOutcome.Leaves("game.cameraX=0 game.hazard=1"))
        {
            Worlds = TallOneSize,
        },
        // With no Camera.Init the game moves the camera the boot set up over the scene (#1717).
        new(
            "a game that moves the camera with no Camera.Init reads boxes from where it starts and moves",
            GameOverTwin(
                "i16 started; i16 moved;",
                string.Empty,
                """
                if (frames == 0) { started = Camera.AabbTiles(0, 0, 8, 8, 2); }
                Camera.SetPosition(16, 0);
                moved = Camera.AabbTiles(0, 0, 8, 8, 2);
                """),
            ConformanceOutcome.Leaves("game.started=1 game.moved=0"))
        {
            Worlds = OneSize,
        },
        // Game.Run applies the camera from its first frame, before this Update sets the camera up (#1859).
        new(
            "a game that sets the camera up in its first Update reads boxes from where it starts and moves",
            GameOverTwin(
                "i16 started; i16 moved;",
                string.Empty,
                """
                if (frames == 0) { Camera.Init(32, 0, 12); started = Camera.AabbTiles(0, 0, 8, 8, 2); }
                Camera.SetPosition(16, 0);
                moved = Camera.AabbTiles(0, 0, 8, 8, 2);
                """),
            ConformanceOutcome.Leaves("game.started=1 game.moved=0"))
        {
            Worlds = OneSize,
        },
        new(
            "a game that follows a spot before its own Camera.Init reads boxes from where the camera starts",
            GameOverTwin("Spot spot; i16 hazard;", "Camera.Follow(spot); Camera.Init(32, 0, 12);", "hazard = Camera.AabbTiles(0, 0, 8, 8, 2);"),
            ConformanceOutcome.Leaves("game.hazard=1"))
        {
            Worlds = OneSize,
        },
        new(
            "a box hits through the tile at only its near or its far edge",
            Program(
                World + "Scene.Map(32, 0, 4); Camera.Init(32, 0, 4); Camera.SetPosition(0, 0); Video.WaitVBlank(); Camera.Apply();",
                """
                i16 worldFar = Scene.AabbTiles(4, 8, 8, 8, 2);
                i16 worldNear = Scene.AabbTiles(4, 16, 8, 8, 1);
                i16 worldFarRow = Scene.AabbTiles(0, 12, 8, 8, 1);
                i16 worldNearRow = Scene.AabbTiles(8, 12, 8, 8, 2);
                i16 cameraFar = Camera.AabbTiles(4, 8, 8, 8, 2);
                i16 cameraNear = Camera.AabbTiles(4, 16, 8, 8, 1);
                i16 cameraFarRow = Camera.AabbTiles(0, 12, 8, 8, 1);
                """),
            ConformanceOutcome.Leaves("worldFar=1 worldNear=1 worldFarRow=1 worldNearRow=1 cameraFar=1 cameraNear=1 cameraFarRow=1")),
        new(
            "a box hit-top over a scene of 40 rows answers y 304 and -1 as complete words",
            HitContract(
                40, 38,
                """
                i16 footWorldY = 304;
                i16 hitTop = Camera.AabbHitTop(0, footWorldY - 4, 8, 12, 1);
                i16 noHit = Camera.AabbHitTop(0, footWorldY - 4, 8, 12, 4);
                i16 worldHitTop = Scene.AabbHitTop(0, footWorldY - 4, 8, 12, 1);
                """),
            ConformanceOutcome.Leaves("hitTop=304 noHit=-1 worldHitTop=304")),
        ByteHitTopRefused(
            "a camera box hit-top narrowed to a byte is refused over a scene taller than 32 rows",
            "u8 hitTop = (u8)Camera.AabbHitTop(0, 300, 8, 12, 1);"),
        ByteHitTopRefused(
            "a scene box hit-top narrowed to a byte is refused over a scene taller than 32 rows",
            "u8 hitTop = (u8)Scene.AabbHitTop(0, 0, 8, 8, 1);"),
        ByteHitTopRefused(
            "nested identity calls preserve the hit-top byte diagnostic",
            "u8 hitTop = (u8)Identity(Identity(Scene.AabbHitTop(0, 248, 8, 8, 1)));",
            "i16 Identity(i16 value) => value;\n"),
        ByteHitTopRefused(
            "a helper returning the scene hit-top through a word cast still requires a word",
            "u8 hitTop = (u8)Top();",
            "i16 Top() => (i16)Scene.AabbHitTop(0, 248, 8, 8, 1);\n"),
        ByteHitTopRefused(
            "a helper returning the camera hit-top still requires a word",
            "u8 hitTop = (u8)Top();",
            "i16 Top() { return Camera.AabbHitTop(0, 248, 8, 8, 1); }\n"),
        new(
            "a discarded hit-top return does not restrict a byte destination",
            "i16 Top(bool read) { if (read) { return Scene.AabbHitTop(0, 256, 8, 8, 1); } return 1; }\n" +
            HitContract(33, 32, "u8 other = (u8)Top(false);"),
            ConformanceOutcome.Leaves("other=1")),
        new(
            "box hit-tops narrowed to a byte keep answering over a scene of 32 rows",
            HitContract(
                32, 31,
                """
                u8 cameraNoHit = (u8)Camera.AabbHitTop(0, 0, 8, 8, 4);
                u8 worldNoHit = (u8)Scene.AabbHitTop(0, 0, 8, 8, 1);
                """),
            ConformanceOutcome.Leaves("cameraNoHit=255 worldNoHit=255")),
        // Large, 119 tiles of 16 pixels, 238 columns, striped (StripedWorld), repeats: with the camera at its column 237, X
        // 1896, a box at screen X 152, 19 columns on, the most the Game Boy's screen holds, reads column 256, past 255,
        // which counts round to column 18, solid, not to column 0, sky (#2301).
        StripedCameraBoxes(
            "a camera box past column 255 of a scene 238 columns wide counts round at the scene's width",
            tiles: 119, cameraX: 1896, screenX: 152, width: 8, constant: false),
        StripedCameraBoxes(
            "a camera box at a constant screen X past column 255 of a scene 238 columns wide counts round at the scene's width",
            tiles: 119, cameraX: 1896, screenX: 152, width: 8, constant: true),
        // The camera's fine X, 4, and screen X 252 make pixel 256, past a byte, in the camera's column plus 32 (#3856).
        // Over 48 columns that is column 32, solid, not the camera's own, 0, sky; over 238, from column 224, hazard, it
        // is column 256, which counts round to 18, solid, not to 0, sky. The Game Boy's screen ends at 160, so only a
        // screen X the program computes reaches there.
        StripedCameraBoxes(
            "a camera box at screen X 252 under a fine scroll of 4 reads the column 32 past the camera's",
            tiles: 24, cameraX: 4, screenX: 252, width: 4, constant: false),
        StripedCameraBoxes(
            "a camera box at a constant screen X 252 under a fine scroll of 4 reads the column 32 past the camera's",
            tiles: 24, cameraX: 4, screenX: 252, width: 4, constant: true),
        StripedCameraBoxes(
            "a camera box at screen X 252 under a fine scroll of 4 counts round a scene 238 columns wide",
            tiles: 119, cameraX: 1796, screenX: 252, width: 4, constant: false),
        StripedCameraBoxes(
            "a camera box at a constant screen X 252 under a fine scroll of 4 counts round a scene 238 columns wide",
            tiles: 119, cameraX: 1796, screenX: 252, width: 4, constant: true),
        // A 40-column repeating scene (20 tiles of 16 pixels, narrower than 64 columns) placed at camera X 520 (past
        // both 255 and its own 320-pixel right edge): column 65 mod 40 = 25, and screen X 24 reads column 28 (tile 14,
        // solid) on Game Boy, NES and Master System (#2297).
        StripedCameraBoxes(
            "a camera placed past the right edge of a repeating scene 40 columns wide matches every target",
            tiles: 20, cameraX: 520, screenX: 24, width: 8, constant: false),
        // A runtime-indexed struct array whose element stride is not a power of two (7 bytes: i16 x, i16 y, u8 a, b, c)
        // must not lose the coordinate's low byte in scratch while evaluating its high byte (#4148): (0, 0) is solid,
        // (8, 8) is a hazard, (16, 8) is open, and row 3 (y = 24) is solid floor.
        new(
            "scene box queries read runtime-indexed word fields of a 7-byte struct array",
            """
            struct Box { i16 x; i16 y; u8 a; u8 b; u8 c; }
            void Main() {
                Scene.Column(0, 1, 1, 1, 1);
                Scene.Column(1, 1, 1, 1, 1);
                Scene.Column(2, 1, 1, 1, 1);
                Scene.Column(3, 1, 1, 1, 1);
                Scene.Flags(0, 1, 0, 0, 1);
                Scene.Flags(1, 0, 2, 0, 1);
                Scene.Flags(2, 0, 0, 0, 1);
                Scene.Flags(3, 0, 0, 0, 1);
                Scene.Map(32, 0, 4);
                Box boxes[3];
                boxes[0].x = 16; boxes[0].y = 8;
                boxes[1].x = 8;  boxes[1].y = 8;
                boxes[2].x = 16; boxes[2].y = 20;
                u8 openSolid = 0;
                u8 hazardHit = 0;
                i16 hitTop = -1;
                for (u8 i in 0..3) {
                    if (i == 0) { openSolid = (u8)Scene.AabbTiles(boxes[i].x, boxes[i].y, 8, 8, 1); }
                    if (i == 1) { hazardHit = (u8)Scene.AabbTiles(boxes[i].x, boxes[i].y, 8, 8, 2); }
                    if (i == 2) { hitTop = Scene.AabbHitTop(boxes[i].x, boxes[i].y, 8, 8, 1); }
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("openSolid=0 hazardHit=1 hitTop=24")),
        // Signed negative screen X (the frost-arena pattern) with and without Scene.SetTile changes:
        // cameraX = 48 (col 6), col 2 row 4 and col 3 row 2 are solid; boxes at negative screen X read cols 2..4,
        // straddle the left edge of the shown-once scene, and miss past the left edge, both before and after SetTile.
        new(
            "camera boxes read negative signed screen X with and without changed cells",
            """
            SceneAsset Level = Scene.Load("level.tmj");
            void Main()
            {
                Video.Init();
                Camera.Init(40, 0, 30);
                u16 frames = 0;
                while (Camera.X() != 48 && frames < 200) { Camera.SetPosition(48, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 negLeft = -32;
                i16 negCol3 = -24;
                i16 negCol4 = -16;
                i16 negOut = -64;
                i16 negStraddle = -52;
                u8 beforeHit = (u8)Camera.AabbTiles(negLeft, 32, 8, 8, 1);
                i16 beforeTop = Camera.AabbHitTop(negLeft, 16, 16, 24, 1);
                u8 beforeOut = (u8)Camera.AabbTiles(negOut, 32, 8, 8, 1);
                u8 beforeStraddle = (u8)Camera.AabbTiles(negStraddle, 32, 28, 8, 1);
                Scene.SetTile(24, 16, "sky");
                Scene.SetTile(32, 8, "wall");
                Video.WaitVBlank();
                u8 afterOpened = (u8)Camera.AabbTiles(negCol3, 16, 8, 8, 1);
                i16 afterTop = Camera.AabbHitTop(negLeft, 16, 16, 24, 1);
                i16 afterPlacedTop = Camera.AabbHitTop(negCol4, 8, 8, 24, 1);
                u8 afterOut = (u8)Camera.AabbTiles(negOut, 32, 8, 8, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("beforeHit=1 beforeTop=16 beforeOut=0 beforeStraddle=1 afterOpened=0 afterTop=32 afterPlacedTop=8 afterOut=0"))
        {
            Worlds = SignedScreenWorld,
        },
        // 193 + 32767 = 32960, a multiple of the 320-pixel period. Truncating to i16 would read pixel 64.
        // At camera 194 the last pixel of the wide box is 194 + 512 + 254 = 960. Fine X + 254 needs nine bits.
        new(
            "repeating camera boxes keep the carry past the signed pixel limit",
            """
            SceneAsset Level = Scene.Load("level.tmj");
            SpriteAsset Wide = Sprite.Asset("wide.aseprite", 1);
            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Level);
                Camera.Init(40, 0, 30);
                u16 frames = 0;
                while (Camera.X() != 193 && frames < 400) { Camera.SetPosition(193, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 camera = Camera.X();
                i16 x = 32767;
                u8 hit = Camera.AabbTiles(x, 16, 1, 1, 1);
                i16 top = Camera.AabbHitTop(x, 16, 1, 1, 1);
                i16 lastColumn = Camera.AabbHitTop(x, 32, 9, 1, 2);
                i16 negative = -193;
                i16 left = Camera.AabbHitTop(negative, 16, 1, 1, 1);
                while (Camera.X() != 194 && frames < 410) { Camera.SetPosition(194, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 fineCamera = Camera.X();
                i16 start = 512;
                i16 wideTop = Camera.AabbHitTop(start, 16, Sprite.Width(Wide), 1, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("camera=193 hit=1 top=16 lastColumn=32 left=16 fineCamera=194 wideTop=16"))
        {
            Worlds = new(() =>
            {
                var directory = RepeatingChangedWorld.Value;
                TestSprite.Write(Path.Combine(directory, "wide.aseprite"), 256, 8, 1, (_, _) => (255, 255, 255), box: (0, 0, 255, 8));
                return directory;
            }),
        },
        // Repeating camera boxes with Scene.SetTile changes use the unified 1-or-2-piece changed-cell split across the
        // wrap seam (emberwick cut field pattern): opened cells on piece 1, unmodified solids on piece 2, piece 2 higher
        // than piece 1, piece 1 higher than piece 2, and negative signed screen X wrapping across column 0.
        new(
            "repeating camera boxes split changed cells across the wrap seam",
            """
            SceneAsset Level = Scene.Load("level.tmj");
            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Level);
                Camera.Init(40, 0, 30);
                u16 frames = 0;
                while (Camera.X() != 304 && frames < 400) { Camera.SetPosition(304, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                Scene.SetTile(312, 24, "sky");
                Scene.SetTile(0, 8, "wall");
                Scene.SetTile(304, 8, "sky");
                Video.WaitVBlank();
                i16 camera = Camera.X();
                i16 far = 32656;
                i16 farEdge = 32655;
                u8 farHit = Camera.AabbTiles(far, 8, 1, 1, 1);
                i16 farTop = Camera.AabbHitTop(farEdge, 8, 2, 1, 1);
                i16 sx8 = 8;
                u8 openedPiece1 = (u8)Camera.AabbTiles(sx8, 24, 8, 8, 1);
                u8 seamMiss = (u8)Camera.AabbTiles(sx8, 24, 16, 8, 1);
                u8 seamPiece2Hit = (u8)Camera.AabbTiles(sx8, 16, 16, 16, 1);
                i16 p2WorldTop = Camera.AabbHitTop(sx8, 16, 16, 16, 1);
                i16 p2WorldHazardTop = Camera.AabbHitTop(sx8, 16, 24, 24, 2);
                i16 seamTop = Camera.AabbHitTop(sx8, 8, 16, 24, 1);
                Scene.SetTile(312, 24, "wall");
                Video.WaitVBlank();
                i16 bothPiecesTop = Camera.AabbHitTop(sx8, 8, 16, 24, 1);
                Scene.SetTile(312, 0, "wall");
                Video.WaitVBlank();
                i16 piece1HigherTop = Camera.AabbHitTop(sx8, 0, 16, 24, 1);
                frames = 0;
                while (Camera.X() != 8 && frames < 400) { Camera.SetPosition(8, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 neg16 = -16;
                i16 neg24 = -24;
                u8 negWrapHit = (u8)Camera.AabbTiles(neg16, 24, 16, 8, 1);
                i16 negWrapTop = Camera.AabbHitTop(neg16, 8, 16, 24, 1);
                u8 negOpened = (u8)Camera.AabbTiles(neg24, 8, 8, 8, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("camera=304 farHit=1 farTop=8 openedPiece1=0 seamMiss=0 seamPiece2Hit=1 p2WorldTop=16 p2WorldHazardTop=32 seamTop=8 bothPiecesTop=8 piece1HigherTop=0 negWrapHit=1 negWrapTop=8 negOpened=0"))
        {
            Worlds = RepeatingChangedWorld,
        },
        // Mixed repeating and shown-once activatable scenes with Scene.SetTile active (SdkAabbColumnWrap.PerActiveScene):
        // when Once is active, negative screen X past column 0 misses even with changes; when Loop is active, the same
        // negative screen X wraps to column 39 and sees both ROM and changed tiles.
        new(
            "mixed repeating and shown-once scenes switch changed-cell wrapping on activation",
            """
            SceneAsset Once = Scene.Load("once.tmj");
            SceneAsset Loop = Scene.Load("loop.tmj");
            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Loop);
                Camera.Init(40, 0, 30);
                Scene.BeginActivate(Once);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                Scene.SetTile(0, 16, "sky");
                Video.WaitVBlank();
                i16 neg8 = -8;
                u8 onceLeft = (u8)Camera.AabbTiles(neg8, 24, 8, 8, 1);
                u8 onceOpened = (u8)Camera.AabbTiles(0, 16, 8, 8, 1);
                Scene.BeginActivate(Loop);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                Scene.SetTile(0, 16, "sky");
                Video.WaitVBlank();
                u8 loopLeft = (u8)Camera.AabbTiles(neg8, 24, 8, 8, 1);
                u8 loopOpened = (u8)Camera.AabbTiles(0, 16, 8, 8, 1);
                i16 loopSeamTop = Camera.AabbHitTop(neg8, 16, 16, 16, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            ConformanceOutcome.Leaves("onceLeft=0 onceOpened=0 loopLeft=1 loopOpened=0 loopSeamTop=24"))
        {
            Worlds = MixedRepeatChangedWorlds,
        },
    ];

    // A scene of `tiles` tiles of 16 pixels, striped (StripedWorld), which repeats, and with the camera at `cameraX` a
    // camera box at `screenX`, `width` wide, which reads a solid column: at a screen X the program computes, or at a
    // `constant` one, which the Game Boy refuses past its screen's 160 pixels.
    private static ConformanceCase StripedCameraBoxes(string name, int tiles, int cameraX, int screenX, int width, bool constant)
    {
        var x = constant ? screenX.ToString(System.Globalization.CultureInfo.InvariantCulture) : "sx";
        var leaves = ConformanceOutcome.Leaves($"cameraX={cameraX} cameraSolid=1");
        var fitsTheGameBoy = !constant || screenX < 160;
        return new(
            name,
            $$"""
            SceneAsset Large = Scene.Load("large.tmj");
            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Large);
                Camera.Init({{tiles * 2}}, 0, 30);
                u16 frames = 0;
                while (Camera.X() != {{cameraX}} && frames < 1000) { Camera.SetPosition({{cameraX}}, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 cameraX = Camera.X();
                u8 sx = {{screenX}};
                i16 cameraSolid = Camera.AabbTiles({{x}}, 0, {{width}}, 8, 1);
                u8 done = 1;
                while (true) { }
            }
            """,
            fitsTheGameBoy ? leaves : ConformanceOutcome.Rejects("'Camera.AabbTiles' argument 1 must be between -32768 and 159 on Game Boy."),
            leaves,
            leaves)
        {
            Worlds = new(() => CollectiblePrograms.Worlds("collectibles", 16, ("large.tmj", tiles, 15, StripedWorld(tiles, 15), SolidTiles))),
        };
    }

    public static TheoryData<string> Names => ConformanceCase.Names(All);

    public static ConformanceCase Named(string name) => All.Single(conformanceCase => conformanceCase.Name == name);
}
