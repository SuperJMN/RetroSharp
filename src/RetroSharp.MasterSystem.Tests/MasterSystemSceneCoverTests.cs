namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Scene.Cover on the Master System and the Game Gear (#3746), in the programs samples/pause-screen is not: a loop of
/// its own over a camera that streams columns only, covered in the middle of a walk and restarted under the page; a
/// page turned and a page opened again at once, with their prints; a scene request made over the page; and a scene no
/// camera streams, with its HUD in the background's last row (#3942).
/// </summary>
[LongRunning]
public sealed class MasterSystemSceneCoverTests
{
    // The frames without a picture the owner accepted (#3705): covering, and uncovering.
    private const int CoverFrames = 4;
    private const int UncoverFrames = 10;

    // Over runner's stage1 (312x40 cells), whose camera streams columns only, a program with its own loop changes a
    // tile on the first screen and walks right 8 pixels a frame; the test has it change a tile on screen and cover its
    // scene in the middle of that walk, when the last step's column and that tile's redraw still wait for the frame
    // wait, uncover it, cover it again, uncover it changing another tile on screen and initializing its camera again
    // in the same step, and at last initialize its camera again under the page.
    private const string OwnLoopProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            u16 targetX = 0;
            u16 cutX = 0;
            u8 cover = 0;
            u8 again = 0;
            Video.Init();
            Scene.Load("stage1.tmx");
            Camera.Init(312, 0, 40);
            bool near = Scene.SetTile(32, 96, "dirt");
            while (true)
            {
                if (cover == 1) { bool cut = Scene.SetTile((i16)cutX, 96, "dirt"); Scene.Cover(); cover = 2; }
                if (cover == 3) { Scene.Uncover(); cover = 4; }
                if (cover == 5) { Scene.Uncover(); bool far = Scene.SetTile((i16)cutX, 96, "dirt"); Camera.Init(312, 0, 40); cover = 4; }
                if (cover == 6) { Scene.Cover(); cover = 2; }
                if (again == 1) { Camera.Init(312, 0, 40); again = 2; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_program_with_its_own_loop_covers_a_scene_in_mid_walk_and_gets_it_back_where_its_camera_stood(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = MasterSystemCameraRestartTests.RunnerStage1WithDirt();
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            OwnLoopProgram, directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = Variables(compiled);
        // Each changed 16x16 cell turns into the dirt of tile (93, 18).
        var tiles = TiledWorld(Path.Combine(directory, "stage1.tmx"), profile);
        var world = MasterSystemCameraRestartTests.WithDirt(tiles, 186, (4, 12));
        var machine = NewMachine(compiled, gameGear);
        var corner = (profile.WindowX, (int)MasterSystemRomBuilder.WindowScrollY(profile));
        var frame = 0;
        var target = 0;

        int CameraX() => MasterSystemSampleObservation.Word(machine, compiled.RamAddress("camera.XLow"));

        void PokeWord(string name, int value)
        {
            machine.Poke(variables[name], (byte)value);
            machine.Poke((ushort)(variables[name] + 1), (byte)(value >> 8));
        }

        // The program changes the tile 64 pixels right of x to dirt at its next cover or uncover: a cell on screen
        // for a camera at x, on both machines.
        void CutAt(int x)
        {
            PokeWord("cutX", x + 64);
            world = MasterSystemCameraRestartTests.WithDirt(world, 186, ((x + 64) / 16 * 2, 12));
        }

        // A frame, with the target 8 pixels on while the program walks.
        void Next(string context, bool walking = true)
        {
            target += walking ? 8 : 0;
            PokeWord("targetX", target);
            var step = Step(machine, QuietLine);
            frame++;
            AssertSafe(step, $"{context}, frame {frame}");
            AssertDisplayComesOnOutsideThePicture(step, $"{context}, frame {frame}");
        }

        bool ShowsPage() => machine.DisplayEnabled && machine.Vram(NameTable, 32 * NameTableRows * 2).All(value => value == 0);

        // Frames until the picture is back, the page or the scene: those without one.
        int Dark(string context, Func<bool> shown, int most, bool walking = true)
        {
            var dark = 0;
            for (var waited = 0; !shown(); waited++)
            {
                Assert.True(waited < most + 4, $"{context}: no picture came back in {most + 4} frames.");
                Next(context, walking);
                dark += machine.DisplayEnabled ? 0 : 1;
            }

            Assert.True(dark >= 1 && dark <= most, $"{context}: {dark} frames had no picture, not 1 to {most}.");
            return dark;
        }

        for (var i = 0; i < 12; i++)
        {
            Next("boot", walking: false);
        }

        for (var i = 0; i < 40; i++)
        {
            Next("the walk");
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"the walk, frame {frame}");
        }

        // The cover, with the camera a step from its target, that step's column not yet written and a tile changed
        // in the same step.
        var before = CameraX();
        Assert.True(before > 200 && before < target, $"The camera is at {before} of {target}: the cover does not come in the middle of a walk.");
        CutAt(before);
        machine.Poke(variables["cover"], 1);
        Dark("the cover", ShowsPage, CoverFrames);
        var held = CameraX();
        Assert.InRange(held - before, 0, 16);
        for (var i = 0; i < 20; i++)
        {
            Next("under the page");
            Assert.True(ShowsPage(), $"under the page, frame {frame}: the screen is not the blank page.");
            Assert.Equal(corner, (machine.VdpRegister(8), machine.VdpRegister(9)));
            Assert.Equal(held, CameraX());
        }

        // The scene comes back where the camera stood, whole, and the camera walks on to its target from there.
        Assert.True(target - held >= 160, "The target did not move under the page, so the run does not show the camera held.");
        machine.Poke(variables["cover"], 3);
        Dark("the uncover", () => machine.DisplayEnabled && !ShowsPage(), UncoverFrames, walking: false);
        Assert.InRange(MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, "the scene back").X - held, 0, 8);
        var previous = CameraX();
        for (var i = 0; i < 40 && CameraX() != target; i++)
        {
            Next("the walk after the page", walking: false);
            var shown = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"the walk after the page, frame {frame}").X;
            Assert.InRange(shown - previous, 0, 8);
            previous = shown;
        }

        Assert.Equal(target, CameraX());

        // An uncover whose step also changes a tile on screen and initializes the camera again: the scene comes back
        // at the camera's start, and the tile's redraw, queued for the camera where it stood, lands nowhere.
        machine.Poke(variables["cover"], 6);
        Dark("the second cover", ShowsPage, CoverFrames, walking: false);
        CutAt(target);
        target = 0;
        machine.Poke(variables["cover"], 5);
        Dark("the uncover with a restart", () => machine.DisplayEnabled && !ShowsPage(), UncoverFrames, walking: false);
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal((0, 0), MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"after the uncover with a restart, frame {frame}"));
            Next("after the uncover with a restart", walking: false);
        }

        // A camera initialized again under the page writes nothing of the scene: the page stays, blank, and the scene
        // comes back at the camera's start with its changed tile.
        machine.Poke(variables["cover"], 6);
        Dark("the third cover", ShowsPage, CoverFrames, walking: false);
        machine.Poke(variables["again"], 1);
        for (var i = 0; i < 12; i++)
        {
            Next("the restart under the page", walking: false);
            Assert.True(ShowsPage(), $"the restart under the page, frame {frame}: the screen is not the blank page.");
        }

        Assert.Equal(2, machine.Peek(variables["again"]));
        machine.Poke(variables["cover"], 3);
        Dark("the last uncover", () => machine.DisplayEnabled && !ShowsPage(), UncoverFrames, walking: false);
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal((0, 0), MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"after the restart, frame {frame}"));
            Next("after the restart", walking: false);
        }

        Assert.Equal(0, machine.ResetCount);
    }

    // The zone of samples/pause-screen under a camera that follows a still walker, and a page with more text than one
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

    // A program with its own loop, whose camera brings in a column and a row in the step that opens a chest: they take the
    // vertical blank's two jobs (MasterSystemVBlankBudget), so the chest's redraw waits, and the page the next step asks
    // for opens on it. The redraw lands before the page clears the name table, and the scene comes back with the chest open.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 11)] // The box starts on the chest's first row, (240 - 136) / 8.
    [InlineData(true, 5)]
    public void A_redraw_the_camera_left_waiting_lands_on_the_scene_and_not_on_the_page(bool gameGear, int rows)
    {
        var run = PageRun.Start(
            $$"""
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Camera.Init(80, 0, 56);
                u8 waits = 0;
                u8 set = 0;
                i16 x = 212;
                i16 y = 132;
                while (true)
                {
                    if (waits == 150) { x = 216; y = 136; set = Scene.SetTile(336, 240, "chest-open") ? 2 : 1; }
                    if (waits == 151) { Scene.Cover(rows: {{rows}}); }
                    if (waits == 170) { Scene.Uncover(); }
                    Camera.SetPosition(x, y);
                    Camera.Apply();
                    Video.WaitVBlank();
                    waits += 1;
                }
            }
            """,
            gameGear);

        // The name-table cell of the chest's first cell, the world's column 42 and row 30, which the page shows too.
        const int Chest = (30 % 28 * 32) + (42 % 32);
        run.FramesUntil("waits", 150, () => { });
        var closed = run.Run.BackgroundCells[Chest];
        run.FramesUntil("waits", 151, () => { });
        Assert.Equal((2, closed), (run.Run.Byte("set"), run.Run.BackgroundCells[Chest]));
        run.FramesUntil("waits", 152 + rows, () => { });
        var first = rows == 0 ? 0 : run.Screen.Rows - rows;
        run.FramesUntil("waits", 170, () => Assert.Equal((true, 0), (run.Run.DisplayOn, run.Screen.PrintedCells(first))));
        run.FramesUntil("waits", 190, () => { });
        Assert.NotEqual(closed, run.Run.BackgroundCells[Chest]);
        Assert.NotEqual(0, run.Run.BackgroundCells[Chest]);
        run.AssertSafe();
    }

    // The game turns the page: it uncovers and covers in the same update, and prints the next page.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Uncovering_and_covering_in_one_update_turns_the_page_without_showing_the_scene(bool gameGear)
    {
        var page = PageRun.Start(
            PageProgramStart + "        if (frame == 40) { Scene.Uncover(); Scene.Cover(); Text.Print(Ui, 0, 6, \"TSRQ\"); }\n" + PageProgramEnd,
            gameGear);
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
        Assert.Equal(4, page.Screen.PrintedCells());
        page.AssertSafe();
    }

    // The game prints a third row and uncovers in the same update, covers again on the next with another row, and
    // uncovers for good later.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_page_opened_again_at_once_shows_blank_first_and_its_dropped_prints_reach_neither_page_nor_scene(bool gameGear)
    {
        var page = PageRun.Start(
            PageProgramStart
            + "        if (frame == 40) { Text.Print(Ui, 0, 9, \"ABCDEFGHIJKLMNOPQRST\"); Scene.Uncover(); }\n"
            + "        if (frame == 41) { Scene.Cover(); Text.Print(Ui, 0, 6, \"TSRQPONMLKJIHGFEDCBA\"); }\n"
            + "        if (frame == 70) { Scene.Uncover(); }\n"
            + PageProgramEnd,
            gameGear);
        page.FramesUntil("game.frame", 15, () => { });
        var scene = page.Screen.Background();
        var first = 0;
        var second = 0;
        var between = 0;

        page.FramesUntil("game.frame", 90, () =>
        {
            if (!page.Run.DisplayOn)
            {
                return;
            }

            if (!page.ShowsPage)
            {
                // The scene, between the pages and after them: as it was, with no print on it.
                Assert.Equal(scene, page.Screen.Background());
                between += page.Run.Byte("game.frame") is > 40 and < 70 ? 1 : 0;
                return;
            }

            var rows = Enumerable.Range(0, page.Screen.Rows).Where(row => page.Printed(row) != 0).ToHashSet();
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

    // A line the scene printed outside the HUD under a camera that streams (#3950): it comes back with the scene where
    // the camera left it, and the page's text over its cells does not. When the camera walks left to the scene's first
    // column meanwhile, or up to its first row, its columns or its rows take the name-table cells of the line, which
    // then is not on the screen before the cover and does not come back after it.
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "if (walker.x > 12) { walker.x -= 6; }")]
    [InlineData(true, "if (walker.x > 12) { walker.x -= 6; }")]
    [InlineData(false, "if (walker.y > 12) { walker.y -= 6; }")]
    [InlineData(true, "if (walker.y > 12) { walker.y -= 6; }")]
    public void A_line_printed_over_a_scene_the_camera_streams_comes_back_unless_the_camera_wrote_over_it(bool gameGear, string walk)
    {
        var page = PageRun.Start(SceneCoverPrintScenario.Source(walk), gameGear);
        SceneCoverPrintScenario.AssertLineComesBackUnlessOverwritten(
            walk,
            page.FramesUntil,
            () => page.Run.DisplayOn,
            () => page.ShowsPage,
            () => [.. page.Run.BackgroundCells.Skip((2 * 32) + 4).Take(4)],
            page.Screen.Background,
            page.AssertSafe);
    }

    // Under Game.Run the page takes the prints from the cover and shows a frame later. The camera stands from the
    // cover: a step it took in between would bring an edge in while the kept cells are the page's, not those the
    // edge forgets the scene's prints in (#3971).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Under_Game_Run_a_walking_camera_stands_from_the_cover_a_frame_before_the_page_shows(bool gameGear)
    {
        var page = PageRun.Start(
            SceneCoverPrintScenario.Program
                .Replace("WALK", "if (walker.x > 12) { walker.x -= 6; }", StringComparison.Ordinal)
                .Replace("frame == 200", "frame == 40", StringComparison.Ordinal),
            gameGear);
        var seen = new Dictionary<int, int>();
        var cameraX = MasterSystemUnderTest.SymbolAddress(page.Run, "camera.XLow");
        page.FramesUntil("game.frame", 45, () => seen[page.Run.Byte("game.frame")] = page.Run.ByteAt(cameraX) | (page.Run.ByteAt(cameraX + 1) << 8));

        Assert.NotEqual(seen[39], seen[40]); // the camera walks until the update that covers, whose step the frame shows
        Assert.Equal(seen[40], seen[41]);
        Assert.Equal(seen[40], seen[44]);
        Assert.True(page.ShowsPage);
        page.AssertSafe();
    }

    // Over runner's stage1, whose camera streams columns only, a program with its own loop prints a line over the
    // scene from its loop, at run time, initializes its camera again, and covers the scene with a page that prints
    // over the line's cells.
    private const string RestartedPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            u16 targetX = 0;
            u8 cover = 0;
            u8 again = 0;
            u8 sign = 0;
            Video.Init();
            Scene.Load("stage1.tmx");
            Camera.Init(312, 0, 40);
            while (true)
            {
                if (sign == 1) { Text.Print(Ui, 4, 2, "SIGN"); sign = 2; }
                if (again == 1) { Camera.Init(312, 0, 40); again = 2; }
                if (cover == 1) { Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); cover = 2; }
                if (cover == 3) { Scene.Uncover(); cover = 4; }
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // The scene's line is the scene's, as its changed cells are (#3971): a camera initialized again writes the boot's
    // name table and then the line, and an uncover writes the camera's columns and then the line.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_line_the_scene_printed_stays_through_a_camera_restart_and_a_cover(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = MasterSystemCameraRestartTests.RunnerStage1WithDirt();
        File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            RestartedPrintProgram, directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);

        // The name-table cells of the screen's third row from its third column, the line's and the page's.
        int[] Cells() => [.. machine.Vram((ushort)(NameTable + (((2 * 32) + 2) * 2)), 8 * 2).Where((_, index) => index % 2 == 0).Select(tile => (int)tile)];

        void Frames(int count, string context)
        {
            for (var frame = 0; frame < count; frame++)
            {
                AssertSafe(Step(machine, QuietLine), $"{context}, frame {frame}");
            }
        }

        Frames(12, "boot");
        var scene = Cells();
        machine.Poke(variables["sign"], 1);
        Frames(4, "the print");
        var line = Cells();
        Assert.Equal((scene[0], scene[1], scene[6], scene[7]), (line[0], line[1], line[6], line[7]));
        Assert.Equal(4, line.Skip(2).Take(4).Distinct().Count()); // S, I, G and N

        machine.Poke(variables["again"], 1);
        Frames(12, "the restart");
        Assert.Equal(2, machine.Peek(variables["again"]));
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(line, Cells());

        machine.Poke(variables["cover"], 1);
        Frames(20, "the cover");
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(6, Cells().Take(6).Distinct().Count()); // P, A, U, S, E and D
        Assert.Equal(0, Cells()[6]);

        machine.Poke(variables["cover"], 3);
        Frames(20, "the uncover");
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(line, Cells());
        Assert.Equal(0, machine.ResetCount);
    }

    // A print at a column and a row that are not constants keeps every cell of the screen, and the Master System's 768
    // leave no room for the scene's to wait apart from the page's: the build warns RS2006 when a run-time print outside
    // the HUD can run over the uncovered scene, and does not when every such print is made on a cover (#4059). The Game
    // Gear's 360 cells leave room for the copy either way.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_program_whose_prints_keep_too_many_cells_for_the_scenes_to_wait_is_told_they_do_not_come_back(bool gameGear, bool coveredOnly)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = MasterSystemCameraRestartTests.RunnerStage1WithDirt();
        File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        var source = coveredOnly
            ? RestartedPrintProgram
                .Replace("if (sign == 1) { Text.Print(Ui, 4, 2, \"SIGN\"); sign = 2; }", "", StringComparison.Ordinal)
                .Replace("Text.Print(Ui, 2, 2, \"PAUSED\");", "Text.Print(Ui, cover, again, \"PAUSED\");", StringComparison.Ordinal)
            : RestartedPrintProgram.Replace("Text.Print(Ui, 4, 2, \"SIGN\");", "Text.Print(Ui, cover, again, \"SIGN\");", StringComparison.Ordinal);
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

        var lost = Portable2DMasterSystemTilemapWrites.ScenePrintsLost(profile.DisplayName, 768, 768);
        Assert.Equal(!gameGear && !coveredOnly ? 1 : 0, compiled.Warnings.Count(warning => warning.Message == lost));
        Assert.DoesNotContain(compiled.Warnings, warning => (gameGear || coveredOnly) && warning.Message.Contains("does not come back", StringComparison.Ordinal));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scene_request_closes_the_page_and_the_new_scene_shows_as_one_requested_over_no_page(bool gameGear)
    {
        var covered = PageRun.Start(RequestProgram.Replace("COVERS", "true", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var plain = PageRun.Start(RequestProgram.Replace("COVERS", "false", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var pages = 0;
        var left = false;
        var shown = 0;
        covered.FramesUntil("game.frame", 15, () => { });
        plain.FramesUntil("game.frame", 15, () => { });
        var field = covered.Screen.Background();

        covered.FramesUntil("game.frame", 80, () =>
        {
            // Once the request has closed the page, no frame shows it again, the new scene's first included, and none
            // shows the field, whose name table the page took.
            var page = covered.ShowsPage;
            pages += page ? 1 : 0;
            Assert.False(covered.Run.DisplayOn && covered.Run.Byte("game.frame") > 22 && covered.Screen.Background() == field, "The field shows again after the page covered it.");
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
        Assert.Equal(plain.Screen.Background(), covered.Screen.Background());
        Assert.True(covered.Screen.PrintedCells() > 100, "The tower leaves most of the screen blank, so it cannot be told from a page.");
        covered.AssertSafe();
    }

    // A program with its own loop covers the field and begins the tower's activation over the page, which it advances a
    // call a frame from six frame waits later, as one that fades out first does; COVERS says whether it covers at all.
    private const string OwnRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("assets/maps/field.tmj");
        SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            Video.Init();
            u8 waits = 0;
            u8 covered = 0;
            u8 loaded = 0;
            bool loading = false;
            Scene.BeginActivate(Field);
            while (!Scene.AdvanceActivation()) { }
            while (true)
            {
                Camera.SetPosition(36, 60);
                Camera.Apply();
                Video.WaitVBlank();
                waits += 1;
                if (loading && waits >= 36 && Scene.AdvanceActivation()) { loading = false; loaded = 1; }
                if (waits == 20 && COVERS) { Scene.Cover(); }
                if (waits == 30)
                {
                    Scene.BeginActivate(Tower);
                    covered = Scene.IsCovered() ? 2 : 1;
                    loading = true;
                }
            }
        }
        """;

    // The frame waits between the request and the activation's first transfer leave the page on screen: the field,
    // whose name table the page took, is not written again for a scene that is about to go.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scene_request_of_a_program_with_its_own_loop_closes_the_page_without_showing_the_scene_it_leaves(bool gameGear)
    {
        var covered = PageRun.Start(OwnRequestProgram.Replace("COVERS", "true", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var plain = PageRun.Start(OwnRequestProgram.Replace("COVERS", "false", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        covered.FramesUntil("waits", 15, () => { });
        var field = covered.Screen.Background();
        var pages = 0;
        var afterLoad = new List<bool>();

        covered.FramesUntil("waits", 90, () =>
        {
            pages += covered.ShowsPage ? 1 : 0;
            Assert.False(covered.Run.DisplayOn && covered.Run.Byte("waits") > 24 && covered.Run.Byte("loaded") == 0 && covered.Screen.Background() == field, "The field shows again after the page covered it.");
            if (covered.Run.Byte("loaded") == 1 && covered.Run.DisplayOn)
            {
                afterLoad.Add(covered.ShowsPage);
            }
        });
        plain.FramesUntil("waits", 90, () => { });

        Assert.InRange(pages, 12, 18);
        Assert.Equal(1, covered.Run.Byte("covered"));
        Assert.NotEmpty(afterLoad);
        Assert.DoesNotContain(true, afterLoad);
        Assert.Equal(plain.Screen.Background(), covered.Screen.Background());
        covered.AssertSafe();
    }

    // A game over a scene that fits both screens, which no camera streams (#3942): the hall of samples/top-down-rooms,
    // with a HUD row. It changes cells, four in one column and one at the world's first column whose lower half the Game
    // Gear's HUD row hides, and collects the gem, covers the hall with a page that names a cell above the HUD, printing
    // the HUD in the same update, and uncovers it. CHANGE asks for another scene first, which then holds the gem at the
    // same cell.
    private const string FixedSceneProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Hall = Scene.Load("hall.tmj");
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
            u8 second;
            u8 third;
            u8 fourth;
            u8 low;
            Walker walker;

            void Start() { Hud.Print(Ui, 0, 0, "GEMS 00"); FOLLOW }

            void Update()
            {
                frame += 1;
                if (frame == 5) { CHANGE }
                if (frame == 27 SETTLED) { EARLY }
                if (frame == 30 SETTLED)
                {
                    set = Scene.SetTile(32, 48, "chest-open") ? 2 : 1;
                    took = Scene.Collect(96, 80, 16, 16, TileKind.Gem) + 1;
                }
                if (frame == 31 SETTLED) { second = Scene.SetTile(32, 64, "chest-open") ? 2 : 1; }
                if (frame == 32 SETTLED) { third = Scene.SetTile(32, 80, "chest-open") ? 2 : 1; }
                if (frame == 33 SETTLED)
                {
                    fourth = Scene.SetTile(32, 96, "chest-open") ? 2 : 1;
                    Hud.Print(Ui, 0, 0, "GEMS 01");
                }
                if (frame == 34 SETTLED) { low = Scene.SetTile(0, 128, "chest-open") ? 2 : 1; }
                if (frame == 40 SETTLED) { PRINT }
                if (frame == 50) { Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); Hud.Print(Ui, 0, 0, "GEMS 02"); Hud.Print(Ui, Viewport.Width / 8 - 1, 0, "!"); }
                if (frame == 80) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // FOLLOWS: a follow over the hall, whose camera streams nothing on the Master System and whose image shows the hall
    // from the camera's start left of it, so its columns are not the name table's (#3604). (On the Game Gear, under a
    // HUD row, it streams rows, the page of #3746.)
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void A_scene_no_camera_streams_comes_back_as_it_was_and_its_HUD_row_shows_throughout(bool gameGear, bool changesScene, bool follows) =>
        AssertFixedSceneComesBack(gameGear, changesScene, follows, prints: false);

    // PRINT: the scene prints a line over itself outside the HUD before the cover, in cells the page's print then
    // takes (#3950): it comes back with the scene, and none of the page's text does. EARLY: it also prints over the
    // cell it then changes and over the gem it then collects, whose redraws take those cells: the changed and the
    // collected cells come back, not the prints under them.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_line_the_scene_printed_outside_the_HUD_comes_back_with_it_and_the_pages_text_does_not(bool gameGear, bool changesScene) =>
        AssertFixedSceneComesBack(gameGear, changesScene, follows: false, prints: true);

    private static void AssertFixedSceneComesBack(bool gameGear, bool changesScene, bool follows, bool prints)
    {
        // The screen cells of the cell the program changes and of the gem it collects: the Master System centres the hall.
        var (chest, gem) = gameGear ? ((Column: 4, Row: 6), (Column: 12, Row: 10)) : ((Column: 10, Row: 9), (Column: 18, Row: 13));
        var directory = Directory.CreateTempSubdirectory("retrosharp-fixed-cover-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            WriteCellar(directory);
            var page = PageRun.Start(
                FixedSceneProgram
                    .Replace("SCENES", changesScene ? "SceneAsset Cellar = Scene.Load(\"cellar.tmj\");" : "", StringComparison.Ordinal)
                    .Replace("CHANGE", changesScene ? "Scene.Activate(Cellar);" : "", StringComparison.Ordinal)
                    .Replace("SETTLED", changesScene ? "&& !Scene.IsActivating()" : "", StringComparison.Ordinal)
                    .Replace("FOLLOW", follows ? "walker.x = 80; walker.y = 72; Camera.Follow(walker);" : "", StringComparison.Ordinal)
                    .Replace("PRINT", prints ? "Text.Print(Ui, 3, 2, \"SIGN\");" : "", StringComparison.Ordinal)
                    .Replace("EARLY", prints ? $"Text.Print(Ui, {chest.Column}, {chest.Row}, \"AB\"); Text.Print(Ui, {gem.Column}, {gem.Row}, \"CD\");" : "", StringComparison.Ordinal),
                gameGear,
                directory);
            AssertComesBack(page, follows, changesScene, prints, chest, gem);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertComesBack(PageRun page, bool shownRight, bool changesScene, bool prints, (int Column, int Row) chest, (int Column, int Row) gem)
    {
        var screen = page.Screen;
        var hudRow = screen.Rows - 1;
        int[] Hud() => screen.Row(hudRow);

        // The page: the rows above the HUD's blank, but for the cells its print names.
        bool ShowsPage() => Enumerable.Range(0, hudRow).All(row => screen.Row(row).Where((_, column) => row != 2 || column is < 2 or > 7).All(cell => cell == 0));

        string Scene() => string.Join(',', Enumerable.Range(0, hudRow).SelectMany(screen.Row));

        page.FramesUntil("game.frame", 3, () => { });
        var first = Scene();
        page.FramesUntil("game.frame", 25, () => { });
        var untouched = Scene();
        Assert.True(changesScene != (first == untouched), "The scene shown before the frames' changes is not the one the program asked for.");

        // The cells of the cell the program changes and of the gem it collects, which its early prints write first.
        int[] Taken() => [.. screen.Cells(chest.Column, chest.Row, 2), .. screen.Cells(gem.Column, gem.Row, 2)];
        var plain = Taken();
        page.FramesUntil("game.frame", 29, () => { });
        var printedEarly = Taken();
        Assert.Equal(prints ? 4 : 0, printedEarly.Zip(plain).Count(cell => cell.First != cell.Second));
        page.FramesUntil("game.frame", 40, () => { });
        Assert.True(!prints || Taken().Zip(printedEarly).All(cell => cell.First != cell.Second), "The redraws of the changed cell and of the collected gem do not take the cells the early prints wrote, so the run does not show a print under a redraw.");
        Assert.Equal(2, page.Run.Byte("game.set"));
        Assert.Equal(2, page.Run.Byte("game.took"));
        // Fixed scenes redraw by rows, so all four changes in the column take and come back with the scene.
        Assert.Equal((2, 2, 2), (page.Run.Byte("game.second"), page.Run.Byte("game.third"), page.Run.Byte("game.fourth")));
        Assert.Equal(2, page.Run.Byte("game.low"));
        Assert.NotEqual(untouched, Scene()); // the changed and the collected cells show before the cover
        Assert.True(!shownRight || screen.Row(1)[0] == 0, "The hall shows from the screen's first column, so the run does not show a name table whose columns are not the scene's.");
        var hud = Hud();
        Assert.True(hud.Count(cell => cell != 0) >= 6, "The HUD's row shows no text, so the run does not show it kept.");
        var before = string.Empty;
        var unprinted = screen.Cells(2, 2, 6);
        page.FramesUntil("game.frame", 49, () => before = page.Run.DisplayOn ? Scene() : before);
        var sign = screen.Cells(2, 2, 6);
        Assert.Equal(prints ? 4 : 0, sign.Zip(unprinted).Skip(1).Take(4).Count(cell => cell.First != cell.Second));
        Assert.Equal((unprinted[0], unprinted[5]), (sign[0], sign[5])); // the cells beside the line keep the scene's tiles
        Assert.True(screen.PrintedCells() > 200, "The scene leaves most of the screen blank, so it cannot be told from a page.");

        // Every frame with a picture shows the HUD's row, as it was until the HUD's print made with the cover shows,
        // from the next picture on, the scene's last one before the page: a HUD print never waits for the page, its
        // last cell, past where the feed's cursor stands, no more than its first (#4730). The
        // scene shows until the page does, then the page, with its print whole from some frame on, then the scene again
        // as the last frame before the cover showed it.
        var dark = new[] { 0, 0 };
        var pages = 0;
        var printed = 0;
        var back = false;
        int[]? covered = null;
        var early = 0;
        page.FramesUntil("game.frame", 110, () =>
        {
            if (!page.Run.DisplayOn)
            {
                dark[pages == 0 ? 0 : 1] += back ? 0 : 1;
                return;
            }

            var shown = Hud();
            if (shown.SequenceEqual(hud))
            {
                Assert.Null(covered);
            }
            else
            {
                covered ??= shown;
                Assert.Equal(covered, shown);
            }

            if (!back && ShowsPage())
            {
                Assert.NotNull(covered);
                pages++;
                printed = Math.Max(printed, screen.Cells(2, 2, 6).Count(cell => cell != 0));
                // Once the page's print shows whole, none of its cells shows the scene's line.
                Assert.True(printed < 6 || !prints || screen.Cells(3, 2, 4).Zip(sign.Skip(1)).All(cell => cell.First != cell.Second),
                    "The page shows a cell of the line the scene printed.");
                return;
            }

            // The scene: still the last picture before the cover, or back as it.
            Assert.Equal(before, Scene());
            early += pages == 0 && covered is not null ? 1 : 0;
            back = pages != 0;
        });

        Assert.True(pages > 20, $"The page showed on {pages} frames, so the run does not cover the scene.");
        Assert.Equal(6, printed);
        Assert.True(early > 0, "No picture of the scene showed the HUD's print made with the cover: it waited for the page.");
        Assert.True(back, "The scene did not come back after the uncover.");
        Assert.InRange(dark[0], 1, CoverFrames);
        Assert.InRange(dark[1], 1, UncoverFrames);
        page.AssertSafe();
    }

    // The hall with a wall across its middle, so a picture of the hall is not one of it, and the gem where the hall has it.
    private static void WriteCellar(string directory)
    {
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "hall.tmj")))!;
        var scene = map["layers"]!.AsArray().Single(layer => (string?)layer!["name"] == "scene")!;
        var width = (int)scene["width"]!;
        for (var row = 1; row < 4; row++)
        {
            scene["data"]![(row * width) + 4] = 2;
        }

        File.WriteAllText(Path.Combine(directory, "cellar.tmj"), map.ToJsonString());
    }

    // A fixed scene that draws a sprite asset's tile in the background (SetupWritesSpriteTilesAsBackground) keeps the
    // sprite-palette attribute bit ($0800) when Scene.Uncover() writes the scene again (#3996).
    [Fact]
    public void A_fixed_scene_with_sprite_tiles_drawn_as_background_keeps_their_sprite_palette_and_its_run_time_glyphs_the_background_one_after_uncover()
    {
        // A sprite tile drawn as background shows the sprite palette, and a glyph printed at run time the background
        // palette (#4066), before a cover and after the uncover.
        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Icon = Sprite.Asset("../shared/emberwick/assets/sprites/hero.png", 16, 16);
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            struct Probe : IGame
            {
                u8 frame;

                void Start()
                {
                    Tilemap.Set(4, 4, 6);
                    Text.Print(Ui, 8, 8, $"{frame}");
                }

                void Update()
                {
                    if (frame < 120) { frame += 1; }
                    if (frame == 15) { Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); }
                    if (frame == 40) { Scene.Uncover(); }
                }

                void Draw() { }
            }

            void Main()
            {
                Probe game;
                Game.Run(ref game);
            }
            """;
        var page = PageRun.Start(source, gameGear: false, directory: "samples/pause-screen");
        page.FramesUntil("game.frame", 14, () => { });
        var before = page.Screen.Cells(4, 4, 1)[0];
        var glyph = page.Screen.Cells(8, 8, 1)[0];
        Assert.Equal(6 | 0x0800, before);
        Assert.InRange(glyph, 7, 0xFF);

        page.FramesUntil("game.frame", 60, () => { });
        Assert.True(page.Run.DisplayOn, "Scene did not come back after uncover.");
        Assert.Equal(before, page.Screen.Cells(4, 4, 1)[0]);
        Assert.Equal(glyph, page.Screen.Cells(8, 8, 1)[0]);
        page.AssertSafe();
    }

    // Without an uncovered playfield print, column scrolls, row scrolls, cover/uncover transitions, and closing a band
    // skip scanning kept playfield cells, even after Hud.Print and after printing on a cover page (#4788). Once an
    // uncovered playfield print runs, those paths do their full work; activating another scene clears that state again.
    [Fact]
    public void Idle_scrolling_and_row_staging_skip_scene_print_scans_until_an_uncovered_playfield_print_is_made()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 mark = 0;
                u8 done = 0;
                u8 step = 0;
                Video.Init();
                while (true)
                {
                    step += 1;
                    // Walk camera to (16, 16) in 8-pixel steps.
                    if (step >= 1 && step <= 3) { Camera.SetPosition(16, 16); Camera.Apply(); }
                    if (step == 4) { Hud.Print(Ui, 1, 0, "HP"); }

                    // Idle column scroll (16 -> 15 crosses left edge) and idle row scroll (16 -> 15 steps TopSlot to row 1).
                    if (step == 5)
                    {
                        mark = 1;
                        Camera.SetPosition(15, 16);
                        Camera.Apply();
                        mark = 2;
                    }
                    if (step == 6)
                    {
                        mark = 3;
                        Camera.SetPosition(15, 15);
                        Camera.Apply();
                        mark = 4;
                    }

                    // Walk to (16, 0) so a 2-row box covers name-table rows 21 and 22, both kept above the HUD.
                    if (step >= 7 && step <= 10) { Camera.SetPosition(16, 0); Camera.Apply(); }

                    // Idle cover, page print (must NOT activate scene prints), and idle uncover + row stage.
                    if (step == 11)
                    {
                        mark = 5;
                        Scene.Cover(rows: 2);
                        mark = 6;
                        Text.Print(Ui, 1, 21, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 1, 22, "ABCDEFGHIJKLMNOPQRST");
                    }
                    if (step == 15)
                    {
                        mark = 7;
                        Scene.Uncover();
                        mark = 8;
                    }
                    if (step == 16) { mark = 9; }

                    // After HUD print and cover/uncover, walk back to (16, 16) and scroll again: still idle fast-exit.
                    if (step == 18) { Hud.Print(Ui, 1, 0, "OK"); }
                    if (step >= 19 && step <= 22) { Camera.SetPosition(16, 16); Camera.Apply(); }
                    if (step == 23)
                    {
                        mark = 10;
                        Camera.SetPosition(15, 16);
                        Camera.Apply();
                        mark = 11;
                    }
                    if (step == 24)
                    {
                        mark = 12;
                        Camera.SetPosition(15, 15);
                        Camera.Apply();
                        mark = 13;
                    }

                    // Now make uncovered playfield prints so every path runs its active scan.
                    if (step == 25)
                    {
                        Text.Print(Ui, 1, 1, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 1, 2, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 1, 3, "ABCDEFGHIJKLMNOPQRST");
                    }
                    if (step >= 28 && step <= 30) { Camera.SetPosition(16, 16); Camera.Apply(); }
                    if (step == 31)
                    {
                        mark = 14;
                        Camera.SetPosition(15, 16);
                        Camera.Apply();
                        mark = 15;
                    }
                    if (step == 32)
                    {
                        mark = 16;
                        Camera.SetPosition(15, 15);
                        Camera.Apply();
                        mark = 17;
                    }
                    if (step >= 33 && step <= 36) { Camera.SetPosition(16, 0); Camera.Apply(); }
                    if (step == 37)
                    {
                        mark = 18;
                        Scene.Cover(rows: 2);
                        mark = 19;
                    }
                    if (step == 41)
                    {
                        mark = 20;
                        Scene.Uncover();
                        mark = 21;
                    }
                    if (step == 42) { mark = 22; }
                    if (step == 44) { done = 1; }
                    Video.WaitVBlank();
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/pause-screen"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: MasterSystemProfile.MasterSystem);
        var variables = Variables(compiled);
        var doneAddress = variables["done"];
        var markAddress = variables["mark"];
        var machine = NewMachine(compiled, gameGear: false);
        machine.TraceWritesTo([doneAddress, markAddress, Layout.Interrupts.FramePending]);

        var marks = new Dictionary<int, long>();
        long? idlePatchCycles = null;
        long? activePatchCycles = null;
        var waitingForFramePendingAfter = 0;
        var finished = false;
        for (var frame = 0; frame < 60 && !finished; frame++)
        {
            machine.RunFrame();
            foreach (var write in machine.LastFrameTracedWrites)
            {
                if (write.Address == markAddress)
                {
                    marks[write.Value] = (long)write.Cycle;
                    if (write.Value is 9 or 22)
                    {
                        waitingForFramePendingAfter = write.Value;
                    }
                }
                else if (write.Address == Layout.Interrupts.FramePending && write.Value == 0 && waitingForFramePendingAfter != 0)
                {
                    var elapsed = (long)write.Cycle - marks[waitingForFramePendingAfter];
                    if (waitingForFramePendingAfter == 9)
                    {
                        idlePatchCycles = elapsed;
                    }
                    else
                    {
                        activePatchCycles = elapsed;
                    }

                    waitingForFramePendingAfter = 0;
                }
                else if (write.Address == doneAddress && write.Value == 1)
                {
                    finished = true;
                }
            }
        }

        Assert.True(finished, "The idle-vs-active probe program did not finish within 60 frames.");
        Assert.NotNull(idlePatchCycles);
        Assert.NotNull(activePatchCycles);

        var idleCol = marks[2] - marks[1];
        var idleRow = marks[4] - marks[3];
        var idleCover = marks[6] - marks[5];
        var idleUncover = marks[8] - marks[7];
        var postCoverIdleCol = marks[11] - marks[10];
        var postCoverIdleRow = marks[13] - marks[12];
        var activeCol = marks[15] - marks[14];
        var activeRow = marks[17] - marks[16];
        var activeCover = marks[19] - marks[18];
        var activeUncover = marks[21] - marks[20];

        Assert.True(idleCol + 800 < activeCol, $"Idle column scroll ({idleCol} T) did not skip text_forget_column vs active ({activeCol} T).");
        Assert.True(postCoverIdleCol + 800 < activeCol, $"Post-cover idle column scroll ({postCoverIdleCol} T) did not stay skipped vs active ({activeCol} T).");
        Assert.True(idleRow + 300 < activeRow, $"Idle row scroll ({idleRow} T) did not skip text_forget_row vs active ({activeRow} T).");
        Assert.True(postCoverIdleRow + 300 < activeRow, $"Post-cover idle row scroll ({postCoverIdleRow} T) did not stay skipped vs active ({activeRow} T).");
        Assert.True(idleCover + 1000 < activeCover, $"Idle Scene.Cover ({idleCover} T) did not skip saving playfield cells vs active ({activeCover} T).");
        Assert.True(idleUncover + 1000 < activeUncover, $"Idle Scene.Uncover ({idleUncover} T) did not skip restoring saved cells vs active ({activeUncover} T).");
        Assert.True(idlePatchCycles.Value + 400 < activePatchCycles.Value, $"Idle row staging ({idlePatchCycles.Value} T) did not skip text_patch_row vs active ({activePatchCycles.Value} T).");
        Assert.Equal(0, machine.ResetCount);
    }

    // A print made on a cover page while no scene print is active is cleared on uncover: if the scene later prints
    // elsewhere and covers/uncovers again, only the scene's own print returns, never the earlier page print (#4788).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_page_print_dropped_without_scene_prints_does_not_return_after_a_later_scene_print(bool gameGear)
    {
        var source = SceneCoverPrintScenario.Program
            .Replace("if (frame == 10) { Text.Print(Ui, 4, 2, \"SIGN\"); }", "if (frame == 10) { Scene.Cover(); Text.Print(Ui, 2, 2, \"PAUSED\"); }", StringComparison.Ordinal)
            .Replace("if (frame > 12 && frame < 60) { WALK }", "if (frame == 40) { Scene.Uncover(); }\n        if (frame == 70) { Text.Print(Ui, 2, 6, \"SIGN\"); }", StringComparison.Ordinal)
            .Replace("if (frame == 200) { Scene.Cover(); Text.Print(Ui, 2, 2, \"PAUSED\"); }", "if (frame == 100) { Scene.Cover(); }", StringComparison.Ordinal)
            .Replace("if (frame == 230) { Scene.Uncover(); }", "if (frame == 130) { Scene.Uncover(); }", StringComparison.Ordinal);

        var page = PageRun.Start(source, gameGear);
        page.FramesUntil("game.frame", 9, () => { });
        int[] PageLine() => [.. page.Run.BackgroundCells.Skip((2 * 32) + 2).Take(6)];
        int[] SceneLine() => [.. page.Run.BackgroundCells.Skip((6 * 32) + 2).Take(4)];
        var originalPageCells = PageLine();
        var originalSceneCells = SceneLine();

        page.FramesUntil("game.frame", 95, () => { });
        var sign = SceneLine();
        Assert.True(sign.Zip(originalSceneCells).All(cell => cell.First != cell.Second), "The scene's later print did not show before the second cover.");
        Assert.Equal(originalPageCells, PageLine());

        page.FramesUntil("game.frame", 160, () => { });
        Assert.True(page.Run.DisplayOn && !page.ShowsPage, "The scene did not return after the second uncover.");
        Assert.Equal(sign, SceneLine());
        Assert.Equal(originalPageCells, PageLine());
        page.AssertSafe();
    }

    // Activating another scene discards active playfield prints (including any saved copy from a prior cover), so the
    // previous scene's print never returns on a cover/uncover in the new scene and idle scrolling is restored (#4788).
    [Fact]
    public void Activating_another_scene_clears_active_scene_prints_and_restores_idle_scrolling()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("assets/maps/field.tmj");
            SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 mark = 0;
                u8 phase = 0;
                u8 done = 0;
                u8 step = 0;
                Video.Init();
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { }
                while (true)
                {
                    step += 1;
                    if (step >= 1 && step <= 3) { Camera.SetPosition(16, 16); Camera.Apply(); }
                    // Print on Field, cover and uncover so Saved holds "SIGN", then measure an active column scroll.
                    if (step == 4)
                    {
                        Text.Print(Ui, 4, 2, "SIGN");
                        Text.Print(Ui, 4, 18, "MARK");
                    }
                    if (step == 6) { Scene.Cover(); }
                    if (step == 12) { Scene.Uncover(); }
                    if (step == 18)
                    {
                        mark = 1;
                        Camera.SetPosition(15, 16);
                        Camera.Apply();
                        mark = 2;
                    }
                    // Activate Tower: EmitDiscard must clear active scene prints and restore idle fast-exit.
                    if (step == 19)
                    {
                        Scene.BeginActivate(Tower);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    }
                    if (step >= 20 && step <= 22) { Camera.SetPosition(16, 16); Camera.Apply(); }
                    if (step == 23) { phase = 1; }
                    if (step == 24)
                    {
                        mark = 3;
                        Camera.SetPosition(15, 16);
                        Camera.Apply();
                        mark = 4;
                    }
                    // Cover and uncover in Tower: Field's saved "SIGN" must not ghost onto Tower.
                    if (step == 25) { Scene.Cover(); }
                    if (step == 31) { Scene.Uncover(); }
                    if (step == 37) { phase = 2; done = 1; }
                    Video.WaitVBlank();
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/top-down-rooms"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: MasterSystemProfile.MasterSystem);
        var variables = Variables(compiled);
        var doneAddress = variables["done"];
        var markAddress = variables["mark"];
        var phaseAddress = variables["phase"];
        var machine = NewMachine(compiled, gameGear: false);
        machine.TraceWritesTo([doneAddress, markAddress]);

        int[] TowerSignCells() => [.. machine.Vram((ushort)(NameTable + (((2 * 32) + 4) * 2)), 4 * 2).Where((_, index) => index % 2 == 0).Select(tile => (int)tile)];

        var marks = new Dictionary<int, long>();
        int[]? towerBeforeCover = null;
        var finished = false;
        for (var frame = 0; frame < 120 && !finished; frame++)
        {
            machine.RunFrame();
            foreach (var write in machine.LastFrameTracedWrites)
            {
                if (write.Address == markAddress)
                {
                    marks[write.Value] = (long)write.Cycle;
                }
                else if (write.Address == doneAddress && write.Value == 1)
                {
                    finished = true;
                }
            }

            if (towerBeforeCover is null && machine.Peek(phaseAddress) == 1)
            {
                towerBeforeCover = TowerSignCells();
            }
        }

        Assert.True(finished, "The scene-switch discard probe did not finish within 120 frames.");
        Assert.NotNull(towerBeforeCover);
        Assert.Equal(towerBeforeCover, TowerSignCells());
        var activeCol = marks[2] - marks[1];
        var afterSwitchCol = marks[4] - marks[3];
        Assert.True(afterSwitchCol + 1000 < activeCol, $"Column scroll after Scene.Activate ({afterSwitchCol} T) did not restore idle fast-exit vs active ({activeCol} T).");
        Assert.Equal(0, machine.ResetCount);
    }

    // Over a fixed scene whose HUD sits in the background's last rows (HasHudRange), Hud.Print does not activate scene
    // print saving/restoring, while an uncovered playfield Text.Print does and returns after uncover (#4788).
    [Fact]
    public void Background_row_hud_prints_do_not_activate_scene_print_saving()
    {
        const string source = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 mark = 0;
                u8 done = 0;
                u8 step = 0;
                Video.Init();
                Scene.Load("../top-down-rooms/assets/maps/hall.tmj");
                while (true)
                {
                    step += 1;
                    if (step == 2) { Hud.Print(Ui, 1, 0, "HP 3"); }
                    if (step == 5)
                    {
                        mark = 1;
                        Scene.Cover();
                        mark = 2;
                        Text.Print(Ui, 1, 2, "ABCDEFGHIJKLMNOPQRST");
                        Text.Print(Ui, 1, 4, "ABCDEFGHIJKLMNOPQRST");
                    }
                    if (step == 12) { Scene.Uncover(); }
                    if (step == 20) { Text.Print(Ui, 4, 2, "SIGN"); }
                    if (step == 24)
                    {
                        mark = 3;
                        Scene.Cover();
                        mark = 4;
                    }
                    if (step == 30) { Scene.Uncover(); }
                    if (step == 38) { done = 1; }
                    Video.WaitVBlank();
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/pause-screen"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: MasterSystemProfile.MasterSystem);
        var run = MasterSystemCodegenRun.Run(compiled, maxFrames: 60);

        var idleCover = run.SpanCycles(1);
        var activeCover = run.SpanCycles(3);
        Assert.True(idleCover + 500 < activeCover, $"Fixed-scene Hud.Print triggered scene-print saving: idle cover ({idleCover} T) vs active ({activeCover} T).");
        var sign = Enumerable.Range(0, 4).Select(i => (int)run.Machine.Vram((ushort)(NameTable + (((2 * 32) + 4 + i) * 2)), 2)[0]).ToArray();
        Assert.Equal(4, sign.Distinct().Count());
        Assert.DoesNotContain(0, sign);
        Assert.Equal(0, run.Machine.ResetCount);
    }

    // A program of these tests, run a frame at a time and read by its counter.
    internal sealed class PageRun
    {
        private int frames;

        private PageRun(ProgramRun run, MasterSystemUnderTest target, MasterSystemProfile profile)
        {
            Run = run;
            Screen = new MasterSystemScreen(run, target, profile);
        }

        public ProgramRun Run { get; }

        public MasterSystemScreen Screen { get; }

        // A picture that is blank but for at most the two rows of text these pages hold.
        public bool ShowsPage => Run.DisplayOn && Screen.PrintedCells() <= 40;

        public static PageRun Start(string source, bool gameGear, string directory = "samples/pause-screen")
        {
            var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
            return new PageRun(
                target.Run(source, TestRepository.Directory(directory)),
                target,
                gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        }

        // The cells of a screen row that show a tile.
        public int Printed(int row) => Screen.Row(row).Count(cell => cell != 0);

        // Runs frame by frame until the program's counter reaches `last`, with `each` after every frame.
        public void FramesUntil(string counter, int last, Action each)
        {
            for (var frame = 0; Run.Byte(counter) < last; frame++)
            {
                Assert.True(frame < 600, $"'{counter}' did not reach {last} in 600 frames: it is {Run.Byte(counter)}.");
                Run.RunFrames(++frames);
                each();
            }
        }

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }
    }
}

/// <summary>
/// What a Master System or Game Gear program's screen shows of its background, for the tests of the page: its cells
/// (<see cref="MasterSystemUnderTest.ShownCells"/>) and its pixels (<see cref="MasterSystemUnderTest.ShownBackground"/>).
/// </summary>
internal sealed class MasterSystemScreen(ProgramRun run, MasterSystemUnderTest target, MasterSystemProfile profile)
{
    public int Rows => profile.Capabilities.ScreenTiles.Height;

    private int Columns => profile.Capabilities.ScreenTiles.Width;

    /// <summary>The scroll registers that show the name table from its first cell at the screen's corner.</summary>
    public (int X, int Y) Corner => (profile.WindowX, MasterSystemRomBuilder.WindowScrollY(profile));

    /// <summary>The screen cells that show a tile other than the blank one.</summary>
    public int PrintedCells(int firstRow = 0) => target.ShownCells(run).Skip(firstRow * Columns).Count(cell => cell != 0);

    /// <summary>The entries of a screen row's cells.</summary>
    public int[] Row(int row) => Cells(0, row, Columns);

    /// <summary>The entries of <paramref name="count"/> cells from screen cell column, row.</summary>
    public int[] Cells(int column, int row, int count) => [.. target.ShownCells(run).Skip((row * Columns) + column).Take(count)];

    /// <summary>The background the screen shows, the colour of each pixel.</summary>
    public string Background() => string.Join(',', Pixels());

    /// <summary>The background the screen shows, the colour of each pixel, row after row.</summary>
    public IReadOnlyList<int> Pixels() => target.ShownBackground(run);
}
