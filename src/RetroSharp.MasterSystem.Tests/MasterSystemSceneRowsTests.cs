namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using PageRun = RetroSharp.MasterSystem.Tests.MasterSystemSceneCoverTests.PageRun;

/// <summary>
/// The scene's rows as Scene.Uncover gives them back from under a box on the Master System and the Game Gear (#3975,
/// #4012): a row in each vertical blank, with the display on, each as its scene holds it then, under every kind of camera
/// and scene. The boxes cover every row of the screen but the first, the most a box may.
/// </summary>
[LongRunning]
public sealed class MasterSystemSceneRowsTests
{
    // ASSETS declares the scenes, START places the game in one, CHANGE changes its cells before the box opens, and WALK
    // moves the camera's target in the step that closes it. A box opens a row a frame too.
    private const string Program = """
        import RetroSharp.Portable2D;

        ASSETS

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                START
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { CHANGE }
                if (frame == 40) { Scene.Cover(rows: Viewport.Height / 8 - 1); }
                if (frame == 80) { Scene.Uncover(); WALK }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    private const string RoomKinds = "enum TileKind { None, Chest, Bush, Heart, Gem }";

    // Past the follow's dead zone, an eighth of the screen right of its middle, by six pixels.
    private const string WalkRight = "walker.x += Viewport.Width / 8 + 6;";

    /// <summary>The scenes, by what the camera that shows them streams, each with the cells of 8 pixels CHANGE changes on the screen.</summary>
    public static TheoryData<bool, string, int> Scenes()
    {
        var data = new TheoryData<bool, string, int>();
        foreach (var gameGear in (bool[])[false, true])
        {
            data.Add(gameGear, "both axes", 8);
            data.Add(gameGear, "both axes, over a scene smaller than the screen", 8);
            data.Add(gameGear, "columns", 8);
            data.Add(gameGear, "columns, over the smaller of two scenes", 0);
            data.Add(gameGear, "none", 8);
            data.Add(gameGear, "none, over an activated scene", 8);
        }

        return data;
    }

    private static (PageRun Run, bool Walks) Start(string scene, bool gameGear)
    {
        var (directory, assets, start, change, walk) = scene switch
        {
            // samples/pause-screen's zone, scrolled on both axes to its middle, off the cell grid.
            "both axes" => (
                "samples/pause-screen",
                $"SceneAsset Zone = Scene.Load(\"assets/maps/zone.tmj\"); {RoomKinds}",
                "walker.x = 290; walker.y = 226; Camera.Follow(walker);",
                "Scene.SetTile(336, 192, \"chest-open\"); Scene.Collect(352, 192, 16, 16, TileKind.Gem);",
                WalkRight),
            // The hall is smaller than the Master System's screen, whose rows and columns outside it show blank.
            "both axes, over a scene smaller than the screen" => (
                "samples/top-down-rooms",
                $"SceneAsset Field = Scene.Load(\"assets/maps/field.tmj\"); SceneAsset Hall = Scene.Load(\"assets/maps/hall.tmj\"); {RoomKinds}",
                "walker.x = 72; walker.y = 64; Scene.Activate(Hall); Camera.Follow(walker);",
                "Scene.SetTile(32, 80, \"chest-open\"); Scene.Collect(96, 80, 16, 16, TileKind.Gem);",
                ""),
            // samples/collectibles' level is shorter than the Master System's screen: the rows above and below it show blank.
            "columns" => (
                "samples/collectibles",
                "SceneAsset Level = Scene.Load(\"assets/maps/level.tmj\"); enum TileKind { None, Coin }",
                "walker.x = 180; walker.y = 112; Camera.Follow(walker);",
                "Scene.SetTile(192, 112, \"sky\"); Scene.Collect(112, 112, 16, 16, TileKind.Coin);",
                WalkRight),
            // Two scenes of cells of 16 pixels, 40 wide and 9 tall, and 8 wide and 6 tall, of sky with a block in each row,
            // a step further right from row to row, and ground in the last. The wide one makes the camera stream columns;
            // the program shows the small one, whose start row and row count are its own.
            "columns, over the smaller of two scenes" => (
                CollectiblePrograms.Worlds("collectibles", 16, Steps("tall.tmj", 40, 9), Steps("short.tmj", 8, 6)),
                "SceneAsset Tall = Scene.Load(\"tall.tmj\"); SceneAsset Short = Scene.Load(\"short.tmj\"); enum TileKind { None, Coin }",
                "walker.x = 60; walker.y = 40; Scene.Activate(Short); Camera.Follow(walker);",
                "",
                ""),
            "none" => (
                "samples/collectibles",
                "SceneAsset Level = Scene.Load(\"assets/maps/level.tmj\"); enum TileKind { None, Coin }",
                "",
                "Scene.SetTile(80, 112, \"sky\"); Scene.Collect(112, 112, 16, 16, TileKind.Coin);",
                ""),
            _ => (
                "samples/top-down-rooms",
                $"SceneAsset Field = Scene.Load(\"assets/maps/field.tmj\"); SceneAsset Hall = Scene.Load(\"assets/maps/hall.tmj\"); {RoomKinds}",
                "Scene.Activate(Hall);",
                "Scene.SetTile(32, 80, \"chest-open\"); Scene.Collect(96, 80, 16, 16, TileKind.Gem);",
                ""),
        };
        return (PageRun.Start(
            Program
                .Replace("ASSETS", assets, StringComparison.Ordinal)
                .Replace("START", start, StringComparison.Ordinal)
                .Replace("CHANGE", change, StringComparison.Ordinal)
                .Replace("WALK", walk, StringComparison.Ordinal),
            gameGear,
            directory), walk.Length != 0);
    }

    private static (string, int, int, int[], object[]?) Steps(string name, int columns, int rows) =>
        (name, columns, rows, [.. Enumerable.Range(0, columns * rows).Select(cell => cell / columns == rows - 1 || cell % columns == cell / columns ? 2 : 1)], null);

    [Theory]
    [MemberData(nameof(Scenes))]
    public void A_box_that_closes_gives_the_scene_back_a_row_a_frame_with_its_collected_and_changed_cells(bool gameGear, string scene, int changed)
    {
        var (run, walks) = Start(scene, gameGear);
        int CameraX() => run.Run.ByteAt(MasterSystemUnderTest.SymbolAddress(run.Run, "camera.XLow"));
        int[][] Rows() => [.. Enumerable.Range(0, run.Screen.Rows).Select(run.Screen.Row)];
        run.FramesUntil("game.frame", 19, () => { });
        var untouched = Rows();
        run.FramesUntil("game.frame", 39, () => { });
        var before = Rows();
        Assert.Equal(changed, before.SelectMany(row => row).Zip(untouched.SelectMany(row => row)).Count(cell => cell.First != cell.Second));
        run.FramesUntil("game.frame", 79, () => { });
        var blank = new int[before[0].Length];
        Assert.Equal([before[0], .. before.Skip(1).Select(_ => blank)], Rows());

        // Each frame after the one the game uncovers on shows one row more of the scene over the rows still blank, with a
        // step of the game: the box starts closing at the second frame wait, where the loop marks its draws. The camera
        // stands until the last row, though its target moved, and then walks on.
        run.FramesUntil("game.frame", 80, () => { });
        for (var frame = 81; frame <= 80 + run.Screen.Rows; frame++)
        {
            var frames = 0;
            run.FramesUntil("game.frame", frame, () => frames++);
            Assert.Equal((1, true), (frames, run.Run.DisplayOn));
            Assert.Equal([.. before.Take(frame - 80), .. before.Skip(frame - 80).Select(_ => blank)], Rows());
        }

        if (walks)
        {
            var camera = CameraX();
            run.FramesUntil("game.frame", 120, () => { });
            Assert.Equal(camera + 6, CameraX());
        }

        run.AssertSafe();
    }

    // A program with its own loop closes a box and, two frame waits later, begins another scene's activation, which it
    // advances from four frame waits after that, as one that fades out first does. What the camera holds is then the
    // scene's to come, so no row more of the box closes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_closing_box_gives_no_row_back_while_a_scene_activation_is_pending(bool gameGear)
    {
        var run = PageRun.Start(
            """
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("assets/maps/field.tmj");
            SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");
            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                u8 waits = 0;
                bool loading = false;
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { }
                while (true)
                {
                    Camera.SetPosition(36, 60);
                    Camera.Apply();
                    Video.WaitVBlank();
                    waits += 1;
                    if (waits == 20) { Scene.Cover(rows: Viewport.Height / 8 - 1); }
                    if (waits == 60) { Scene.Uncover(); }
                    if (waits == 62) { Scene.BeginActivate(Tower); loading = true; }
                    if (loading && waits >= 66 && Scene.AdvanceActivation()) { loading = false; }
                }
            }
            """,
            gameGear,
            "samples/top-down-rooms");
        run.FramesUntil("waits", 60, () => { });
        var box = run.Screen.PrintedCells();
        run.FramesUntil("waits", 62, () => { });
        var closing = run.Screen.Background();
        Assert.True(run.Screen.PrintedCells() > box, "No row of the box closed before the request, so the run does not show the rest waiting.");
        run.FramesUntil("waits", 65, () => Assert.Equal(closing, run.Screen.Background()));
        run.FramesUntil("waits", 120, () => { });
        Assert.True(run.Printed(run.Screen.Rows - 1) > 0, "The new scene does not show where the box was.");
        run.AssertSafe();
    }

    // A closing box and a cell changing every step take both jobs of the vertical blank (MasterSystemVBlankBudget).
    // The box must advance a row a frame even then. The animated ground waits until the box is gone.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 64)]
    [InlineData(true, 64)]
    public void While_a_box_closes_animated_tiles_wait_beside_a_redraw(bool gameGear, int y)
    {
        const int columns = 48;
        var rows = gameGear ? 9 : 12;
        object Named(string name) => new { name = "name", type = "string", value = name };
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, columns, rows,
            ("level.tmj", [.. Enumerable.Range(0, columns * rows).Select(cell => cell % columns == 1 ? 3 : cell / columns == rows - 1 ? 2 : 1)],
            [
                new { id = 0, properties = new[] { Named("sky") } },
                new { id = 1, properties = new[] { Named("ground") }, animation = new[] { new { tileid = 1, duration = 50 }, new { tileid = 0, duration = 50 } } },
                new { id = 2, properties = new[] { Named("coin") } },
            ]));
        var run = PageRun.Start(
            Program
                .Replace("ASSETS", "SceneAsset Level = Scene.Load(\"level.tmj\");", StringComparison.Ordinal)
                .Replace("START", "walker.x = 16; walker.y = 96; Camera.Follow(walker);", StringComparison.Ordinal)
                .Replace("if (frame == 20) { CHANGE }", $"if ((frame & 1) != 0) {{ Scene.SetTile(32, {y}, \"coin\"); }} else {{ Scene.SetTile(32, {y}, \"sky\"); }}", StringComparison.Ordinal)
                .Replace("WALK", "", StringComparison.Ordinal),
            gameGear,
            directory);

        int Cell() => run.Screen.Cells(4, y / 8, 1)[0];

        // Count frames and how often the same blank wrote both the changed cell and the ground's tiles.
        (int Frames, int Both) Advance(int last, int ground)
        {
            var frames = 0;
            var (cell, tiles, both) = (Cell(), Convert.ToHexString(run.Run.SpritePatternBytes(ground)), 0);
            run.FramesUntil("game.frame", last, () =>
            {
                frames++;
                var (cellNow, tilesNow) = (Cell(), Convert.ToHexString(run.Run.SpritePatternBytes(ground)));
                both += cellNow != cell && tilesNow != tiles ? 1 : 0;
                (cell, tiles) = (cellNow, tilesNow);
            });
            return (frames, both);
        }

        run.FramesUntil("game.frame", 38, () => { });
        var even = Cell();
        run.FramesUntil("game.frame", 39, () => { });
        var odd = Cell();
        Assert.NotEqual(even, odd);
        var ground = run.Screen.Cells(0, (rows - 1) * 2, 1)[0] & 0x1FF;

        // A column of coins distinguishes every restored row from the blank box, even where the sky tile is blank.
        int Marker(int row) => run.Screen.Cells(2, row, 1)[0];
        var markers = Enumerable.Range(0, run.Screen.Rows).Select(Marker).ToArray();
        Assert.DoesNotContain(0, markers);
        run.FramesUntil("game.frame", 79, () => { });
        Assert.Equal(0, run.Screen.PrintedCells(1));
        run.FramesUntil("game.frame", 81, () => { });
        for (var row = 1; row < run.Screen.Rows; row++)
        {
            Assert.Equal(0, Marker(row));
            Assert.Equal((1, 0), Advance(81 + row, ground));
            Assert.Equal(markers[row], Marker(row));
        }

        run.FramesUntil("game.frame", 110, () => { });
        Assert.NotEqual(0, Advance(129, ground).Both);
        Assert.Equal(odd, Cell());
        run.FramesUntil("game.frame", 130, () => { });
        Assert.Equal(even, Cell());
        run.AssertSafe();
    }
}
