namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using PageRun = RetroSharp.NES.Tests.NesSceneCoverTests.PageRun;

/// <summary>
/// Scene.Cover(rows) on the NES (#4013), in the programs samples/dialogue-box is not: a box whose text changes in
/// place, the whole page and a box in turn, one opened with a tile changed under it and a camera initialized again
/// under it, in a program with its own loop, one over cells the scene colours with other palettes, and the programs
/// the build refuses. The box's cells are the scene's own under the camera, written a column a frame, so each case
/// reads what the screen shows: the rows above the box never change, its rows show blank cells and its text only, and
/// the scene comes back to the pixel.
/// </summary>
[LongRunning]
public sealed class NesSceneBoxTests
{
    // The frames a box takes to open or to close: a column of the screen's 33 a frame, and the frames the publication
    // and the queues take to start it.
    private const int BandFrames = 33 + 4;

    // The zone of samples/pause-screen under a camera that follows a still walker, off the cell grid on both axes.
    private const string ZoneProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        static class Screen
        {
            const i16 Rows = Viewport.Height / 8;
        }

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
            u8 top;

            void Start()
            {
                walker.x = 290;
                walker.y = WALKERY;
                top = (u8)(Screen.Rows - 2);
                Camera.Follow(walker);
            }

            void Update()
            {
                if (frame < 250) { frame += 1; }
                STEPS
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    private static string Zone(string steps, int walkerY = 226) =>
        ZoneProgram.Replace("WALKERY", $"{walkerY}", StringComparison.Ordinal).Replace("STEPS", steps, StringComparison.Ordinal);

    // The game changes the box's message: it uncovers and covers the same rows in one update and prints the next
    // line. It also prints above the box while it shows, which is the part of the page that does not show. The camera
    // stands in the middle of the zone, off the grid, where the box's rows lie in the lower name tables, or at the
    // zone's first row, on the grid, where they lie in the upper ones; a row lower in the zone, the box's first row is the
    // lower of its pair of colour rows, so the row above it goes blank too.
    [Theory]
    [InlineData(226)]
    [InlineData(40)]
    [InlineData(234)]
    public void Uncovering_and_covering_the_same_rows_in_one_update_changes_the_box_text_where_it_shows(int walkerY)
    {
        var box = Box.Start(Zone(
            """
            if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "ABCDEFGH"); Text.Print(Ui, 2, 2, "UP"); }
            if (frame == 70) { Scene.Uncover(); Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 1, "TSRQ"); }
            if (frame == 120) { Scene.Uncover(); }
            """,
            walkerY));
        box.Until(19);
        var scene = box.Background();
        Assert.True(box.Printed(0) + box.Printed(1) > 12, "The zone leaves the box's rows nearly blank, so a blank box cannot be told from it.");
        Assert.True(walkerY == 40 ? box.Camera.Y == 0 : box.Camera.Y % 8 != 0, $"The camera is at row {box.Camera.Y}: the run does not show a box at the zone's first row, or one off the grid.");
        Assert.True(box.StartsLowerInPair == (walkerY == 226), $"The camera is at row {box.Camera.Y}: the box's first row is not where the run needs it in its pair of colour rows.");

        // The first message, with the zone above the box as it was on every frame, and a picture on each.
        box.Until(69, () => box.AssertZoneAbove(scene));
        Assert.Equal((8, 0), (box.Printed(0), box.Printed(1)));
        Assert.DoesNotContain(0, box.Cells(2, 0, 8));
        box.AssertBlankBesideText(textRow: 0);
        var first = box.Cells(2, 0, 8);

        // The message changes where it shows: the first goes a column a frame, and the second comes once it is gone;
        // the zone never shows in the box's rows.
        box.Until(119, () =>
        {
            box.AssertZoneAbove(scene);
            Assert.True(box.Printed(0) == 0 || box.Printed(1) == 0, "The box shows both messages.");
            Assert.All(box.Cells(0, 0, 32).Where(tile => tile != 0), tile => Assert.Contains(tile, first));
        });
        Assert.Equal((0, 4), (box.Printed(0), box.Printed(1)));
        Assert.DoesNotContain(0, box.Cells(2, 1, 4));

        box.Until(120 + BandFrames);
        Assert.Equal(scene, box.Background());
        box.AssertSafe();
    }

    // The game grows its box in one update, from two rows to four, and prints at the new first row: the two rows the
    // first box leaves are the zone's again before the new box blanks all four.
    [Fact]
    public void A_box_of_other_rows_gives_the_scene_its_rows_back_and_opens_at_its_own()
    {
        var box = Box.Start(
            Zone(
                """
                if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "ABCDEFGH"); }
                if (frame == 70) { Scene.Uncover(); Scene.Cover(rows: 4); Text.Print(Ui, 2, Screen.Rows - 4, "TSRQ"); }
                if (frame == 170) { Scene.Uncover(); }
                """),
            rows: 4);
        box.Until(19);
        var scene = box.Background();
        var lower = box.Cells(0, 2, 32).Concat(box.Cells(0, 3, 32)).ToArray();
        Assert.True(lower.Count(tile => tile != 0) > 12, "The zone leaves the first box's rows nearly blank, so the run does not show them given back.");
        box.Until(69, () => box.AssertZoneAbove(scene));
        Assert.Equal((8, 0), (box.Printed(2), box.Printed(3)));

        // The zone's two rows come back, and then the four rows go blank, with the new text in the end.
        var givenBack = false;
        box.Until(169, () =>
        {
            box.AssertZoneAbove(scene);
            givenBack |= box.Cells(0, 2, 32).Concat(box.Cells(0, 3, 32)).SequenceEqual(lower);
        });
        Assert.True(givenBack, "The first box's rows did not show the zone again before the new box opened.");
        Assert.Equal((4, 0, 0, 0), (box.Printed(0), box.Printed(1), box.Printed(2), box.Printed(3)));
        Assert.DoesNotContain(0, box.Cells(2, 0, 4));

        box.Until(170 + BandFrames);
        Assert.Equal(scene, box.Background());
        box.AssertSafe();
    }

    // The whole page after a box and a box after the whole page: the page shows blank but for its own text and sprite,
    // no frame shows the scene with the page's cursor sprite, and the box or the zone shows again as it was. The page
    // comes once the box shows (uncover 70, cover 70), while its rows are still being blanked (30, 30), or while its
    // rows are still being given back to the scene (70, 80, at walker (40, 40) where the camera stands at (0, 0) and
    // the box lies in the first name table, so leftover closing columns would overwrite the blank page if not dropped,
    // #4167).
    [Theory]
    [InlineData(70, 70, true, 290, 226)]
    [InlineData(30, 30, true, 290, 226)]
    [InlineData(30, 30, false, 290, 226)]
    [InlineData(70, 80, false, 40, 40)]
    public void The_whole_page_and_a_box_take_each_others_place(int uncover, int cover, bool boxAgain, int walkerX, int walkerY)
    {
        var steps = $$"""
            if (frame == 20) { inBox = true; Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "ABCDEFGH"); }
            if (frame == {{uncover}}) { inBox = false; Scene.Uncover(); }
            if (frame == {{cover}}) { Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); }
            if (frame == 120) { Scene.Uncover(); {{(boxAgain ? "inBox = true; Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 1, \"TSRQ\");" : "")}} }
            if (frame == 190) { inBox = false; Scene.Uncover(); }
            """;
        var source = Zone(steps, walkerY)
            .Replace("FontAsset Ui", "SpriteAsset Marker = Sprite.Asset(\"../shared/emberwick/assets/sprites/heart.png\", 8, 8);\nFontAsset Ui", StringComparison.Ordinal)
            .Replace("u8 top;", "u8 top;\n    bool inBox;", StringComparison.Ordinal)
            .Replace("walker.x = 290;", $"walker.x = {walkerX};", StringComparison.Ordinal)
            .Replace("void Draw() { }", "void Draw() { if (Scene.IsCovered() && !inBox) { Sprite.Draw(Marker, 16, 40, 0); } else { Sprite.Draw(Marker, 120, 80, 0); } }", StringComparison.Ordinal);

        var box = Box.Start(source);
        box.Until(19);
        var scene = box.Background();
        if (uncover != cover)
        {
            box.Until(uncover - 1);
            Assert.Equal(8, box.Printed(0));
            var openedBox = box.Band(box.Background());
            box.Until(cover - 1);
            Assert.True(box.Camera == (0, 0), $"The camera is at {box.Camera}: the box's band no longer lies in the first name table the page shows.");
            var midClose = box.Band(box.Background());
            Assert.True(midClose != openedBox && midClose != box.Band(scene), "The box is not mid-close when the whole page covers, so the run does not exercise a closing band.");
        }
        else
        {
            box.Until(cover - 1);
            Assert.True(cover == 30 ? box.Printed(0) + box.Printed(1) > 8 : box.Printed(0) == 8, "The box does not stand as the run needs it when the page comes: whole, or with rows still to blank.");
        }

        // Covering: every frame with a picture before the page shows holds the scene's sprite, never the page's cursor,
        // and the page opens within a few frames without waiting for any box band to finish.
        var dark = 0;
        var openingFrames = 0;
        while (!box.Page.ShowsPage)
        {
            openingFrames++;
            Assert.True(openingFrames <= 10, $"The page did not show within 10 frames of covering (still waiting after {openingFrames} frames).");
            if (box.Page.Run.DisplayOn)
            {
                Assert.Equal(0, dark);
                var sprite = Assert.Single(box.Page.Run.ShownSprites);
                Assert.Equal((120, 80), (sprite.X, sprite.Y));
            }
            else
            {
                dark++;
            }

            box.Page.Frame();
        }

        Assert.InRange(dark, 1, 4);

        // While the page shows: blank but for PAUSED, with no leftover scene-row columns landing on it.
        box.Until(119, () =>
        {
            Assert.True(box.Page.ShowsPage, "The page did not stay shown.");
            Assert.True(box.Page.PrintedCells() <= 6, $"Leftover scene cells ({box.Page.PrintedCells()}) landed on the blank page.");
        });
        Assert.Equal(6, box.Page.Printed(2));
        Assert.Equal(6, box.Page.PrintedCells());
        var pageSprite = Assert.Single(box.Page.Run.ShownSprites);
        Assert.Equal((16, 40), (pageSprite.X, pageSprite.Y));

        box.Until(189);
        Assert.True(box.Page.Run.DisplayOn, "The zone does not show.");
        Assert.Equal(box.Above(scene), box.Above(box.Background()));
        Assert.Equal(boxAgain ? (0, 4) : (box.Printed(0), box.Printed(1)), (box.Printed(0), box.Printed(1)));
        Assert.True(boxAgain || box.Background() == scene, "The zone does not come back as it was after the page.");

        box.Until(190 + BandFrames);
        Assert.Equal(scene, box.Background());
        var backSprite = Assert.Single(box.Page.Run.ShownSprites);
        Assert.Equal((120, 80), (backSprite.X, backSprite.Y));
        box.AssertSafe();
    }

    // Over runner-lift's level, a program with its own loop walks its camera right, a column a frame, so the lead always
    // has a column to write; it changes tiles under the box's rows, two of them at the screen's first columns, and covers
    // them in the same step, and uncovers later; RESTART is its camera initialized again under the box once its text
    // shows, or nothing. BOX is the box, or nothing.
    private const string OwnLoopProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        enum TileKind { None, Coin }

        void Main()
        {
            u8 frame = 0;
            u16 x = 0;
            Video.Init();
            Scene.Load("Part2.tmx");
            Camera.Init(320, 0, 30);
            while (true)
            {
                if (frame < 250) { frame += 1; }
                if (frame < 30) { x += 8; }
                if (frame == 20)
                {
                    bool cut = Scene.SetTile(200, Viewport.Height - 16, "sky");
                    bool first = Scene.SetTile((i16)x - 8, Viewport.Height - 16, "sky");
                    bool second = Scene.SetTile((i16)x, Viewport.Height - 16, "sky");
                    BOX
                }
                RESTART
                if (frame == 130) { Scene.Uncover(); }
                Camera.SetPosition((i16)x, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // A restart draws the scene again whole, which drops the box: the frames that follow open it again, with its text.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_program_with_its_own_loop_shows_a_box_over_a_tile_it_just_changed_and_gets_it_back_changed(bool restarts)
    {
        var directory = CollectibleTests.RunnerLiftCoinDirectory();
        try
        {
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            var source = OwnLoopProgram.Replace("RESTART", restarts ? "if (frame == 70) { x = 0; Camera.Init(320, 0, 30); }" : "", StringComparison.Ordinal);
            var box = Box.Start(source.Replace("BOX", "Scene.Cover(rows: 2); Text.Print(Ui, 2, Viewport.Height / 8 - 2, \"TALK\");", StringComparison.Ordinal), directory, counter: "frame");
            var plain = Box.Start(source.Replace("BOX", "", StringComparison.Ordinal), directory, counter: "frame");
            box.Until(19);
            plain.Until(19);
            Assert.Equal(plain.Background(), box.Background());
            Assert.True(box.Printed(0) + box.Printed(1) > 12, "The level leaves the box's rows nearly blank, so a blank box cannot be told from it.");

            // The camera stands from the cover, and the box holds blank cells and its text only from the frame it shows
            // blank, the changed tile included; after a restart, from the frame it shows blank again.
            var standing = box.Camera;
            var shown = false;
            for (var frame = 20; frame < 130; frame++)
            {
                box.Until(frame);
                plain.Until(frame);
                var again = restarts && frame >= 70;
                Assert.True(again || box.Page.Run.DisplayOn, $"Frame {frame}: a frame had no picture.");
                Assert.True(again || box.Camera == standing, $"Frame {frame}: the camera walked under the box.");
                shown = frame != 70 && (shown || (box.Page.Run.DisplayOn && box.Printed(1) == 0
                    && box.Cells(0, 0, 2).Concat(box.Cells(6, 0, 26)).All(tile => tile == 0)));
                Assert.True(!shown || box.Printed(0) + box.Printed(1) <= 4, $"Frame {frame}: a cell of the level landed on the box.");
                Assert.True(!restarts || frame != 69 || box.Printed(0) == 4, "The box's text does not show before the restart, so the run does not show it written again.");
            }

            Assert.True(shown, "The box did not show blank.");
            Assert.Equal(4, box.Printed(0));
            Assert.DoesNotContain(0, box.Cells(2, 0, 4));

            // The level comes back with the tiles as the program changed them, the camera where the program puts it. Its
            // tiles above the box animate, and the animation stands while the box shows, as under the page, so those rows
            // show another frame of it than the program with no box: the box's rows hold none.
            box.Until(130 + BandFrames + 40);
            plain.Until(130 + BandFrames + 40);
            Assert.Equal(plain.Camera, box.Camera);
            Assert.Equal(box.Band(plain.Background()), box.Band(box.Background()));
            box.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Over a stage whose art takes several background palettes, a program with its own loop walks its camera to the
    // right and covers the playfield's last rows: they take the first palette, the fonts', with the box, and the
    // stage's palettes come back with the stage.
    [Fact]
    public void The_box_takes_the_first_palette_over_cells_the_scene_colors_with_another_and_gives_them_back()
    {
        var box = Box.Start(
            """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void Main()
            {
                u8 frame = 0;
                u16 x = 0;
                Video.Init();
                Scene.Load("assets/maps/stage1-short.tmj");
                while (true)
                {
                    if (frame < 250) { frame += 1; }
                    if (frame < 36) { x += 8; }
                    if (frame == 40) { Scene.Cover(rows: 4); Text.Print(Ui, 0, Viewport.Height / 8 - 4, "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345"); }
                    if (frame == 100) { Scene.Uncover(); }
                    Camera.SetPosition((i16)x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            "samples/tiled-hscroll",
            counter: "frame",
            rows: 4);
        box.Until(39);
        var stage = box.Background();
        var palettes = Enumerable.Range(0, 3).Select(box.Palettes).ToArray();
        Assert.All(palettes, row => Assert.Contains(row, palette => palette != 0));

        box.Until(99);
        Assert.Equal(32, box.Printed(0));
        Assert.All(Enumerable.Range(0, 3), row => Assert.All(box.Palettes(row), palette => Assert.Equal(0, palette)));

        box.Until(100 + BandFrames);
        Assert.Equal(palettes, Enumerable.Range(0, 3).Select(box.Palettes).ToArray());
        Assert.Equal(stage, box.Background());
        box.AssertSafe();
    }

    // A box's column is budgeted by the rows its band writes (#4047): its rows, the row under the playfield the camera
    // shows in part and the upper row of the colour pair it starts in. A box of 20 rows, whose column of 22 rows is the
    // costliest work of its frames, opens and closes with every vertical blank ending its writes within the window and
    // the frame plan's model of it; and what its columns add to a vertical blank, the worst of the box's frames less the
    // worst of those before it, whose camera stands, is within the model's term for the band's column, which guards the
    // band's cost a row.
    [Fact]
    public void A_box_opens_and_closes_within_the_frame_plan_s_model_of_its_column()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            Zone("if (frame == 20) { Scene.Cover(rows: 20); Text.Print(Ui, 2, Screen.Rows - 2, \"ABCDEFGH\"); }\nif (frame == 90) { Scene.Uncover(); }"),
            TestRepository.Directory("samples/pause-screen"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var videoSafe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        var column = videoSafe.Contributors.SingleOrDefault(work => work.Id == Portable2DCpuWork.WorldCommit && work.Basis == "a column of a dialogue box's band of 22 rows");
        Assert.True(column is not null, "The frame plan's model of the window no longer counts the box's column as its costliest work, so the run does not check it.");
        var cpu = new NesTestCpu(build.Rom);
        var frame = build.Report.UserVariables.Single(variable => variable.Name == "game.frame").Address;
        void RunUntil(int last)
        {
            for (var frames = 0; frames < 600 && cpu.Ram(frame) < last; frames++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.True(cpu.Ram(frame) >= last, $"The program's frame reached {cpu.Ram(frame)}, short of {last}.");
        }

        RunUntil(19);
        var before = NesColumnLeadTests.NmiToLastWrite(cpu);
        Assert.True(before.Length > 0, "No frame before the box wrote with the display on, so the run has nothing to measure the box's columns against.");
        RunUntil(90 + BandFrames);
        var modelled = Assert.IsType<long>(videoSafe.KnownUpper);
        var all = NesColumnLeadTests.NmiToLastWrite(cpu);
        var nmiToLastWrite = all.Max();
        var added = all.Skip(before.Length).Max() - before.Max();
        Assert.True(
            added <= column.UnitUpper,
            $"The box's columns add up to {added} cycles to a vertical blank, past the frame plan's {column.UnitUpper} for its band's column.");
        Assert.True(
            nmiToLastWrite <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow && nmiToLastWrite <= modelled,
            $"A vertical blank ended its PPU and OAM writes {nmiToLastWrite} cycles after the NMI, past the {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow}-cycle window or the frame plan's model of {modelled}.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // Beside 64 retained sprites and the run-time prints' queue, a box of 2 constant rows, whose band writes 4, fits the
    // vertical blank (#4047), beside a cover of 40 rows, the whole page, which makes no band; and one whose rows are
    // computed at run time, budgeted as the most a box covers, the playfield's 30 rows less one, and its band 31, does
    // not: the build names the box's column and says to cover fewer rows. Nor does one that covers 40 rows or 26, whose
    // band of 26 rows writes 28.
    [Fact]
    public void A_box_is_budgeted_by_its_constant_rows_and_one_of_run_time_rows_by_the_playfield_s()
    {
        string Source(string rows) =>
            Zone($"if (frame == 20) {{ Scene.Cover(rows: {rows}); Text.Print(Ui, 2, Screen.Rows - 2, \"ABCDEFGH\"); }}\nif (frame == 60) {{ Scene.Uncover(); Scene.Cover(rows: 40); }}")
                .Replace("FontAsset Ui", "SpriteAsset Big = Sprite.Asset(\"../shared/emberwick/assets/sprites/boss.aseprite\");\nFontAsset Ui", StringComparison.Ordinal)
                .Replace("void Draw() { }", "void Draw() { for (u8 i = 0; i < 4; i += 1) { Sprite.Draw(Big, (i16)(i * 40), (i16)(i * 40), 0); } }", StringComparison.Ordinal);
        var directory = TestRepository.Directory("samples/pause-screen");

        NesUnderTest.Instance.Build(Source("2"), directory);
        var error = Assert.Throws<CompilerDiagnosticException>(() => NesUnderTest.Instance.Build(Source("(u8)(top - 1)"), directory));
        Assert.Equal(DiagnosticCodes.TargetConstructUnsupported, Assert.Single(error.Diagnostics).Code);

        Assert.Contains("a column of a dialogue box's band of 31 rows", error.Message, StringComparison.Ordinal);
        Assert.Contains("To fit, cover fewer rows with Scene.Cover(rows)", error.Message, StringComparison.Ordinal);

        var either = Assert.Throws<CompilerDiagnosticException>(() => NesUnderTest.Instance.Build(Source("top > 3 ? 40 : 26"), directory));
        Assert.Contains("a column of a dialogue box's band of 28 rows", either.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_box_opens_and_closes_over_a_plain_camera_scene()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-box-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: null, rows: 15);
            const string source = """
                import RetroSharp.Portable2D;

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    u8 frame = 0;
                    u16 x = 0;
                    Video.Init();
                    Scene.Load("field.tmj");
                    Camera.Init(40, 0, 30);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame < 12) { x += 4; }
                        if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Viewport.Height / 8 - 2, "ABCDEFGH"); }
                        if (frame == 70) { Scene.Uncover(); }
                        Camera.SetPosition((i16)x, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            AssertNonLeadBoxOpensAndCloses(source, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_box_opens_and_closes_over_a_fixed_scene()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-box-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            const string source = """
                import RetroSharp.Portable2D;

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    u8 frame = 0;
                    Video.Init();
                    Scene.Load("field.tmj");
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Viewport.Height / 8 - 2, "ABCDEFGH"); }
                        if (frame == 70) { Scene.Uncover(); }
                        Video.WaitVBlank();
                    }
                }
                """;
            AssertNonLeadBoxOpensAndCloses(source, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertNonLeadBoxOpensAndCloses(string source, string directory)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.DoesNotContain("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);

        var box = Box.Start(source, directory, counter: "frame", rows: 2);
        box.Until(19);
        var scene = box.Background();
        Assert.True(box.Printed(0) + box.Printed(1) > 12, "The scene leaves the box's rows nearly blank.");

        box.Until(69, () => box.AssertZoneAbove(scene));
        Assert.Equal((8, 0), (box.Printed(0), box.Printed(1)));
        Assert.DoesNotContain(0, box.Cells(2, 0, 8));
        box.AssertBlankBesideText(textRow: 0);

        box.Until(70 + BandFrames, () => box.AssertZoneAbove(scene));
        Assert.Equal(scene, box.Background());
        box.AssertSafe();
    }

    // A program with its own loop, no camera and a two-row HUD, the HUD in the screen's last rows of the first name table
    // (#4283), whose second row shows a number: the scene's text above the HUD, then a cover of ROWS rows of the
    // playfield and the HUD's rows, with text down to the HUD's last row, at a constant column and at one it computes,
    // the HUD's number printed again while covered, and the uncover; the HUD's number printed again; then a cover that
    // leaves the HUD (LATER: a box of 2 rows or the whole page), under which the HUD's number changes again. The HUD is
    // printed only when it changes, so its rows show what the page and the scene's writes leave there.
    private const string HudCoverProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            Video.Init();
            u8 frame = 0;
            u8 lives = 3;
            u8 hudRows = Hud.Rows;
            i16 column = 4;
            Text.Print(Ui, 2, Viewport.Height / 8 - 2, "SCENE");
            while (true)
            {
                if (frame < 250) { frame += 1; }
                if (frame == 2) { Hud.Print(Ui, 0, 0, "HP"); }
                if (frame == 2 || frame == 30 || frame == 135 || frame == 160) { Hud.Print(Ui, 0, 1, $"LV{lives}"); }
                if (frame == 20)
                {
                    Scene.Cover(rows: ROWS, hud: true);
                    Text.Print(Ui, 0, Viewport.Height / 8 - 1, "BOX");
                    Text.Print(Ui, 0, Viewport.Height / 8, "HUDROW");
                    Text.Print(Ui, column, Viewport.Height / 8 + 1, "LAST");
                }
                if (frame == 29) { lives = 7; }
                if (frame == 90) { Scene.Uncover(); }
                if (frame == 134) { lives = 9; }
                if (frame == 150) { Scene.Cover(LATER); }
                if (frame == 159) { lives = 5; }
                if (frame == 220) { Scene.Uncover(); }
                Video.WaitVBlank();
            }
        }
        """;

    // The box of 4 rows and the HUD's runs its band to the screen's last row, a column a frame; the whole page turns at
    // once. Either way the HUD's rows show the HUD or the page, never a Hud.Print on the page, the page shows the text
    // printed at the HUD's rows and nothing else there, the HUD comes back with the number printed while covered, and
    // the HUD's next print shows. A cover that leaves the HUD, a box or the whole page, shows the HUD's number printed
    // under it; a program whose covers are all whole pages makes no band.
    [Theory]
    [InlineData(4, "rows: 2")]
    [InlineData(0, "rows: 2")]
    [InlineData(0, "")]
    public void A_cover_of_the_huds_rows_shows_the_page_to_the_screens_last_row_and_the_hud_again_as_last_printed(int rows, string later)
    {
        var run = PageRun.Start(HudCoverProgram.Replace("ROWS", $"{rows}", StringComparison.Ordinal).Replace("LATER", later, StringComparison.Ordinal));
        const int Hud = 27;
        var top = rows == 0 ? 0 : Hud - rows;

        // The scene's text above the HUD, and the HUD's rows, before the cover.
        run.FramesUntil("frame", 15, () => { });
        Assert.Equal(2, run.Run.Byte("hudRows"));
        int[][] Rows(int first, int count) => [.. Enumerable.Range(first, count).Select(run.Row)];
        var scene = Rows(0, Hud);
        var hud = Rows(Hud, 2);
        Assert.True(scene[Hud - 2].Skip(2).Take(5).All(tile => tile != 0), "The scene's text does not show above the HUD.");
        Assert.True(hud[0].Take(2).All(tile => tile != 0) && hud[1].Take(3).All(tile => tile != 0), "The HUD's text does not show before the cover.");
        Assert.True(hud[0].Skip(2).Concat(hud[1].Skip(3)).All(tile => tile == 0), "The HUD shows more than its text before the cover.");
        var three = hud[1][2];

        // Each frame the HUD's rows show the HUD as printed before the cover or the page's blank and text; the rows
        // above the page's never change; and the whole page shows the scene and the HUD, the page, then the scene and
        // the HUD with the number printed while covered, in that order.
        var shown = new List<char>();
        run.FramesUntil("frame", 89, () =>
        {
            Assert.True(Rows(0, top).Zip(scene).All(pair => pair.First.SequenceEqual(pair.Second)), "The rows above the page changed.");
            var hudRows = Rows(Hud, 2);
            Assert.True(hudRows[1][2] == three || hudRows[1][2] == 0, "The HUD's number printed while covered shows on the page.");
            if (run.Run.DisplayOn)
            {
                shown.Add(hudRows[0].SequenceEqual(hud[0]) && hudRows[1].SequenceEqual(hud[1]) ? 'S' : 'P');
            }
        });

        // The page, from its first row down to the screen's last, holds only the text printed on it.
        var page = Rows(top, 30 - top);
        int[] Row(int row) => page[row - top];
        Assert.True(Row(Hud - 1).Take(3).All(tile => tile != 0) && Row(Hud).Take(6).All(tile => tile != 0) && Row(Hud + 1).Skip(4).Take(4).All(tile => tile != 0),
            "The page shows without its text.");
        Assert.True(Row(Hud - 1).Skip(3).Concat(Row(Hud).Skip(6)).Concat(Row(Hud + 1).Take(4)).Concat(Row(Hud + 1).Skip(8)).All(tile => tile == 0),
            "The page's rows show more than the text printed there: a HUD print or the scene reached the page.");
        Assert.True(Enumerable.Range(top, Hud - 1 - top).All(row => Row(row).All(tile => tile == 0)), "The page's rows above its text are not blank.");

        // The scene and the HUD again, with the number printed while covered, once the page has gone.
        run.FramesUntil("frame", 130, () => { });
        Assert.True(Rows(0, Hud).Zip(scene).All(pair => pair.First.SequenceEqual(pair.Second)), "The scene does not come back as it was.");
        var back = Rows(Hud, 2);
        Assert.Equal(hud[0], back[0]);
        Assert.Equal(hud[1].Take(2), back[1].Take(2));
        Assert.True(back[1][2] != 0 && back[1][2] != three, "The HUD does not show the number printed while covered.");
        Assert.Equal(hud[1].Skip(3), back[1].Skip(3));
        if (rows == 0)
        {
            Assert.Matches("^S+P+$", string.Concat(shown));
        }

        // The HUD's next print shows.
        var seven = back[1][2];
        run.FramesUntil("frame", 145, () => { });
        var nine = run.Row(Hud + 1)[2];
        Assert.True(nine != 0 && nine != seven && nine != three, "The HUD's print after the cover does not show.");

        // Under a cover that leaves the HUD, the HUD's number printed under it shows.
        run.FramesUntil("frame", 210, () => { });
        Assert.True(Rows(25, 2).All(row => row.All(tile => tile == 0)), "The cover that leaves the HUD does not show.");
        var under = Rows(Hud, 2);
        Assert.Equal(hud[0], under[0]);
        Assert.True(under[1][2] != 0 && under[1][2] != nine && under[1][2] != seven && under[1][2] != three, "The HUD's number printed under a cover that leaves the HUD does not show.");
        run.AssertSafe();
    }

    // A program with its own loop, no camera and a two-row HUD covers ROWS rows of its playfield and the HUD's, prints the
    // HUD's number while covered, then covers the same rows without the HUD's in place of the first page, with no
    // uncover between, and later the HUD's rows again.
    private const string HudTurnProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            Video.Init();
            u8 frame = 0;
            u8 lives = 3;
            Text.Print(Ui, 2, Viewport.Height / 8 - 2, "SCENE");
            while (true)
            {
                if (frame < 250) { frame += 1; }
                if (frame == 2) { Hud.Print(Ui, 0, 0, "HP"); }
                if (frame == 2 || frame == 40) { Hud.Print(Ui, 0, 1, $"LV{lives}"); }
                if (frame == 20) { Scene.Cover(rows: ROWS, hud: true); }
                if (frame == 39) { lives = 7; }
                if (frame == 60) { Scene.Cover(rows: ROWS); }
                if (frame == 150) { Scene.Cover(rows: ROWS, hud: true); }
                Video.WaitVBlank();
            }
        }
        """;

    // A page or a box that turns from covering the HUD's rows to leaving them shows the HUD there, as last printed, and
    // the HUD's rows go blank again when it turns back.
    [Theory]
    [InlineData(4)]
    [InlineData(0)]
    public void A_cover_that_turns_to_leave_the_huds_rows_shows_the_hud_as_last_printed(int rows)
    {
        var run = PageRun.Start(HudTurnProgram.Replace("ROWS", $"{rows}", StringComparison.Ordinal));
        const int Hud = 27;
        int[][] Rows(int first, int count) => [.. Enumerable.Range(first, count).Select(run.Row)];
        run.FramesUntil("frame", 15, () => { });
        var hud = Rows(Hud, 2);
        Assert.True(hud[0].Take(2).All(tile => tile != 0) && hud[1].Take(3).All(tile => tile != 0), "The HUD's text does not show before the cover.");

        run.FramesUntil("frame", 59, () => { });
        Assert.True(Rows(Hud, 3).All(row => row.All(tile => tile == 0)), "The page does not cover the HUD's rows.");

        run.FramesUntil("frame", 140, () => { });
        var shown = Rows(Hud, 2);
        Assert.Equal(hud[0], shown[0]);
        Assert.Equal(hud[1].Take(2), shown[1].Take(2));
        Assert.True(shown[1][2] != 0 && shown[1][2] != hud[1][2], "The HUD does not show the number printed while its rows were covered.");
        Assert.True(Rows(23, 4).All(row => row.All(tile => tile == 0)), "The cover does not show above the HUD.");

        run.FramesUntil("frame", 230, () => { });
        Assert.True(Rows(Hud, 3).All(row => row.All(tile => tile == 0)), "The page does not cover the HUD's rows again.");
        run.AssertSafe();
    }

    // A program with its own loop and a one-row HUD covers the scene and the HUD's rows, then, in one step with no frame
    // wait, asks for another scene and loads it.
    private const string HudRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");
        FontAsset Ui = Font.Asset("../emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            Video.Init();
            u8 waits = 0;
            u8 loaded = 0;
            Hud.Print(Ui, 0, 0, "HP");
            while (true)
            {
                Video.WaitVBlank();
                if (waits < 250) { waits += 1; }
                if (waits == 20) { Scene.Cover(hud: true); }
                if (waits == 30)
                {
                    Scene.BeginActivate(Second);
                    while (!Scene.AdvanceActivation()) { }
                    loaded = 1;
                }
            }
        }
        """;

    // The activation leaves the HUD's rows as they are, which held the page: the HUD comes back over the new scene's
    // first frames, through the text feed (#4294 makes it whole from the first).
    [Fact]
    public void A_scene_loaded_over_a_page_over_the_huds_rows_shows_its_hud()
    {
        var run = PageRun.Start(HudRequestProgram, "samples/shared/world-activation");
        const int Hud = 28;
        run.FramesUntil("waits", 15, () => { });
        var hud = run.Row(Hud);
        Assert.True(hud.Take(2).All(tile => tile != 0), "The HUD's text does not show before the cover.");

        run.FramesUntil("waits", 29, () => { });
        Assert.True(run.Row(Hud).All(tile => tile == 0), "The page does not cover the HUD's row, so the run does not load a scene under it.");

        run.FramesUntil("waits", 60, () => { });
        Assert.Equal(1, run.Run.Byte("loaded"));
        Assert.Equal(hud, run.Row(Hud));
        run.AssertSafe();
    }

    // A program with a scrolling camera over samples/shared/emberwick's world.tmj (80x58 8x8 cells, packed Lead) and a 1-row
    // HUD shown through the split (row 58, columns 0..31): walks the camera to (CAMX, CAMY), covers ROWS playfield rows
    // plus the HUD's rows (hud: true), prints at playfield and HUD rows (constant and runtime columns), updates the HUD
    // while covered, uncovers, prints the HUD again, then opens a hud: false cover (box or whole page) and updates the
    // HUD under it. At Y=240 (ring row 30) screen row 28 is ring row 58, the split's own row; at Y=118 (ring row 14,
    // fine Y 6) screen row 28 is ring row 42 and scanline 239 shows ring row 44.
    private const string SplitHudCoverProgram = """
        import RetroSharp.Portable2D;

        SceneAsset World = Scene.Load("assets/maps/world.tmj");
        FontAsset Ui = Font.Asset("assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        enum TileKind { None, Chest, Bush, Lock }

        void Main()
        {
            Video.Init();
            u8 frame = 0;
            u8 lives = 3;
            u8 hudRows = Hud.Rows;
            i16 column = 14;
            Camera.Init(80, 0, 58);
            while (true)
            {
                if (frame < 250) { frame += 1; }
                if (frame == 2) { Hud.Print(Ui, 6, 0, "GOLD"); }
                if (frame == 2 || frame == 62 || frame == 161 || frame == 185) { Hud.Print(Ui, 0, 0, $"HP{lives}"); }
                if (frame == 52)
                {
                    Scene.Cover(rows: ROWS, hud: true);
                    Text.Print(Ui, 0, Viewport.Height / 8 - 1, "BOX");
                    Text.Print(Ui, 4, Viewport.Height / 8, "HUDROW");
                    Text.Print(Ui, column, Viewport.Height / 8, "TAIL");
                }
                if (frame == 61) { lives = 7; }
                if (frame == 115) { Scene.Uncover(); }
                if (frame == 160) { lives = 9; }
                if (frame == 175) { Scene.Cover(LATER); }
                if (frame == 184) { lives = 5; }
                if (frame == 240) { Scene.Uncover(); }
                Camera.SetPosition(CAMX, CAMY);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // Under a scrolling camera whose HUD shows through the split (#4293), both a whole page (rows: 0) and a box
    // (rows: 4) with hud: true turn the split off only once the page/box is shown (keeping the HUD visible during the
    // box's opening and closing bands so map rows never flash on rows 28-29), show the page down to the screen's last
    // row with text at the HUD's row — whether the box's ring rows lie in the scene (CAMY=118, off-grid fine Y 6) or
    // overlap the split's own rows at the bottom of the map (CAMY=240, ring row 30 so screen row 28 is ring row 58,
    // both at CAMX=0 and CAMX=128 where half the HUD lies off-screen and right nametable $2F80..$2F9F stays blank).
    // On uncover the split shows the HUD again with what Hud.Print last wrote while covered, and a hud: false box at
    // CAMY=240 never blanks the split's row.
    [Theory]
    [InlineData(4, "rows: 2", 0, 240)]
    [InlineData(4, "rows: 2", 128, 240)]
    [InlineData(4, "rows: 2", 64, 118)]
    [InlineData(0, "", 64, 118)]
    public void A_cover_of_the_rows_of_a_HUD_the_split_shows_covers_them_and_restores_the_HUD_unchanged(int rows, string later, int camX, int camY)
    {
        var source = SplitHudCoverProgram
            .Replace("ROWS", $"{rows}", StringComparison.Ordinal)
            .Replace("LATER", later, StringComparison.Ordinal)
            .Replace("CAMX", $"{camX}", StringComparison.Ordinal)
            .Replace("CAMY", $"{camY}", StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/shared/emberwick"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains("a split of the screen", build.Report.ExtensionSections.Hud().Shown, StringComparison.Ordinal);
        var videoSafe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        var modelled = Assert.IsType<long>(videoSafe.KnownUpper);

        var run = PageRun.Start(NesUnderTest.Of(build));
        var pageShown = build.RamAddress("scene page.Shown");
        const int Hud = 28;
        var top = rows == 0 ? 0 : Hud - rows;

        // Before the cover: camera reached (camX, camY), scene shows above row 28, split shows HUD ("HP3") at row 28.
        run.FramesUntil("frame", 50, () => { });
        Assert.Equal(1, run.Run.Byte("hudRows"));
        Assert.Equal((camX, camY), run.Camera);
        var startRingRow = run.Cpu.ShownScroll(0).Y / 8;
        if (camY == 240)
        {
            Assert.Equal(58, (startRingRow + Hud) % 60);
        }
        else
        {
            Assert.True(run.Camera.Y % 8 != 0, $"Camera Y {run.Camera.Y} is on the cell grid, so off-grid scroll is not exercised.");
            // Precondition: ring row startRingRow + 30 holds non-zero scene tiles so scanline 239 tests hudEndRow + 1.
            var belowRow = (startRingRow + 30) % 60;
            var belowTable = (belowRow / 30 * 2) + ((run.Camera.X / 8) / 32);
            var belowBase = 0x2000 + (belowTable * 0x400) + ((belowRow % 30) * 32);
            Assert.True(Enumerable.Range(0, 32).Any(col => run.Cpu.PpuVram((ushort)(belowBase + col)) != 0),
                $"Ring row {belowRow} is already blank, so scanline 239 no longer tests hudEndRow.");
        }

        var scenePicture = run.Background();
        var hudBefore = run.Row(Hud);
        Assert.True(hudBefore.Take(3).All(tile => tile != 0) && hudBefore.Skip(6).Take(4).All(tile => tile != 0),
            "The split HUD's text does not show before the cover.");
        Assert.True(hudBefore.Skip(3).Take(3).Concat(hudBefore.Skip(10)).All(tile => tile == 0),
            "The split HUD shows more than its text before the cover.");
        var three = hudBefore[2];

        // During the cover:
        // - For a box, pixels above the colour-pair band never change.
        // - While a box opens at camY=118 (not overlapping the split's row 58), the split stays ON so row 28 keeps
        //   showing the HUD rather than flashing map terrain.
        // - On EVERY rendered frame once the page/box is shown (scene page.Shown == 1), ZERO split IRQs fire
        //   (catches a stale IRQ left armed from before blanking).
        var coverStartLine = rows == 0 ? 0 : (top * 8) - (run.Cpu.ShownScroll(0).Y % 8) - (((run.Cpu.ShownScroll(0).Y / 8) + top) % 2 == 1 ? 8 : 0);
        var seenDigitCells = new List<int>();
        var writesCursor = run.Cpu.PpuWrites.Count;
        var prevPageShown = run.Cpu.Ram(pageShown);
        var sawShownFrame = false;
        run.FramesUntil("frame", 114, () =>
        {
            var frameWrites = run.Cpu.PpuWrites.Skip(writesCursor).ToArray();
            writesCursor = run.Cpu.PpuWrites.Count;
            var shownAtNmi = prevPageShown;
            prevPageShown = run.Cpu.Ram(pageShown);
            if (run.Run.DisplayOn)
            {
                if (rows > 0)
                {
                    Assert.Equal(scenePicture[..(coverStartLine * 256)], run.Background()[..(coverStartLine * 256)]);
                }

                if (shownAtNmi == 1)
                {
                    sawShownFrame = true;
                    Assert.DoesNotContain(frameWrites, write => write.InIrqHandler);
                }
                else if (rows > 0 && camY == 118 && run.Run.Byte("frame") >= 52)
                {
                    // Opening band: split stays on, HUD stays visible (no map terrain on row 28).
                    Assert.Equal(hudBefore, run.Row(Hud));
                }

                seenDigitCells.Add(run.Row(Hud)[2]);
            }
        });
        Assert.True(sawShownFrame, "Never observed a rendered frame with the cover shown.");

        // At frame 114 the cover is fully shown with the split off: row 27 has "BOX" (cols 0..2), row 28 has "HUDROW"
        // (cols 4..9) and "TAIL" (cols 14..17), row 29 and scanline 239 are blank.
        Assert.True(run.Run.DisplayOn, "The cover is not shown.");
        var boxRow = run.Row(Hud - 1);
        var hudPageRow = run.Row(Hud);
        Assert.True(boxRow.Take(3).All(tile => tile != 0) && boxRow.Skip(3).All(tile => tile == 0),
            "The row above the HUD does not show only BOX.");
        Assert.True(
            hudPageRow.Take(4).All(tile => tile == 0)
            && hudPageRow.Skip(4).Take(6).All(tile => tile != 0)
            && hudPageRow.Skip(10).Take(4).All(tile => tile == 0)
            && hudPageRow.Skip(14).Take(4).All(tile => tile != 0)
            && hudPageRow.Skip(18).All(tile => tile == 0),
            "The HUD's row does not show only the page's HUDROW and TAIL text.");
        Assert.True(run.Row(Hud + 1).All(tile => tile == 0), "The bottom cropped row below the HUD is not blank under the cover.");
        var bottomLineColors = Enumerable.Range(0, 256).Select(x => run.Cpu.BackgroundColor(x, 239)).Distinct().Count();
        Assert.True(bottomLineColors <= 1, "Scanline 239 below the cover is not uniformly blank under off-grid vertical scroll.");
        if (rows == 0)
        {
            Assert.True(Enumerable.Range(0, Hud - 1).All(row => run.Row(row).All(tile => tile == 0)),
                "The whole page is not blank above its text.");
        }

        // After Scene.Uncover(): while closing at camY=118 the split resumes immediately so row 28 shows the HUD
        // rather than map terrain; once closed, the scene picture and split HUD come back with "HP7".
        run.FramesUntil("frame", 158, () =>
        {
            if (rows > 0 && camY == 118 && run.Run.DisplayOn && run.Run.Byte("frame") >= 116)
            {
                var row28 = run.Row(Hud);
                Assert.Equal(hudBefore.Take(2), row28.Take(2));
                Assert.Equal(hudBefore.Skip(3), row28.Skip(3));
            }
        });
        Assert.True(run.Run.DisplayOn, "The scene did not come back.");
        Assert.Equal(scenePicture[..(Hud * 8 * 256)], run.Background()[..(Hud * 8 * 256)]);
        var hudBack = run.Row(Hud);
        Assert.Equal(hudBefore.Take(2), hudBack.Take(2));
        Assert.True(hudBack[2] != 0 && hudBack[2] != three, "The split HUD does not show HP7 printed while covered.");
        Assert.Equal(hudBefore.Skip(3), hudBack.Skip(3));
        if (rows > 0 && camX >= 128 && camY == 240)
        {
            // Right-nametable ring row 58 ($2F80..$2F9F, columns 32..63) must remain blank: EmitPatchHudCells only patches columns 0..31.
            Assert.True(Enumerable.Range(0, 32).All(col => run.Cpu.PpuVram((ushort)(0x2F80 + col)) == 0),
                "EmitPatchHudCells wrote HUD tiles into the right nametable's ring row 58.");
        }
        var seven = hudBack[2];
        Assert.DoesNotContain(seven, seenDigitCells);

        // The HUD's next print ("HP9") shows.
        run.FramesUntil("frame", 170, () => { });
        var nine = run.Row(Hud)[2];
        Assert.True(nine != 0 && nine != seven && nine != three, "The split HUD's print after uncover does not show.");

        // Under a hud: false cover (box or whole page), the split HUD stays intact (even at CAMY=240 where a box's
        // band reaches ring row 58!) and shows "HP5" printed under it.
        run.FramesUntil("frame", 230, () => { });
        Assert.True(run.Row(Hud - 2).All(tile => tile == 0) && run.Row(Hud - 1).All(tile => tile == 0),
            "The hud: false cover does not show above the HUD.");
        var hudUnder = run.Row(Hud);
        Assert.Equal(hudBefore.Take(2), hudUnder.Take(2));
        Assert.True(hudUnder[2] != 0 && hudUnder[2] != nine && hudUnder[2] != seven && hudUnder[2] != three,
            "The split HUD does not show HP5 printed under a hud: false cover.");
        Assert.Equal(hudBefore.Skip(3), hudUnder.Skip(3));

        // Verify VBlank budget (excluding mid-frame split IRQ writes) stayed within hardware VBlank and the frame plan.
        var vblankWrites = run.Cpu.PpuWrites
            .Where(write => !write.InIrqHandler)
            .Select(write => (write.Cycle, write.RenderingEnabled))
            .Concat(run.Cpu.OamDmaTransfers.Select(dma => (Cycle: dma.Cycle + NesFramePlan.OamDmaCycles, dma.RenderingEnabled)))
            .ToArray();
        var nmiToLastWrite = run.Cpu.NmiObservations.Zip(run.Cpu.NmiObservations.Skip(1))
            .Select(pair => vblankWrites.Where(write => write.Cycle >= pair.First.StartCycle && write.Cycle < pair.Second.StartCycle).ToArray())
            .Zip(run.Cpu.NmiObservations)
            .Where(frame => frame.First.Length > 0 && frame.First.All(write => write.RenderingEnabled))
            .Select(frame => frame.First.Max(write => write.Cycle) - frame.Second.StartCycle)
            .Max();
        Assert.True(
            nmiToLastWrite <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow && nmiToLastWrite <= modelled,
            $"A vertical blank ended its PPU and OAM writes {nmiToLastWrite} cycles after the NMI, past the {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow}-cycle window or the frame plan's model of {modelled}.");
        run.AssertSafe();
    }

    // Over a short scene centered above row 0 beside a tall scene (so HidesTop is true), a hud: true box keeps the
    // top-hiding interrupt armed and keeps the HUD split armed while opening/closing, turning off only the HUD split
    // once opened; a hud: true whole page shows from row 0 with no interrupt at all and restores top hiding from the
    // very first rendered frame after Scene.Uncover().
    [Fact]
    public void A_split_cover_over_a_short_scene_keeps_the_top_hidden_and_turns_off_only_the_HUD_split()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-split-hides-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: 40, rows: 29);
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Short = Scene.Load("hall.tmj");
                SceneAsset Tall = Scene.Load("field.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    u8 lives = 3;
                    Scene.BeginActivate(Short);
                    while (!Scene.AdvanceActivation()) { }
                    Camera.Init(80, 0, 58);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2 || frame == 30 || frame == 145) { Hud.Print(Ui, 0, 0, $"HP{lives}"); }
                        if (frame == 20)
                        {
                            Scene.Cover(rows: 4, hud: true);
                            Text.Print(Ui, 4, Viewport.Height / 8, "BOXHUD");
                        }
                        if (frame == 29) { lives = 7; }
                        if (frame == 80) { Scene.Uncover(); }
                        if (frame == 135)
                        {
                            Scene.Cover(hud: true);
                            Text.Print(Ui, 2, 1, "TOP");
                            Text.Print(Ui, 4, Viewport.Height / 8, "PAGEHUD");
                        }
                        if (frame == 144) { lives = 9; }
                        if (frame == 165) { Scene.Uncover(); }
                        Camera.SetPosition(0, -32);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var run = PageRun.Start(NesUnderTest.Of(build));
            var pageShown = build.RamAddress("scene page.Shown");
            const int Hud = 28;
            run.FramesUntil("frame", 18, () => { });
            Assert.True(run.Cpu.Ram(NesRuntimeMemoryLayout.ScrollSplit.LastHiddenLine) != 0,
                "The short scene did not activate HidesTop above row 0, so the test no longer exercises it.");
            var beforePicture = run.Background();
            var hudBefore = run.Row(Hud);
            Assert.True(hudBefore.Take(3).All(tile => tile != 0), "The split HUD does not show over the short scene.");

            // While the hud: true box is opening (frame 25, PageOpening), BOTH the top-hiding IRQ ($2001) and the HUD
            // split IRQ ($2005/$2006) fire so the HUD stays visible during the opening band.
            run.FramesUntil("frame", 25, () => { });
            var openIrqStart = run.Cpu.PpuWrites.Count;
            run.Frame();
            var openIrqWrites = run.Cpu.PpuWrites.Skip(openIrqStart).Where(write => write.InIrqHandler).ToArray();
            Assert.Contains(openIrqWrites, w => w.Register == 0x2001);
            Assert.Contains(openIrqWrites, w => w.Register == 0x2006);
            Assert.Equal(hudBefore, run.Row(Hud));

            // Once the hud: true box is opened: only the top-hiding IRQ ($2001) runs — no split IRQ ($2005/$2006) —
            // top lines stay hidden, and row 28 shows BOXHUD.
            run.FramesUntil("frame", 75, () => { });
            var boxIrqStart = run.Cpu.PpuWrites.Count;
            run.Frame();
            var boxIrqWrites = run.Cpu.PpuWrites.Skip(boxIrqStart).Where(write => write.InIrqHandler).ToArray();
            Assert.True(boxIrqWrites.Length == 1 && boxIrqWrites[0].Register == 0x2001,
                $"Expected only the top-hiding $2001 IRQ write during a hud: true box over a short scene, saw {string.Join(", ", boxIrqWrites.Select(w => $"${w.Register:X4}"))}.");
            Assert.Equal(beforePicture[..(4 * 8 * 256)], run.Background()[..(4 * 8 * 256)]);
            var boxHudRow = run.Row(Hud);
            Assert.True(boxHudRow.Skip(4).Take(6).All(tile => tile != 0) && boxHudRow.Take(4).All(tile => tile == 0),
                "The hud: true box over a short scene does not show BOXHUD at row 28.");

            // Uncover box: HUD shows HP7 and picture matches.
            run.FramesUntil("frame", 130, () => { });
            Assert.Equal(beforePicture[..(Hud * 8 * 256)], run.Background()[..(Hud * 8 * 256)]);
            var hudAfterBox = run.Row(Hud);
            Assert.True(hudAfterBox[2] != 0 && hudAfterBox[2] != hudBefore[2], "HP7 did not appear after uncovering the box.");

            // Under the hud: true whole page: NO IRQ writes at all from the very first shown frame, row 1 shows TOP,
            // row 28 shows PAGEHUD.
            var pageIrqCursor = run.Cpu.PpuWrites.Count;
            var prevWholeShown = run.Cpu.Ram(pageShown);
            run.FramesUntil("frame", 160, () =>
            {
                var frameWrites = run.Cpu.PpuWrites.Skip(pageIrqCursor).ToArray();
                pageIrqCursor = run.Cpu.PpuWrites.Count;
                var shownAtNmi = prevWholeShown;
                prevWholeShown = run.Cpu.Ram(pageShown);
                if (run.Run.DisplayOn && shownAtNmi == 1)
                {
                    Assert.DoesNotContain(frameWrites, write => write.InIrqHandler);
                }
            });
            Assert.True(run.Row(1).Skip(2).Take(3).All(tile => tile != 0), "Row 1 of the whole page is not visible.");
            Assert.True(run.Row(Hud).Skip(4).Take(7).All(tile => tile != 0), "Row 28 of the whole page does not show PAGEHUD.");

            // Uncover whole page: on the VERY FIRST rendered frame back on the short scene, top lines are hidden again
            // (no HUD/ring tiles at scanline 0) and the HUD shows HP9.
            var firstRenderedChecked = false;
            run.FramesUntil("frame", 190, () =>
            {
                if (!firstRenderedChecked && run.Run.Byte("frame") >= 166 && run.Run.DisplayOn && !run.ShowsPage)
                {
                    firstRenderedChecked = true;
                    Assert.Equal(beforePicture[..(4 * 8 * 256)], run.Background()[..(4 * 8 * 256)]);
                }
            });
            Assert.True(firstRenderedChecked, "Never observed the first rendered frame after uncovering the whole page.");
            var hudAfterPage = run.Row(Hud);
            Assert.True(hudAfterPage[2] != 0 && hudAfterPage[2] != hudAfterBox[2] && hudAfterPage[2] != hudBefore[2],
                "HP9 did not appear after uncovering the whole page.");
            run.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Covers the other two split placements: (1) NameTableColumn == 0 with NameTableRow == 28 crossing from $2000 into
    // $2800 (2-row HUD over an 80x16 packed Lead scene, so SceneWriteWholeRows == 28 stops before the split), where a
    // whole page blanks $2000 rows 28..29 and nes_page_write_hud restores both runs without clobbering $23C0..$23DF
    // attributes on uncover and on a direct hud: true -> hud: false turn; and (2) NameTableColumn == 32 (vertical-only
    // camera over a narrow 20x40 scene), where a whole page at Y=0 and a box verify EmitPatchHudCells leaves the left
    // nametable's scene rows (including rows 0..1) untouched while restoring the right nametable's split HUD.
    [Fact]
    public void A_split_cover_restores_HUD_rows_in_upper_and_right_name_tables()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-split-place-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: 40, rows: 8);
            // Case 1: 3-row HUD (rows 26, 27, 28, cropped 29 -> 4 split rows) over 80x16 Lead scene ->
            // split at NameTableRow 28 (rows 28, 29 in $2000 and rows 30, 31 in $2800), with text on row 2 ($2800) so
            // a single-run write from $2380 would corrupt $23C0..$23DF attributes with non-zero glyphs.
            const string upperSource = """
                import RetroSharp.Portable2D;

                SceneAsset Field = Scene.Load("field.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    u8 lives = 3;
                    Camera.Init(80, 0, 16);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2) { Hud.Print(Ui, 0, 0, "TOP"); Hud.Print(Ui, 0, 1, "MID"); }
                        if (frame == 2 || frame == 30 || frame == 110) { Hud.Print(Ui, 0, 2, $"LV{lives}"); }
                        if (frame == 20)
                        {
                            Scene.Cover(hud: true);
                            Text.Print(Ui, 4, Viewport.Height / 8, "ROWZERO");
                            Text.Print(Ui, 4, Viewport.Height / 8 + 2, "ROWTWO");
                        }
                        if (frame == 29) { lives = 7; }
                        if (frame == 60) { Scene.Cover(); }
                        if (frame == 90) { Scene.Uncover(); }
                        if (frame == 100) { Scene.Cover(hud: true); }
                        if (frame == 109) { lives = 9; }
                        if (frame == 130) { Scene.Uncover(); }
                        Camera.SetPosition(16, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            var upperBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                upperSource,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Contains("nes_packed_lead_fill", upperBuild.Report.CodeSymbols.Keys);
            Assert.Contains("rows 28 to 31", upperBuild.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);
            var upper = PageRun.Start(NesUnderTest.Of(upperBuild));
            upper.FramesUntil("frame", 18, () => { });
            var upperScene = upper.Background();
            var upperHud0 = upper.Row(26);
            var upperHud1 = upper.Row(27);
            var upperHud2 = upper.Row(28);
            Assert.True(upperHud0.Take(3).All(t => t != 0) && upperHud1.Take(3).All(t => t != 0) && upperHud2.Take(3).All(t => t != 0));
            var three = upperHud2[2];

            // Covered (hud: true whole page): rows 26 and 28 show ROWZERO and ROWTWO.
            upper.FramesUntil("frame", 55, () => { });
            Assert.True(upper.Row(26).Skip(4).Take(7).All(t => t != 0) && upper.Row(26).Take(4).All(t => t == 0));
            Assert.True(upper.Row(28).Skip(4).Take(6).All(t => t != 0) && upper.Row(28).Take(4).All(t => t == 0));

            // Direct turn to hud: false whole page: split comes back with TOP, MID, and LV7 across $2000/$2800!
            upper.FramesUntil("frame", 85, () => { });
            Assert.Equal(upperHud0, upper.Row(26));
            Assert.Equal(upperHud1, upper.Row(27));
            var afterTurn = upper.Row(28);
            Assert.Equal(upperHud2.Take(2), afterTurn.Take(2));
            Assert.True(afterTurn[2] != 0 && afterTurn[2] != three, "Direct turn hud: true -> hud: false did not restore LV7.");

            // Uncover after second hud: true whole page: scene palettes (rows 0..25, including $23C0..$23DF) and split
            // HUD rows across $2000/$2800 come back intact with TOP, MID, and LV9.
            upper.FramesUntil("frame", 160, () => { });
            Assert.Equal(upperScene[..(26 * 8 * 256)], upper.Background()[..(26 * 8 * 256)]);
            Assert.Equal(upperHud0, upper.Row(26));
            Assert.Equal(upperHud1, upper.Row(27));
            var afterUncover = upper.Row(28);
            Assert.Equal(upperHud2.Take(2), afterUncover.Take(2));
            Assert.True(afterUncover[2] != 0 && afterUncover[2] != afterTurn[2] && afterUncover[2] != three,
                "Uncover after hud: true whole page did not restore LV9 across $2000/$2800.");
            Assert.True(upper.Row(29).All(t => t == 0), "The fourth split row in $2800 was not kept blank.");
            upper.AssertSafe();

            // Case 2: Vertical-only camera over a narrow 20x40 scene -> split in right name tables (NameTableColumn == 32).
            // Tests both a box at Y=40 and a whole page at Y=0 (where ring rows 0..1 are visible at the top of the screen).
            NesSceneRowsTests.CropMap(Path.Combine(directory, "tower.tmj"), columns: 10, rows: 20);
            const string rightSource = """
                import RetroSharp.Portable2D;

                SceneAsset Tower = Scene.Load("tower.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    u8 lives = 3;
                    i16 y = 0;
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2 || frame == 30 || frame == 145) { Hud.Print(Ui, 0, 0, $"HP{lives}"); }
                        if (frame == 20)
                        {
                            Scene.Cover(hud: true);
                            Text.Print(Ui, 4, Viewport.Height / 8, "RIGHTPAGE");
                        }
                        if (frame == 29) { lives = 7; }
                        if (frame == 45) { Scene.Uncover(); }
                        if (frame == 75) { y = 40; }
                        if (frame == 110)
                        {
                            Scene.Cover(rows: 4, hud: true);
                            Text.Print(Ui, 4, Viewport.Height / 8, "RIGHTBOX");
                        }
                        if (frame == 144) { lives = 9; }
                        if (frame == 165) { Scene.Uncover(); }
                        Camera.SetY(y);
                        Camera.Apply();
                        Video.WaitVBlank();
                    }
                }
                """;
            var rightBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                rightSource,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Contains("of the right name tables", rightBuild.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);
            var right = PageRun.Start(NesUnderTest.Of(rightBuild));
            right.FramesUntil("frame", 18, () => { });
            Assert.Equal((0, 0), right.Camera);
            var rightSceneAt0 = right.Background();
            var rightHudBefore = right.Row(28);
            Assert.True(rightHudBefore.Take(3).All(t => t != 0));

            // Whole page at Y=0: shows RIGHTPAGE at row 28, then uncover restores rows 0..27 (ring rows 0..1 NOT
            // overwritten by EmitPatchHudCells!) and shows HP7 in the right nametable's split.
            right.FramesUntil("frame", 42, () => { });
            Assert.True(right.Row(28).Skip(4).Take(9).All(t => t != 0) && right.Row(28).Take(4).All(t => t == 0));

            right.FramesUntil("frame", 70, () => { });
            Assert.Equal(rightSceneAt0[..(28 * 8 * 256)], right.Background()[..(28 * 8 * 256)]);
            var rightHudAfterPage = right.Row(28);
            Assert.Equal(rightHudBefore.Take(2), rightHudAfterPage.Take(2));
            Assert.True(rightHudAfterPage[2] != 0 && rightHudAfterPage[2] != rightHudBefore[2],
                "Right-nametable split HUD did not restore HP7 after uncovering whole page.");

            // Box at Y=40: shows RIGHTBOX at row 28, then uncover restores scene and shows HP9.
            right.FramesUntil("frame", 105, () => { });
            Assert.Equal((0, 40), right.Camera);
            var rightSceneAt40 = right.Background();

            right.FramesUntil("frame", 160, () => { });
            Assert.True(right.Row(28).Skip(4).Take(8).All(t => t != 0) && right.Row(28).Take(4).All(t => t == 0));

            right.FramesUntil("frame", 215, () => { });
            Assert.Equal(rightSceneAt40[..(28 * 8 * 256)], right.Background()[..(28 * 8 * 256)]);
            var rightHudAfterBox = right.Row(28);
            Assert.Equal(rightHudBefore.Take(2), rightHudAfterBox.Take(2));
            Assert.True(rightHudAfterBox[2] != 0 && rightHudAfterBox[2] != rightHudAfterPage[2] && rightHudAfterBox[2] != rightHudBefore[2],
                "Right-nametable split HUD did not restore HP9 after uncovering box.");
            right.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Even in a program that never passes hud: true, a hud: false box at the map's bottom (where the band's extra row
    // under vertical scrolling reaches split.NameTableRow = 58) must keep the split's HUD row intact while open and
    // after uncover (#4293).
    [Fact]
    public void A_hud_false_box_at_the_maps_bottom_keeps_the_split_HUD_intact_without_hud_true()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset World = Scene.Load("assets/maps/world.tmj");
            FontAsset Ui = Font.Asset("assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Lock }

            void Main()
            {
                Video.Init();
                u8 frame = 0;
                Camera.Init(80, 0, 58);
                while (true)
                {
                    if (frame < 250) { frame += 1; }
                    if (frame == 2) { Hud.Print(Ui, 0, 0, "HPHPHPHP"); }
                    if (frame == 45)
                    {
                        Scene.Cover(rows: 2);
                        Text.Print(Ui, 2, Viewport.Height / 8 - 2, "TALK");
                    }
                    if (frame == 110) { Scene.Uncover(); }
                    Camera.SetPosition(0, 240);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var run = PageRun.Start(source, "samples/shared/emberwick");
        const int Hud = 28;
        run.FramesUntil("frame", 43, () => { });
        Assert.Equal((0, 240), run.Camera);
        Assert.Equal(58, ((run.Cpu.ShownScroll(0).Y / 8) + Hud) % 60);
        var hudBefore = run.Row(Hud);
        Assert.True(hudBefore.Take(8).All(tile => tile != 0), "The split HUD does not show HPHPHPHP before the box.");

        run.FramesUntil("frame", 105, () => Assert.Equal(hudBefore, run.Row(Hud)));
        Assert.True(run.Row(Hud - 2).Skip(2).Take(4).All(tile => tile != 0), "The box text TALK does not show.");

        run.FramesUntil("frame", 155, () => Assert.Equal(hudBefore, run.Row(Hud)));
        run.AssertSafe();
    }

    // A hud: true box under a split budgets its band as rows + 2 + hud beside NesScrollSplit.VideoSafeCycles and
    // retained sprites: a 4-row box (band of 8 rows) fits, while a 16-row box (band of 20 rows) overflows the
    // video-safe window and is refused with RS3100 naming the band's exact row count.
    [Fact]
    public void A_split_HUD_box_is_refused_when_its_band_exceeds_the_video_safe_window()
    {
        string Source(int rows) => SplitHudCoverProgram
            .Replace("ROWS", $"{rows}", StringComparison.Ordinal)
            .Replace("LATER", "rows: 2", StringComparison.Ordinal)
            .Replace("CAMX", "0", StringComparison.Ordinal)
            .Replace("CAMY", "0", StringComparison.Ordinal)
            .Replace("FontAsset Ui", "SpriteAsset Big = Sprite.Asset(\"assets/sprites/boss.aseprite\");\nFontAsset Ui", StringComparison.Ordinal)
            .Replace("Video.WaitVBlank();", "for (u8 i = 0; i < 4; i += 1) { Sprite.Draw(Big, (i16)(i * 40), (i16)(i * 40), 0); }\n        Video.WaitVBlank();", StringComparison.Ordinal);
        var directory = TestRepository.Directory("samples/shared/emberwick");

        NesUnderTest.Instance.Build(Source(4), directory);
        var error = Assert.Throws<CompilerDiagnosticException>(() => NesUnderTest.Instance.Build(Source(16), directory));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.TargetConstructUnsupported, diagnostic.Code);
        Assert.Contains("a column of a dialogue box's band of 20 rows", error.Message, StringComparison.Ordinal);
    }

    // A 4-row hud: true box over a 2-row split HUD (a 9-row band, AIDialogue's shape in samples/emberwick-ai, #4531)
    // fits beside 64 retained sprites and runtime text writes because the band commits only the attribute groups its
    // rows touch; opening and closing across the nametable boundary and the split's rows restores tiles, attributes,
    // and both HUD rows within the modelled video-safe cycle bound.
    [Fact]
    public void A_two_row_split_HUD_four_row_box_fits_the_video_safe_window_and_restores_attributes_across_the_nametable_boundary()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-band-2hud-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/sprites/boss.aseprite"), Path.Combine(directory, "boss.aseprite"));
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: null, rows: 27);
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset World = Scene.Load("field.tmj");
                SpriteAsset Big = Sprite.Asset("boss.aseprite");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    Camera.Init(80, 0, 54);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2)
                        {
                            Hud.Print(Ui, 0, 0, "HP3");
                            Hud.Print(Ui, 0, 1, "BARKLINE");
                        }
                        if (frame == 45)
                        {
                            Scene.Cover(rows: 4, hud: true);
                            Text.Print(Ui, 2, Viewport.Height / 8 - 4, "LINEONE");
                            Text.Print(Ui, 2, Viewport.Height / 8, "OVERHUD");
                        }
                        if (frame == 120) { Scene.Uncover(); }
                        for (u8 i = 0; i < 4; i += 1) { Sprite.Draw(Big, (i16)(i * 40), (i16)(i * 40), 0); }
                        Camera.SetPosition(16, 216);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var videoSafe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
            var modelled = Assert.IsType<long>(videoSafe.KnownUpper);
            Assert.True(modelled <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow, $"Modelled video-safe {modelled} exceeds {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow}.");

            var run = PageRun.Start(NesUnderTest.Of(build));
            run.FramesUntil("frame", 43, () => { });
            // Camera at Y=216: screen row 23 is ring row 50 (last block before split at row 54); the 9-row band spans
            // ring rows 50..58, crossing row 54 into the split's uncovered gap rows 54..58.
            Assert.Equal((16, 216), run.Camera);
            var before = run.Background();
            var hud0Before = run.Row(27);
            var hud1Before = run.Row(28);
            Assert.True(hud0Before.Take(3).All(t => t != 0) && hud1Before.Take(8).All(t => t != 0), "Both split HUD rows should show before the box.");

            run.FramesUntil("frame", 115, () => { });
            Assert.True(run.Row(23).Skip(2).Take(7).All(t => t != 0), "Box text LINEONE did not show.");
            Assert.True(run.Row(27).Skip(2).Take(7).All(t => t != 0), "Box text OVERHUD did not show over the HUD.");

            run.FramesUntil("frame", 190, () => { });
            Assert.Equal(before, run.Background());
            Assert.Equal(hud0Before, run.Row(27));
            Assert.Equal(hud1Before, run.Row(28));

            var writes = run.Cpu.PpuWrites.Where(write => !write.InIrqHandler).Select(write => (write.Cycle, write.RenderingEnabled))
                .Concat(run.Cpu.OamDmaTransfers.Select(dma => (Cycle: dma.Cycle + NesFramePlan.OamDmaCycles, dma.RenderingEnabled)))
                .ToArray();
            var nmiToLastWrite = run.Cpu.NmiObservations.Zip(run.Cpu.NmiObservations.Skip(1))
                .Select(pair => writes.Where(write => write.Cycle >= pair.First.StartCycle && write.Cycle < pair.Second.StartCycle).ToArray())
                .Zip(run.Cpu.NmiObservations)
                .Where(frame => frame.First.Length > 0 && frame.First.All(write => write.RenderingEnabled))
                .Select(frame => frame.First.Max(write => write.Cycle) - frame.Second.StartCycle)
                .Max();
            Assert.True(
                nmiToLastWrite <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow && nmiToLastWrite <= modelled,
                $"VBlank ended writes at {nmiToLastWrite} cycles, past {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow} or modelled {modelled}.");
            run.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A narrow centred scene (tower.tmj cropped to 20x28 tiles, startColumn = -6) under Camera.Follow beside a wide
    // scene (SceneReader.Lead, packed camera) has real tiles on the box rows in columns 6..25 and backdrop margins on
    // the left (columns 0..5, world -6..-1) and right (columns 26..31, world 20..25). Opening Scene.Cover(rows) or
    // Scene.Cover(rows, hud: true), printing into both margins, uncovering, and reopening/turning the page in place
    // must blank and restore every column 0..31 — tiles and attributes — with zero stale glyphs left in either margin
    // and the narrow scene's adjacent columns untouched (#4541).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_box_over_a_narrow_centred_scene_clears_and_restores_both_margins_on_uncover_and_reopen(bool withHud)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-narrow-box-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            var mapRows = withHud ? 13 : 14;
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: null, rows: mapRows);
            NesSceneRowsTests.CropMap(Path.Combine(directory, "tower.tmj"), columns: 10, rows: mapRows);
            var hudSetup = withHud
                ? """
                  Hud.Print(Ui, 0, 0, "HP3");
                  Hud.Print(Ui, 0, 1, "BARKLINE");
                  """
                : "";
            var coverArgs = withHud ? "rows: 4, hud: true" : "rows: 4";
            var source = $$"""
                import RetroSharp.Portable2D;

                SceneAsset Field = Scene.Load("field.tmj");
                SceneAsset Narrow = Scene.Load("tower.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                static class Screen
                {
                    const i16 Rows = Viewport.Height / 8;
                }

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
                        walker.x = 80;
                        walker.y = 72;
                        Scene.Activate(Narrow);
                        Camera.Follow(walker);
                        {{hudSetup}}
                    }

                    void Update()
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 15)
                        {
                            Scene.Cover({{coverArgs}});
                            Text.Print(Ui, 1, Screen.Rows - 4, "LEFT1");
                            Text.Print(Ui, 10, Screen.Rows - 4, "MID1");
                            Text.Print(Ui, 26, Screen.Rows - 4, "RGHT1");
                            {{(withHud ? "Text.Print(Ui, 1, Screen.Rows, \"LHUD1\"); Text.Print(Ui, 26, Screen.Rows, \"RHUD1\");" : "")}}
                        }
                        if (frame == 55) { Scene.Uncover(); }
                        if (frame == 100)
                        {
                            Scene.Cover({{coverArgs}});
                            Text.Print(Ui, 1, Screen.Rows - 4, "LEFT2");
                            Text.Print(Ui, 26, Screen.Rows - 4, "RGHT2");
                        }
                        if (frame == 140)
                        {
                            Scene.Uncover();
                            Scene.Cover({{coverArgs}});
                            Text.Print(Ui, 1, Screen.Rows - 3, "LEFT3");
                            Text.Print(Ui, 26, Screen.Rows - 3, "RGHT3");
                        }
                        if (frame == 180) { Scene.Uncover(); }
                    }

                    void Draw() { }
                }

                void Main()
                {
                    Probe game;
                    Game.Run(ref game);
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var run = PageRun.Start(NesUnderTest.Of(build));
            var playfieldRows = withHud ? 27 : 30;
            var boxTop = playfieldRows - 4;

            run.FramesUntil("game.frame", 14, () => { });
            Assert.Equal(-48, (short)run.Camera.X);
            var scene = run.Background();
            var hud0Before = withHud ? run.Row(27) : [];
            var hud1Before = withHud ? run.Row(28) : [];
            Assert.True(run.Row(boxTop).Skip(6).Take(20).Any(tile => tile != 0), "Expected non-blank narrow-scene tiles on boxTop before covering.");
            for (var r = boxTop; r < playfieldRows; r++)
            {
                var row = run.Row(r);
                Assert.True(row.Take(6).All(tile => tile == 0) && row.Skip(26).All(tile => tile == 0), $"Expected blank margins on row {r} before covering.");
            }

            void AssertMarginsAndSceneRestored()
            {
                for (var r = boxTop; r < playfieldRows; r++)
                {
                    var row = run.Row(r);
                    Assert.True(row.Take(6).All(tile => tile == 0), $"Left margin columns 0..5 on row {r} retained stale glyphs after Scene.Uncover().");
                    Assert.True(row.Skip(26).All(tile => tile == 0), $"Right margin columns 26..31 on row {r} retained stale glyphs after Scene.Uncover().");
                }

                Assert.Equal(scene, run.Background());
                if (withHud)
                {
                    Assert.Equal(hud0Before, run.Row(27));
                    Assert.Equal(hud1Before, run.Row(28));
                }

                for (var r = boxTop; r < playfieldRows; r++)
                {
                    var (sx, sy) = run.Cpu.ShownScroll(r * 8);
                    var ringRow = sy / 8;
                    foreach (var col in Enumerable.Range(0, 6).Concat(Enumerable.Range(26, 6)))
                    {
                        var ringCol = ((sx / 8) + col) % 64;
                        var table = (ringRow / 30 * 2) + (ringCol / 32);
                        var attr = run.Cpu.PpuVram((ushort)(0x23C0 + (table * 0x400) + (ringRow % 30 / 4 * 8) + (ringCol % 32 / 4)));
                        var palette = (attr >> ((ringRow % 30 % 4 / 2 * 4) + (ringCol % 4 / 2 * 2))) & 3;
                        Assert.Equal(0, palette);
                    }
                }
            }

            // First box open: text lands in both left (1..5) and right (26..30) margins.
            run.FramesUntil("game.frame", 54, () => { });
            var page1Top = run.Row(boxTop);
            Assert.True(page1Top.Skip(1).Take(5).All(tile => tile != 0), "Left margin text LEFT1 did not appear in the first box.");
            Assert.True(page1Top.Skip(26).Take(5).All(tile => tile != 0), "Right margin text RGHT1 did not appear in the first box.");

            // First uncover: every column 0..31 (margins + narrow scene tiles + attributes + HUD) is restored cleanly.
            run.FramesUntil("game.frame", 55 + BandFrames, () => { });
            AssertMarginsAndSceneRestored();

            // Second box + in-place page turn: old margin text on boxTop is cleared, new margin text lands on boxTop + 1.
            run.FramesUntil("game.frame", 139, () => { });
            Assert.True(run.Row(boxTop).Skip(1).Take(5).All(tile => tile != 0), "Left margin text LEFT2 did not appear before page turn.");
            run.FramesUntil("game.frame", 179, () => { });
            Assert.True(run.Row(boxTop).All(tile => tile == 0), "Reopening the box left stale glyphs from the previous page on boxTop.");
            var page3Row = run.Row(boxTop + 1);
            Assert.True(page3Row.Skip(1).Take(5).All(tile => tile != 0), "Left margin text LEFT3 did not appear in the reopened box.");
            Assert.True(page3Row.Skip(26).Take(5).All(tile => tile != 0), "Right margin text RGHT3 did not appear in the reopened box.");

            // Second uncover: restored cleanly again.
            run.FramesUntil("game.frame", 180 + BandFrames, () => { });
            AssertMarginsAndSceneRestored();
            run.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A program of these tests and the box it shows: the playfield's last `rows` rows, with no HUD under them.
    private sealed class Box
    {
        private readonly int rows;

        private readonly string counter;

        private Box(PageRun page, int rows, string counter)
        {
            Page = page;
            this.rows = rows;
            this.counter = counter;
        }

        public PageRun Page { get; }

        public (int X, int Y) Camera => Page.Camera;

        // The box's first row: these programs' playfield is the screen, 30 rows, whose last the bottom overscan crops.
        private int Top => 30 - rows;

        // The screen line that shows the first line of the cells the screen finds at the box's first row, and the first
        // the box blanks: a row more where that row is the lower of a 16-pixel colour block.
        private int FirstLine
        {
            get
            {
                var (_, y) = Page.Cpu.ShownScroll(0);
                return (Top * 8) - (y % 8) - (StartsLowerInPair ? 8 : 0);
            }
        }

        // Whether the box's first row is the lower of its pair of colour rows, under the scroll.
        public bool StartsLowerInPair => ((Page.Cpu.ShownScroll(0).Y / 8) + Top) % 2 == 1;

        public static Box Start(string source, string directory = "samples/pause-screen", string counter = "game.frame", int rows = 2) =>
            new(PageRun.Start(source, directory), rows, counter);

        // Runs frame by frame until the program's counter reaches `last`, with `each` after every frame.
        public void Until(int last, Action? each = null) => Page.FramesUntil(counter, last, each ?? (() => { }));

        // The picture down to the bottom overscan, a colour a pixel.
        public string Background() => Page.Background();

        // The cells of the box's row, counted from its first, that show a tile.
        public int Printed(int row) => Page.Row(Top + row).Count(tile => tile != 0);

        // The tiles of `count` cells from a column of the box's row, as the screen finds them under the scroll.
        public int[] Cells(int column, int row, int count) =>
            [.. Page.Row(Top + row).Skip(column).Take(count)];

        // The part of a picture above the box's blank band.
        public string Above(string picture) => picture[..(FirstLine * 256)];

        // The part of a picture from the box's blank band down.
        public string Band(string picture) => picture[(FirstLine * 256)..];

        // The band's lines but the box's row `textRow`, which holds text, show one colour: the row above the box's first
        // where that row is the lower of its pair of colour rows, and the lines under the text's row to the picture's end.
        public void AssertBlankBesideText(int textRow)
        {
            var picture = Background();
            var (_, y) = Page.Cpu.ShownScroll(0);
            var rowLine = ((Top + textRow) * 8) - (y % 8);
            var lines = picture[(FirstLine * 256)..(rowLine * 256)] + picture[((rowLine + 8) * 256)..];
            Assert.True(lines.Distinct().Count() <= 1, "A line of the box's band beside its text is not blank.");
        }

        // Each frame has a picture, and the zone above the box is as it was.
        public void AssertZoneAbove(string scene)
        {
            Assert.True(Page.Run.DisplayOn, "A frame had no picture.");
            Assert.Equal(Above(scene), Above(Background()));
        }

        // The palette each cell of the box's row, counted from its first, takes from its attribute byte, under the scroll.
        public int[] Palettes(int row)
        {
            var (x, y) = Page.Cpu.ShownScroll((Top + row) * 8);
            return
            [
                .. from cell in Enumerable.Range(0, 32)
                   let ringColumn = ((x / 8) + cell) % 64
                   let ringRow = y / 8
                   let table = (ringRow / 30 * 2) + (ringColumn / 32)
                   let attribute = Page.Cpu.PpuVram((ushort)(0x23C0 + (table * 0x400) + (ringRow % 30 / 4 * 8) + (ringColumn % 32 / 4)))
                   select (attribute >> ((ringRow % 30 % 4 / 2 * 4) + (ringColumn % 4 / 2 * 2))) & 3,
            ];
        }

        public void AssertSafe() => Page.AssertSafe();
    }
}
