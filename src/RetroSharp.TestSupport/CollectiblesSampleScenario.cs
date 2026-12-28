namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// What a player of samples/collectibles sees on every target (#1444): the runner walks right along the
/// ground and takes the coins in its way, each coin turning into sky as it is taken; the coin in the air
/// stays. It walks on to the end of the level, far enough for the taken coins' columns to leave the
/// background, and back: the taken coins stay sky and the count stays. A starts the level again: every
/// coin is back and the count is 0. Every frame is checked for resets and unsafe video writes.
/// </summary>
internal static class CollectiblesSampleScenario
{
    public const string SampleDirectory = "samples/collectibles";
    public const string SourcePath = "coins.rcs";

    private const string X = "game.runner.x";
    private const string Coins = "game.coins";

    // The level's coins, in 8x8 cells (each coin is a 16x16 tile, 2x2 cells): on the ground row (cells 14
    // and 15) at authored columns 5, 6, 7, 12, 20 and 21, and two in the air the runner never reaches.
    private static readonly int[] GroundCoinColumns = [5, 6, 7, 12, 20, 21];
    private static readonly int[] AirCoinColumns = [9, 10];
    private const int GroundRow = 7;
    private const int AirRow = 5;
    private const int FirstX = 16;

    private const int ActivationFrames = 600;

    /// <summary>The sample as it is: a 512-pixel level that A activates again.</summary>
    public static void Run(TileChangeMachine machine) => Run(machine, lastX: 480, reactivates: true);

    /// <summary>
    /// The sample's walk over a level whose runner walks right to <paramref name="lastX"/>, and its activation
    /// again when <paramref name="reactivates"/>.
    /// </summary>
    public static void Run(TileChangeMachine machine, int lastX, bool reactivates)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        Assert.Equal(FirstX, machine.Word(X));
        Assert.Equal(0, machine.Byte(Coins));

        // With the runner at the start, the camera shows the level's first 20 columns of 8x8 cells.
        var sky = machine.ShownTile(0, 0);
        var coin = CoinTiles(machine, 5, GroundRow);
        Assert.True(coin.All(tile => tile != sky), $"The first coin's tiles {string.Join(", ", coin)} are not told from the sky's {sky}; the scenario cannot see a coin turn into sky.");
        foreach (var column in new[] { 5, 6, 7 })
        {
            AssertCoin(machine, column, GroundRow, coin, "at the start");
        }

        AssertCoin(machine, AirCoinColumns[0], AirRow, coin, "at the start");

        // Walk right past the first three coins, while they are still on the screen: each is sky, at once.
        Walk(machine, "right", x => x >= 136, Step);
        for (var i = 0; i < 3; i++)
        {
            Step("standing past the first coins");
        }

        Assert.Equal(3, machine.Byte(Coins));
        foreach (var column in new[] { 5, 6, 7 })
        {
            AssertSky(machine, column, GroundRow, sky, "just after the runner took it");
        }

        // On to the end of the level: every ground coin taken, the air coins left. A level wider than the
        // background streams the air coin's column out, and back in on the way back.
        Walk(machine, "right", x => x >= lastX, Step);
        Assert.Equal(GroundCoinColumns.Length, machine.Byte(Coins));
        var streams = (lastX + 32) / 8 - AirCoinColumns[0] * 2 > machine.RingColumns;
        if (streams)
        {
            for (var i = 0; i < 10; i++)
            {
                Step("at the end of the level");
            }

            Assert.True(machine.ShownTile(AirCoinColumns[0] * 2, AirRow * 2) != coin[0],
                "At the end of the level the background still holds the air coin's column, so the walk back does not stream the coins' columns in again.");
        }

        // And back to the start, which streams the taken coins' columns in again.
        Walk(machine, "left", x => x <= FirstX, Step);
        for (var i = 0; i < 10; i++)
        {
            Step("back at the start");
        }

        Assert.Equal(GroundCoinColumns.Length, machine.Byte(Coins));
        foreach (var column in new[] { 5, 6, 7, 12 })
        {
            AssertSky(machine, column, GroundRow, sky, "after the camera scrolled away and back");
        }

        AssertCoin(machine, AirCoinColumns[0], AirRow, coin, "after the camera scrolled away and back");
        if (!reactivates)
        {
            return;
        }

        // A activates the level again: every coin is back.
        machine.Held.Add(machine.ButtonA);
        for (var i = 0; i < 4; i++)
        {
            Step("pressing A");
        }

        machine.Held.Remove(machine.ButtonA);
        for (var i = 0; i < ActivationFrames && machine.ShownTile(5 * 2, GroundRow * 2) != coin[0]; i++)
        {
            Step("activating the level");
        }

        for (var i = 0; i < 10; i++)
        {
            Step("the level again");
        }

        Assert.Equal(0, machine.Byte(Coins));
        Assert.Equal(FirstX, machine.Word(X));
        foreach (var column in new[] { 5, 6, 7, 12 })
        {
            AssertCoin(machine, column, GroundRow, coin, "after the level was activated again");
        }

        // The coins can be taken again.
        Walk(machine, "right", x => x >= 136, Step);
        for (var i = 0; i < 3; i++)
        {
            Step("standing past the first coins again");
        }

        Assert.Equal(3, machine.Byte(Coins));
        AssertSky(machine, 6, GroundRow, sky, "taken again after the level was activated again");
    }

    /// <summary>
    /// The sample with its coin tile animated in Tiled (coin, then ground, 100 ms each; <see cref="Variant"/>):
    /// the runner takes the first three coins, which stay sky over many animation frames while the air coin
    /// keeps animating, and, when <paramref name="reactivates"/>, A starts the level again with every coin back,
    /// animating again.
    /// </summary>
    public static void RunAnimatedCoins(TileChangeMachine machine, bool reactivates = true)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        var sky = machine.ShownTile(0, 0);
        AssertAnimates(machine, AirCoinColumns[0], AirRow, sky, Step, "at the start");

        Walk(machine, "right", x => x >= 136, Step);
        for (var i = 0; i < 3; i++)
        {
            Step("standing past the first coins");
        }

        Assert.Equal(3, machine.Byte(Coins));

        // A 100 ms frame lasts six displayed frames: two seconds hold twenty animation frames.
        for (var i = 0; i < 120; i++)
        {
            Step("while the coins animate");
            foreach (var column in new[] { 5, 6, 7 })
            {
                AssertSky(machine, column, GroundRow, sky, $"{i + 1} frames after the runner took it, while the coins animate");
            }
        }

        AssertAnimates(machine, AirCoinColumns[0], AirRow, sky, Step, "after the runner took the ground coins");
        if (!reactivates)
        {
            return;
        }

        machine.Held.Add(machine.ButtonA);
        for (var i = 0; i < 4; i++)
        {
            Step("pressing A");
        }

        machine.Held.Remove(machine.ButtonA);
        for (var i = 0; i < ActivationFrames && machine.ShownTile(5 * 2, GroundRow * 2) == sky; i++)
        {
            Step("activating the level");
        }

        Assert.Equal(0, machine.Byte(Coins));
        AssertAnimates(machine, 5, GroundRow, sky, Step, "after the level was activated again");
    }

    // The coin at an authored column and row shows something other than sky, and, where the target animates by
    // rewriting the background's tiles, more than one picture over a second.
    private static void AssertAnimates(TileChangeMachine machine, int column, int row, int sky, Action<string> step, string when)
    {
        var shown = new HashSet<int>();
        for (var i = 0; i < 60; i++)
        {
            step($"watching the coin at column {column} animate {when}");
            shown.Add(machine.ShownTile(column * 2, row * 2));
        }

        Assert.True(shown.Any(tile => tile != sky), $"The coin at column {column}, row {row} shows only sky {when}.");
        if (machine.AnimatesShownTiles)
        {
            Assert.True(shown.Count > 1, $"The coin at column {column}, row {row} shows only tile {shown.First()} for a second {when}; its animation does not run.");
        }
    }

    /// <summary>
    /// The sample with its level <paramref name="width"/> tiles of 16 pixels wide, its runner walking to its end,
    /// without the activation A asks for when <paramref name="reactivates"/> is false, so the program declares no
    /// activation, its ground tile animated when <paramref name="animatedGround"/> and its coin tile when
    /// <paramref name="animatedCoin"/>, in a directory of its own.
    /// It returns the source, the directory and the runner's last x.
    /// </summary>
    public static (string Source, string Directory, int LastX) Variant(string repository, int width, bool reactivates, bool animatedGround, bool animatedCoin = false)
    {
        var sample = Path.Combine(repository, SampleDirectory);
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-collectibles-variant", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var lastX = width * 16 - 32;
        var source = File.ReadAllText(Path.Combine(sample, SourcePath))
            .Replace("const i16 LastX = 480;", $"const i16 LastX = {lastX};", StringComparison.Ordinal)
            .Replace("../shared/", Path.Combine(repository, "samples", "shared") + "/", StringComparison.Ordinal);
        if (!reactivates)
        {
            var start = source.IndexOf("        // A starts the level again", StringComparison.Ordinal);
            var end = source.IndexOf("    void Draw()", StringComparison.Ordinal);
            source = string.Concat(source.AsSpan(0, start), "    }\n\n", source.AsSpan(end));
        }

        var tilesetsDir = Path.Combine(directory, "assets", "tilesets");
        var mapsDir = Path.Combine(directory, "assets", "maps");
        Directory.CreateDirectory(tilesetsDir);
        Directory.CreateDirectory(mapsDir);
        var tileset = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "tilesets", "coins.tsj")))!;
        tileset["image"] = Path.Combine(repository, "samples", "shared", "collectibles", "tiles.png");
        if (animatedGround)
        {
            tileset["tiles"]![1]!["animation"] = new JsonArray(
                new JsonObject { ["tileid"] = 1, ["duration"] = 250 },
                new JsonObject { ["tileid"] = 0, ["duration"] = 250 });
        }

        if (animatedCoin)
        {
            tileset["tiles"]![2]!["animation"] = new JsonArray(
                new JsonObject { ["tileid"] = 2, ["duration"] = 100 },
                new JsonObject { ["tileid"] = 1, ["duration"] = 100 });
        }

        File.WriteAllText(Path.Combine(tilesetsDir, "coins.tsj"), tileset.ToJsonString());
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "level.tmj")))!;
        var oldWidth = (int)map["width"]!;
        var height = (int)map["height"]!;
        var data = map["layers"]![0]!["data"]!.AsArray().Select(gid => (int)gid!).ToArray();
        var wide = new JsonArray();
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                wide.Add(column < oldWidth ? data[row * oldWidth + column] : data[row * oldWidth]);
            }
        }

        map["width"] = width;
        map["layers"]![0]!["width"] = width;
        map["layers"]![0]!["data"] = wide;
        File.WriteAllText(Path.Combine(mapsDir, "level.tmj"), map.ToJsonString());
        return (source, directory, lastX);
    }

    // The tall level's runner flies in both axes; its coins and the cells B changes, in authored 16x16 cells.
    private const string Y = "game.runner.y";
    private const string Changes = "game.changes";
    private const string CameraX = "game.cameraX";
    private const string CameraY = "game.cameraY";
    private const string SteerX = "game.steerX";
    private const string SteerY = "game.steerY";
    private static readonly (int Column, int Row)[] TopCoins = [(4, 0), (5, 0)];
    private static readonly (int Column, int Row)[] BottomCoins = [(4, 13), (5, 13)];
    private static readonly (int Column, int Row) TopRightCoin = (38, 0);
    private static readonly (int Column, int Row) BottomRightCoin = (38, 13);
    private static readonly (int Column, int Row) TopChange = (9, 0);
    private static readonly (int Column, int Row) BottomChange = (8, 13);
    private static readonly (int Column, int Row) CornerChange = (36, 13);

    /// <summary>
    /// samples/collectibles over a level <paramref name="width"/> by <paramref name="height"/> tiles of 16 pixels (#1503),
    /// as tall as runner-lift's with the default 15, its ground the bottom row, so a camera that follows the runner
    /// streams rows as well as columns: coins at the top, at the bottom and in the top and bottom right corners, a
    /// runner that flies with the d-pad and changes the cell it covers to ground with B (Scene.SetTile), and A
    /// activating the level again. Its ground tile is animated when <paramref name="animatedGround"/>, in a directory
    /// of its own. When <paramref name="placedScreen"/> is given, the game places the camera of a screen that size with
    /// Camera.SetPosition instead of Camera.Follow, on the runner or where Start's steering asks, within the level, and
    /// then takes coins and changes cells in the same Update (#1778). It returns the source and the directory.
    /// </summary>
    public static (string Source, string Directory) TallVariant(string repository, int width = 40, int height = 15, bool animatedGround = false, (int Width, int Height)? placedScreen = null, int speed = 2) =>
        FlyingVariant(repository, width, height, TopCoins.Concat(BottomCoins).Append(TopRightCoin).Append(BottomRightCoin), animatedGround, firstWorldWidth: 0, activatesInStart: false, "retrosharp-collectibles-tall", placedScreen: placedScreen, speed: speed);

    // The right end level's coins and the cells B changes, in authored 16x16 cells: one of each at the left end and,
    // two and four columns from its right edge, at the right end (#1521); and one of each at the left end that the
    // runner takes and changes once it is back from the right end (#1561).
    private static readonly (int Column, int Row) LeftEndCoin = (1, 3);
    private static readonly (int Column, int Row) LeftEndChange = (3, 3);
    private static readonly (int Column, int Row) ReturnChange = (2, 3);
    private static readonly (int Column, int Row) ReturnCoin = (2, 5);
    private static (int Column, int Row) RightEndChange(int width) => (width - 4, 3);
    private static (int Column, int Row) RightEndCoin(int width) => (width - 2, 3);

    // As tall as the sample's level and the Game Boy's screen, so no target's camera streams its rows while no call
    // places its Y.
    private const int RightEndHeight = 9;

    /// <summary>
    /// The flying runner of <see cref="TallVariant"/> over a level <paramref name="width"/> tiles of 16 pixels wide and
    /// as tall as the sample's (#1521), so the camera that follows it streams only columns, Start's steering placing its X
    /// alone: a coin and a cell to change
    /// near each end. When <paramref name="firstWorldWidth"/> is not 0, the program loads first a world that wide, of sky
    /// and ground, which only places the level in the camera's map beside it, and the level second; nothing is active
    /// until A activates the level. When <paramref name="activatesInStart"/>, Start activates the level before
    /// Camera.Follow, as samples/platformer-showcase does (#1554). When <paramref name="stillLevel"/>, the program never
    /// activates a world, A does nothing and the ground tile is animated, as a still level with a moving detail (#1557).
    /// It returns the source and the directory.
    /// </summary>
    public static (string Source, string Directory) RightEndVariant(string repository, int width, int firstWorldWidth = 0, bool activatesInStart = false, bool stillLevel = false) =>
        FlyingVariant(repository, width, RightEndHeight, [LeftEndCoin, ReturnCoin, RightEndCoin(width)], animatedGround: stillLevel, firstWorldWidth, activatesInStart, "retrosharp-collectibles-right-end", activatesWithA: !stillLevel, steersRows: false);

    public static (string Source, string Directory) RightEndRepeatingVariant(string repository, int width, (int Width, int Height) placedScreen)
    {
        var (source, directory) = FlyingVariant(
            repository,
            width,
            RightEndHeight,
            [LeftEndCoin, ReturnCoin, RightEndCoin(width)],
            animatedGround: false,
            firstWorldWidth: 0,
            activatesInStart: false,
            directoryName: "retrosharp-collectibles-right-end-repeat",
            activatesWithA: false,
            placedScreen: placedScreen,
            steersRows: false);
        source = source
            .Replace("TallGame game;", "Scene.RepeatHorizontally(Level);\n                TallGame game;", StringComparison.Ordinal)
            .Replace("Camera.SetPosition(cameraX, cameraY);", "Camera.SetX(cameraX);", StringComparison.Ordinal);
        return (source, directory);
    }

    private static (string Source, string Directory) FlyingVariant(string repository, int width, int height, IEnumerable<(int Column, int Row)> coinCells, bool animatedGround, int firstWorldWidth, bool activatesInStart, string directoryName, bool activatesWithA = true, (int Width, int Height)? placedScreen = null, int speed = 2, bool steersRows = true)
    {
        var sample = Path.Combine(repository, SampleDirectory);
        var directory = Path.Combine(Path.GetTempPath(), directoryName, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var tilesetsDir = Path.Combine(directory, "assets", "tilesets");
        var mapsDir = Path.Combine(directory, "assets", "maps");
        Directory.CreateDirectory(tilesetsDir);
        Directory.CreateDirectory(mapsDir);
        var tileset = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "tilesets", "coins.tsj")))!;
        tileset["image"] = Path.Combine(repository, "samples", "shared", "collectibles", "tiles.png");
        tileset["tiles"]![1]!["properties"]!.AsArray().Add(new JsonObject { ["name"] = "name", ["type"] = "string", ["value"] = "ground" });
        if (animatedGround)
        {
            tileset["tiles"]![1]!["animation"] = new JsonArray(
                new JsonObject { ["tileid"] = 1, ["duration"] = 250 },
                new JsonObject { ["tileid"] = 0, ["duration"] = 250 });
        }

        File.WriteAllText(Path.Combine(tilesetsDir, "coins.tsj"), tileset.ToJsonString());

        // A world of sky over a ground row, with coins in the given cells.
        void WriteWorld(string file, int worldWidth, IEnumerable<(int Column, int Row)> worldCoins)
        {
            var coins = worldCoins.ToHashSet();
            var data = new JsonArray();
            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < worldWidth; column++)
                {
                    data.Add(row == height - 1 ? 2 : coins.Contains((column, row)) ? 3 : 1);
                }
            }

            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "level.tmj")))!;
            map["width"] = worldWidth;
            map["height"] = height;
            map["layers"]![0]!["width"] = worldWidth;
            map["layers"]![0]!["height"] = height;
            map["layers"]![0]!["data"] = data;
            foreach (var property in map["properties"]?.AsArray() ?? [])
            {
                if ((string?)property!["name"] == "retrosharpSceneHeight")
                {
                    property["value"] = height;
                }
            }

            File.WriteAllText(Path.Combine(mapsDir, file), map.ToJsonString());
        }

        WriteWorld("level.tmj", width, coinCells);
        var firstWorld = "";
        if (firstWorldWidth != 0)
        {
            WriteWorld("first.tmj", firstWorldWidth, []);
            firstWorld = "SceneAsset First = Scene.Load(\"assets/maps/first.tmj\");";
        }

        var hero = Path.Combine(repository, "samples", "shared", "managed-world", "hero.png");
        var startActivation = activatesInStart ? "Scene.Activate(Level);" : "";
        var activationWithA = activatesWithA
            ? "if (Input.WasPressed(Button.A)) { coins = 0; changes = 0; runner.x = 16; runner.y = 16; Scene.Activate(Level); }"
            : "";
        // Without Camera.Follow the game keeps the camera's position itself: the runner near the middle of the screen,
        // or where steering asks, within the level, placed before the coins and the cells.
        var placesCamera = placedScreen is not null;
        var (screenWidth, screenHeight) = placedScreen ?? (0, 0);
        // A level whose rows no camera streams is steered along its columns alone: a call that places the camera's Y streams
        // rows over every scene (#3651).
        // The placed camera's position is worked out in locals and stored once it lies within the level: a test frame
        // may end inside Update, where the camera's fields must not hold a position before it is clamped.
        var steered = placesCamera ? "x = steerX; y = steerY;" : steersRows ? "Camera.SetPosition(steerX, steerY);" : "Camera.SetX(steerX);";
        var followed = placesCamera ? $"x = runner.x - {screenWidth / 2 - 8}; y = runner.y - {screenHeight / 2 - 8};" : "";
        var placed = placesCamera
            ? $"if (x < 0) {{ x = 0; }} if (x > {width * 16 - screenWidth}) {{ x = {width * 16 - screenWidth}; }} if (y < 0) {{ y = 0; }} if (y > {height * 16 - screenHeight}) {{ y = {height * 16 - screenHeight}; }} cameraX = x; cameraY = y; Camera.SetPosition(cameraX, cameraY);"
            : "cameraX = Camera.X(); cameraY = Camera.Y();";
        var source = $$"""
            import RetroSharp.Portable2D;

            // samples/collectibles with a runner that flies (#1503, #1521): it flies with the d-pad, takes the
            // coins its box covers and changes the cell it covers to ground with B; A starts the level again.
            SpriteAsset Hero = Sprite.Asset("{{hero}}", 16, 16);

            {{firstWorld}}
            SceneAsset Level = Scene.Load("assets/maps/level.tmj");

            enum TileKind { None, Coin }

            struct Runner : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
                pure i16 Width() => 16;
                pure i16 Height() => 16;
            }

            struct TallGame : IGame
            {
                Runner runner;
                u8 coins;
                u8 changes;

                // Start hands the d-pad to the camera, which then moves on its own at the runner's speed.
                bool steering;
                i16 steerX;
                i16 steerY;
                i16 cameraX;
                i16 cameraY;

                void Start()
                {
                    runner.x = 16;
                    runner.y = 16;
                    {{startActivation}}
                    {{(placesCamera ? $"Camera.Init({width * 2}, 0, {height * 2});" : "Camera.Follow(runner);")}}
                }

                void Update()
                {
                    if (Input.WasPressed(Button.Start))
                    {
                        steering = !steering;
                        {{(placesCamera ? "steerX = cameraX; steerY = cameraY;" : "steerX = Camera.X(); steerY = Camera.Y();")}}
                        {{(placesCamera ? "" : "if (!steering) { Camera.ResumeFollow(); }")}}
                    }

                    {{(placesCamera ? "i16 x = cameraX; i16 y = cameraY;" : "")}}
                    if (steering)
                    {
                        if (Input.IsDown(Button.Right)) { steerX += 2; }
                        if (Input.IsDown(Button.Left)) { steerX -= 2; }
                        if (Input.IsDown(Button.Down)) { steerY += 2; }
                        if (Input.IsDown(Button.Up)) { steerY -= 2; }
                        {{steered}}
                    }
                    else
                    {
                        if (Input.IsDown(Button.Right) && runner.x < {{width * 16 - 16}}) { runner.x += {{speed}}; }
                        if (Input.IsDown(Button.Left) && runner.x > 0) { runner.x -= {{speed}}; }
                        if (Input.IsDown(Button.Down) && runner.y < {{(height - 2) * 16}}) { runner.y += {{speed}}; }
                        if (Input.IsDown(Button.Up) && runner.y > 0) { runner.y -= {{speed}}; }
                        {{followed}}
                    }

                    {{placed}}
                    coins += (u8)Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);
                    if (Input.WasPressed(Button.B))
                    {
                        if (Scene.SetTile(runner.x, runner.y, "ground")) { changes += 1; }
                    }

                    {{activationWithA}}
                }

                void Draw()
                {
                    Sprite.DrawWorld(Hero, runner.x, runner.y, 0);
                }
            }

            void Main()
            {
                TallGame game;
                Game.Run(ref game);
            }
            """;
        return (source, directory);
    }

    /// <summary>
    /// What a player of <see cref="TallVariant"/> sees on every target whose camera streams its rows (#1503): the
    /// runner takes the coins at the top and changes a cell there, flies down and does the same at the bottom; flying
    /// up and down again, the camera streams the rows back in with the coins taken and the cells changed. It takes the
    /// right corners' coins and changes a cell in the bottom right corner, flies diagonally away and back to each
    /// corner, which the camera streams in at its leading corner, and back to the start: nothing came back. A starts
    /// the level again with every coin back and every cell as authored. Every frame is checked for resets and unsafe
    /// video writes.
    /// </summary>
    public static void RunTall(TileChangeMachine machine)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        void Fly(string what, Func<int, int, bool> until, params string[] buttons)
        {
            foreach (var button in buttons)
            {
                machine.Held.Add(button);
            }

            for (var i = 0; i < 900 && !until(machine.Word(X), machine.Word(Y)); i++)
            {
                Step($"flying {what}");
            }

            foreach (var button in buttons)
            {
                machine.Held.Remove(button);
            }

            Assert.True(until(machine.Word(X), machine.Word(Y)), $"Flying {what} did not get the runner there: it is at {machine.Word(X)}, {machine.Word(Y)}.");
            for (var i = 0; i < 4; i++)
            {
                Step($"after flying {what}");
            }
        }

        void Press(string button, string what)
        {
            machine.Held.Add(button);
            Step(what);
            Step(what);
            machine.Held.Remove(button);
            for (var i = 0; i < 4; i++)
            {
                Step($"after {what}");
            }
        }

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        Assert.Equal((16, 16, 0), (machine.Word(X), machine.Word(Y), machine.Byte(Coins)));
        var sky = machine.ShownTile(0, 0);
        var coin = Cell(machine, TopCoins[0]);
        Assert.True(coin.All(tile => tile != sky), $"The first coin's tiles {string.Join(", ", coin)} are not told from the sky's {sky}; the scenario cannot see a coin turn into sky.");

        // The top: the coins taken and a cell changed to ground.
        Fly("up", (_, y) => y <= 0, "up");
        Fly("right along the top", (x, _) => x >= TopChange.Column * 16, "right");
        Assert.Equal(TopCoins.Length, machine.Byte(Coins));
        Press(machine.ButtonB, "pressing B at the top");
        Assert.Equal(1, machine.Byte(Changes));
        var ground = Cell(machine, TopChange);
        Assert.True(ground.All(tile => tile != sky), $"The changed cell shows tiles {string.Join(", ", ground)}, not told from the sky's {sky}.");
        AssertCells(machine, TopCoins, sky, "just after the runner took it at the top");

        // The bottom: the camera streams rows down, and the bottom coins and a cell there, in another column, go the same
        // way.
        Fly("down", (_, y) => y >= BottomChange.Row * 16, "down");
        Fly("left to the cell to change at the bottom", (x, _) => x <= BottomChange.Column * 16 + 8, "left");
        Press(machine.ButtonB, "pressing B at the bottom");
        Assert.Equal(2, machine.Byte(Changes));
        Fly("left along the bottom", (x, _) => x <= BottomCoins[0].Column * 16, "left");
        Assert.Equal(TopCoins.Length + BottomCoins.Length, machine.Byte(Coins));
        AssertCells(machine, BottomCoins, sky, "just after the runner took it at the bottom");
        AssertChanged(machine, BottomChange, ground, "just after the runner changed it at the bottom");

        // Up and down again: each row streams back in as it was left.
        Fly("up again", (_, y) => y <= 0, "up");
        AssertCells(machine, TopCoins, sky, "after the camera scrolled down and back up");
        AssertChanged(machine, TopChange, ground, "after the camera scrolled down and back up");
        Fly("down again", (_, y) => y >= BottomChange.Row * 16, "down");
        AssertCells(machine, BottomCoins, sky, "after the camera scrolled up and back down");
        AssertChanged(machine, BottomChange, ground, "after the camera scrolled up and back down");

        // The right corners: their coins taken and a cell changed in the bottom one.
        Fly("right along the bottom", (x, _) => x >= CornerChange.Column * 16, "right");
        Press(machine.ButtonB, "pressing B in the bottom right corner");
        Assert.Equal(3, machine.Byte(Changes));
        Fly("into the bottom right corner", (x, _) => x >= BottomRightCoin.Column * 16, "right");
        Fly("up into the top right corner", (_, y) => y <= 0, "up");
        Assert.Equal(TopCoins.Length + BottomCoins.Length + 2, machine.Byte(Coins));
        AssertCells(machine, [TopRightCoin], sky, "just after the runner took it");

        // Diagonally away from each corner and back, so the camera streams the corner in at its leading corner.
        Fly("diagonally away from the top right corner", (x, _) => x <= TopRightCoin.Column * 16 - 192, "left", "down");
        Fly("diagonally back to the top right corner", (x, y) => x >= TopRightCoin.Column * 16 && y <= 0, "right", "up");
        AssertCells(machine, [TopRightCoin], sky, "after the camera came back diagonally");
        Fly("diagonally away from the bottom right corner", (x, y) => x <= BottomRightCoin.Column * 16 - 192 && y <= 16, "left", "up");
        Fly("diagonally back to the bottom right corner", (x, y) => x >= BottomRightCoin.Column * 16 && y >= BottomRightCoin.Row * 16, "right", "down");
        AssertCells(machine, [BottomRightCoin], sky, "after the camera came back diagonally");
        AssertChanged(machine, CornerChange, ground, "after the camera came back diagonally");

        // Back to the start along the top: the columns stream in with the coins taken and the cell changed.
        Fly("up to the top right corner", (_, y) => y <= 0, "up");
        Fly("left along the top", (x, _) => x <= 16, "left");
        AssertCells(machine, TopCoins, sky, "after the camera scrolled away and back");
        AssertChanged(machine, TopChange, ground, "after the camera scrolled away and back");
        Assert.Equal((TopCoins.Length + BottomCoins.Length + 2, 3), (machine.Byte(Coins), machine.Byte(Changes)));

        // A activates the level again: every coin is back and every cell as authored.
        machine.Held.Add(machine.ButtonA);
        for (var i = 0; i < 4; i++)
        {
            Step("pressing A");
        }

        machine.Held.Remove(machine.ButtonA);
        for (var i = 0; i < ActivationFrames && machine.ShownTile(TopCoins[0].Column * 2, TopCoins[0].Row * 2) != coin[0]; i++)
        {
            Step("activating the level");
        }

        for (var i = 0; i < 10; i++)
        {
            Step("the level again");
        }

        Assert.Equal((0, 0, 16, 16), (machine.Byte(Coins), machine.Byte(Changes), machine.Word(X), machine.Word(Y)));
        foreach (var cell in TopCoins)
        {
            Assert.True(Cell(machine, cell).SequenceEqual(coin), $"The coin at {cell} shows tiles {string.Join(", ", Cell(machine, cell))} after the level was activated again, not the coin's.");
        }

        AssertCells(machine, [TopChange], sky, "after the level was activated again");
        Fly("down after the level was activated again", (_, y) => y >= BottomChange.Row * 16, "down");
        Assert.True(Cell(machine, BottomCoins[0]).SequenceEqual(coin), $"The bottom coin shows tiles {string.Join(", ", Cell(machine, BottomCoins[0]))} after the level was activated again, not the coin's.");
        AssertCells(machine, [BottomChange], sky, "after the level was activated again");
    }

    /// <summary>
    /// A coin taken while the camera scrolls (#1714): the runner of <see cref="TallVariant"/>, over a level wide enough
    /// for the camera to scroll on past the top right corner's coin, flies up to the top and right at
    /// <paramref name="speed"/> pixels a frame, a placed camera following it, and takes that coin; when
    /// <paramref name="diagonal"/>, over a level at least 20 cells tall, it turns down and right from the top so that it
    /// takes the bottom right coin while the camera scrolls both ways, changing the cell its corner is in with B on the
    /// same frame. The picture crosses a column on the frame of the take, and a row too on the diagonal, so that frame
    /// commits an edge. It keeps flying, and the coin shows sky within <see cref="RedrawFrames"/> frames; on the diagonal
    /// the cell Scene.SetTile changed shows the world's tile, not the sky's or a coin's, within the same bound while the
    /// camera keeps moving (#1825). Every frame is checked for resets and unsafe video writes.
    /// </summary>
    public static void RunTakenWhileScrolling(TileChangeMachine machine, int speed, bool diagonal = false)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        var sky = machine.ShownTile(0, 0);
        var coinTiles = Cell(machine, TopCoins[0]);
        machine.Held.Add("up");
        for (var i = 0; i < 300 && machine.Word(Y) > 0; i++)
        {
            Step("flying up");
        }

        machine.Held.Remove("up");
        machine.Held.Add("right");
        var coin = diagonal ? BottomRightCoin : TopRightCoin;
        // Along the top to the diagonal that crosses the coin, or on to the coin.
        var turn = diagonal ? (coin.Column - coin.Row) * 16 : 0;
        for (var i = 0; i < 600 && machine.Word(X) < turn; i++)
        {
            Step("flying right along the top");
        }

        machine.Held.Add(diagonal ? "down" : "right");
        var taken = TopCoins.Length + 1;
        var (before, after) = ((X: 0, Y: 0), (X: 0, Y: 0));
        for (var i = 0; i < 600 && machine.Byte(Coins) < taken; i++)
        {
            // On the diagonal, B on the frame of the take also changes the cell the runner's corner is in, so a coin
            // and a cell join the queue together.
            if (diagonal && machine.Word(X) + speed > (coin.Column - 1) * 16 && machine.Word(Y) + speed > (coin.Row - 1) * 16)
            {
                machine.Held.Add(machine.ButtonB);
            }

            before = machine.ShownCamera($"frame {frame + 1} (flying to the coin)");
            Step("flying to the coin");
            after = machine.ShownCamera($"frame {frame} (flying to the coin)");
        }

        machine.Held.Remove(machine.ButtonB);
        Assert.Equal(taken, machine.Byte(Coins));
        Assert.Equal(diagonal ? 1 : 0, machine.Byte(Changes));
        var changed = (Column: machine.Word(X) / 16, Row: machine.Word(Y) / 16);
        Assert.True(
            before.X >> 3 != after.X >> 3 && (!diagonal || before.Y >> 3 != after.Y >> 3),
            $"On the frame the runner took the coin the picture moved from {before.X},{before.Y} to {after.X},{after.Y}, without crossing {(diagonal ? "both a column and a row" : "a column")}: the test no longer takes the coin on a frame that commits an edge.");
        // Both redraws, the coin's and on the diagonal the changed cell's, count from the take.
        bool CellChanged() => !diagonal || Cell(machine, changed).All(tile => tile != sky && !coinTiles.Contains(tile));
        for (var i = 0; i < RedrawFrames && !(Cell(machine, coin).All(tile => tile == sky) && CellChanged()); i++)
        {
            Step("after the runner took the coin");
        }

        var shown = Cell(machine, coin);
        Assert.True(shown.All(tile => tile == sky), $"The coin at {coin} shows tiles {string.Join(", ", shown)} {RedrawFrames} frames after the runner took it, not the sky's {sky}; the camera is at {machine.Word(CameraX)}, {machine.Word(CameraY)}.");
        if (diagonal)
        {
            // The cell Scene.SetTile changed on the same frame shows the world's tile, neither the sky nor a coin, as the camera keeps moving (#1825).
            var cell = Cell(machine, changed);
            Assert.True(CellChanged(), $"The changed cell {changed} shows tiles {string.Join(", ", cell)} {RedrawFrames} frames after Scene.SetTile, the sky's {sky} or a coin's {string.Join(", ", coinTiles)}, not the ground's; the camera is at {machine.Word(CameraX)}, {machine.Word(CameraY)}.");
        }

        machine.Held.Clear();
    }

    /// <summary>
    /// The camera of <see cref="TallVariant"/> streaming a corner in diagonally (#1503): the runner takes the bottom right
    /// corner's coin and changes the cell two columns left of it, and Start hands the d-pad to the camera. For each
    /// camera position of <paramref name="approaches"/>, at which a corner cell's column and row come into view
    /// together, the camera moves away from the corner and back at the same speed on both axes, from several distances,
    /// so the column and the row it streams wait together for one commit or another, and on into the corner: the coin
    /// stays taken and the cell changed. Each state of <paramref name="observe"/> is asked after every frame of the way
    /// back whether the frame left the target in it, such as a column that commits before its row or after it, and the
    /// run asserts that some frame did, for each. When <paramref name="changeWhileBothWait"/> is given, last, B changes
    /// the corner coin's cell to ground while the camera has queued the cell's column and its row and written neither
    /// (#1778): at its camera position, whose step queues both, a column committed last, so the row commits first and
    /// the column writes the cell last. Only a game that places the camera before it changes cells, as
    /// <see cref="TallVariant"/> does with a placed screen, changes one then: a followed camera steps after Update, and
    /// each frame boundary commits one of the two. Its Waited, asked after the frame that changed the cell, tells
    /// whether the column still waited then; the cell shows ground once the camera stops in the corner. Every frame is
    /// checked for resets and unsafe video writes.
    /// </summary>
    public static void RunDiagonalCorner(TileChangeMachine machine, IReadOnlyList<(int X, int Y)> approaches, IReadOnlyList<(string State, Func<bool> Holds)>? observe = null, int passes = 4, (int X, int Y, Func<bool> Waited)? changeWhileBothWait = null)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        void Hold(string what, Func<bool> until, Action? each, params string[] buttons)
        {
            foreach (var button in buttons)
            {
                machine.Held.Add(button);
            }

            for (var i = 0; i < 900 && !until(); i++)
            {
                Step(what);
                each?.Invoke();
            }

            foreach (var button in buttons)
            {
                machine.Held.Remove(button);
            }

            Assert.True(until(), $"{what} did not get there: the runner is at {machine.Word(X)}, {machine.Word(Y)}, the camera at {machine.Word(CameraX)}, {machine.Word(CameraY)}.");
        }

        void Press(string button, string what)
        {
            machine.Held.Add(button);
            Step(what);
            Step(what);
            machine.Held.Remove(button);
            for (var i = 0; i < 4; i++)
            {
                Step($"after {what}");
            }
        }

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        var sky = machine.ShownTile(0, 0);
        Hold("flying down", () => machine.Word(Y) >= BottomChange.Row * 16, null, "down");
        Hold("flying right along the bottom", () => machine.Word(X) >= CornerChange.Column * 16, null, "right");
        Press(machine.ButtonB, "pressing B in the bottom right corner");
        var ground = Cell(machine, CornerChange);
        Assert.True(ground.All(tile => tile != sky), $"The changed cell shows tiles {string.Join(", ", ground)}, not told from the sky's {sky}.");
        Hold("flying into the bottom right corner", () => machine.Word(X) >= BottomRightCoin.Column * 16, null, "right");
        for (var i = 0; i < 4; i++)
        {
            Step("in the corner");
        }

        Assert.Equal((BottomCoins.Length + 1, 1), (machine.Byte(Coins), machine.Byte(Changes)));
        AssertCells(machine, [BottomRightCoin], sky, "just after the runner took it");
        Press(machine.ButtonStart, "pressing Start");

        // On into the corner, where the camera stops and shows both cells.
        void IntoTheCorner()
        {
            var last = (X: -1, Y: -1);
            Hold(
                "steering on into the corner",
                () =>
                {
                    var now = (machine.Word(CameraX), machine.Word(CameraY));
                    var stopped = now == last;
                    last = now;
                    return stopped;
                },
                null,
                "right",
                "down");
            for (var i = 0; i < 4; i++)
            {
                Step("after the camera came back");
            }
        }

        var observed = new HashSet<string>();
        foreach (var (x, y) in approaches)
        {
            for (var pass = 0; pass < passes; pass++)
            {
                var distance = Math.Min(16 + 8 * pass, Math.Min(x, y));
                Hold($"steering away from {x}, {y}", () => machine.Word(SteerX) <= x - distance && machine.Word(SteerY) <= y - distance, null, "left", "up");
                Hold($"steering right to {x - distance}", () => machine.Word(SteerX) >= x - distance, null, "right");
                Hold($"steering down to {y - distance}", () => machine.Word(SteerY) >= y - distance, null, "down");
                for (var i = 0; i < 4; i++)
                {
                    Step("waiting for the camera");
                }

                // A machine's frame may run from one line 0 to the next, as the Game Boy's harness does, and Game.Run polls
                // the d-pad after its camera's commit and its draws, in the vertical blank before that line, where the
                // harness has not released the button yet: the update after the frame whose steer reached its mark still
                // reads it held, so the steer may move one step past.
                Assert.Equal((machine.Word(SteerX), machine.Word(SteerY)), (machine.Word(CameraX), machine.Word(CameraY)));
                Hold(
                    $"steering diagonally back over {x}, {y} from {distance} pixels",
                    () => machine.Word(CameraX) >= x + 16 && machine.Word(CameraY) >= y + 16,
                    () => observed.UnionWith((observe ?? []).Where(state => state.Holds()).Select(state => state.State)),
                    "right",
                    "down");
                IntoTheCorner();

                AssertCells(machine, [BottomRightCoin], sky, $"after the camera came back diagonally over {x}, {y} from {distance} pixels");
                AssertChanged(machine, CornerChange, ground, $"after the camera came back diagonally over {x}, {y} from {distance} pixels");
            }
        }

        foreach (var (state, _) in observe ?? [])
        {
            Assert.True(observed.Contains(state), $"No frame of the diagonal ways back left {state}; the test no longer exercises it.");
        }

        if (changeWhileBothWait is var (changeX, changeY, waited))
        {
            // The camera steers 16 pixels up and left of the change's position, the last 8 of them right, which commits a
            // column, and diagonally back. B, held from the frame before the camera step reaches the position, changes the
            // cell on the frame whose step queues its column and row.
            const int distance = 16;
            Hold("steering away from the change", () => machine.Word(SteerX) <= changeX - distance - 8 && machine.Word(SteerY) <= changeY - distance, null, "left", "up");
            Hold("steering right before the change", () => machine.Word(SteerX) >= changeX - distance - 8, null, "right");
            Hold("steering down before the change", () => machine.Word(SteerY) >= changeY - distance, null, "down");
            Hold("steering right over a column before the change", () => machine.Word(SteerX) >= changeX - distance, null, "right");
            for (var i = 0; i < 4; i++)
            {
                Step("waiting for the camera");
            }

            Assert.Equal((changeX - distance, changeY - distance), (machine.Word(CameraX), machine.Word(CameraY)));
            Hold("steering diagonally to the change", () => machine.Word(SteerX) >= changeX - 2, null, "right", "down");
            Hold("pressing B as the camera queues the cell's column and row", () => machine.Byte(Changes) == 2, null, "right", "down", machine.ButtonB);
            Assert.True(waited(), $"The cell changed at steer {machine.Word(SteerX)}, {machine.Word(SteerY)} while its column did not wait behind its row, so the test no longer exercises a change both wait for.");
            IntoTheCorner();
            AssertChanged(machine, BottomRightCoin, ground, "after the camera wrote the column and the row that waited when B changed it");
        }
    }

    // The queued-row level's bottom row (#1728), over its ground row: coins from QueuedRowFirstCoin, then the cell B
    // changes as the camera reaches the row; and a cell on the row above, over a cell of sky, that B changes
    // as the camera reaches the bottom row.
    private const int QueuedRowFirstCoin = 6;

    private static (int Column, int Row) QueuedRowChange(int coins, int row) => (QueuedRowFirstCoin + coins, row);

    private static (int Column, int Row) AboveQueuedRowChange(int coins, int row) => (QueuedRowFirstCoin + coins + 1, row - 1);

    /// <summary>
    /// The flying runner of <see cref="TallVariant"/> over a level whose bottom row, <paramref name="row"/>, holds
    /// <paramref name="coins"/> coins side by side and a cell to change after them (#1728), for
    /// <see cref="RunQueuedRow"/>. It returns the source and the directory.
    /// </summary>
    public static (string Source, string Directory) QueuedRowVariant(string repository, int coins, int row) =>
        FlyingVariant(repository, 40, row + 2, Enumerable.Range(QueuedRowFirstCoin, coins).Select(column => (column, row)), animatedGround: false, firstWorldWidth: 0, activatesInStart: false, "retrosharp-collectibles-queued-row");

    /// <summary>
    /// A row of coins and a changed cell on <see cref="QueuedRowVariant"/> with <paramref name="coins"/> coins (#1728): the
    /// runner takes them along the bottom row, stops on the cell after them and Start hands the d-pad to the camera. The
    /// camera goes up and comes back down 2 pixels a frame to <paramref name="rowY"/>, where it streams the bottom row's top
    /// 8x8 row in, and B changes the runner's cell. The row shows the coins taken and the cell changed, and so does the
    /// rest of the row. Back with the runner on the row above, B changes its cell as the camera steers the same way: that
    /// cell shows changed, and the bottom row's cell beneath it stays sky. Every frame is checked for resets and unsafe
    /// video writes.
    /// </summary>
    public static void RunQueuedRow(TileChangeMachine machine, int coins, int row, int rowY)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        void Hold(string what, Func<bool> until, params string[] buttons)
        {
            foreach (var button in buttons)
            {
                machine.Held.Add(button);
            }

            for (var i = 0; i < 900 && !until(); i++)
            {
                Step(what);
            }

            foreach (var button in buttons)
            {
                machine.Held.Remove(button);
            }

            Assert.True(until(), $"{what} did not get there: the runner is at {machine.Word(X)}, {machine.Word(Y)}, the camera at {machine.Word(CameraX)}, {machine.Word(CameraY)}.");
        }

        void Press(string button, string what)
        {
            machine.Held.Add(button);
            Step(what);
            Step(what);
            machine.Held.Remove(button);
            for (var i = 0; i < 4; i++)
            {
                Step($"after {what}");
            }
        }

        // The camera steers to the coins' left, up above rowY and back down to it, and stops there. B, held until the
        // game changes the runner's cell, changes it on the first frame the game runs after it steered to rowY.
        void ChangeAsTheCameraReachesTheRow(int changed)
        {
            Press(machine.ButtonStart, "pressing Start");
            var left = (QueuedRowFirstCoin - 1) * 16;
            Hold($"steering to {left}", () => machine.Word(SteerX) == left, machine.Word(SteerX) < left ? "right" : "left");
            Hold($"steering up from {rowY}", () => machine.Word(SteerY) <= rowY - 16, "up");
            for (var i = 0; i < 4; i++)
            {
                Step("waiting for the camera");
            }

            Hold($"steering down to {rowY}", () => machine.Word(SteerY) >= rowY, "down");
            Assert.Equal(rowY, machine.Word(SteerY));
            machine.Held.Add(machine.ButtonB);
            for (var i = 0; i < 3 && machine.Byte(Changes) != changed; i++)
            {
                Step("pressing B as the camera reaches the row");
            }

            machine.Held.Remove(machine.ButtonB);
            Assert.Equal((rowY, changed), (machine.Word(CameraY), machine.Byte(Changes)));
        }

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        var sky = machine.ShownTile(0, 0);
        Hold("flying down", () => machine.Word(Y) >= row * 16, "down");
        var changed = QueuedRowChange(coins, row);
        Hold("flying right along the coins to the cell to change", () => machine.Word(X) >= changed.Column * 16, "right");
        Assert.Equal((coins, 0), (machine.Byte(Coins), machine.Byte(Changes)));
        var coinCells = Enumerable.Range(QueuedRowFirstCoin, coins).Select(column => (column, row)).ToArray();
        int[] Top((int Column, int Row) cell) => [machine.ShownTile(cell.Column * 2, cell.Row * 2), machine.ShownTile(cell.Column * 2 + 1, cell.Row * 2)];
        ChangeAsTheCameraReachesTheRow(1);

        // The row's top 8x8 row shows the coins taken and the cell changed.
        Step("the frame that writes the row");
        foreach (var cell in coinCells)
        {
            Assert.True(Top(cell).All(tile => tile == sky), $"The coin at {cell} shows tiles {string.Join(", ", Top(cell))} on its top row in the vertical blank that wrote it, not the sky's {sky}.");
        }

        Assert.True(Top(changed).All(tile => tile != sky), $"The changed cell at {changed} shows tiles {string.Join(", ", Top(changed))} on its top row in the vertical blank that wrote it, the sky's {sky}.");

        Hold("steering down over the bottom row", () => machine.Word(CameraY) >= rowY + 16, "down");
        AssertCells(machine, coinCells, sky, "after the camera streamed the bottom row in");
        var ground = Cell(machine, changed);
        Assert.True(ground.All(tile => tile != sky), $"The changed cell shows tiles {string.Join(", ", ground)}, not told from the sky's {sky}.");

        // The row above: a change asked as the camera streams the bottom row goes to its own cell, not to that row.
        var above = AboveQueuedRowChange(coins, row);
        Press(machine.ButtonStart, "pressing Start");
        Hold("flying up into the row above", () => machine.Word(Y) <= above.Row * 16 + 8, "up");
        Hold("flying right to the cell to change above", () => machine.Word(X) >= above.Column * 16, "right");
        ChangeAsTheCameraReachesTheRow(2);
        for (var i = 0; i < RedrawFrames; i++)
        {
            Step("after the change above");
        }

        AssertChanged(machine, above, ground, "while the camera wrote the row below it");
        Hold("steering down over the bottom row again", () => machine.Word(CameraY) >= rowY + 16, "down");
        AssertChanged(machine, above, ground, "after the camera streamed the bottom row in again");
        AssertCells(machine, coinCells.Append((above.Column, row)), sky, "after the camera streamed the bottom row in again");
        AssertChanged(machine, changed, ground, "after the camera streamed the bottom row in again");

        // Away and back diagonally: the camera leaves the coins' rows up and to the left and returns down and to the right,
        // so the row and a column stream in together; the coins stay taken and the cells changed.
        var awayX = (QueuedRowFirstCoin - 1) * 16;
        Hold("steering away diagonally", () => machine.Word(SteerY) <= rowY - 48 && machine.Word(SteerX) <= awayX - 48, "up", "left");
        for (var i = 0; i < 4; i++)
        {
            Step("waiting for the camera away");
        }

        Hold("steering back diagonally", () => machine.Word(SteerY) >= rowY + 16 && machine.Word(SteerX) >= awayX, "down", "right");
        for (var i = 0; i < RedrawFrames; i++)
        {
            Step("after the diagonal return");
        }

        AssertCells(machine, coinCells.Append((above.Column, row)), sky, "after the camera went away and came back diagonally");
        AssertChanged(machine, above, ground, "after the camera went away and came back diagonally");
        AssertChanged(machine, changed, ground, "after the camera went away and came back diagonally");
    }

    // The displayed frames a taken coin or a changed cell on the screen may take to show.
    private const int RedrawFrames = 2;

    /// <summary>
    /// What a player of <see cref="RightEndVariant"/> sees (#1521): the runner takes the coin and changes the cell at
    /// the level's left end, flies right until the camera stops at the level's right end, and changes the cell and
    /// takes the coin there; each shows sky or ground within <see cref="RedrawFrames"/> frames of the change, at either
    /// end. It then flies back until the camera is at the level's left edge again, changes a cell and takes a coin there,
    /// which show as soon (#1561). <paramref name="screenWidth"/> is the target's screen width in pixels. When
    /// <paramref name="activatesLevel"/>, no world is active until A activates the level. <paramref name="atRightEnd"/>,
    /// when given, runs once the camera has stopped at the right end, before the changes there (#1557). Every frame is
    /// checked for resets and unsafe video writes. When <paramref name="returnsToRightEnd"/>, the runner flies right again
    /// at the end, to where the coin taken and the cell changed at the right end show once more (#2294).
    /// </summary>
    public static void RunRightEnd(TileChangeMachine machine, int width, int screenWidth, bool activatesLevel = false, Action? atRightEnd = null, bool returnsToRightEnd = false)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        void Hold(string what, Func<bool> until, params string[] buttons)
        {
            foreach (var button in buttons)
            {
                machine.Held.Add(button);
            }

            for (var i = 0; i < 1500 && !until(); i++)
            {
                Step(what);
            }

            foreach (var button in buttons)
            {
                machine.Held.Remove(button);
            }

            Assert.True(until(), $"{what} did not get there: the runner is at {machine.Word(X)}, {machine.Word(Y)}, the camera at {machine.Word(CameraX)}.");
        }

        // The change shows within RedrawFrames frames of the one that made it.
        void Shows(string what, (int Column, int Row) cell, int[] tiles)
        {
            for (var i = 0; i < RedrawFrames && !Cell(machine, cell).SequenceEqual(tiles); i++)
            {
                Step($"after {what}");
            }

            var shown = Cell(machine, cell);
            Assert.True(shown.SequenceEqual(tiles), $"The cell at {cell} shows tiles {string.Join(", ", shown)} {RedrawFrames} frames after {what}, not {string.Join(", ", tiles)}; the camera is at {machine.Word(CameraX)}.");
        }

        void ChangeCell(string what, (int Column, int Row) cell, int[] tiles)
        {
            var changes = machine.Byte(Changes);
            Hold(what, () => machine.Byte(Changes) != changes, machine.ButtonB);
            Assert.Equal(changes + 1, machine.Byte(Changes));
            Shows(what, cell, tiles);
        }

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        var sky = machine.ShownTile(0, 0);
        var skyCell = new[] { sky, sky, sky, sky };
        var ground = Cell(machine, (0, RightEndHeight - 1));
        if (activatesLevel)
        {
            // Nothing shows a coin before A activates the level, whose left end shows its coin.
            Assert.True(Cell(machine, LeftEndCoin).SequenceEqual(skyCell), "A coin shows before the level is active, so the test cannot tell the level was activated.");
            Hold("pressing A to activate the level", () => !Cell(machine, LeftEndCoin).SequenceEqual(skyCell), machine.ButtonA);
            for (var i = 0; i < 10; i++)
            {
                Step("the level");
            }

            Assert.Equal((16, 16, 0), (machine.Word(X), machine.Word(Y), machine.Word(CameraX)));

            // The level may load its tiles where the first world had its own. The NES draws an activated world a few
            // rows a frame from the top, so its ground row may follow its coin by more frames than the wait above
            // (#1557).
            sky = machine.ShownTile(0, 0);
            skyCell = [sky, sky, sky, sky];
            for (var i = 0; i < ActivationFrames && Cell(machine, (0, RightEndHeight - 1)).Any(tile => tile == sky); i++)
            {
                Step("the level's ground");
            }

            ground = Cell(machine, (0, RightEndHeight - 1));
        }

        var coin = Cell(machine, LeftEndCoin);
        Assert.True(coin.All(tile => tile != sky) && ground.All(tile => tile != sky), $"The coin's tiles {string.Join(", ", coin)} or the ground's {string.Join(", ", ground)} are not told from the sky's {sky}; the scenario cannot see a cell change.");

        // The left end, with the camera at the level's left edge.
        Hold("flying down onto the left end's coin", () => machine.Byte(Coins) == 1, "down");
        Shows("the runner took the left end's coin", LeftEndCoin, skyCell);
        Hold("flying down to the left end's cell", () => machine.Word(Y) >= LeftEndChange.Row * 16, "down");
        Hold("flying right to the left end's cell", () => machine.Word(X) >= LeftEndChange.Column * 16, "right");
        Assert.Equal(0, machine.Word(CameraX));
        ChangeCell("pressing B at the left end", LeftEndChange, ground);

        // The right end, with the camera stopped at the level's right edge: its cursors have wrapped past the width.
        var rightEdge = width * 16 - screenWidth;
        var change = RightEndChange(width);
        Hold("flying right to the right end's cell", () => machine.Word(X) >= change.Column * 16, "right");
        for (var i = 0; i < 4; i++)
        {
            Step("waiting for the camera");
        }

        Assert.True(machine.Word(CameraX) == rightEdge, $"The camera is at {machine.Word(CameraX)}, not at the level's right edge {rightEdge}, when the runner changes the cell there; the test no longer exercises the right end.");
        atRightEnd?.Invoke();
        Assert.True(Cell(machine, change).SequenceEqual(skyCell), $"The right end's cell shows {string.Join(", ", Cell(machine, change))} before it changes, not the sky.");
        ChangeCell("pressing B at the right end", change, ground);
        Assert.True(Cell(machine, RightEndCoin(width)).SequenceEqual(coin), $"The right end's coin shows {string.Join(", ", Cell(machine, RightEndCoin(width)))} before the runner takes it, not the coin.");
        Hold("flying right onto the right end's coin", () => machine.Byte(Coins) == 2, "right");
        Assert.Equal(rightEdge, machine.Word(CameraX));
        Shows("the runner took the right end's coin", RightEndCoin(width), skyCell);
        for (var i = 0; i < 10; i++)
        {
            Step("at the right end");
        }

        Assert.Equal((2, 2), (machine.Byte(Coins), machine.Byte(Changes)));
        Assert.True(Cell(machine, change).SequenceEqual(ground), $"The right end's changed cell shows {string.Join(", ", Cell(machine, change))} after the runner took the coin, not the ground.");

        // Back at the left end, with the camera at the level's left edge again after its cursors wrapped at the right
        // end (#1561): the cells taken and changed there before stay, and a cell changed and a coin taken there now show
        // at once. The runner may go on a step after the d-pad is released, because a test frame of the Game Boy ends
        // between the input poll and the Update that applies it, so it aims at the middle of the cell's column.
        Hold("flying left back to the left end", () => machine.Word(X) <= ReturnChange.Column * 16 + 8, "left");
        for (var i = 0; i < 4; i++)
        {
            Step("back at the left end");
        }

        Assert.True(machine.Word(CameraX) == 0, $"The camera is at {machine.Word(CameraX)}, not at the level's left edge, back at the left end; the test no longer exercises the left end after the right one.");
        Assert.True(machine.Word(X) / 16 == ReturnChange.Column, $"The runner is at x {machine.Word(X)}, outside the column of the cell it changes back at the left end.");
        Assert.True(Cell(machine, LeftEndCoin).SequenceEqual(skyCell), $"The left end's taken coin shows {string.Join(", ", Cell(machine, LeftEndCoin))} back from the right end, not the sky.");
        Assert.True(Cell(machine, LeftEndChange).SequenceEqual(ground), $"The left end's changed cell shows {string.Join(", ", Cell(machine, LeftEndChange))} back from the right end, not the ground.");
        Assert.True(Cell(machine, ReturnChange).SequenceEqual(skyCell), $"The left end's cell to change shows {string.Join(", ", Cell(machine, ReturnChange))} before it changes, not the sky.");
        ChangeCell("pressing B back at the left end", ReturnChange, ground);
        Assert.True(Cell(machine, ReturnCoin).SequenceEqual(coin), $"The left end's second coin shows {string.Join(", ", Cell(machine, ReturnCoin))} before the runner takes it, not the coin.");
        Hold("flying down onto the left end's second coin", () => machine.Byte(Coins) == 3, "down");
        Assert.Equal(0, machine.Word(CameraX));
        Shows("the runner took the left end's second coin back from the right end", ReturnCoin, skyCell);
        for (var i = 0; i < 10; i++)
        {
            Step("back at the left end");
        }

        Assert.Equal((3, 3), (machine.Byte(Coins), machine.Byte(Changes)));
        Assert.True(Cell(machine, ReturnChange).SequenceEqual(ground), $"The left end's cell changed back from the right end shows {string.Join(", ", Cell(machine, ReturnChange))} after the runner took the coin, not the ground.");

        if (returnsToRightEnd)
        {
            // At the left edge the tilemap holds 32 columns of 8x8 tiles, so the right end's columns were scrolled out and
            // are streamed again now, with the coin taken and the cell changed there before.
            Hold("flying right to the right end again", () => machine.Word(CameraX) == rightEdge, "right");
            for (var i = 0; i < 4; i++)
            {
                Step("at the right end again");
            }

            Assert.True(Cell(machine, RightEndCoin(width)).SequenceEqual(skyCell), $"The right end's taken coin shows {string.Join(", ", Cell(machine, RightEndCoin(width)))} back at the right end, not the sky.");
            Assert.True(Cell(machine, change).SequenceEqual(ground), $"The right end's changed cell shows {string.Join(", ", Cell(machine, change))} back at the right end, not the ground.");
        }
    }

    // The four 8x8 tiles of an authored 16x16 cell.
    private static int[] Cell(TileChangeMachine machine, (int Column, int Row) cell) => CoinTiles(machine, cell.Column, cell.Row);

    private static void AssertCells(TileChangeMachine machine, IEnumerable<(int Column, int Row)> cells, int sky, string when)
    {
        foreach (var cell in cells)
        {
            var shown = Cell(machine, cell);
            Assert.True(shown.All(tile => tile == sky), $"The cell at {cell} shows tiles {string.Join(", ", shown)} {when}, not the sky's {sky}.");
        }
    }

    private static void AssertChanged(TileChangeMachine machine, (int Column, int Row) cell, int[] ground, string when)
    {
        var shown = Cell(machine, cell);
        Assert.True(shown.SequenceEqual(ground), $"The changed cell at {cell} shows tiles {string.Join(", ", shown)} {when}, not the ground's {string.Join(", ", ground)}.");
    }

    private static void Walk(TileChangeMachine machine, string button, Func<int, bool> until, Action<string> step)
    {
        machine.Held.Add(button);
        for (var i = 0; i < 600 && !until(machine.Word(X)); i++)
        {
            step($"walking {button}");
        }

        machine.Held.Remove(button);
        Assert.True(until(machine.Word(X)), $"Walking {button} did not get the runner there: it is at x {machine.Word(X)}.");
    }

    // The four cells of the coin at an authored (16x16) column and row.
    private static int[] CoinTiles(TileChangeMachine machine, int column, int row) =>
        [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
         machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];

    private static void AssertCoin(TileChangeMachine machine, int column, int row, int[] coin, string when)
    {
        var shown = CoinTiles(machine, column, row);
        Assert.True(shown.SequenceEqual(coin), $"The coin at column {column}, row {row} shows tiles {string.Join(", ", shown)} {when}, not the coin's {string.Join(", ", coin)}.");
    }

    private static void AssertSky(TileChangeMachine machine, int column, int row, int sky, string when)
    {
        var shown = CoinTiles(machine, column, row);
        Assert.True(shown.All(tile => tile == sky), $"The coin at column {column}, row {row} shows tiles {string.Join(", ", shown)} {when}, not the sky's {sky}.");
    }
}
