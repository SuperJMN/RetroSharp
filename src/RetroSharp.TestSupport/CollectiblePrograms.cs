namespace RetroSharp.TestSupport;

using System.Text.Json;
using RetroSharp.Core.Imaging;
using Xunit;

/// <summary>
/// Programs over Tiled worlds with collectibles (#1444), which every target runs alike: Scene.Collect takes the
/// collectibles of its kind under its box, counts each once, and a collected cell reads as its replacement's
/// kind, to Scene.TileKindAt and so to the walk Scene.TouchTiles answers, while its collision flags stay; and a box over more
/// collectibles than the redraw queue holds takes the rest on the next frames.
/// </summary>
/// <remarks>
/// The value world is 80x4 tiles of 8x8, row 3 solid ground: Coin tiles (sky once collected) at columns 64 to
/// 67 of row 2, a Gem tile (Dust once collected, a kind of its own) at column 70 and the Dust tile at column
/// 72. They lie past the columns a world without a camera draws, so the values do not depend on the redraw
/// queue. The queue world is 8x4 tiles of 16x16 with four coins on the screen at columns 1 to 4 of row 2.
/// </remarks>
internal static class CollectiblePrograms
{
    public const string MapFileName = "collectibles.tmj";

    private const string Kinds = "enum TileKind { None, Coin, Gem, Dust }";

    // gid 1 sky ("sky"), 2 ground (solid), 3 Coin, 4 Gem, 5 Dust ("dust").
    private static readonly Lazy<string> ValueDirectory = new(() => WriteWorld(
        "tile-pieces", 8, 80, 4,
        Enumerable.Range(0, 80 * 4).Select(cell => (Column: cell % 80, Row: cell / 80) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: >= 64 and <= 67 } => 3,
            { Row: 2, Column: 70 } => 4,
            { Row: 2, Column: 72 } => 5,
            _ => 1,
        }).ToArray()));

    // gid 1 sky ("sky"), 2 ground (solid), 3 Coin; 16x4 tiles of 16x16, as wide as every screen, so that a camera that
    // does not scroll shows it from column 0 (#3604).
    private static readonly Lazy<string> QueueDirectory = new(() => WriteWorld(
        "collectibles", 16, 16, 4,
        Enumerable.Range(0, 16 * 4).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: >= 1 and <= 4 } => 3,
            _ => 1,
        }).ToArray()));

    // Two worlds of 64x4 tiles of 8x8, row 3 solid ground, for explicit activation, which the NES takes up to
    // 64 columns wide. The first has Coins at columns 40, 41 and 50 to 57 of row 2, ten collectibles, so their
    // bits fill more than one byte. The second has Coins at columns 8
    // and 9 of row 1 and 40 of row 2, a Gem at column 12 of row 1 and the Dust tile at column 14.
    private static readonly Lazy<string> TwoWorldsDirectory = new(() => WriteWorlds(
        "tile-pieces", 8, 64, 4,
        [
            (MapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
            {
                { Row: 3 } => 2,
                { Row: 2, Column: 40 or 41 or (>= 50 and <= 57) } => 3,
                _ => 1,
            }).ToArray()),
            (SecondMapFileName, Enumerable.Range(0, 64 * 4).Select(cell => (Column: cell % 64, Row: cell / 64) switch
            {
                { Row: 3 } => 2,
                { Row: 1, Column: 8 or 9 } => 3,
                { Row: 2, Column: 40 } => 3,
                { Row: 1, Column: 12 } => 4,
                { Row: 1, Column: 14 } => 5,
                _ => 1,
            }).ToArray()),
        ]));

    public const string SecondMapFileName = "second.tmj";

    /// <summary>The directory of the value world, written once per test run.</summary>
    public static string ValueWorldDirectory => ValueDirectory.Value;

    /// <summary>The directory of the queue world, written once per test run.</summary>
    public static string QueueWorldDirectory => QueueDirectory.Value;

    /// <summary>A program and the values it leaves on every target.</summary>
    public sealed record Case(string Name, string Source, string Values)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Case> All { get; } =
    [
        new(
            "Scene.Collect takes the collectibles of its kind under its box once, and a taken cell reads as its replacement's kind",
            Program(
                """
                i16 before = Scene.TileKindAt(516, 20);
                i16 first = Scene.Collect(512, 16, 8, 8, TileKind.Coin);
                i16 again = Scene.Collect(512, 16, 8, 8, TileKind.Coin);
                i16 after = Scene.TileKindAt(516, 20);
                i16 neighbour = Scene.TileKindAt(524, 20);
                i16 gemAsCoin = Scene.Collect(560, 16, 8, 8, TileKind.Coin);
                i16 gem = Scene.Collect(560, 16, 8, 8, TileKind.Gem);
                i16 dust = Scene.TileKindAt(563, 19);
                i16 gemAgain = Scene.Collect(560, 16, 8, 8, TileKind.Gem);
                i16 sky = Scene.Collect(0, 0, 32, 16, TileKind.Coin);
                i16 solid = Scene.AabbTiles(512, 16, 32, 8, 1);
                i16 floor = Scene.AabbTiles(512, 24, 8, 8, 1);
                """),
            // Coin is 1 and Dust 3; the Gem is collected into the Dust tile, a kind of its own.
            "before=1 first=1 again=0 after=0 neighbour=1 gemAsCoin=0 gem=1 dust=3 gemAgain=0 sky=0 solid=0 floor=1"),
        new(
            "Scene.Collect counts every collectible its box covers, unaligned boxes included, and nothing outside the scene",
            Program(
                """
                i16 left = -16;
                i16 three = Scene.Collect(516, 16, 20, 8, TileKind.Coin);
                i16 last = Scene.Collect(536, 20, 4, 4, TileKind.Coin);
                i16 none = Scene.Collect(512, 16, 32, 8, TileKind.Coin);
                i16 outside = Scene.Collect(left, 16, 8, 8, TileKind.Coin);
                i16 below = Scene.Collect(512, 40, 8, 8, TileKind.Coin);
                """),
            // The 20-pixel box from x 516 covers columns 64 to 66 (516..535); the 4x4 box inside column 67 takes it.
            "three=3 last=1 none=0 outside=0 below=0"),
        // #1523: the argument is an i16, so 512 + step * 8 is 528, column 66, and not its low byte, 16, a sky cell.
        new(
            "Scene.Collect and Scene.TileKindAt take a coordinate computed from a byte at its full width",
            Program(
                """
                u8 step = 2;
                i16 kind = Scene.TileKindAt(512 + step * 8, 20);
                i16 taken = Scene.Collect(512 + step * 8, 16, 8, 8, TileKind.Coin);
                """),
            "kind=1 taken=1"),
        // A program that collects reads a cell's kind through Scene.Collect's read, whose bounds this case judges.
        // Column 152 of row 1 lies 72 columns past the scene's right edge, where a row read on past the edge would
        // reach row 2's Dust, column 72, a kind no collectible's table holds; row 4 lies below the scene's last. The
        // pixels are variables, which the build cannot place outside the scene.
        new(
            "In a program that collects, Scene.TileKindAt answers no kind and Scene.Collect takes nothing past the scene's right and bottom edges",
            Program(
                """
                i16 farX = 1220;
                i16 lowY = 36;
                i16 pastRight = Scene.TileKindAt(farX, 12);
                i16 below = Scene.TileKindAt(516, lowY);
                i16 taken = Scene.Collect(farX, 12, 8, 8, TileKind.Coin);
                """),
            "pastRight=0 below=0 taken=0"),
        new(
            "Scene.Collect of a kind no scene holds takes nothing",
            Program(
                "enum TileKind { None, Coin, Gem, Dust, Key }",
                "",
                """
                i16 keys = Scene.Collect(512, 16, 32, 8, TileKind.Key);
                i16 coin = Scene.TileKindAt(516, 20);
                """),
            "keys=0 coin=1"),
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var program in All)
            {
                names.Add(program.Name);
            }

            return names;
        }
    }

    public static Case Named(string name) => All.Single(program => program.Name == name);

    /// <summary>
    /// A program over two worlds it activates in turn: it collects in the first, activates the second, whose
    /// collectibles lie elsewhere and include a kind the first does not hold, and collects there, then
    /// activates the first again. Each world answers from its own tables, and each activation starts its
    /// world with every collectible back (<see cref="TwoWorldValues"/>).
    /// </summary>
    public const string TwoWorldsProgram = """
        enum TileKind { None, Coin, Gem, Dust }

        SceneAsset First = Scene.Load("collectibles.tmj");
        SceneAsset Second = Scene.Load("second.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 firstCoin = Scene.Collect(320, 16, 8, 8, TileKind.Coin);
            i16 firstAgain = Scene.Collect(320, 16, 8, 8, TileKind.Coin);
            i16 firstSky = Scene.Collect(64, 8, 16, 8, TileKind.Coin);
            i16 firstFar = Scene.Collect(456, 16, 8, 8, TileKind.Coin);
            Video.WaitVBlank();

            Scene.BeginActivate(Second);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 secondKind = Scene.TileKindAt(68, 12);
            i16 secondCoins = Scene.Collect(64, 8, 16, 8, TileKind.Coin);
            i16 secondGem = Scene.Collect(96, 8, 8, 8, TileKind.Gem);
            i16 secondDust = Scene.TileKindAt(100, 12);
            Video.WaitVBlank();
            i16 secondLast = Scene.Collect(320, 16, 16, 8, TileKind.Coin);
            Video.WaitVBlank();

            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            i16 backKind = Scene.TileKindAt(324, 20);
            i16 backCoins = Scene.Collect(320, 16, 16, 8, TileKind.Coin);
            i16 backFar = Scene.Collect(456, 16, 8, 8, TileKind.Coin);
            u8 done = 1;
            while (true) { }
        }
        """;

    // The first world's coin is taken once; the second world's coins at columns 8 and 9 and its Gem are its own
    // collectibles 0 to 2, which the first world's taken coin 0 does not mark; its coin at column 40 is its
    // collectible 3, and column 41 holds none there. Back in the first world both coins, 0 and 1, are back,
    // although the second world took its own 0 and 1, and so is the coin at column 57, its collectible 9, whose
    // bit lies in the second byte.
    public const string TwoWorldValues =
        "firstCoin=1 firstAgain=0 firstSky=0 firstFar=1 secondKind=1 secondCoins=2 secondGem=1 secondDust=3 secondLast=1 backKind=1 backCoins=2 backFar=1";

    /// <summary>
    /// A program over the two worlds that changes the first world's cell at column 12 of row 1, where the second has
    /// its Gem, to sky and, in the same frame, begins the second's activation and advances it twice before its next
    /// frame wait, so a target that copies the new world over several calls has written its name table before that
    /// wait. While the activation is pending it collects the first world's coin at column 40 of row 2 and changes
    /// the cell at column 12 of row 1 to sky: once as the activation begins and again on every frame until it
    /// commits. It then collects the second world's coins, those that share the first's bits and the one under the
    /// pending collect's box, and changes the second world's Dust at column 14 to sky
    /// (<see cref="AssertPendingActivation"/>).
    /// </summary>
    public const string PendingActivationProgram = """
        enum TileKind { None, Coin, Gem, Dust }

        SceneAsset First = Scene.Load("collectibles.tmj");
        SceneAsset Second = Scene.Load("second.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Video.WaitVBlank();
            bool firstSet = Scene.SetTile(96, 8, "sky");
            Scene.BeginActivate(Second);
            bool activating = Scene.IsActivating();
            i16 pendingTaken = Scene.Collect(320, 16, 8, 8, TileKind.Coin);
            i16 pendingSet = 0;
            if (Scene.SetTile(96, 8, "sky")) { pendingSet += 1; }
            Scene.AdvanceActivation();
            while (!Scene.AdvanceActivation())
            {
                pendingTaken += Scene.Collect(320, 16, 8, 8, TileKind.Coin);
                if (Scene.SetTile(96, 8, "sky")) { pendingSet += 1; }
                Video.WaitVBlank();
            }

            i16 secondCoins = Scene.Collect(64, 8, 16, 8, TileKind.Coin);
            i16 secondGem = Scene.TileKindAt(100, 12);
            Video.WaitVBlank();
            i16 secondFar = Scene.Collect(320, 16, 8, 8, TileKind.Coin);
            bool secondSet = Scene.SetTile(112, 8, "sky");
            Video.WaitVBlank();
            Video.WaitVBlank();
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Runs <see cref="PendingActivationProgram"/> on <paramref name="machine"/> until it is done, and checks the rule
    /// every target keeps while a world activation is pending (#1694): a collect takes nothing and a change is
    /// refused, so nothing either asked for reaches the new world, nor does the change the old world took as the
    /// activation began. The second world then has every coin, its Gem cell reads as a Gem and shows its own tile,
    /// not the sky either change would have drawn into it, and a change after the commit is taken and shown.
    /// </summary>
    public static void AssertPendingActivation(TileChangeMachine machine)
    {
        AssertChangeStaysInItsWorld(machine);
        Xunit.Assert.True(machine.Byte("activating") == 1, "Scene.IsActivating did not answer true once the activation began; the test does not exercise a pending activation.");
        Xunit.Assert.True(machine.Word("pendingTaken") == 0, $"A collect while the activation was pending took {machine.Word("pendingTaken")} coins.");
        Xunit.Assert.True(machine.Word("pendingSet") == 0, $"A change while the activation was pending was taken {machine.Word("pendingSet")} times.");
        Xunit.Assert.Equal((2, 2, 1), (machine.Word("secondCoins"), machine.Word("secondGem"), machine.Word("secondFar")));
    }

    /// <summary>
    /// A program over the two worlds that only changes tiles: it changes the first world's cell at column 12 of row 1,
    /// where the second has its Gem, to sky and, in the same frame, activates the second without a frame wait, whose
    /// redraw queue the activation empties as it does a collecting program's (#1698); it then changes the second
    /// world's Dust at column 14 to sky.
    /// </summary>
    public const string PendingActivationChangesProgram = """
        enum TileKind { None, Coin, Gem, Dust }

        SceneAsset First = Scene.Load("collectibles.tmj");
        SceneAsset Second = Scene.Load("second.tmj");

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Video.WaitVBlank();
            bool firstSet = Scene.SetTile(96, 8, "sky");
            Scene.BeginActivate(Second);
            while (!Scene.AdvanceActivation()) { }

            bool secondSet = Scene.SetTile(112, 8, "sky");
            Video.WaitVBlank();
            Video.WaitVBlank();
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Runs <see cref="PendingActivationProgram"/> or <see cref="PendingActivationChangesProgram"/> until it is done:
    /// the change the first world took as the second's activation began does not reach the second world, whose Gem
    /// shows its own tile, while a change after the commit is taken and shown.
    /// </summary>
    public static void AssertChangeStaysInItsWorld(TileChangeMachine machine)
    {
        for (var frame = 1; frame <= 600 && machine.Byte("done") == 0; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Xunit.Assert.True(machine.Byte("done") == 1, "The program did not finish within 600 frames.");
        Xunit.Assert.True(machine.Byte("firstSet") == 1, "The first scene refused the change made as the activation began; the test does not exercise its redraw.");
        Xunit.Assert.True(machine.Byte("secondSet") == 1, "The second scene refused the change made after its commit.");

        var sky = machine.ShownTile(0, 1);
        Xunit.Assert.True(machine.ShownTile(14, 1) == sky, "The change made after the commit does not show; the test cannot read the screen.");
        Xunit.Assert.True(machine.ShownTile(12, 1) != sky, "The second scene's Gem shows the sky a change made in the first scene, or asked for while the activation was pending, drew.");
    }

    /// <summary>The directory of the two worlds <see cref="TwoWorldsProgram"/> activates, written once per test run.</summary>
    public static string TwoWorldDirectory => TwoWorldsDirectory.Value;

    public static void Assert<TMachine>(Case program, Func<string, string, CodegenRun<TMachine>> run) =>
        run(program.Source, ValueWorldDirectory).AssertValues(program.Values);

    /// <summary>
    /// A game over the queue world that takes, from its tenth frame, the four coins on the screen with two boxes
    /// of two coins each, counting what each frame took (<see cref="AssertQueue"/>).
    /// </summary>
    public const string QueueGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("collectibles.tmj");

        enum TileKind { None, Coin }

        struct QueueGame : IGame
        {
            u8 frames;
            u8 first;
            u8 total;

            void Start() { }

            void Draw() { }

            void Update()
            {
                // The first frames show the coins; then the boxes take them.
                if (frames >= 10)
                {
                    u8 taken = (u8)Scene.Collect(16, 32, 32, 16, TileKind.Coin);
                    taken += (u8)Scene.Collect(48, 32, 32, 16, TileKind.Coin);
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
    /// The queue game on a target: the first frame of its boxes takes as many coins as the target's queue redraws in one
    /// vertical blank, fewer than the four its boxes cover, the next frames take the rest, and every coin shows
    /// sky, with every frame safe.
    /// </summary>
    public static void AssertQueue(TileChangeMachine machine, int coinsPerFrame)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 5; i++)
        {
            Step("showing the coins");
        }

        var sky = machine.ShownTile(0, 0);
        var coin = machine.ShownTile(2, 4);
        Xunit.Assert.True(coin != sky, "The queue scene's coin is not told from the sky before the boxes take it; the test cannot see it turn into sky.");
        Xunit.Assert.Equal(0, machine.Byte("game.total"));
        for (var i = 0; i < 60 && machine.Byte("game.frames") < 30; i++)
        {
            Step("taking the coins");
        }

        Xunit.Assert.Equal(coinsPerFrame, machine.Byte("game.first"));
        Xunit.Assert.Equal(4, machine.Byte("game.total"));
        for (var column = 2; column < 10; column++)
        {
            for (var row = 4; row < 6; row++)
            {
                Xunit.Assert.True(machine.ShownTile(column, row) == sky, $"The cell at column {column}, row {row} shows tile {machine.ShownTile(column, row)}, not the sky's {sky}, once its coin was taken.");
            }
        }
    }

    /// <summary>
    /// The queue world (<see cref="QueueWorldDirectory"/>), <paramref name="width"/> tiles wide, its ground animated, so
    /// that a target which streams animated worlds through a packed camera does so; written per call.
    /// </summary>
    public static string AnimatedQueueWorld(int width)
    {
        object Property(string name, string value) => new { name, type = "string", value };
        return Worlds(
            "collectibles", 16, width, 4,
            (MapFileName, Enumerable.Range(0, width * 4).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: 3 } => 2,
                { Row: 2, Column: >= 1 and <= 4 } => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } },
                new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
            ]));
    }

    /// <summary>
    /// A program over the queue world, or one <paramref name="columns"/> columns of 8x8 cells wide with its coins where
    /// the queue world has them, that never waits for a frame (#1807): its loop applies the camera and takes the four
    /// coins on the screen with two boxes of two coins each, more than any target's queue redraws at once
    /// (<see cref="AssertNoWaitQueue"/>).
    /// </summary>
    public static string NoWaitGame(int columns = 16) => $$"""
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("collectibles.tmj");

        enum TileKind { None, Coin }

        void Main()
        {
            Video.Init();
            Camera.Init({{columns}}, 0, 8);
            u8 total = 0;
            while (true)
            {
                Camera.SetPosition(0, 0);
                Camera.Apply();
                total += (u8)Scene.Collect(16, 32, 32, 16, TileKind.Coin);
                total += (u8)Scene.Collect(48, 32, 32, 16, TileKind.Coin);
            }
        }
        """;

    /// <summary>
    /// <see cref="NoWaitGame"/> on a target: with no frame wait, the redraw queue drains where the loop applies its
    /// camera, inside a vertical blank, so the boxes take the four coins, more than one drain redraws, and every coin
    /// shows sky, with every frame safe.
    /// </summary>
    public static void AssertNoWaitQueue(TileChangeMachine machine)
    {
        for (var frame = 1; frame <= 60; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Xunit.Assert.Equal(4, machine.Byte("total"));
        var sky = machine.ShownTile(0, 0);
        for (var column = 2; column < 10; column++)
        {
            for (var row = 4; row < 6; row++)
            {
                Xunit.Assert.True(machine.ShownTile(column, row) == sky, $"The cell at column {column}, row {row} shows tile {machine.ShownTile(column, row)}, not the sky's {sky}, once its coin was taken.");
            }
        }
    }

    private static string Program(string body) => Program("", body);

    private static string Program(string declarations, string body) => Program(Kinds, declarations, body);

    private static string Program(string kinds, string declarations, string body) => $$"""
        {{kinds}}

        {{declarations}}

        void Main()
        {
            Scene.Load("{{MapFileName}}");
            {{body}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // A world of 'art' tiles (samples/shared/<art>/tiles.png) of 'size' pixels: tile 0 sky named "sky", 1 solid
    // ground, 2 Coin collected into sky; with 8x8 art also 3 Gem collected into the "dust" tile 4, of kind Dust.
    private static string WriteWorld(string art, int size, int width, int height, int[] data) =>
        WriteWorlds(art, size, width, height, [(MapFileName, data)]);

    private static string WriteWorlds(string art, int size, int width, int height, (string FileName, int[] Data)[] maps) =>
        Worlds(art, size, width, height, maps.Select(map => (map.FileName, map.Data, (object[]?)null)).ToArray());

    /// <summary>
    /// Maps of 'art' tiles (samples/shared/&lt;art&gt;/tiles.png, or a PNG path) of 'size' pixels, of one shape, each its own file in one directory, which it returns:
    /// each with its own tiles' properties (Tiled's <c>tiles</c> array), or by default tile 0 sky named "sky",
    /// 1 solid ground, 2 Coin collected into sky, and with 8x8 art 3 Gem collected into the Dust tile 4, "dust".
    /// </summary>
    public static string Worlds(string art, int size, int width, int height, params (string FileName, int[] Data, object[]? Tiles)[] maps) =>
        Worlds(art, size, maps.Select(map => (map.FileName, width, height, map.Data, map.Tiles)).ToArray());

    /// <summary>Maps as the other overload writes them, each of its own shape.</summary>
    public static string Worlds(string art, int size, params (string FileName, int Width, int Height, int[] Data, object[]? Tiles)[] maps) =>
        Worlds(maps.Select(map => (map.FileName, art, size, map.Width, map.Height, map.Data, map.Tiles)).ToArray());

    /// <summary>Maps as the other overloads write them, each of its own art, cell size and shape.</summary>
    public static string Worlds(params (string FileName, string Art, int Size, int Width, int Height, int[] Data, object[]? Tiles)[] maps) =>
        Write(maps.Select(map => (map.FileName, MapJson(map.Art, map.Size, map.Width, map.Height, map.Data, map.Tiles))).ToArray(), maps.Select(map => map.Art));

    /// <summary>
    /// A map as <see cref="Worlds"/> writes one, with a Tiled <c>collision</c> layer beside its world layer, whose
    /// numbers are the cells' collision flags (1 Solid, 2 Hazard, 4 Platform) instead of their tiles' properties,
    /// written under each of the file names.
    /// </summary>
    public static string WorldWithCollisionLayer(string art, int size, int width, int height, int[] data, object[]? tiles, int[] collision, params string[] fileNames) =>
        Write(fileNames.Select(fileName => (fileName, MapJson(art, size, width, height, data, tiles, collision))).ToArray(), [art]);

    // The PNG of 'art' tiles: samples/shared/<art>/tiles.png, or the PNG path it is.
    private static string ArtFile(string art) => art.EndsWith(".png", StringComparison.Ordinal) ? art : Path.Combine(TestRepository.Root(), "samples", "shared", art, "tiles.png");

    // The copy of 'art' a map draws from, beside it: Tiled names an image relative to its map, and a game's AI bundle
    // carries the image only by such a path (#4464).
    private static string ArtName(string art) => art.EndsWith(".png", StringComparison.Ordinal) ? Path.GetFileName(art) : art + ".png";

    private static string Write((string FileName, string Json)[] files, IEnumerable<string> arts)
    {
        // One directory per set of worlds and the art they name, named by their content and the art's files, so the test
        // process writes it once and its classes share it; each file is written whole and moved into place, so a reader
        // never sees half.
        var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Concat(files.Select(file => file.FileName + file.Json).Concat(arts.Select(ArtFile))))))[..16];
        var directory = Path.Combine(TestTemp.Directory("collectibles"), name);
        foreach (var (fileName, json) in files)
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path) || File.ReadAllText(path) != json)
            {
                Directory.CreateDirectory(directory);
                var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                File.WriteAllText(written, json);
                File.Move(written, path, overwrite: true);
            }
        }

        foreach (var art in arts.Distinct(StringComparer.Ordinal))
        {
            var path = Path.Combine(directory, ArtName(art));
            var bytes = File.ReadAllBytes(ArtFile(art));
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                File.WriteAllBytes(written, bytes);
                File.Move(written, path, overwrite: true);
            }
        }

        return directory;
    }

    private static string MapJson(string art, int size, int width, int height, int[] data, object[]? tileProperties, int[]? collision = null)
    {
        object Layer(int id, string name, int[] cells) => new { id, name, type = "tilelayer", width, height, x = 0, y = 0, opacity = 1, visible = true, data = cells };
        var tiles = ArtFile(art);
        object Property(string name, string value) => new { name, type = "string", value };
        var properties = new List<object>
        {
            new { id = 0, properties = new[] { Property("name", "sky") } },
            new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } },
            new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
        };
        if (size == 8)
        {
            properties.Add(new { id = 3, properties = new[] { Property("kind", "Gem"), Property("collected", "dust") } });
            properties.Add(new { id = 4, properties = new[] { Property("kind", "Dust"), Property("name", "dust") } });
        }

        var tileCount = PngImage.Read(tiles).Width / size;
        var map = new
        {
            type = "map",
            version = "1.10",
            orientation = "orthogonal",
            renderorder = "right-down",
            infinite = false,
            width,
            height,
            tilewidth = size,
            tileheight = size,
            properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            tilesets = new[]
            {
                new
                {
                    firstgid = 1,
                    name = art,
                    tilewidth = size,
                    tileheight = size,
                    tilecount = tileCount,
                    columns = tileCount,
                    image = ArtName(art),
                    imagewidth = tileCount * size,
                    imageheight = size,
                    tiles = tileProperties ?? properties.ToArray(),
                },
            },
            layers = collision is null ? new[] { Layer(1, "scene", data) } : [Layer(1, "scene", data), Layer(2, "collision", collision)],
        };

        return JsonSerializer.Serialize(map);
    }
}
