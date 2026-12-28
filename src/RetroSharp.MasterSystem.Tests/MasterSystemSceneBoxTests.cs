namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;
using PageRun = RetroSharp.MasterSystem.Tests.MasterSystemSceneCoverTests.PageRun;

/// <summary>
/// Scene.Cover(rows) on the Master System and the Game Gear (#4012), in the programs samples/dialogue-box is not: a
/// box whose text changes in place, one that shrinks over a line the scene printed, one opened with tiles changed
/// under it and a camera initialized again under it, in a program with its own loop over a camera that streams only
/// columns, a scene request made under a box, the whole page and a box in turn, and a scene no camera streams. The
/// box's cells are the scene's own under the camera, so each case reads what the screen shows: the rows above the box
/// never change, its rows show blank cells and its text only, and the scene comes back to the pixel.
/// </summary>
[LongRunning]
public sealed class MasterSystemSceneBoxTests
{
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

            void Start()
            {
                walker.x = 290;
                walker.y = WALKERY;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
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

    private static string Zone(int walkerY = 226) => ZoneProgram.Replace("WALKERY", $"{walkerY}", StringComparison.Ordinal);

    // The game changes the box's message: it uncovers and covers the same rows in one update and prints the next
    // line. It also prints above the box while it shows, which is the part of the page that does not show.
    // The camera stands in the middle of the zone, where the box's rows wrap around the name table's, or at the
    // zone's first row, where they do not.
    [Theory]
    [InlineData(false, 226)]
    [InlineData(true, 226)]
    [InlineData(false, 40)]
    [InlineData(true, 40)]
    public void Uncovering_and_covering_the_same_rows_in_one_update_changes_the_box_text_where_it_shows(bool gameGear, int walkerY)
    {
        var box = Box.Start(
            Zone(walkerY).Replace(
                "STEPS",
                """
                if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "ABCDEFGH"); Text.Print(Ui, 2, 2, "UP"); }
                if (frame == 40) { Scene.Uncover(); Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 1, "TSRQ"); }
                if (frame == 70) { Scene.Uncover(); }
                """,
                StringComparison.Ordinal),
            gameGear,
            rows: 2);
        box.Until(19);
        var scene = box.Pixels();
        Assert.True(box.Printed(0) + box.Printed(1) > 12, "The zone leaves the box's rows nearly blank, so a blank box cannot be told from it.");
        Assert.True(walkerY == 40 ? box.CameraY == 0 : box.CameraY % 8 != 0 && box.CameraY / 8 % 28 + box.Run.Screen.Rows > 28,
            $"The camera is at row {box.CameraY}: the run does not show a box at the zone's first row, or one whose rows wrap around the name table's.");

        // The first message, with the zone above the box as it was on every frame.
        box.Until(39, () => Assert.Equal(box.Above(scene), box.Above(box.Pixels())));
        Assert.Equal(8, box.Printed(0));
        Assert.Equal(0, box.Printed(1));
        Assert.DoesNotContain(0, box.Cells(2, 0, 8));

        // The message changes where it shows: each frame's box holds the first line whole, nothing, or the second
        // line, and the zone never shows in its rows.
        box.Until(60, () =>
        {
            Assert.Equal(box.Above(scene), box.Above(box.Pixels()));
            Assert.True(box.Printed(0) is 0 or 8 && box.Printed(1) <= 4, "The zone showed in the box's rows as its message changed.");
            Assert.True(box.Printed(0) == 0 || box.Printed(1) == 0, "The box shows both messages.");
        });
        Assert.Equal(0, box.Printed(0));
        Assert.Equal(4, box.Printed(1));
        Assert.DoesNotContain(0, box.Cells(2, 1, 4));

        box.Until(80);
        Assert.Equal(scene, box.Pixels());
        box.AssertSafe();
    }

    // The scene prints a line, at the name-table cells the screen shows in the first row of a box of three rows; the
    // box covers it, and then shrinks to one row in one update: the two rows it leaves come back with the line. It
    // then grows to three rows again, in one update too.
    [Theory]
    [InlineData(false, 26, 9, 6)]
    [InlineData(true, 0, 6, 6)]
    public void A_box_that_shrinks_gives_back_the_rows_it_leaves_with_the_line_the_scene_printed_there(bool gameGear, int column, int row, int shownColumn)
    {
        var box = Box.Start(
            Zone().Replace(
                "STEPS",
                $$"""
                if (frame == 10) { Text.Print(Ui, {{column}}, {{row}}, "SIGN"); }
                if (frame == 30) { Scene.Cover(rows: 3); Text.Print(Ui, 2, Screen.Rows - 1, "BOX"); }
                if (frame == 50) { Scene.Uncover(); Scene.Cover(rows: 1); Text.Print(Ui, 2, Screen.Rows - 1, "NEW"); }
                if (frame == 80) { Scene.Uncover(); Scene.Cover(rows: 3); Text.Print(Ui, 2, Screen.Rows - 2, "BIG"); }
                if (frame == 110) { Scene.Uncover(); }
                """,
                StringComparison.Ordinal),
            gameGear,
            rows: 3);
        box.Until(9);
        var unprinted = box.Cells(shownColumn, 0, 4);
        box.Until(29);
        var sign = box.Cells(shownColumn, 0, 4);
        Assert.True(sign.Zip(unprinted).All(cell => cell.First != 0 && cell.First != cell.Second), "The line the scene prints does not show in the first row of the box, so the run does not cover a line.");
        var scene = box.Pixels();

        box.Until(49, () => Assert.Equal(box.Above(scene), box.Above(box.Pixels())));
        Assert.Equal((0, 0, 3), (box.Printed(0), box.Printed(1), box.Printed(2)));
        var first = box.Cells(2, 2, 3);

        // One row is the box now, with its new message; the two above it are the zone's, the line among them.
        box.Until(70, () => Assert.Equal(box.Above(scene), box.Above(box.Pixels())));
        Assert.Equal(box.Lines(scene, 0, 2), box.Lines(box.Pixels(), 0, 2));
        Assert.Equal(sign, box.Cells(shownColumn, 0, 4));
        Assert.Equal(3, box.Printed(2));
        Assert.All(box.Cells(2, 2, 3).Zip(first), cell => Assert.NotEqual(cell.First, cell.Second));

        // Three rows again: the line is under the box, whose message is on its second row.
        box.Until(109, () => Assert.Equal(box.Above(scene), box.Above(box.Pixels())));
        Assert.Equal((0, 3, 0), (box.Printed(0), box.Printed(1), box.Printed(2)));

        box.Until(125);
        Assert.Equal(scene, box.Pixels());
        box.AssertSafe();
    }

    // The whole page after a box and a box after the whole page, each in one update: the page shows blank but for its
    // own text at the screen's corner, and the box shows again over the zone as it was. The page comes once the box
    // shows (TURN 40) or while its rows are still being written (TURN 22), and the box comes after it, or the zone.
    [Theory]
    [InlineData(false, 40, true)]
    [InlineData(true, 40, true)]
    [InlineData(false, 22, true)]
    [InlineData(true, 22, true)]
    [InlineData(false, 22, false)]
    [InlineData(true, 22, false)]
    public void The_whole_page_and_a_box_take_each_others_place(bool gameGear, int turn, bool boxAgain)
    {
        var box = Box.Start(
            Zone().Replace(
                "STEPS",
                $$"""
                if (frame == 20) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "ABCDEFGH"); }
                if (frame == {{turn}}) { Scene.Uncover(); Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); }
                if (frame == 70) { Scene.Uncover(); AGAIN }
                if (frame == 110) { Scene.Uncover(); }
                """,
                StringComparison.Ordinal).Replace("AGAIN", boxAgain ? "Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 1, \"TSRQ\");" : "", StringComparison.Ordinal),
            gameGear,
            rows: 2);
        box.Until(19);
        var scene = box.Pixels();
        box.Until(turn - 1);
        Assert.True(turn == 22 ? box.Printed(0) != 0 : box.Printed(0) == 8, "The box does not stand as the run needs it when the page comes: whole, or with rows still to write.");

        box.Until(69);
        Assert.True(box.Run.Run.DisplayOn, "The page does not show.");
        Assert.Equal(box.Run.Screen.Corner, (box.Run.Run.ShownScrollX, box.Run.Run.ShownScrollY));
        Assert.Equal(6, box.Run.Screen.PrintedCells());
        Assert.DoesNotContain(0, box.Run.Screen.Cells(2, 2, 6));

        box.Until(109);
        Assert.True(box.Run.Run.DisplayOn, "The zone does not show.");
        Assert.Equal(box.Above(scene), box.Above(box.Pixels()));
        if (boxAgain)
        {
            Assert.Equal((0, 4), (box.Printed(0), box.Printed(1)));
        }
        else
        {
            Assert.Equal(scene, box.Pixels());
        }

        box.Until(125);
        Assert.Equal(scene, box.Pixels());
        box.AssertSafe();
    }

    // Over runner's stage1, whose camera streams only columns, a program with its own loop walks off the cell grid,
    // changes three tiles under the box's rows and covers them in the same step, and uncovers later; RESTART is its
    // camera initialized again under the box, or nothing. PLAIN is the same program with no box.
    private const string OwnLoopProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            u8 frame = 0;
            u16 x = 0;
            Video.Init();
            Scene.Load("stage1.tmx");
            Camera.Init(312, 0, 40);
            while (true)
            {
                frame += 1;
                if (frame < 12) { x += 3; }
                if (frame == 20)
                {
                    bool first = Scene.SetTile(64, Viewport.Height - 16, "dirt");
                    bool second = Scene.SetTile(96, Viewport.Height - 16, "dirt");
                    bool third = Scene.SetTile(128, Viewport.Height - 16, "dirt");
                    BOX
                }
                RESTART
                if (frame == 50) { Scene.Uncover(); }
                Camera.SetPosition((i16)x, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_program_with_its_own_loop_shows_a_box_over_tiles_it_just_changed_and_gets_them_back_changed(bool gameGear, bool restarts)
    {
        var directory = MasterSystemCameraRestartTests.RunnerStage1WithDirt();
        try
        {
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            var source = OwnLoopProgram.Replace("RESTART", restarts ? "if (frame == 35) { x = 0; Camera.Init(312, 0, 40); }" : "", StringComparison.Ordinal);
            var box = Box.Start(
                source.Replace("BOX", "Scene.Cover(rows: 2); Text.Print(Ui, 2, Viewport.Height / 8 - 2, \"TALK\");", StringComparison.Ordinal),
                gameGear,
                rows: 2,
                directory,
                counter: "frame");
            var plain = Box.Start(source.Replace("BOX", "", StringComparison.Ordinal), gameGear, rows: 2, directory, counter: "frame");
            box.Until(19);
            plain.Until(19);
            Assert.True(box.CameraX % 8 != 0, $"The camera is at {box.CameraX}: the stage is not scrolled by a part of a cell.");
            Assert.Equal(plain.Pixels(), box.Pixels());
            var unchanged = plain.Pixels();

            // From its first frame the box holds blank cells and its text only: no changed tile lands on it. A restart
            // draws the stage again, whole, and the frames that follow open the box again with its text.
            var shown = false;
            for (var frame = 20; frame < 50; frame++)
            {
                box.Until(frame);
                plain.Until(frame);
                var again = restarts && frame is >= 35 and < 44;
                Assert.True(again || box.Run.Run.DisplayOn, "A frame had no picture: the display is off.");
                shown |= box.Printed(0) == 4 && box.Printed(1) == 0 && box.Cells(2, 0, 4).All(tile => tile != 0) && box.Cells(0, 0, 2).Concat(box.Cells(0, 1, 2)).All(tile => tile == 0);
                Assert.True(again || !shown || box.Printed(0) + box.Printed(1) <= 4, $"Frame {frame}: a cell of the stage landed on the box.");
                Assert.True(again || box.Above(plain.Pixels()).SequenceEqual(box.Above(box.Pixels())), $"Frame {frame}: the stage above the box is not the one of the program with no box.");
                Assert.True(frame != 34 || box.Printed(0) == 4, "The box's text does not show before the restart.");
            }

            Assert.True(shown, "The box did not show.");
            Assert.Equal(4, box.Printed(0));
            Assert.DoesNotContain(0, box.Cells(2, 0, 4));
            Assert.NotEqual(unchanged, plain.Pixels()); // the changed tiles show under the box's rows
            Assert.Equal(restarts ? 0 : 33, box.CameraX);

            // The stage comes back with the tiles as the program changed them.
            box.Until(70);
            plain.Until(70);
            Assert.Equal(plain.Pixels(), box.Pixels());
            box.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The field of samples/top-down-rooms under a box; the game then requests the tower, while the box's rows are
    // still being written (AT 22) or once it shows (AT 30), changes a tile and prints a line as the tower loads, where
    // its walker walks on, and covers the same rows again in the tower.
    private const string RequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("assets/maps/field.tmj");
        SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame, ISceneLoaded
        {
            Walker walker;
            u8 frame;
            u8 second;

            void Start()
            {
                walker.x = 290;
                walker.y = 226;
                Scene.Activate(Field);
                Camera.Follow(walker);
                HUD
            }

            // The tower changes a tile and prints its name as it loads, before its first frame.
            void OnSceneLoaded()
            {
                if (Scene.IsActive(Tower))
                {
                    bool opened = Scene.SetTile(160, 240, "chest-open");
                    Text.Print(Ui, 3, 2, "TOWER");
                }
            }

            void Update()
            {
                frame += 1;
                if (frame == 20 && COVERS) { Scene.Cover(rows: 2); }
                if (frame == AT)
                {
                    walker.x = 130;
                    walker.y = 250;
                    Scene.Activate(Tower);
                }
                // In the tower the walker steps to the edge of the follow's dead zone, an eighth of the screen right of
                // the middle, where the camera placed it, and walks on, so the camera follows it on each frame.
                if (Scene.IsActive(Tower) && second < 60) { second += 1; if (second == 1) { walker.x += Viewport.Width / 8; } if (second < 15) { walker.x += 1; } }
                if (second == 20 && COVERS) { Scene.Cover(rows: 2); }
                if (second == 40) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // With HUD, a HUD of sprites whose rows the box covers too (#4282): the tower shows it, as the game that never
    // covered does, and the box over it hides it again.
    [Theory]
    [InlineData(false, 22, false)]
    [InlineData(true, 22, false)]
    [InlineData(false, 30, false)]
    [InlineData(true, 30, false)]
    [InlineData(false, 30, true)]
    [InlineData(true, 22, true)]
    public void A_scene_request_under_a_box_shows_the_new_scene_whole_and_a_box_opens_over_it(bool gameGear, int at, bool hud)
    {
        var source = RequestProgram
            .Replace("AT", $"{at}", StringComparison.Ordinal)
            .Replace("HUD", hud ? "Hud.Print(Ui, 1, 0, \"HP\");" : "", StringComparison.Ordinal)
            .Replace("Scene.Cover(rows: 2)", hud ? "Scene.Cover(rows: 2, hud: true)" : "Scene.Cover(rows: 2)", StringComparison.Ordinal);
        var rows = hud ? 3 : 2;
        var box = Box.Start(source.Replace("COVERS", "true", StringComparison.Ordinal), gameGear, rows, "samples/top-down-rooms");
        var plain = Box.Start(source.Replace("COVERS", "false", StringComparison.Ordinal), gameGear, rows, "samples/top-down-rooms");

        // The tower, as the game that never covered shows it on each frame of its walker's walk, with the line it
        // printed in the name table's cells.
        var walked = new HashSet<int>();
        for (var second = 1; second < 20; second++)
        {
            box.Until(second, "game.second");
            plain.Until(second, "game.second");
            Assert.True(box.Run.Run.DisplayOn == plain.Run.Run.DisplayOn, $"Step {second}: one tower shows and the other does not.");
            Assert.True(!box.Run.Run.DisplayOn || plain.Pixels().SequenceEqual(box.Pixels()), $"Step {second}: the tower is not the one requested over no box.");
            Assert.True(plain.Run.Run.BackgroundCells.SequenceEqual(box.Run.Run.BackgroundCells), $"Step {second}: the tower's name table is not the one requested over no box: its line or its tile lands on another frame.");
            Assert.Equal(plain.Run.Run.ShownScrollX, box.Run.Run.ShownScrollX);
            Assert.Equal(plain.Run.Run.ShownSprites, box.Run.Run.ShownSprites);
            walked.Add(plain.Run.Run.ShownScrollX);
        }

        Assert.Equal(hud, plain.Run.Run.ShownSprites.Any());

        Assert.True(walked.Count > 10, "The camera does not follow the walker through the tower's first frames, so the run does not show a camera that stands.");
        Assert.True(box.Run.Run.DisplayOn, "The tower does not show.");
        Assert.Equal(plain.Pixels(), box.Pixels());
        Assert.DoesNotContain(0, plain.Run.Run.BackgroundCells.Skip((2 * 32) + 3).Take(5));
        Assert.Equal(plain.Run.Run.BackgroundCells, box.Run.Run.BackgroundCells);
        Assert.True(box.Printed(0) + box.Printed(1) > 12, "The tower leaves the box's rows nearly blank, so a blank box cannot be told from it.");

        // The box over it, and the tower back.
        box.Until(39, "game.second");
        Assert.Equal(box.Above(plain.Pixels()), box.Above(box.Pixels()));
        Assert.Equal(0, box.Printed(0) + box.Printed(1));
        Assert.Equal(hud ? 0 : plain.Run.Run.ShownSprites.Count, box.Run.Run.ShownSprites.Count);
        box.Until(59, "game.second");
        Assert.Equal(plain.Pixels(), box.Pixels());
        box.AssertSafe();
    }

    // A cover that takes the HUD's rows too, Scene.Cover(rows, hud: true), over the HUD drawn with sprites under the
    // zone's camera (#4282): a box over the playfield's last two rows and the HUD's, or the whole page. While it shows,
    // the page reaches the screen's last row, a Text.Print at the HUD's row lands there and no HUD sprite shows; a
    // Hud.Print meanwhile, where there is one, changes the HUD unseen, and the uncover gives the zone back to the pixel
    // and the HUD with what it last printed, also when nothing printed to it under the cover. On every frame the HUD's
    // sprites show whole or not at all.
    [Theory]
    [InlineData(false, 2, true)]
    [InlineData(true, 2, true)]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, true)]
    [InlineData(false, 2, false)]
    public void A_cover_of_the_huds_rows_takes_the_sprite_HUD_away_while_it_shows_and_gives_it_back_whole(bool gameGear, int rows, bool reprints)
    {
        var reprint = reprints ? """if (frame == 40) { Hud.Print(Ui, 1, 0, "HP 20"); }""" : "";
        var source = Zone().Replace("STEPS", $$"""
            if (frame == 2) { Hud.Print(Ui, 1, 0, "HP 10"); }
            if (frame == 20) { Scene.Cover(rows: {{rows}}, hud: true); Text.Print(Ui, 1, Screen.Rows - 2, "LYRA"); Text.Print(Ui, 1, Screen.Rows, "BYE."); }
            {{reprint}}
            if (frame == 60) { Scene.Uncover(); }
            """, StringComparison.Ordinal);
        var run = PageRun.Start(source, gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 1;
        ShownCell[] Hud() => [.. run.Run.ShownSprites.Where(sprite => sprite.Y == hudRow * 8).OrderBy(sprite => sprite.X)];
        run.FramesUntil("game.frame", 19, () => { });
        var zone = screen.Pixels();
        var before = Hud();
        Assert.Equal(4, before.Length); // HP 10
        var hidden = 0;
        run.FramesUntil("game.frame", 59, () =>
        {
            var hud = Hud();
            Assert.True(hud.Length == 0 || hud.SequenceEqual(before), $"A frame of the cover shows {hud.Length} of the HUD's 4 sprites, or others.");
            hidden += hud.Length == 0 ? 1 : 0;
        });

        // The page down to the screen's last row: LYRA on the playfield's last row but one, BYE. on the HUD's, and no
        // HUD sprite, though the HUD now reads HP 20 where it printed it again.
        Assert.True(hidden >= 30, $"The HUD's sprites showed on {40 - hidden} of the cover's 40 frames.");
        Assert.Empty(Hud());
        Assert.True(run.Run.DisplayOn, "The cover shows no picture.");
        Assert.Equal(4, run.Printed(hudRow - 2));
        Assert.Equal(0, run.Printed(hudRow - 1));
        Assert.Equal(4, run.Printed(hudRow));
        Assert.DoesNotContain(0, screen.Cells(1, hudRow, 4));

        run.FramesUntil("game.frame", 90, () =>
        {
            var hud = Hud();
            Assert.True(hud.Length == 0 || hud.Length == 4, $"A frame of the uncover shows {hud.Length} of the HUD's 4 sprites.");
        });
        var after = Hud();
        Assert.Equal(zone, screen.Pixels());
        Assert.Equal(before.Select(sprite => (sprite.X, sprite.Y)), after.Select(sprite => (sprite.X, sprite.Y)));
        Assert.Equal(reprints ? 1 : 0, before.Zip(after).Count(pair => pair.First.Tile != pair.Second.Tile)); // HP 10, then HP 20 or HP 10 again
        run.AssertSafe();
    }

    // A box over the HUD's rows that becomes, in one update, a box of the same rows that leaves them: the HUD's row
    // shows the zone again, as it was, with the HUD's sprites whole over it, and the box stays above it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_box_that_stops_covering_the_huds_rows_gives_them_back_to_the_zone_and_the_HUD(bool gameGear)
    {
        var source = Zone().Replace("STEPS", """
            if (frame == 2) { Hud.Print(Ui, 1, 0, "HP 10"); }
            if (frame == 20) { Scene.Cover(rows: 2, hud: true); Text.Print(Ui, 1, Screen.Rows, "BYE."); }
            if (frame == 40) { Scene.Cover(rows: 2); Text.Print(Ui, 1, Screen.Rows - 2, "LYRA"); }
            """, StringComparison.Ordinal);
        var run = PageRun.Start(source, gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 1;
        ShownCell[] Hud() => [.. run.Run.ShownSprites.Where(sprite => sprite.Y == hudRow * 8).OrderBy(sprite => sprite.X)];
        run.FramesUntil("game.frame", 19, () => { });
        var zoneRow = screen.Row(hudRow);
        var before = Hud();
        Assert.Equal(4, before.Length); // HP 10
        run.FramesUntil("game.frame", 39, () => { });
        Assert.Empty(Hud());
        Assert.Equal(4, run.Printed(hudRow));

        run.FramesUntil("game.frame", 70, () =>
        {
            var hud = Hud();
            Assert.True(hud.Length == 0 || hud.SequenceEqual(before), $"A frame shows {hud.Length} of the HUD's 4 sprites, or others.");
        });
        Assert.Equal(before, Hud());
        Assert.Equal(zoneRow, screen.Row(hudRow));
        Assert.Equal(4, run.Printed(hudRow - 2)); // LYRA
        Assert.Equal(0, run.Printed(hudRow - 1));
        run.AssertSafe();
    }

    // Over runner's stage1, a program with its own loop covers the HUD's rows with a box, then uncovers and initializes
    // its camera again in one step: the restart writes the stage again, whole, and the HUD's sprites come back whole.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_restart_in_the_step_that_uncovers_a_box_over_the_huds_rows_gives_the_HUD_back(bool gameGear)
    {
        var directory = MasterSystemCameraRestartTests.RunnerStage1WithDirt();
        try
        {
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            var run = PageRun.Start("""
                import RetroSharp.Portable2D;

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                void Main()
                {
                    u8 frame = 0;
                    u16 x = 0;
                    Video.Init();
                    Scene.Load("stage1.tmx");
                    Camera.Init(312, 0, 40);
                    Hud.Print(Ui, 1, 0, "HP 10");
                    while (true)
                    {
                        frame += 1;
                        if (frame < 12) { x += 3; }
                        if (frame == 20) { Scene.Cover(rows: 2, hud: true); Text.Print(Ui, 1, Viewport.Height / 8, "BYE."); }
                        if (frame == 40) { Scene.Uncover(); x = 0; Camera.Init(312, 0, 40); }
                        Camera.SetPosition((i16)x, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """, gameGear, directory);
            var hudRow = run.Screen.Rows - 1;
            ShownCell[] Hud() => [.. run.Run.ShownSprites.Where(sprite => sprite.Y == hudRow * 8).OrderBy(sprite => sprite.X)];
            run.FramesUntil("frame", 19, () => { });
            var before = Hud();
            Assert.Equal(4, before.Length); // HP 10
            run.FramesUntil("frame", 39, () => { });
            Assert.Empty(Hud());
            Assert.Equal(4, run.Printed(hudRow));
            run.FramesUntil("frame", 70, () => { });
            Assert.Equal(before, Hud());
            Assert.Equal(0, run.Printed(hudRow - 1));
            run.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // samples/top-down-rooms' field under the whole page over the HUD's rows; the game requests the tower under it,
    // which shows with its HUD, as the game that never covered shows it, until the whole page covers it again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scene_request_under_the_whole_page_over_the_huds_rows_shows_the_new_scene_with_its_HUD(bool gameGear)
    {
        var source = RequestProgram
            .Replace("AT", "30", StringComparison.Ordinal)
            .Replace("HUD", "Hud.Print(Ui, 1, 0, \"HP\");", StringComparison.Ordinal)
            .Replace("Scene.Cover(rows: 2)", "Scene.Cover(hud: true)", StringComparison.Ordinal);
        var page = PageRun.Start(source.Replace("COVERS", "true", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var plain = PageRun.Start(source.Replace("COVERS", "false", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        page.FramesUntil("game.frame", 29, () => { });
        Assert.Empty(page.Run.ShownSprites);
        page.FramesUntil("game.second", 19, () => { });
        plain.FramesUntil("game.second", 19, () => { });
        Assert.NotEmpty(plain.Run.ShownSprites);
        Assert.Equal(plain.Run.ShownSprites, page.Run.ShownSprites);
        Assert.Equal(plain.Screen.Pixels(), page.Screen.Pixels());
        page.FramesUntil("game.second", 39, () => { });
        Assert.Empty(page.Run.ShownSprites);
        page.AssertSafe();
    }

    // The zone with no camera, whose HUD is the name table's last row (#4290), and the cover of these tests in place
    // of the program's own.
    private static string FixedSceneWithHud(string steps) =>
        FixedSceneProgram
            .Replace("HUD", "Hud.Print(Ui, 0, 0, \"SCORE 00\");", StringComparison.Ordinal)
            .Replace("if (frame == 25) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, \"TALK\"); }", steps, StringComparison.Ordinal);

    // What the screen's row of a name-table HUD may show while a page takes it and gives it back: the HUD as one of
    // `huds` holds it, whole; a blank row; or the page's four characters from column 1 and nothing else.
    private static bool IsHudOrPageRow(int[] row, params int[][] huds) =>
        huds.Any(row.SequenceEqual) || row.All(cell => cell == 0) || row.Select((cell, column) => (cell != 0) == (column is >= 1 and <= 4)).All(same => same);

    // A cover that takes the HUD's rows too over a HUD in the name table's last row, under no camera (#4290): a box
    // over the playfield's last two rows and the HUD's, or the whole page. While it shows, the page reaches the
    // screen's last row and a Text.Print at the HUD's row lands there; a Hud.Print meanwhile changes the HUD unseen,
    // and the uncover gives the zone back to the pixel and the HUD with what it last printed. Every frame shows the
    // HUD's row whole, blank or with the page's text, and the playfield of the same screen.
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public void A_cover_of_the_huds_rows_takes_the_name_table_HUD_and_gives_it_back_as_last_printed(bool gameGear, int rows)
    {
        var run = PageRun.Start(
            FixedSceneWithHud($$"""
                if (frame == 25) { Scene.Cover(rows: {{rows}}, hud: true); Text.Print(Ui, 2, Screen.Rows - 2, "TALK"); Text.Print(Ui, 1, Screen.Rows, "BYE."); }
                if (frame == 40) { Hud.Print(Ui, 7, 0, "7"); }
                """),
            gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 1;
        var width = (gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem).Capabilities.ScreenPixels.Width;
        IEnumerable<int> Above(int row) => screen.Pixels().Take(row * 8 * width);
        int PlayfieldText() => Enumerable.Range(0, hudRow).Sum(run.Printed);
        run.FramesUntil("game.frame", 24, () => { });
        var before = screen.Row(hudRow);
        var playfield = Above(hudRow).ToList();
        var top = rows == 0 ? 0 : hudRow - rows;
        Assert.True(before.Count(cell => cell != 0) >= 6, "The HUD row is blank.");

        // Each frame with a picture: above the page's first row the zone; and the HUD with the zone under a box or
        // whole, or the page down to the screen's last row.
        void Frame(params int[][] huds)
        {
            Assert.True(rows == 0 || run.Run.DisplayOn, "The display went off for a box.");
            if (!run.Run.DisplayOn)
            {
                return;
            }

            var hud = screen.Row(hudRow);
            Assert.True(IsHudOrPageRow(hud, huds), $"A frame shows the HUD's row as neither the HUD nor the page: {string.Join(',', hud)}.");
            Assert.Equal(playfield.Take(top * 8 * width), Above(top));
            Assert.True(rows != 0 || huds.Any(hud.SequenceEqual) == playfield.SequenceEqual(Above(hudRow)), "A frame shows the HUD over the page, or the zone over the page's last row.");
        }

        run.FramesUntil("game.frame", 49, () => Frame(before));

        // The page down to the screen's last row: TALK on the playfield's last row but one, BYE. on the HUD's.
        Assert.True(run.Run.DisplayOn, "The cover shows no picture.");
        Assert.Equal(4, PlayfieldText() - (rows == 0 ? 0 : Enumerable.Range(0, top).Sum(run.Printed)));
        Assert.Equal(4, run.Printed(hudRow - 2));
        Assert.Equal(4, run.Printed(hudRow));
        Assert.DoesNotContain(0, screen.Cells(1, hudRow, 4));

        var shown = new List<int[]>();
        run.FramesUntil("game.frame", 80, () =>
        {
            if (run.Run.DisplayOn)
            {
                shown.Add(screen.Row(hudRow));
            }
        });
        var after = screen.Row(hudRow);
        Assert.All(shown, hud => Assert.True(IsHudOrPageRow(hud, after), $"A frame of the uncover shows the HUD's row half-drawn: {string.Join(',', hud)}."));
        Assert.Equal(before.Select(cell => cell != 0), after.Select(cell => cell != 0));
        Assert.Equal(1, before.Zip(after).Count(pair => pair.First != pair.Second)); // SCORE 00, SCORE 07
        Assert.Equal(playfield, Above(hudRow));
        run.AssertSafe();
    }

    // A box over the HUD's row that becomes, in one update, a box of the same rows that leaves it: the HUD's row shows
    // the HUD again, with what it printed meanwhile, and the box stays above it, blank again for the line printed then.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_box_that_stops_covering_the_rows_of_a_name_table_HUD_gives_them_back_to_the_HUD(bool gameGear)
    {
        var run = PageRun.Start(
            FixedSceneWithHud("""
                if (frame == 25) { Scene.Cover(rows: 2, hud: true); Text.Print(Ui, 2, Screen.Rows - 2, "TALK"); Text.Print(Ui, 1, Screen.Rows, "BYE."); }
                if (frame == 32) { Hud.Print(Ui, 7, 0, "7"); }
                if (frame == 40) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "LYRA"); }
                """).Replace("if (frame == 50) { Scene.Uncover(); }", "", StringComparison.Ordinal),
            gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 1;
        run.FramesUntil("game.frame", 24, () => { });
        var before = screen.Row(hudRow);
        run.FramesUntil("game.frame", 39, () => { });
        Assert.Equal(4, run.Printed(hudRow));

        var shown = new List<int[]>();
        run.FramesUntil("game.frame", 60, () =>
        {
            Assert.True(run.Run.DisplayOn, "The display went off for a box.");
            shown.Add(screen.Row(hudRow));
        });
        var after = screen.Row(hudRow);
        Assert.All(shown, hud => Assert.True(IsHudOrPageRow(hud, after), $"A frame shows the HUD's row half-drawn: {string.Join(',', hud)}."));
        Assert.Equal(1, before.Zip(after).Count(pair => pair.First != pair.Second)); // SCORE 00, SCORE 07
        Assert.Equal(4, run.Printed(hudRow - 2)); // LYRA
        Assert.Equal(0, run.Printed(hudRow - 1));
        run.AssertSafe();
    }

    // A box closes over a HUD of two rows in the name table, a row a frame, while the game prints on the HUD's first
    // row on every frame up to `last`: a print made after that row was written again, before the box has given the
    // HUD's last row back, shows too.
    [Theory]
    [InlineData(false, 52)]
    [InlineData(false, 53)]
    [InlineData(false, 54)]
    [InlineData(false, 55)]
    [InlineData(true, 54)]
    public void A_Hud_Print_made_while_a_box_gives_the_rows_of_a_name_table_HUD_back_shows(bool gameGear, int last)
    {
        var run = PageRun.Start(
            FixedSceneProgram
                .Replace("HUD", "Hud.Print(Ui, 0, 1, \"SCORE 00\");", StringComparison.Ordinal)
                .Replace(
                    "if (frame == 25) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, \"TALK\"); }",
                    $$"""
                    if (frame == 5 || (frame >= 50 && frame <= {{last}} && frame % 2 == 1)) { Hud.Print(Ui, 0, 0, "A"); }
                    if (frame == 15 || (frame >= 50 && frame <= {{last}} && frame % 2 == 0)) { Hud.Print(Ui, 0, 0, "B"); }
                    if (frame == 25) { Scene.Cover(rows: 2, hud: true); }
                    """,
                    StringComparison.Ordinal),
            gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 2;
        run.FramesUntil("game.frame", 14, () => { });
        var a = screen.Cells(0, hudRow, 1)[0];
        run.FramesUntil("game.frame", 24, () => { });
        var b = screen.Cells(0, hudRow, 1)[0];
        Assert.True(a != 0 && b != 0 && a != b, "The HUD's first row does not show the two letters.");

        run.FramesUntil("game.frame", 49, () => { });
        Assert.Equal(0, run.Printed(hudRow) + run.Printed(hudRow + 1));
        run.FramesUntil("game.frame", 75, () => Assert.True(run.Run.DisplayOn, "The display went off for a box."));
        Assert.Equal(last % 2 == 1 ? a : b, screen.Cells(0, hudRow, 1)[0]);
        Assert.Equal(7, run.Printed(hudRow + 1)); // SCORE 00
        run.AssertSafe();
    }

    // The whole page, shown, begins to cover the HUD's row and then leaves it, each in a cover over the cover: the
    // HUD's row is the page's in between, with the text printed there, and the HUD's before and after, while the
    // page's own line stays.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_whole_page_that_starts_and_stops_covering_the_rows_of_a_name_table_HUD_takes_them_and_gives_them_back(bool gameGear)
    {
        var run = PageRun.Start(
            FixedSceneWithHud("""
                if (frame == 25) { Scene.Cover(); Text.Print(Ui, 2, Screen.Rows - 2, "TALK"); }
                if (frame == 33) { Scene.Cover(hud: true); Text.Print(Ui, 1, Screen.Rows, "BYE."); }
                if (frame == 41) { Scene.Cover(); }
                """),
            gameGear);
        var screen = run.Screen;
        var hudRow = screen.Rows - 1;
        int PageText() => Enumerable.Range(0, hudRow).Sum(run.Printed);
        run.FramesUntil("game.frame", 24, () => { });
        var hud = screen.Row(hudRow);
        var scene = screen.Pixels();

        run.FramesUntil("game.frame", 32, () => { });
        Assert.Equal(hud, screen.Row(hudRow));
        Assert.Equal(4, PageText());

        run.FramesUntil("game.frame", 40, () => Assert.True(!run.Run.DisplayOn || IsHudOrPageRow(screen.Row(hudRow), hud)));
        Assert.Equal(4, run.Printed(hudRow));
        Assert.DoesNotContain(0, screen.Cells(1, hudRow, 4));
        Assert.Equal(4, PageText());

        run.FramesUntil("game.frame", 49, () => Assert.True(!run.Run.DisplayOn || IsHudOrPageRow(screen.Row(hudRow), hud)));
        Assert.True(run.Run.DisplayOn, "The page shows no picture.");
        Assert.Equal(hud, screen.Row(hudRow));
        Assert.Equal(4, PageText());

        run.FramesUntil("game.frame", 65, () => { });
        Assert.Equal(scene, screen.Pixels());
        run.AssertSafe();
    }

    // The same over the HUD drawn with sprites under the zone's camera: its sprites hide while the whole page covers
    // their row and show again, whole, when it leaves it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_whole_page_that_starts_and_stops_covering_the_rows_of_a_sprite_HUD_hides_it_and_shows_it_again(bool gameGear)
    {
        var run = PageRun.Start(
            Zone().Replace("STEPS", """
                if (frame == 2) { Hud.Print(Ui, 1, 0, "HP 10"); }
                if (frame == 20) { Scene.Cover(); }
                if (frame == 30) { Scene.Cover(hud: true); }
                if (frame == 40) { Scene.Cover(); }
                """, StringComparison.Ordinal),
            gameGear);
        var hudRow = run.Screen.Rows - 1;
        ShownCell[] Hud() => [.. run.Run.ShownSprites.Where(sprite => sprite.Y == hudRow * 8).OrderBy(sprite => sprite.X)];
        run.FramesUntil("game.frame", 29, () => { });
        var before = Hud();
        Assert.Equal(4, before.Length); // HP 10
        run.FramesUntil("game.frame", 39, () => { });
        Assert.Empty(Hud());
        run.FramesUntil("game.frame", 49, () => { });
        Assert.Equal(before, Hud());
        run.AssertSafe();
    }

    private const string FixedRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("assets/maps/field.tmj");
        SceneAsset Tower = Scene.Load("assets/maps/tower.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;

            void Start()
            {
                Scene.Activate(Field);
                Hud.Print(Ui, 0, 0, "SCORE 00");
            }

            void Update()
            {
                frame += 1;
                if (frame == 20 && COVERS) { Scene.Cover(COVER); Text.Print(Ui, 1, Viewport.Height / 8, "BYE."); }
                if (frame == 30) { Hud.Print(Ui, 7, 0, "7"); Scene.Activate(Tower); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // samples/top-down-rooms' field with no camera, under a page over the row of its name-table HUD, whole or a box;
    // the game prints on the HUD and requests the tower under it, which shows with the HUD as last printed, as the
    // game that never covered shows it.
    [Theory]
    [InlineData(false, "hud: true")]
    [InlineData(true, "hud: true")]
    [InlineData(false, "rows: 2, hud: true")]
    [InlineData(true, "rows: 2, hud: true")]
    public void A_scene_request_under_a_page_over_the_rows_of_a_name_table_HUD_shows_the_new_scene_with_its_HUD(bool gameGear, string cover)
    {
        var source = FixedRequestProgram.Replace("COVER)", $"{cover})", StringComparison.Ordinal);
        var page = PageRun.Start(source.Replace("COVERS", "true", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var plain = PageRun.Start(source.Replace("COVERS", "false", StringComparison.Ordinal), gameGear, "samples/top-down-rooms");
        var hudRow = page.Screen.Rows - 1;
        page.FramesUntil("game.frame", 29, () => { });
        plain.FramesUntil("game.frame", 29, () => { });
        var hud = plain.Screen.Row(hudRow);
        Assert.True(hud.Count(cell => cell != 0) >= 6, "The HUD row is blank.");
        Assert.Equal(4, page.Printed(hudRow));

        var shown = new List<int[]>();
        page.FramesUntil("game.frame", 60, () =>
        {
            if (page.Run.DisplayOn)
            {
                shown.Add(page.Screen.Row(hudRow));
            }
        });
        plain.FramesUntil("game.frame", 60, () => { });
        var after = plain.Screen.Row(hudRow);
        Assert.Equal(1, hud.Zip(after).Count(pair => pair.First != pair.Second)); // SCORE 00, SCORE 07
        Assert.All(shown, row => Assert.True(IsHudOrPageRow(row, after), $"A frame shows the HUD's row half-drawn: {string.Join(',', row)}."));
        Assert.Equal(plain.Screen.Pixels(), page.Screen.Pixels());
        Assert.Equal(plain.Run.BackgroundCells, page.Run.BackgroundCells);
        page.AssertSafe();
    }

    // samples/repeat-vscroll's strip, which repeats down the screen, so no row of it lies past the scene: its camera
    // scrolls up off the cell grid and stands, and the program shows a box and closes it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_box_shows_over_a_scene_that_repeats_vertically(bool gameGear)
    {
        var sample = TestRepository.Path("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(sample);
        Assert.Contains("    i16 cameraY = 0;\n", source, StringComparison.Ordinal);
        Assert.Contains("        cameraY -= 1;\n", source, StringComparison.Ordinal);
        source = source
            .Replace("    i16 cameraY = 0;\n", "    i16 cameraY = 0;\n    u8 frame = 0;\n", StringComparison.Ordinal)
            .Replace(
                "        cameraY -= 1;\n",
                "        frame += 1;\n        if (frame < 20) { cameraY -= 1; }\n        if (frame == 30) { Scene.Cover(rows: 2); }\n        if (frame == 50) { Scene.Uncover(); }\n",
                StringComparison.Ordinal);
        var box = Box.Start(source, gameGear, rows: 2, "samples/repeat-vscroll", counter: "frame");
        box.Until(29);
        var scene = box.Pixels();
        Assert.True(box.CameraY % 8 != 0, $"The camera is at row {box.CameraY}: the strip is not scrolled by a part of a cell.");
        Assert.True(box.Printed(0) + box.Printed(1) > 8, "The strip leaves the box's rows nearly blank, so a blank box cannot be told from it.");

        box.Until(45, () => Assert.Equal(box.Above(scene), box.Above(box.Pixels())));
        Assert.Equal(0, box.Printed(0) + box.Printed(1));

        box.Until(60);
        Assert.Equal(scene, box.Pixels());
        box.AssertSafe();
    }

    private const string FixedSceneProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        static class Screen
        {
            const i16 Rows = Viewport.Height / 8;
        }

        struct Probe : IGame
        {
            u8 frame;
            u8 set;

            void Start() { HUD }

            void Update()
            {
                frame += 1;
                if (frame == 10)
                {
                    set = Scene.SetTile(64, (Screen.Rows - 2) * 8, "chest-open") ? 2 : 1;
                    Text.Print(Ui, 12, Screen.Rows - 2, "SIGN");
                }
                if (frame == 25) { Scene.Cover(rows: 2); Text.Print(Ui, 2, Screen.Rows - 2, "TALK"); }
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

    // A dialogue box over a scene no camera streams: display stays on every frame, rows above (and any HUD below) stay
    // untouched, box prints land in its rows, and uncover restores the scene with its changed and printed cells.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_box_shows_over_a_scene_no_camera_streams_and_gives_back_changed_and_printed_cells(bool gameGear, bool withHud)
    {
        var source = FixedSceneProgram
            .Replace("HUD", withHud ? "Hud.Print(Ui, 0, 0, \"SCORE 00\");" : "", StringComparison.Ordinal);
        var run = PageRun.Start(source, gameGear, "samples/pause-screen");
        var screen = run.Screen;
        var boxTop = screen.Rows - 2 - (withHud ? 1 : 0);
        var hudRow = screen.Rows - 1;
        run.FramesUntil("game.frame", 9, () => { });
        var initialTop = screen.Row(boxTop);
        run.FramesUntil("game.frame", 24, () => { });
        Assert.Equal(2, run.Run.Byte("game.set"));
        var scene = screen.Pixels();
        var hudBefore = withHud ? screen.Row(hudRow) : [];
        Assert.True(screen.Row(boxTop).Zip(initialTop).Count(cell => cell.First != cell.Second) >= 6, "Neither the changed cell nor the scene's print showed in the box's top row.");
        if (withHud)
        {
            Assert.True(hudBefore.Count(cell => cell != 0) >= 6, "The HUD row is blank.");
        }

        var width = (gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem).Capabilities.ScreenPixels.Width;
        var abovePixels = boxTop * 8 * width;
        run.FramesUntil("game.frame", 49, () =>
        {
            Assert.True(run.Run.DisplayOn, "Display went off while showing a box over a fixed scene.");
            Assert.Equal(scene.Take(abovePixels), screen.Pixels().Take(abovePixels));
            if (withHud)
            {
                Assert.Equal(hudBefore, screen.Row(hudRow));
            }
        });
        Assert.Equal(4, run.Printed(boxTop));
        Assert.Equal(0, run.Printed(boxTop + 1));
        Assert.DoesNotContain(0, screen.Cells(2, boxTop, 4));

        run.FramesUntil("game.frame", 65, () =>
        {
            Assert.True(run.Run.DisplayOn, "Display went off while uncovering a box over a fixed scene.");
        });
        Assert.Equal(scene, screen.Pixels());
        run.AssertSafe();
    }

    // A program of these tests and the box it shows: the playfield's last `rows` rows, with no HUD under them.
    private sealed class Box
    {
        private readonly int rows;

        private readonly string counter;

        private readonly int width;

        private Box(PageRun run, int rows, string counter, MasterSystemProfile profile)
        {
            Run = run;
            this.rows = rows;
            this.counter = counter;
            width = profile.Capabilities.ScreenPixels.Width;
        }

        public PageRun Run { get; }

        public int CameraX => Word(MasterSystemUnderTest.SymbolAddress(Run.Run, "camera.XLow"));

        public int CameraY => Word(MasterSystemUnderTest.SymbolAddress(Run.Run, "camera.YLow"));

        private int Word(int low) => Run.Run.ByteAt(low) | (Run.Run.ByteAt(low + 1) << 8);

        private int Top => Run.Screen.Rows - rows;

        // The screen line that shows the first line of the cells the screen finds at the box's first row: the camera
        // stands a part of a cell down its row, so that many lines above the row.
        private int FirstLine => (Top * 8) - (CameraY % 8);

        public static Box Start(string source, bool gameGear, int rows, string directory = "samples/pause-screen", string counter = "game.frame") =>
            new(PageRun.Start(source, gameGear, directory), rows, counter, gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

        // Runs frame by frame until the program's counter reaches `last`, with `each` after every frame.
        public void Until(int last, Action? each = null) => Run.FramesUntil(counter, last, each ?? (() => { }));

        public void Until(int last, string other) => Run.FramesUntil(other, last, () => { });

        public IReadOnlyList<int> Pixels() => Run.Screen.Pixels();

        // The cells of the box's row, counted from its first, that show a tile.
        public int Printed(int row) => Run.Printed(Top + row);

        // The tiles of `count` cells from a column of the box's row, as the screen finds them under the scroll.
        public int[] Cells(int column, int row, int count) => Run.Screen.Cells(column, Top + row, count);

        // The part of a picture above the box.
        public IEnumerable<int> Above(IReadOnlyList<int> pixels) => pixels.Take(FirstLine * width);

        // The lines of a picture that `count` rows of the box take from its row `row`.
        public IEnumerable<int> Lines(IReadOnlyList<int> pixels, int row, int count) => pixels.Skip((FirstLine + (row * 8)) * width).Take(count * 8 * width);

        public void AssertSafe() => Run.AssertSafe();
    }
}
