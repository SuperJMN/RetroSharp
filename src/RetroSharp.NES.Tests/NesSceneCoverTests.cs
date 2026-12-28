namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.Cover on the NES (#3747), in the programs samples/pause-screen is not: a loop of its own that covers in the
/// middle of a walk, in the step that changes a tile; a page turned and a page opened again at once, with their
/// prints; a camera whose target moves while the page shows; and a scene request made over the page.
/// </summary>
[LongRunning]
public sealed class NesSceneCoverTests
{
    // The frames without a picture: covering, and uncovering.
    private const int CoverFrames = 4;
    private const int UncoverFrames = 15;

    // And uncovering a scene the lead does not stream.
    private const int UnstreamedUncoverFrames = 6;

    // Over the zone of samples/pause-screen, a program with its own loop walks its camera to the right, a column a
    // frame, so the lead always has a column to write; the test has it change a tile the screen shows and cover its
    // scene in the same step, in the middle of that walk, when the tile's redraw still waits for the frame wait, or
    // only change the tile, and later uncover. The camera then stands past the ring's 31st column, so the changed
    // tile and the lead's next columns lie in the first name table, which the page takes.
    private const string OwnLoopProgram = """
        import RetroSharp.Portable2D;

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            u16 targetX = 0;
            u8 step = 0;
            Video.Init();
            Scene.Load("assets/maps/zone.tmj");
            while (true)
            {
                if (step == 1) { bool cut = Scene.SetTile(512, 32, "chest-open"); Scene.Cover(); step = 2; }
                if (step == 3) { Scene.Uncover(); step = 4; }
                if (step == 5) { bool cut = Scene.SetTile(512, 32, "chest-open"); step = 4; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    [Fact]
    public void A_program_with_its_own_loop_covers_a_scene_in_mid_walk_and_gets_it_back_with_the_tile_it_changed()
    {
        var covered = PageRun.Start(OwnLoopProgram);
        var plain = PageRun.Start(OwnLoopProgram);
        var target = 0;

        void Walk(PageRun run, int frames, int pixels)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                target += pixels;
                run.Run.SetWord("targetX", target);
                run.Frame();
            }
        }

        covered.Frames(12);
        Walk(covered, 35, 8);
        Assert.Equal((280, 0), covered.Camera);
        var before = covered.Background();

        // The page: blank from its first frame, with nothing of the scene's redraw or of its lead on it.
        covered.Run.SetByteAt(covered.Run.Variables["step"].Address, 1);
        var dark = 0;
        for (var waited = 0; !covered.ShowsPage; waited++)
        {
            Assert.True(waited < CoverFrames + 4, "The page did not show within 8 frames.");
            Walk(covered, 1, 8);
            dark += covered.Run.DisplayOn ? 0 : 1;
        }

        Assert.InRange(dark, 1, CoverFrames);
        var camera = covered.Camera;
        for (var frame = 0; frame < 10; frame++)
        {
            covered.Frame();
            Assert.True(covered.ShowsPage, "The page does not stay.");
            Assert.Equal(0, covered.PrintedCells());
            Assert.Equal(camera, covered.Camera);
        }

        // The scene again, where the camera stood, with the tile changed; then the camera walks on to its target.
        covered.Run.SetByteAt(covered.Run.Variables["step"].Address, 3);
        dark = 0;
        for (var waited = 0; covered.ShowsPage || !covered.Run.DisplayOn; waited++)
        {
            Assert.True(waited < UncoverFrames + 4, "The scene did not show within 19 frames.");
            covered.Frame();
            dark += covered.Run.DisplayOn ? 0 : 1;
        }

        Assert.InRange(dark, 1, UncoverFrames);
        Assert.NotEqual(before, covered.Background());
        covered.Frames(40);
        Assert.Equal((target, 0), covered.Camera);

        // The same walk of a scene never covered, whose tile changes at the same place.
        var reached = target;
        target = 0;
        plain.Frames(12);
        Walk(plain, 35, 8);
        plain.Run.SetByteAt(plain.Run.Variables["step"].Address, 5);
        Walk(plain, (reached - target) / 8, 8);
        plain.Frames(40);
        Assert.Equal(covered.Camera, plain.Camera);
        Assert.Equal(plain.Background(), covered.Background());
        covered.AssertSafe();
    }

    // The zone of samples/pause-screen under a camera that follows a walker, and a page with more text than one
    // frame's writes.
    private const string PageProgramStart = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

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
                walker.x = 290;
                walker.y = 226;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20)
                {
                    Scene.Cover();
                    Text.Print(Ui, 0, 2, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
                }
        """;

    private const string PageProgramEnd = """
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // The game turns the page: it uncovers and covers in the same update, and prints the next page.
    [Fact]
    public void Uncovering_and_covering_in_one_update_turns_the_page_without_showing_the_scene()
    {
        var page = PageRun.Start(
            PageProgramStart + "        if (frame == 40) { Scene.Uncover(); Scene.Cover(); Text.Print(Ui, 0, 6, \"TSRQ\"); }\n" + PageProgramEnd);
        page.FramesUntil("game.frame", 39, () => { });
        Assert.True(page.ShowsPage, "The first page does not show.");
        Assert.Equal(40, page.Printed(2) + page.Printed(3));

        // Every frame with a picture is a page's, the first with its text whole or the second without any of it, and
        // the frames between have none.
        var dark = 0;
        page.FramesUntil("game.frame", 60, () =>
        {
            if (!page.Run.DisplayOn)
            {
                dark++;
                return;
            }

            Assert.True(page.ShowsPage, "The scene showed as the page turned.");
            Assert.True(page.Printed(2) + page.Printed(3) == (page.Printed(6) == 0 ? 40 : 0), "A page shows the other's text.");
        });

        Assert.InRange(dark, 1, CoverFrames);
        Assert.Equal(4, page.Printed(6));
        Assert.Equal(4, page.PrintedCells());
        page.AssertSafe();
    }

    // The game's walker walks right, a column a frame, so the lead prepares a column on every frame, and the game
    // covers in mid-walk. Under Game.Run the page takes the prints a frame before it shows: the camera stands from
    // that call, so no column it would bring in forgets a print in cells that are now the page's.
    [Fact]
    public void Under_Game_Run_a_walking_camera_stands_from_the_cover_and_the_page_keeps_every_cell_of_its_text()
    {
        var page = PageRun.Start(PageProgramStart + "        if (frame >= 12 && frame < 40) { walker.x += 8; }\n" + PageProgramEnd);
        page.FramesUntil("game.frame", 18, () => { });
        var walking = page.Camera;
        page.FramesUntil("game.frame", 19, () => { });
        var covered = page.Camera;
        Assert.NotEqual(walking, covered); // it walked up to the update before the cover's
        page.FramesUntil("game.frame", 39, () => Assert.Equal(covered, page.Camera));
        Assert.True(page.ShowsPage, "The page does not show.");
        Assert.Equal((20, 20), (page.Printed(2), page.Printed(3)));
        page.AssertSafe();
    }

    // Over a stage whose art takes several background palettes, a program with its own loop walks its camera to the
    // right and, when the test says, covers its scene and prints a row of text.
    private const string PaletteProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            u16 targetX = 0;
            u8 step = 0;
            Video.Init();
            Scene.Load("assets/maps/stage1-short.tmj");
            while (true)
            {
                if (step == 1) { Scene.Cover(); Text.Print(Ui, 0, ROW, "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345"); step = 2; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // A row of the first name table whose cells the stage colors with other palettes than the first.
    private const int TextRow = 24;

    // The page takes cells the scene colors with another palette than the first: they take the first palette, the
    // fonts', with the page.
    [Fact]
    public void The_page_takes_the_first_palette_over_cells_the_scene_colors_with_another()
    {
        var page = PageRun.Start(
            PaletteProgram.Replace("ROW", TextRow.ToString(), StringComparison.Ordinal),
            "samples/tiled-hscroll");
        page.Frames(12);
        for (var target = 8; target <= 280; target += 8)
        {
            page.Run.SetWord("targetX", target);
            page.Frame();
        }

        Assert.Contains(page.FirstTablePalettes(TextRow), palette => palette != 0);
        page.Run.SetByteAt(page.Run.Variables["step"].Address, 1);
        page.Frames(CoverFrames + 8);
        Assert.True(page.Run.DisplayOn, "The page does not show.");
        Assert.Equal(32, page.Printed(TextRow));
        Assert.Equal(32, page.PrintedCells());
        // The stage's palettes all hold the font's one color at the same entry, so the picture cannot tell them apart:
        // the page's cells take the first palette, every row of them.
        Assert.All(Enumerable.Range(0, PageRun.Rows), row => Assert.All(page.FirstTablePalettes(row), palette => Assert.Equal(0, palette)));
        page.AssertSafe();
    }

    // The game prints a third row and uncovers in the same update, covers again on the next with another row, and
    // uncovers for good later.
    [Fact]
    public void A_page_opened_again_at_once_shows_blank_first_and_its_dropped_prints_reach_neither_page_nor_scene()
    {
        var page = PageRun.Start(
            PageProgramStart
            + "        if (frame == 40) { Text.Print(Ui, 0, 9, \"ABCDEFGHIJKLMNOPQRST\"); Scene.Uncover(); }\n"
            + "        if (frame == 41) { Scene.Cover(); Text.Print(Ui, 0, 6, \"TSRQPONMLKJIHGFEDCBA\"); }\n"
            + "        if (frame == 70) { Scene.Uncover(); }\n"
            + PageProgramEnd);
        page.FramesUntil("game.frame", 15, () => { });
        var scene = page.Background();
        var first = 0;
        var second = 0;
        var between = 0;

        page.FramesUntil("game.frame", 100, () =>
        {
            if (!page.Run.DisplayOn)
            {
                return;
            }

            if (!page.ShowsPage)
            {
                // The scene, between the pages and after them: as it was, with no print on it.
                Assert.Equal(scene, page.Background());
                between += page.Run.Byte("game.frame") is > 40 and < 70 ? 1 : 0;
                return;
            }

            var rows = Enumerable.Range(0, PageRun.Rows).Where(row => page.Printed(row) != 0).ToHashSet();
            if (second == 0 && rows.Contains(2))
            {
                // The first page takes its two rows over the frames their cells need; the row printed with the uncover
                // never shows.
                Assert.Subset(new HashSet<int> { 2, 3 }, rows);
                first = Math.Max(first, page.Printed(2) + page.Printed(3));
            }
            else
            {
                // The second comes blank, with its own row alone.
                Assert.Subset(new HashSet<int> { 6 }, rows);
                second = Math.Max(second, page.Printed(6));
            }
        });

        Assert.Equal(40, first);
        Assert.Equal(20, second);
        Assert.True(between > 0, "The scene did not show between the two pages, so the run does not show a print held for the page it was made for.");
        Assert.True(page.Run.DisplayOn && !page.ShowsPage, "The scene did not show again after the last uncover.");
        page.AssertSafe();
    }

    // The game moves the camera's target while the page shows: the camera stays where the scene comes back, so the
    // first picture after the page is the last before it, and then it walks to its target.
    [Fact]
    public void A_camera_whose_target_moves_under_the_page_stays_until_the_scene_is_back()
    {
        var page = PageRun.Start(
            PageProgramStart
            + "        if (frame > 30 && frame < 50) { walker.x += 2; }\n"
            + "        if (frame == 60) { Scene.Uncover(); }\n"
            + PageProgramEnd);
        page.FramesUntil("game.frame", 19, () => { });
        var scene = page.Background();
        var camera = page.Camera;
        page.FramesUntil("game.frame", 59, () => { });
        Assert.True(page.ShowsPage, "The page does not show.");
        Assert.Equal(camera, page.Camera);

        var dark = 0;
        var first = true;
        page.FramesUntil("game.frame", 62, () =>
        {
            if (!page.Run.DisplayOn)
            {
                dark++;
            }
            else if (!page.ShowsPage && first)
            {
                first = false;
                Assert.Equal(scene, page.Background());
            }
        });
        Assert.InRange(dark, 1, UncoverFrames);
        Assert.False(first, "The scene did not show again.");

        page.FramesUntil("game.frame", 110, () => Assert.True(page.Run.DisplayOn, "A frame had no picture after the scene came back."));
        // The walker walked 38 pixels right from the middle of the screen, past the follow's dead zone, which ends an
        // eighth of the screen right of it (#4163).
        Assert.Equal((camera.X + 38 - 256 / 8, camera.Y), page.Camera);
        page.AssertSafe();
    }

    // Over the field of samples/top-down-rooms, a game covers its scene and then asks for the tower, a scene of another
    // size, and covers again while that request is pending; COVERS says whether it covers at all.
    private const string RequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("assets/maps/field.tmj");
        SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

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
            u8 coveredBefore;
            u8 coveredAfterRequest;
            u8 coveredWhilePending;
            u8 second;

            void Start()
            {
                walker.x = 290;
                walker.y = 226;
                Scene.Activate(Field);
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20 && COVERS) { Scene.Cover(); }
                if (frame == 30)
                {
                    coveredBefore = Scene.IsCovered() ? 2 : 1;
                    walker.x = 130;
                    walker.y = 250;
                    Scene.Activate(Tower);
                    coveredAfterRequest = Scene.IsCovered() ? 2 : 1;
                    if (COVERS) { Scene.Cover(); }
                    coveredWhilePending = Scene.IsCovered() ? 2 : 1;
                }
                if (Scene.IsActive(Tower)) { second = 1; }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_scene_request_closes_the_page_and_the_new_scene_shows_as_one_requested_over_no_page()
    {
        var covered = PageRun.Start(RequestProgram.Replace("COVERS", "true", StringComparison.Ordinal), "samples/top-down-rooms");
        var plain = PageRun.Start(RequestProgram.Replace("COVERS", "false", StringComparison.Ordinal), "samples/top-down-rooms");
        var pages = 0;
        var left = false;
        var shown = 0;
        covered.FramesUntil("game.frame", 15, () => { });
        plain.FramesUntil("game.frame", 15, () => { });
        var field = covered.Background();

        covered.FramesUntil("game.frame", 80, () =>
        {
            // Once the request has closed the page, no frame shows it again, the new scene's first included, and none
            // shows the field, whose name table the page took.
            var page = covered.ShowsPage;
            pages += page ? 1 : 0;
            Assert.False(covered.Run.DisplayOn && covered.Run.Byte("game.frame") > 22 && covered.Background() == field, "The field shows again after the page covered it.");
            left |= covered.Run.Byte("game.coveredAfterRequest") != 0 && !page;
            shown += covered.Run.DisplayOn && left ? 1 : 0;
            Assert.False(left && page, "The page shows again after the request closed it.");
        });
        plain.FramesUntil("game.frame", 80, () => { });

        Assert.InRange(pages, 5, 12);
        Assert.True(shown > 0, "No frame had a picture after the request, so the run does not show the new scene.");
        Assert.Equal(2, covered.Run.Byte("game.coveredBefore"));
        Assert.Equal(1, covered.Run.Byte("game.coveredAfterRequest"));
        Assert.Equal(1, covered.Run.Byte("game.coveredWhilePending"));
        Assert.Equal(1, covered.Run.Byte("game.second"));
        // The tower under its camera, as the game that never covered shows it.
        Assert.Equal(plain.Background(), covered.Background());
        Assert.True(covered.PrintedCells() > 100, "The tower leaves most of the screen blank, so it cannot be told from a page.");
        covered.AssertSafe();
    }

    // Over a scene whose tile animation rewrites name-table tiles, the runner's stage with its question blocks or the
    // animated sample's, a program with its own loop walks its camera and, when the test says, stops the animation,
    // covers its scene and uncovers it.
    private const string AnimatedProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            u16 targetX = 0;
            u8 step = 0;
            Video.Init();
            Scene.Load("SCENE");
            while (true)
            {
                if (step == 1) { BackgroundAnimation.SetEnabled(false); step = 2; }
                if (step == 3) { Scene.Cover(); step = 4; }
                if (step == 5) { Scene.Uncover(); step = 6; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    [Fact]
    public void Cover_holds_the_running_animation_until_the_scene_comes_back()
    {
        var source = AnimatedProgram.Replace("SCENE", "assets/maps/animated.tmj", StringComparison.Ordinal);
        var build = NesUnderTest.Instance.Build(source, TestRepository.Directory("samples/tiled-animation"));

        // The sample changes every six ticks. Two covers a frame duration apart must restore the same picture.
        Assert.Equal(AfterCover(10), AfterCover(16));

        string AfterCover(int frames)
        {
            var page = PageRun.Start(build);
            page.Frames(12);
            page.Run.SetByteAt(page.Run.Variables["step"].Address, 3);
            page.Frames(frames);
            Assert.True(page.Run.DisplayOn && page.PrintedCells() == 0, "The page does not show.");
            page.Run.SetByteAt(page.Run.Variables["step"].Address, 1);
            page.Frames(2);
            page.Run.SetByteAt(page.Run.Variables["step"].Address, 5);
            page.Frames(UncoverFrames + 8);
            Assert.True(page.Run.DisplayOn && page.PrintedCells() > 0, "The scene did not come back.");
            page.AssertSafe();
            return page.Background();
        }
    }

    // The uncover writes the cells again at the frame their source holds, the first: the animation commit then writes
    // the runs the screen shows at the frame the others show (#3955's comment). Stopped at two moments that show two
    // frames, the animation comes back each time as it stood.
    [Theory]
    [InlineData("benchmarks/runner", "assets/maps/stage1.tmx", 320)]
    [InlineData("samples/tiled-animation", "assets/maps/animated.tmj", 64)]
    public void A_scene_whose_animation_rewrites_tiles_comes_back_with_every_animated_cell_at_the_frame_it_stood_at(string directory, string scene, int x)
    {
        var frozen = new HashSet<string>();
        var build = NesUnderTest.Instance.Build(AnimatedProgram.Replace("SCENE", scene, StringComparison.Ordinal), TestRepository.Directory(directory));
        for (var wait = 0; frozen.Count < 2; wait += 3)
        {
            Assert.True(wait < 60, "The picture is the same whenever the animation stops, so the run does not show an animated cell.");
            var page = PageRun.Start(build);
            page.Frames(12);
            for (var target = 8; target <= x; target += 8)
            {
                page.Run.SetWord("targetX", target);
                page.Frame();
            }

            page.Frames(20 + wait);
            page.Run.SetByteAt(page.Run.Variables["step"].Address, 1);
            page.Frames(4);
            var before = page.Background();
            page.Frames(12);
            Assert.Equal(before, page.Background()); // the animation stands
            frozen.Add(before);

            page.Run.SetByteAt(page.Run.Variables["step"].Address, 3);
            page.Frames(CoverFrames + 8);
            Assert.True(page.Run.DisplayOn && page.PrintedCells() == 0, "The page does not show.");
            page.Run.SetByteAt(page.Run.Variables["step"].Address, 5);
            var shown = false;
            for (var frame = 0; frame < UncoverFrames + 8; frame++)
            {
                page.Frame();
                // Every picture that is not the page's, from the first.
                if (page.Run.DisplayOn && page.PrintedCells() != 0)
                {
                    shown = true;
                    Assert.Equal(before, page.Background());
                }
            }

            Assert.True(shown, "The scene did not come back.");
            page.AssertSafe();
        }
    }

    // A game over a scene the camera's lead does not stream (#3955, #3974), built from the hall of samples/top-down-rooms:
    // it changes a cell and collects a gem the screen shows, covers the scene with a page that prints over a cell above
    // the HUD, and uncovers it. PRINT has the scene print a line over itself first, in cells the page's print then
    // takes; HUD prints a HUD row; SCENES and ACTIVATE declare and ask for another scene first, and GUARD waits for it;
    // EARLY prints before the cell changes; AGAIN covers once more.
    private const string UnstreamedProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Room = Scene.Load("SCENE");
        SCENES
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            u8 frame;
            u8 set;
            u8 took;
            Walker walker;

            void Start() { HUD FOLLOW ACTIVATE }

            void Update()
            {
                GUARD
                frame += 1;
                if (frame == 27) { EARLY }
                if (frame == 30) { set = Scene.SetTile(CHEST, "chest-open") ? 2 : 1; }
                // Once the changed cell's redraws have left the queue, which holds four.
                if (frame == 34) { took = Scene.Collect(GEM, 16, 16, TileKind.Gem) + 1; }
                if (frame == 40) { PRINT }
                if (frame == 50) { Scene.Cover(); Text.Print(Ui, 2, ROW, "PAUSED"); }
                if (frame == 80) { Scene.Uncover(); }
                AGAIN
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // The row of the first name table these programs print in, which the screen shows from each of their cameras.
    private const int PrintRow = 20;

    // The kinds of scene the lead does not stream.
    public enum Unstreamed
    {
        // One screen and no camera: the boot's image.
        NoCamera,

        // A follow over the hall, which the name tables hold whole, its image starting left of it (#3611).
        HeldWhole,

        // The same follow over a hall with a wall across it, a scene the program activates over the hall it boots
        // with: the active scene's image.
        Activated,

        // A follow over two halls side by side, a scene the program activates over the one hall it boots with: the
        // cell it changes and the gem it collects lie past the columns the first scene has.
        ActivatedWider,

        // The follow over the hall the program boots with and activates again only later: the image is the scene's
        // chunks, of a scene no activation has made the pending one.
        BootScene,

        // Three halls one above another under a follow that only moves vertically, over four-screen name tables.
        Vertical,

        // Five halls side by side, whose columns the plain camera streams from the scene's rows in ROM: its follow
        // stands where the screen shows the first name table's columns from the third on. The page's rows below the
        // halls' 18 are no column's.
        PlainColumns,

        // The same halls under a HUD row, whose split has the build pack them for a lead: the lead's columns leave the
        // page's rows below the halls too.
        ShortLead,
    }

    // The program of a kind, in a directory of its own with the rooms' files: `early` and `again` are what it does
    // before it changes its cell and after its uncover.
    private static PageRun StartUnstreamed(string directory, Unstreamed kind, bool hud, bool prints, string early = "", string again = "")
    {
        // The map, a hall or several side by side or one above another, and the walker a follow takes, if any.
        var (scene, across, down, walker) = kind switch
        {
            Unstreamed.NoCamera => ("hall.tmj", 1, 1, ((int X, int Y)?)null),
            Unstreamed.HeldWhole or Unstreamed.Activated or Unstreamed.BootScene => ("hall.tmj", 1, 1, (80, 72)),
            Unstreamed.ActivatedWider => ("hall.tmj", 2, 1, (240, 72)),
            Unstreamed.Vertical => ("halls.tmj", 1, 3, (80, 216)),
            _ => ("halls.tmj", 5, 1, (656, 72)),
        };
        var activated = kind is Unstreamed.Activated or Unstreamed.ActivatedWider;
        // The hall the walker stands in holds the cell the program changes and the gem it collects.
        var (left, top) = ((walker?.X ?? 0) / 160 * 160, (walker?.Y ?? 0) / 144 * 144);
        TopDownRoomsReference.CopyTo(directory);
        File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        WriteHalls(directory, across, down, wall: kind == Unstreamed.Activated);
        return PageRun.Start(
            UnstreamedProgram
                .Replace("SCENES", activated ? "SceneAsset Cellar = Scene.Load(\"halls.tmj\");" : "", StringComparison.Ordinal)
                .Replace("SCENE", scene, StringComparison.Ordinal)
                .Replace("HUD", hud ? "Hud.Print(Ui, 0, 0, \"GEMS 00\");" : "", StringComparison.Ordinal)
                .Replace("FOLLOW", walker is { } at ? $"walker.x = {at.X}; walker.y = {at.Y}; Camera.Follow(walker);" : "", StringComparison.Ordinal)
                .Replace("ACTIVATE", activated ? "Scene.Activate(Cellar);" : "", StringComparison.Ordinal)
                .Replace("GUARD", activated ? "if (Scene.IsActivating()) { return; }" : "", StringComparison.Ordinal)
                .Replace("EARLY", early, StringComparison.Ordinal)
                .Replace("AGAIN", kind == Unstreamed.BootScene ? "if (frame == 120) { Scene.Activate(Room); }" : again, StringComparison.Ordinal)
                .Replace("CHEST", $"{left + 32}, {top + 48}", StringComparison.Ordinal)
                .Replace("GEM", $"{left + 96}, {top + 80}", StringComparison.Ordinal)
                .Replace("PRINT", !prints ? "" : kind switch
                {
                    // At a column that is not a constant, the third; with a number; or constant text at a constant place.
                    Unstreamed.Vertical => $"Text.Print(Ui, took + 1, {PrintRow}, \"SIGN\");",
                    Unstreamed.PlainColumns => $"Text.Print(Ui, 3, {PrintRow}, $\"SIG{{took}}\");",
                    _ => $"Text.Print(Ui, 3, {PrintRow}, \"SIGN\");",
                }, StringComparison.Ordinal)
                .Replace("ROW", $"{PrintRow}", StringComparison.Ordinal),
            directory);
    }

    [Theory]
    [InlineData(Unstreamed.NoCamera, false, false)]
    [InlineData(Unstreamed.NoCamera, true, false)]
    [InlineData(Unstreamed.NoCamera, false, true)]
    [InlineData(Unstreamed.NoCamera, true, true)]
    [InlineData(Unstreamed.HeldWhole, false, false)]
    [InlineData(Unstreamed.HeldWhole, true, true)]
    [InlineData(Unstreamed.ActivatedWider, false, false)]
    [InlineData(Unstreamed.BootScene, false, true)]
    [InlineData(Unstreamed.Activated, false, true)]
    [InlineData(Unstreamed.Activated, true, false)]
    [InlineData(Unstreamed.Vertical, false, false)]
    [InlineData(Unstreamed.Vertical, false, true)]
    [InlineData(Unstreamed.PlainColumns, false, false)]
    [InlineData(Unstreamed.PlainColumns, false, true)]
    [InlineData(Unstreamed.ShortLead, true, false)]
    [InlineData(Unstreamed.ShortLead, true, true)]
    public void A_scene_the_lead_does_not_stream_comes_back_as_it_was_with_its_changed_cells_its_prints_and_its_camera(Unstreamed kind, bool hud, bool prints)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            var page = StartUnstreamed(directory, kind, hud, prints);
            // The rows above the HUD's, or the playfield.
            var rows = hud ? PageRun.Rows - 2 : PageRun.Rows;

            // A picture that is blank but for the page's one word.
            bool ShowsPage() => page.Run.DisplayOn && Enumerable.Range(0, rows).Sum(page.Printed) <= 6;

            page.FramesUntil("game.frame", 25, () => { });
            var untouched = page.Background();
            page.FramesUntil("game.frame", 39, () => { });
            Assert.Equal((2, 2), (page.Run.Byte("game.set"), page.Run.Byte("game.took")));
            var changed = page.Background();
            Assert.NotEqual(untouched, changed); // the changed and the collected cells show before the cover
            var before = string.Empty;
            page.FramesUntil("game.frame", 49, () => before = page.Run.DisplayOn ? page.Background() : before);
            Assert.True(prints != (before == changed), "The line the scene printed does not show before the cover.");
            Assert.True(Enumerable.Range(0, rows).Sum(page.Printed) > 100, "The scene leaves most of the screen blank, so it cannot be told from a page.");
            var camera = page.Camera;
            Assert.True(kind is Unstreamed.NoCamera or Unstreamed.HeldWhole or Unstreamed.Activated or Unstreamed.ActivatedWider or Unstreamed.BootScene || camera != (0, 0), "The camera stands at its start, so the run does not show it kept.");

            // The scene shows until the page does, then the page with its word whole from some frame on, then the scene
            // again as the last frame before the cover showed it, its camera where it stood.
            var dark = new[] { 0, 0 };
            var pages = 0;
            var printed = 0;
            var back = false;
            page.FramesUntil("game.frame", 110, () =>
            {
                if (!page.Run.DisplayOn)
                {
                    dark[pages == 0 ? 0 : 1] += back ? 0 : 1;
                    return;
                }

                if (!back && ShowsPage())
                {
                    pages++;
                    printed = Math.Max(printed, page.Printed(PrintRow));
                    return;
                }

                Assert.Equal(before, page.Background());
                Assert.Equal(camera, page.Camera);
                back = pages != 0;
            });

            Assert.True(pages > 20, $"The page showed on {pages} frames, so the run does not cover the scene.");
            Assert.Equal(6, printed);
            Assert.True(back, "The scene did not come back after the uncover.");
            Assert.InRange(dark[0], 1, CoverFrames);
            Assert.InRange(dark[1], 1, UnstreamedUncoverFrames);
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The scene prints over the cell it then changes and over the gem it then collects, whose redraws take those
    // cells: the changed and the collected cells come back, not the prints under them.
    [Fact]
    public void A_print_under_a_changed_or_a_collected_cell_does_not_come_back_with_the_scene()
    {
        var plain = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        var early = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            // Where the changed cell and the gem show: the first and the last screen cells the two redraws change.
            var found = StartUnstreamed(plain, Unstreamed.NoCamera, hud: false, prints: false);
            found.FramesUntil("game.frame", 25, () => { });
            var untouched = Enumerable.Range(0, PageRun.Rows).Select(found.Row).ToArray();
            found.FramesUntil("game.frame", 39, () => { });
            var redrawn = (
                from row in Enumerable.Range(0, PageRun.Rows)
                from column in Enumerable.Range(0, 32)
                where found.Row(row)[column] != untouched[row][column]
                select (Column: column, Row: row)).ToArray();
            Assert.Equal(8, redrawn.Length);
            var (chest, gem) = (redrawn[0], redrawn[^1]);
            var changed = found.Background();

            var page = StartUnstreamed(
                early,
                Unstreamed.NoCamera,
                hud: false,
                prints: false,
                early: $"Text.Print(Ui, {chest.Column}, {chest.Row}, \"A\"); Text.Print(Ui, {gem.Column}, {gem.Row}, \"B\");");
            page.FramesUntil("game.frame", 29, () => { });
            Assert.NotEqual(untouched[chest.Row][chest.Column], page.Row(chest.Row)[chest.Column]);
            Assert.NotEqual(untouched[gem.Row][gem.Column], page.Row(gem.Row)[gem.Column]);
            page.FramesUntil("game.frame", 49, () => { });
            Assert.Equal(changed, page.Background()); // the redraws took the cells the prints wrote

            var back = false;
            page.FramesUntil("game.frame", 110, () =>
            {
                var scene = page.Run.DisplayOn && page.PrintedCells() > 100;
                back |= scene && page.Run.Byte("game.frame") > 80;
                Assert.True(!scene || page.Background() == changed, "A print under a redrawn cell came back with the scene.");
            });
            Assert.True(back, "The scene did not come back after the uncover.");
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(plain, recursive: true);
            Directory.Delete(early, recursive: true);
        }
    }

    // Under a vertical-only camera over a four-screen Image scene (SceneWriteUpperLeftOnly), a cell changed in the
    // lower nametable on the same frame as Scene.Uncover() is drained before rewriting the upper-left nametable (#3996).
    [Fact]
    public void A_cell_changed_in_the_lower_name_table_at_the_uncover_shows_changed()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-lower-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: 16, rows: 30);
            const string source = """
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    Scene.Load("field.tmj");
                    u8 frame = 0;
                    u8 set = 0;
                    while (true)
                    {
                        Camera.SetY(240);
                        if (frame == 10) { Scene.SetTile(128, 320, "chest-open"); }
                        if (frame == 65) { Scene.Cover(); }
                        if (frame == 90)
                        {
                            Scene.Uncover();
                            set = Scene.SetTile(64, 320, "chest-open") ? 2 : 1;
                        }

                        Video.WaitVBlank();
                        Camera.Apply();
                        if (frame < 250) { frame += 1; }
                    }
                }
                """;
            var report = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]).Report;
            Assert.DoesNotContain("nes_packed_lead_fill", report.CodeSymbols.Keys);
            Assert.Contains("nes_scene_write", report.CodeSymbols.Keys);
            var page = PageRun.Start(source, directory);
            page.FramesUntil("frame", 64, () => { });
            Assert.Equal((0, 240), page.Camera);
            var before = page.Background();
            string Cell(string screen, int x0, int y0) =>
                string.Concat(from dy in Enumerable.Range(0, 16) from dx in Enumerable.Range(0, 16) select screen[(y0 + dy) * 256 + x0 + dx]);
            var chest = Cell(before, 128, 80);
            Assert.NotEqual(chest, Cell(before, 64, 80));

            page.FramesUntil("frame", 115, () => { });
            Assert.Equal(2, page.Run.Byte("set"));
            Assert.True(page.Run.DisplayOn, "Scene did not come back after uncover.");
            Assert.Equal((0, 240), page.Camera);
            var after = page.Background();
            Assert.Equal(chest, Cell(after, 64, 80));
            for (var y = 0; y < PageRun.Rows * 8; y++)
            {
                for (var x = 0; x < 256; x++)
                {
                    if (x is >= 64 and < 80 && y is >= 80 and < 96)
                    {
                        continue;
                    }

                    Assert.True(before[(y * 256) + x] == after[(y * 256) + x], $"Pixel ({x},{y}) outside the changed cell changed after uncover.");
                }
            }

            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A static tile drawn in the nametable outside a short lead-streamed scene's band stays after Scene.Uncover (#3996).
    [Fact]
    public void A_tile_drawn_outside_a_short_lead_scene_stays_after_uncover()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-lead-outside-").FullName;
        try
        {
            var sample = TestRepository.Directory("samples/tiled-animation");
            var tilesetsDir = Path.Combine(sample, "assets", "tilesets");
            var tileset = JsonNode.Parse(File.ReadAllText(Path.Combine(tilesetsDir, "animated.tsj")))!;
            tileset["image"] = Path.GetFullPath(Path.Combine(tilesetsDir, (string)tileset["image"]!));
            File.WriteAllText(Path.Combine(directory, "animated.tsj"), tileset.ToJsonString());
            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "animated.tmj")))!;
            map["tilesets"]![0]!["source"] = "animated.tsj";
            var oldW = (int)map["width"]!;
            var newW = oldW * 2;
            const int newH = 12;
            foreach (var layer in map["layers"]!.AsArray())
            {
                if (layer?["data"] is not JsonArray data) continue;
                var cells = data.Select(item => (int)item!).ToArray();
                layer["data"] = new JsonArray([.. Enumerable.Range(0, newW * newH).Select(i => (JsonNode)cells[((i / newW) * oldW) + ((i % newW) % oldW)])]);
                layer["width"] = newW;
                layer["height"] = newH;
            }

            map["width"] = newW;
            map["height"] = newH;
            File.WriteAllText(Path.Combine(directory, "animated.tmj"), map.ToJsonString());
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Level = Scene.Load("animated.tmj");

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
                        Tilemap.Set(4, 0, 1);
                        walker.x = 128;
                        walker.y = 96;
                        Camera.Follow(walker);
                    }

                    void Update()
                    {
                        if (frame < 200) { frame += 1; }
                        if (frame == 25) { Scene.Cover(); }
                        if (frame == 50) { Scene.Uncover(); }
                    }

                    void Draw() { }
                }

                void Main()
                {
                    Probe game;
                    Game.Run(ref game);
                }
                """;
            var report = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]).Report;
            Assert.Contains("nes_packed_lead_fill", report.CodeSymbols.Keys);
            var page = PageRun.Start(source, directory);
            page.FramesUntil("game.frame", 24, () => { });
            var topBefore = page.Row(0);
            Assert.Contains(topBefore, tile => tile != 0);

            page.FramesUntil("game.frame", 80, () => { });
            Assert.True(page.Run.DisplayOn, "Scene did not come back after uncover.");
            Assert.Equal(topBefore, page.Row(0));
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The game covers again on the update after its uncover's, so the scene's publication finds the page taking the
    // prints again: the scene shows between the two pages with the line it printed, read from where it waits, and
    // again after the second.
    [Fact]
    public void A_scene_shown_between_two_pages_shows_the_line_it_printed_and_neither_pages_text()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            var page = StartUnstreamed(
                directory,
                Unstreamed.NoCamera,
                hud: false,
                prints: true,
                again: $"if (frame == 81) {{ Scene.Cover(); Text.Print(Ui, 2, {PrintRow}, \"AGAIN!\"); }} if (frame == 100) {{ Scene.Uncover(); }}");
            var before = string.Empty;
            page.FramesUntil("game.frame", 49, () => before = page.Run.DisplayOn ? page.Background() : before);
            var (between, after, pages) = (0, 0, 0);
            page.FramesUntil("game.frame", 130, () =>
            {
                if (!page.Run.DisplayOn)
                {
                    return;
                }

                if (page.PrintedCells() <= 6)
                {
                    pages += between == 0 ? 0 : 1;
                    return;
                }

                Assert.Equal(before, page.Background());
                between += page.Run.Byte("game.frame") is > 50 and < 100 ? 1 : 0;
                after += pages != 0 ? 1 : 0;
            });

            Assert.True(between > 0, "The scene did not show between the two pages.");
            Assert.True(pages > 5, "The second page did not show.");
            Assert.True(after > 0, "The scene did not come back after the second page.");
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Over a scene the camera streams, a program with its own loop prints a line over the scene, covers the scene with
    // a page that prints over the line's cells, and uncovers it; WALK has its camera walk 40 columns away and back
    // between the print and the cover. Its phase says what it has done.
    private const string StreamedPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("FONT", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The tilesets name their tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            u16 targetX = 0;
            u16 frame = 0;
            u8 phase = 0;
            Video.Init();
            Scene.Load("SCENE");
            HUD
            while (true)
            {
                frame += 1;
                if (frame == 20) { Text.Print(Ui, 3, ROW, "SIGN"); phase = 1; }
                WALK
                if (frame == 1000) { Scene.Cover(); Text.Print(Ui, 2, ROW, "PAUSED"); phase = 2; }
                if (frame == 1040) { Scene.Uncover(); phase = 3; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // A line printed over a scene the camera streams, by its lead (the zone of samples/pause-screen) or column by
    // column (five halls side by side), comes back with the scene and the page's text does not. Once the camera has
    // walked 40 columns away and back, its columns have written over a line in a row they hold, which then does not
    // come back; a line in a row below the halls' 18, which no column writes, stays and comes back.
    [Theory]
    [InlineData("plain", false, 10)]
    [InlineData("plain", true, 10)]
    [InlineData("plain", true, 20)]
    [InlineData("lead", false, 20)]
    [InlineData("lead", true, 20)]
    [InlineData("short lead", false, 10)]
    [InlineData("short lead", true, 10)]
    [InlineData("short lead", true, 20)]
    public void A_line_printed_over_a_scene_the_camera_streams_comes_back_unless_the_camera_wrote_over_it(string camera, bool walksAway, int row)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            WriteHalls(directory, 5, 1, wall: false);
            var source = StreamedPrintProgram
                .Replace("ROW", $"{row}", StringComparison.Ordinal)
                .Replace("WALK", walksAway ? "if (frame == 60) { targetX = 320; } if (frame == 500) { targetX = 0; }" : "", StringComparison.Ordinal);
            // The halls under a HUD row are packed for a lead, whose columns of 18 rows go two to a vertical blank.
            var hud = camera == "short lead";
            source = source.Replace("HUD", hud ? "Hud.Print(Ui, 0, 0, \"GEMS\");" : "", StringComparison.Ordinal);
            var page = camera == "lead"
                ? PageRun.Start(source.Replace("FONT", "../shared/emberwick/assets/fonts/font.png", StringComparison.Ordinal).Replace("SCENE", "assets/maps/zone.tmj", StringComparison.Ordinal))
                : PageRun.Start(source.Replace("FONT", "font.png", StringComparison.Ordinal).Replace("SCENE", "halls.tmj", StringComparison.Ordinal), directory);

            // The cells that show a tile above the HUD's rows, or on the playfield.
            int Cells() => Enumerable.Range(0, hud ? PageRun.Rows - 2 : PageRun.Rows).Sum(page.Printed);

            // The line's cells.
            int[] Line() => page.Row(row)[3..7];

            page.Frames(12);
            var unprinted = Line();
            page.Frames(40);
            Assert.Equal(1, page.Run.Byte("phase"));
            var printed = Line();
            Assert.DoesNotContain(printed.Zip(unprinted), cell => cell.First == cell.Second); // the line shows
            var farthest = 0;
            for (var frame = 0; frame < 930; frame++)
            {
                page.Frame();
                farthest = Math.Max(farthest, page.Camera.X);
            }

            Assert.Equal((0, walksAway ? 320 : 0, 1), (page.Camera.X, farthest, page.Run.Byte("phase")));
            // The columns of the halls hold their 18 rows; the zone's hold every row of the screen.
            var written = walksAway && (camera == "lead" || row < 18);
            Assert.Equal(written ? unprinted : printed, Line());
            var before = page.Background();

            page.FramesUntil("phase", 2, () => { });
            page.Frames(CoverFrames + 8);
            Assert.True(page.Run.DisplayOn && Cells() == 6 && page.Printed(row) == 6, "The page does not show its word alone.");
            page.FramesUntil("phase", 3, () => { });
            var shown = false;
            for (var frame = 0; frame < UncoverFrames + 8; frame++)
            {
                page.Frame();
                // Every picture that is not the page's, from the first.
                if (page.Run.DisplayOn && Cells() > 6)
                {
                    shown = true;
                    Assert.Equal(before, page.Background());
                }
            }

            Assert.True(shown, "The scene did not come back.");
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Over five halls side by side, a program with its own loop walks its plain camera right, a pixel a frame, and
    // covers in the step whose camera call queued a column, when COVERS; it uncovers and walks two columns on.
    private const string PlainWalkProgram = """
        import RetroSharp.Portable2D;

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            u16 targetX = 0;
            u16 frame = 0;
            u8 phase = 0;
            Video.Init();
            Scene.Load("halls.tmj");
            while (true)
            {
                frame += 1;
                if (targetX < 328 || (phase == 2 && targetX < 344)) { targetX += 1; }
                Camera.SetPosition((i16)targetX, 0);
                if (COVERS && targetX == 328 && phase == 0) { Scene.Cover(); phase = 1; }
                if (frame == 400) { if (COVERS) { Scene.Uncover(); } phase = 2; }
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // The column the camera had queued when the page opens never lands on the page, and the uncover writes every
    // column the camera holds, the one at its leading edge too, which the screen shows once the camera walks on: the
    // picture is then the one of the same walk never covered.
    [Fact]
    public void A_plain_camera_covered_with_a_column_pending_walks_on_after_the_uncover_as_one_never_covered()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            WriteHalls(directory, 5, 1, wall: false);
            var covered = PageRun.Start(PlainWalkProgram.Replace("COVERS", "true", StringComparison.Ordinal), directory);
            var plain = PageRun.Start(PlainWalkProgram.Replace("COVERS", "false", StringComparison.Ordinal), directory);
            covered.FramesUntil("phase", 1, () => { });
            Assert.Equal(328, covered.Camera.X);
            var pages = 0;
            for (var frame = 0; frame < 40; frame++)
            {
                covered.Frame();
                pages += covered.Run.DisplayOn ? 1 : 0;
                Assert.True(!covered.Run.DisplayOn || covered.PrintedCells() == 0, "The page shows a cell of the scene.");
            }

            Assert.True(pages > 30, "The page did not show.");
            covered.FramesUntil("phase", 2, () => { });
            covered.Frames(80);
            plain.FramesUntil("phase", 2, () => { });
            plain.Frames(80);
            Assert.Equal((344, 344), (covered.Camera.X, plain.Camera.X));
            Assert.True(plain.PrintedCells() > 100, "The halls leave most of the screen blank.");
            Assert.Equal(plain.Background(), covered.Background());
            covered.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A game that declares two scenes and covers before it activates either: the screen shows no scene, so the uncover
    // leaves it blank, without the page's text, and the scene the game then activates shows.
    [Fact]
    public void A_cover_before_the_first_scene_is_activated_leaves_a_blank_screen_and_the_scene_then_activated_shows()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            WriteHalls(directory, 1, 1, wall: true);
            var page = PageRun.Start(
                """
                import RetroSharp.Portable2D;

                SceneAsset Hall = Scene.Load("hall.tmj");
                SceneAsset Cellar = Scene.Load("halls.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                // The rooms' tileset names its tiles' kinds.
                enum TileKind { None, Chest, Bush, Heart, Gem }

                struct Probe : IGame
                {
                    u8 frame;

                    void Start() { }

                    void Update()
                    {
                        if (frame < 200) { frame += 1; }
                        if (frame == 20) { Scene.Cover(); Text.Print(Ui, 2, 20, "PAUSED"); }
                        if (frame == 50) { Scene.Uncover(); }
                        if (frame == 90) { Scene.Activate(Cellar); }
                    }

                    void Draw() { }
                }

                void Main()
                {
                    Probe game;
                    Game.Run(ref game);
                }
                """,
                directory);
            page.FramesUntil("game.frame", 15, () => { });
            Assert.True(page.Run.DisplayOn && page.PrintedCells() == 0, "The screen shows something before any scene is activated.");
            page.FramesUntil("game.frame", 45, () => { });
            Assert.Equal(6, page.Printed(20)); // the page's word
            page.FramesUntil("game.frame", 85, () => { });
            Assert.True(page.Run.DisplayOn && page.PrintedCells() == 0, "The uncover did not leave the screen blank.");
            page.FramesUntil("game.frame", 200, () => { });
            Assert.True(page.Run.DisplayOn && page.PrintedCells() > 100, "The scene the game activated does not show.");
            page.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A program that initializes its camera again and covers its scene writes the scene's cells from one routine, for
    // the restart and for the uncover: over the hall, both show it as it was, with the line it printed. Over five halls
    // side by side, whose columns the plain camera streams, the restart writes the boot's image and then the line.
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void A_program_that_restarts_its_camera_and_covers_its_scene_shows_the_scene_again_after_each(int halls)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-cover-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            WriteHalls(directory, halls, 1, wall: false);
            AssertRestartsAndCovers(PageRun.Start(RestartProgram.Replace("WIDTH", $"{halls * 20}", StringComparison.Ordinal), directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private const string RestartProgram =
            """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            // The rooms' tileset names its tiles' kinds.
            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 frame = 0;
                Video.Init();
                Scene.Load("halls.tmj");
                Camera.Init(WIDTH, 0, 18);
                while (true)
                {
                    if (frame < 100) { frame += 1; }
                    if (frame == 5) { Text.Print(Ui, 3, 20, "SIGN"); }
                    if (frame == 8) { Tilemap.Set(1, 11, 2); }
                    if (frame == 20) { Camera.Init(WIDTH, 0, 18); }
                    if (frame == 40) { Scene.Cover(); }
                    if (frame == 60) { Scene.Uncover(); }
                    Video.WaitVBlank();
                }
            }
            """;

    private static void AssertRestartsAndCovers(PageRun page)
    {
        page.FramesUntil("frame", 3, () => { });
        var (unprinted, unset) = (page.Row(20)[3..7], page.Row(22)[2]);
        page.FramesUntil("frame", 15, () => { });
        Assert.NotEqual(unset, page.Row(22)[2]); // the cell the program set shows

        // The restart: the boot's name tables again, without the cell set since, and the line the scene printed.
        var restarted = 0;
        page.FramesUntil("frame", 35, () => restarted += page.Run.DisplayOn ? 0 : 1);
        Assert.True(page.Run.DisplayOn && page.PrintedCells() > 100, "The hall leaves most of the screen blank, so it cannot be told from a page.");
        Assert.Equal(unset, page.Row(22)[2]);
        Assert.DoesNotContain(page.Row(20)[3..7].Zip(unprinted), cell => cell.First == cell.Second); // the line shows
        var hall = page.Background();
        var (pages, back) = (0, 0);
        page.FramesUntil("frame", 100, () =>
        {
            if (!page.Run.DisplayOn)
            {
                return;
            }

            if (page.PrintedCells() == 0)
            {
                pages++;
                return;
            }

            Assert.Equal(hall, page.Background());
            back += pages != 0 ? 1 : 0;
        });

        Assert.True(restarted > 0, "No frame went without a picture at the camera's second initialization, so the run does not show a restart.");
        Assert.True(pages > 10 && back > 0, $"The page showed on {pages} frames and the hall on {back} after it.");
        page.AssertSafe();
    }

    // A packed scene's columns leave 103 internal kept cells, so three rows of 20 (60 outside the HUD) need 120 cells
    // with their cover copy and spill to cartridge PRG-RAM when a run-time print outside the HUD can run over the
    // uncovered scene, while staying in internal RAM (no PRG-RAM) when every such print runs only while covered (#4059, #4234).
    [Theory]
    [InlineData(false, "", "", false)]
    [InlineData(true, "        if (frame == 40) { Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(false, "        if (frame == 40) { Scene.Cover(); Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(false, "        if (frame == 40 && Scene.IsCovered()) { Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(true, "        if (frame == 40) { Scene.Cover(); Scene.Uncover(); Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(false, "        if (frame == 40) { Scene.Activate(Zone); Scene.Cover(); if (!Scene.IsCovered()) { return; } Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(true, "        if (frame == 40) { Scene.Activate(Zone); Scene.Cover(); Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(false, "        if (frame == 40) { Scene.Cover(); if (false) { Scene.Uncover(); } Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", "", true)]
    [InlineData(false, "        if (frame == 40) { Scene.Cover(); ShowThird(); }\n", "    void ShowThird() { Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", true)]
    [InlineData(true, "        if (frame == 40) { Scene.Cover(); ShowThird(); }\n        if (frame == 50) { ShowThird(); }\n", "    void ShowThird() { Text.Print(Ui, 0, 6, \"ABCDEFGHIJKLMNOPQRST\"); }\n", true)]
    [InlineData(true, "        if (frame == 40) { Scene.Cover(); Text.Print(Ui, 0, 6, $\"A{DropCover()}BCDEFGHIJKLMNOPQ\"); }\n", "    u8 DropCover() { Scene.Uncover(); return 1; }\n", true)]
    public void A_program_whose_prints_keep_too_many_cells_for_the_scenes_to_wait_spills_only_when_uncovered_prints_can_run(
        bool spillsToPrgRam, string updateTail, string helper, bool sixtyCells)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            PageProgramStart + updateTail + "    }\n" + helper + PageProgramEnd[PageProgramEnd.IndexOf("\n    void Draw()", StringComparison.Ordinal)..],
            TestRepository.Directory("samples/pause-screen"));

        Assert.Equal(spillsToPrgRam, build.Report.PrgRam is not null);
        Assert.Equal(sixtyCells && spillsToPrgRam ? 120 : sixtyCells ? 60 : 40,
            (Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal)).Bytes - 2) / 2);
    }

    // A manual loop that finishes Scene.BeginActivate through Scene.AdvanceActivation before covering keeps no
    // uncovered scene print, so 60 cells printed only on that cover stay in internal RAM; without finishing activation,
    // Scene.Cover may be ignored and the cover copy spills to PRG-RAM (#4059, #4234).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_manual_loop_that_prints_only_after_completing_activation_and_covering_keeps_internal_ram(bool pendingAtCover)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 frame = 0;
                Video.Init();
                Scene.BeginActivate(Zone);
                {{(pendingAtCover ? "" : "while (!Scene.AdvanceActivation()) { }")}}
                while (true)
                {
                    if (frame < 100) { frame += 1; }
                    if (frame == 20)
                    {
                        Scene.Cover();
                        Text.Print(Ui, 0, 2, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 0, 6, "ABCDEFGHIJKLMNOPQRST");
                    }
                    Camera.SetPosition((i16)frame, (i16)frame);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, TestRepository.Directory("samples/pause-screen"));
        Assert.Equal(pendingAtCover, build.Report.PrgRam is not null);
    }

    // halls.tmj: the hall of samples/top-down-rooms `across` times side by side and `down` times one above another,
    // each copy with its gem; with `wall`, a wall across its second to fourth rows, so its picture is not the hall's.
    private static void WriteHalls(string directory, int across, int down, bool wall)
    {
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "hall.tmj")))!;
        var scene = map["layers"]!.AsArray().Single(layer => (string?)layer!["name"] == "scene")!;
        var (width, height) = ((int)scene["width"]!, (int)scene["height"]!);
        var cells = scene["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        var data = new JsonArray();
        for (var row = 0; row < height * down; row++)
        {
            for (var column = 0; column < width * across; column++)
            {
                data.Add(wall && column == 4 && row is > 0 and < 4 ? 2 : cells[(row % height * width) + (column % width)]);
            }
        }

        scene["data"] = data;
        (scene["width"], scene["height"]) = (width * across, height * down);
        (map["width"], map["height"]) = (width * across, height * down);
        File.WriteAllText(Path.Combine(directory, "halls.tmj"), map.ToJsonString());
    }

    internal sealed class PageRun
    {
        // These programs print no HUD: the playfield is the screen but the row the bottom overscan crops.
        public const int Rows = 29;

        private readonly NesTestCpu cpu;

        private int frames;

        private PageRun(ProgramRun run)
        {
            Run = run;
            cpu = NesUnderTest.Cpu(run);
        }

        public ProgramRun Run { get; }

        public NesTestCpu Cpu => cpu;

        public (int X, int Y) Camera =>
            NesUnderTest.Camera(Run);

        // A picture that is blank but for at most the two rows of text these pages hold.
        public bool ShowsPage => Run.DisplayOn && PrintedCells() <= 40;

        public static PageRun Start(TargetBuild build) => new(NesUnderTest.Instance.Run(build));

        public static PageRun Start(string source, string directory = "samples/pause-screen") =>
            new(((ITargetUnderTest)NesUnderTest.Instance).Run(source, TestRepository.Directory(directory)));

        // The cells of a screen row that show a tile.
        public int Printed(int row) => Row(row).Count(tile => tile != 0);

        // The playfield's cells that show a tile.
        public int PrintedCells() => Enumerable.Range(0, Rows).Sum(Printed);

        // The palette each cell of a row of the first name table takes from its attribute byte.
        public int[] FirstTablePalettes(int row) =>
        [
            .. from column in Enumerable.Range(0, 32)
               let attribute = cpu.PpuVram((ushort)(0x23C0 + (row / 4 * 8) + (column / 4)))
               select (attribute >> ((row % 4 / 2 * 4) + (column % 4 / 2 * 2))) & 3,
        ];

        // The playfield's background, a color a pixel.
        public string Background() =>
            string.Concat(from y in Enumerable.Range(0, Rows * 8) from x in Enumerable.Range(0, 256) select (char)('0' + cpu.BackgroundColor(x, y)));

        // A frame, to its picture's last line.
        public void Frame()
        {
            Run.RunFrames(++frames);
            cpu.RunUntilScanline(240);
        }

        public void Frames(int count)
        {
            for (var frame = 0; frame < count; frame++)
            {
                Frame();
            }
        }

        // Runs frame by frame until the program's counter reaches `last`, with `each` after every frame.
        public void FramesUntil(string counter, int last, Action each)
        {
            for (var frame = 0; Run.Byte(counter) < last; frame++)
            {
                Assert.True(frame < 600, $"'{counter}' did not reach {last} in 600 frames: it is {Run.Byte(counter)}.");
                Frame();
                each();
            }
        }

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }

        // The tiles of a screen row's cells, from the name tables at the scroll its first line shows.
        public int[] Row(int row)
        {
            var (x, y) = cpu.ShownScroll(row * 8);
            return
            [
                .. from cell in Enumerable.Range(0, 32)
                   let ringColumn = ((x / 8) + cell) % 64
                   let ringRow = y / 8
                   let table = (ringRow / 30 * 2) + (ringColumn / 32)
                   select (int)cpu.PpuVram((ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringColumn % 32))),
            ];
        }
    }
}
