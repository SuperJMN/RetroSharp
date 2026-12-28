namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json.Nodes;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static MasterSystemCameraTests;

// A scene narrower than the screen's columns shows once: every column the camera shows outside it holds the blank tile,
// never the scene's columns again, wherever the camera stands (#3330).
[LongRunning]
public sealed class MasterSystemNarrowSceneTests
{
    private const int BootFrames = 10;

    // A program whose camera walks left of a scene narrower than the screen, down while there, right past the scene's
    // right end, up, and back left: every column outside the scene shows the blank tile, those the camera writes as it
    // walks and those the boot drew. The scene of samples/tiled-tall, 16 columns by 40 rows, streams rows and columns;
    // the hall of samples/top-down-rooms (Rooms), shorter than the screen, streams only columns; so does the hall in a
    // program that loads a shorter hall first, its first 5 rows ("bands"), and activates the hall, whose band of rows
    // is the longer; and in such a program, the hall's first 3 cells ("slit"), 6 columns, which the camera starts left of
    // by more than their width.
    [Theory]
    [InlineData("sms", "tall")]
    [InlineData("gg", "tall")]
    [InlineData("sms", "hall")]
    [InlineData("gg", "hall")]
    [InlineData("sms", "bands")]
    [InlineData("gg", "bands")]
    [InlineData("sms", "slit")]
    public void Columns_outside_a_scene_narrower_than_the_screen_show_the_blank_tile_wherever_the_camera_walks(string machineId, string shown)
    {
        var (directory, map, width, height, bottom, top) = shown switch
        {
            "tall" => (TestRepository.Path("samples/tiled-tall"), "assets/maps/tall.tmj", 16, 40, 32, 8),
            "slit" => (Rooms(machineId).Directory, "slit.tmj", 6, 18, 0, 0),
            _ => Hall(Rooms(machineId)),
        };
        var (scenes, start) = shown is "bands" or "slit"
            ? ($"SceneAsset Small = Scene.Load(\"short-hall.tmj\");\nSceneAsset Shown = Scene.Load(\"{map}\");",
                "Scene.BeginActivate(Shown);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")
            : ("", $"Scene.Load(\"{map}\");");
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, {{(shown == "tall" ? "y" : "0")}});
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { x -= 4; if (x == -64) { phase = 1; } }
                    else if (phase == 1) { if (y < {{bottom}}) { y += 4; } else { phase = 2; } }
                    else if (phase == 2) { x += 4; if (x == 96) { phase = 3; } }
                    else if (phase == 3) { if (y > {{top}}) { y -= 4; } else { phase = 4; } }
                    else if (x > -24) { x -= 4; }
                }
            }
            """;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(BootFrames);
        var scene = Narrow(MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, map), profile), width, height);
        (int X, int Y)[] stops = [(-64, 0), (-64, bottom), (96, bottom), (96, top), (-24, top)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 200, $"the camera took more than 200 frames to reach {stops[reached]}.");
            machine.RunFrame();
            var camera = AssertScreenShowsWorld(machine, compiled, scene, $"{machineId} {shown} frame {frame}");
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program that loads the wide field of samples/top-down-rooms, first, and activates its tower, cropped to 9 cells of 16
    // pixels, narrower than the screen and taller (Rooms), with a heart at its cell (6, 2). The camera walks to X -124,
    // left of the tower, where the program, a change a frame, takes the heart and opens chests at cell (1, 3), on screen in the columns
    // the camera last brought into view, (8, 2), whose right column the Master System shows in the screen's last
    // pixels, and (2, 18), below the screen. It walks down, so that row streams in; walks right past the tower's end,
    // where it opens a chest at cell (3, 17), whose columns the screen does not show; walks up and back left, so those
    // columns stream in. The columns outside the tower show the blank tile, and each changed cell shows its new tile
    // where the screen shows the tower, never a copy beside it (#3330, the heart half taken in #3480's note).
    [Theory]
    [InlineData("sms", "")]
    [InlineData("gg", "")]
    [InlineData("sms", "Scene.RepeatHorizontally(Field);")]
    public void A_changed_cell_of_a_narrow_scene_shows_where_the_screen_shows_it_and_nowhere_else(string machineId, string repeat)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("field.tmj");
            SceneAsset Tower = Scene.Load("tower.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{repeat}}
                Scene.BeginActivate(Tower);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                u8 change = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { x -= 4; if (x == -124) { phase = 1; } }
                    else if (phase == 1)
                    {
                        if (change == 0) { Scene.Collect(96, 32, 16, 16, TileKind.Heart); }
                        else if (change == 1) { Scene.SetTile(16, 48, "chest-open"); }
                        else if (change == 2) { Scene.SetTile(128, 32, "chest-open"); }
                        else { Scene.SetTile(32, 288, "chest-open"); phase = 2; }
                        change += 1;
                    }
                    else if (phase == 2) { change += 1; if (change == 6) { phase = 3; } }
                    else if (phase == 3) { y += 4; if (y == 256) { phase = 4; } }
                    else if (phase == 4) { x += 4; if (x == 176) { phase = 5; } }
                    else if (phase == 5) { Scene.SetTile(48, 272, "chest-open"); phase = 6; }
                    else if (phase == 6) { y -= 4; if (y == 200) { phase = 7; } }
                    else if (x > -48) { x -= 4; }
                }
            }
            """;
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var phase = MasterSystemSampleObservation.Variables(compiled)["phase"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var tower = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "tower.tmj"), profile);

        // The heart's cell takes the tiles of the tower's floor at its cell (2, 1), and each opened chest's those of its
        // open chest at (1, 1).
        Func<int, int, int> Changed(params (int X, int Y)[] chests) => Narrow(
            (x, y) => (x >> 1, y >> 1) == (6, 2) ? tower(4 + (x & 1), 2 + (y & 1))
                : chests.Contains((x >> 1, y >> 1)) ? tower(2 + (x & 1), 2 + (y & 1))
                : tower(x, y),
            18,
            60);

        var before = Narrow(tower, 18, 60);
        var leftChanged = Changed((1, 3), (8, 2), (2, 18));
        var allChanged = Changed((1, 3), (8, 2), (2, 18), (3, 17));
        (int X, int Y)[] stops = [(-124, 0), (-124, 256), (176, 256), (176, 200), (-48, 200)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 600, $"the camera took more than 600 frames to reach {stops[reached]}, at {AppliedCamera(machine, compiled)}.");
            machine.RunFrame();
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            // A change shows from the frame after the one that made it.
            var now = machine.Peek(phase);
            (Func<int, int, int> Expected, Func<int, int, int>? Alternative) shows = now switch
            {
                0 => (before, null),
                1 or 2 => (leftChanged, before),
                3 or 4 or 5 => (leftChanged, null),
                6 => (allChanged, leftChanged),
                _ => (allChanged, null),
            };
            var alternative = shows.Alternative;
            var camera = AssertScreenShowsWorld(machine, compiled, shows.Expected, $"{machineId} frame {frame} phase {now}", alternative is null ? null : (x, y) => alternative(x, y));
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program that activates a scene at least as wide as the screen: the field of samples/top-down-rooms (Rooms), 40
    // cells of 16 pixels, or on the Game Gear the whole hall, 10 cells, as wide as its screen. It walks the camera past
    // the scene's right end and then up, so columns and rows stream in there. Where the program declares
    // Scene.RepeatHorizontally the scene repeats past its end; where it does not, the scene shows once, with the blank
    // tile past its end, whatever its width (#3900). A program that does not declare it may also load the hall, narrower
    // than the screen, whose activation descriptor then gives its start (#3330).
    [Theory]
    [InlineData("sms", "field.tmj", "Scene.RepeatHorizontally(Field);", "", 600, 160, 100)]
    [InlineData("gg", "field.tmj", "Scene.RepeatHorizontally(Field);", "", 600, 160, 100)]
    [InlineData("gg", "whole-hall.tmj", "Scene.RepeatHorizontally(Field);", "", 96, 0, 0)]
    [InlineData("sms", "field.tmj", "Scene.RepeatHorizontally(Field);", "SceneAsset Hall = Scene.Load(\"hall.tmj\");", 600, 160, 100)]
    [InlineData("gg", "field.tmj", "Scene.RepeatHorizontally(Field);", "SceneAsset Hall = Scene.Load(\"hall.tmj\");", 600, 160, 100)]
    [InlineData("sms", "field.tmj", "", "", 600, 160, 100)]
    [InlineData("gg", "field.tmj", "", "", 600, 160, 100)]
    [InlineData("gg", "whole-hall.tmj", "", "", 96, 0, 0)]
    [InlineData("sms", "field.tmj", "", "SceneAsset Hall = Scene.Load(\"hall.tmj\");", 600, 160, 100)]
    [InlineData("gg", "field.tmj", "", "SceneAsset Hall = Scene.Load(\"hall.tmj\");", 600, 160, 100)]
    public void A_scene_repeats_past_its_end_only_where_the_program_declares_it(string machineId, string map, string declaration, string narrow, int right, int bottom, int top)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("{{map}}");
            {{narrow}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{declaration}}
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 0;
                i16 y = {{bottom}};
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (x < {{right}}) { x += 4; }
                    else if (y > {{top}}) { y -= 4; }
                }
            }
            """;
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var field = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, map), profile, repeats: declaration.Length != 0);
        for (var frame = 0; AppliedCamera(machine, compiled) != (right, top); frame++)
        {
            Assert.True(frame < 400, $"the camera took more than 400 frames to reach ({right}, {top}), at {AppliedCamera(machine, compiled)}.");
            machine.RunFrame();
            if (machine.DisplayEnabled)
            {
                AssertScreenShowsWorld(machine, compiled, field, $"{machineId} frame {frame}");
            }
        }
    }

    // A Game Gear program that also loads the field, so its camera streams columns, and shows the whole hall, 20
    // columns, as wide as the screen. A box walks right while the pad holds right and collects the heart at the hall's
    // cell (6, 2) when it reaches it: the heart's cell shows the floor of the hall's cell (2, 1) from the next frame on
    // (#3509).
    [Fact]
    public void A_tile_a_walk_takes_in_a_scene_as_wide_as_the_game_gear_screen_shows_its_replacement()
    {
        const string machineId = "gg";
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("field.tmj");
            SceneAsset Hall = Scene.Load("whole-hall.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Hall);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 64;
                i16 cameraX = 0;
                u8 taken = 0;
                while (true)
                {
                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    Input.Poll();
                    if (Input.IsDown(Button.Right)) { x += 2; }
                    taken += Scene.Collect(x, 32, 16, 16, TileKind.Heart);
                }
            }
            """;
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var taken = MasterSystemSampleObservation.Variables(compiled)["taken"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "whole-hall.tmj"), profile);
        var whole = Narrow(hall, 20, 18);
        var collected = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? hall(4 + (x & 1), 2 + (y & 1)) : hall(x, y), 20, 18);
        Assert.NotEqual(whole(12, 4), collected(12, 4));

        machine.RunFrames(BootFrames);
        Assert.Equal(0, machine.Peek(taken));
        AssertScreenShowsWorld(machine, compiled, whole, $"{machineId} before the walk");
        machine.Held.Add("right");
        for (var frame = 0; machine.Peek(taken) == 0; frame++)
        {
            Assert.True(frame < 30, "the walk did not reach the heart in 30 frames.");
            machine.RunFrame();
        }

        machine.RunFrame();
        Assert.Equal(1, machine.Peek(taken));
        AssertScreenShowsWorld(machine, compiled, collected, $"{machineId} after the walk took the heart");
    }

    // On the Game Gear, a 20-column scene that repeats horizontally (whole-hall.tmj) holds 21 columns in the name
    // table: at camera X 4 the screen shows column 0 both at its left edge (pixels 0-3) and a scene's width on at its
    // right edge (pixels 156-159). Changing or collecting a cell of column 0 shows the new tile at both places from
    // the very next displayed frame, whether the scene is activated alongside a wider scene or loaded alone (#3812).
    [Theory]
    [InlineData("activated", "set-tile")]
    [InlineData("single", "set-tile")]
    [InlineData("activated", "collect")]
    [InlineData("single", "collect")]
    public void A_changed_or_collected_cell_shows_at_both_places_of_a_20_column_repeating_game_gear_scene(string layout, string action)
    {
        var (directory, _) = Rooms("gg");
        var wholeHallPath = Path.Combine(directory, "whole-hall.tmj");
        PlaceCell(wholeHallPath, cellX: 0, cellY: 3, gid: 7); // Heart in column 0 so Scene.Collect tests column 0
        var profile = MasterSystemProfile.GameGear;
        var (declarations, start) = layout == "activated"
            ? (
                "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"whole-hall.tmj\");",
                "Scene.RepeatHorizontally(Hall);\n    Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")
            : (
                "",
                "Scene.Load(\"whole-hall.tmj\");\n    Scene.RepeatHorizontally();");
        var changeCall = action == "set-tile"
            ? "changed = Scene.SetTile(0, 32, \"chest-open\");"
            : "changed = Scene.Collect(0, 48, 16, 16, TileKind.Heart);";
        var source = $$"""
            import RetroSharp.Portable2D;

            {{declarations}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 cameraX = 4;
                u8 frames = 0;
                u8 changed = 0;
                while (true)
                {
                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (frames < 40) { frames += 1; }
                    if (frames == 20) { {{changeCall}} }
                }
            }
            """;
        var compiled = Compile(source, directory, profile);
        var vars = MasterSystemSampleObservation.Variables(compiled);
        var (framesVar, changedVar) = (vars["frames"], vars["changed"]);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        var hall = MasterSystemSampleObservation.TiledWorld(wholeHallPath, profile, repeats: true);
        Func<int, int, int> after = action == "set-tile"
            ? (x, y) =>
            {
                var wx = ((x % 20) + 20) % 20;
                return (wx >> 1, y >> 1) == (0, 2) ? hall(2 + (wx & 1), 2 + (y & 1)) : hall(wx, y);
            }
            : (x, y) =>
            {
                var wx = ((x % 20) + 20) % 20;
                return (wx >> 1, y >> 1) == (0, 3) ? hall(4 + (wx & 1), 2 + (y & 1)) : hall(wx, y);
            };
        Assert.NotEqual(hall(0, action == "set-tile" ? 4 : 6), after(0, action == "set-tile" ? 4 : 6));

        for (var frame = 0; machine.Peek(framesVar) < 20; frame++)
        {
            Assert.True(frame < 60, $"{layout} {action}: did not reach frame 20.");
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(changedVar));
        // The very next displayed frame must show the new tile at BOTH column 0 (screen X 0..3) and column 20 (screen X 156..159).
        machine.RunFrame();
        AssertScreenShowsWorld(machine, compiled, after, $"{layout} {action} next frame after change");
        machine.RunFrames(5);
        AssertScreenShowsWorld(machine, compiled, after, $"{layout} {action} settled");
    }

    // Over a tall 20-column repeating Game Gear scene (60 rows), a changed cell in column 0 shows at both places when
    // brought in by a streamed row (SpanCountsRound), when changed in the same frame a vertical step queued its row
    // (EmitJumpWhenCursorsHoldColumn), and when changed in the same frame a horizontal step queued column 20
    // (WritesPerTile > 1 handoff past a waiting column list) (#3812).
    [Fact]
    public void A_tall_20_column_repeating_game_gear_scene_redraws_both_places_across_streamed_edges()
    {
        var (directory, _) = Rooms("gg");
        var tallPath = Path.Combine(directory, "whole-tower.tmj");
        File.Copy(TestRepository.Path("samples/top-down-rooms/assets/maps/tower.tmj"), tallPath, overwrite: true);
        var tallNode = JsonNode.Parse(File.ReadAllText(tallPath))!;
        foreach (var tileset in tallNode["tilesets"]?.AsArray() ?? [])
        {
            if (tileset?["source"]?.GetValue<string>() is string tilesetSource)
            {
                tileset["source"] = Path.GetFileName(tilesetSource);
            }
        }

        TopDownRoomsReference.PlaceOpenChest(tallNode);
        File.WriteAllText(tallPath, tallNode.ToJsonString());
        Crop(tallPath, column => column < 10, clearsObjects: true);
        PlaceCell(tallPath, cellX: 0, cellY: 3, gid: 7); // Heart at (0, 3)

        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("field.tmj");
            SceneAsset Tower = Scene.Load("whole-tower.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Tower);
                Scene.BeginActivate(Tower);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 4;
                i16 y = 0;
                u8 phase = 0;
                u8 done = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0)
                    {
                        // Collect the heart at (0, 3) while resting at camera X 4.
                        Scene.Collect(0, 48, 16, 16, TileKind.Heart);
                        phase = 1;
                    }
                    else if (phase == 1)
                    {
                        // Change cell (0, 10) below the screen, then walk down so its rows stream in via RowLists.
                        Scene.SetTile(0, 160, "chest-open");
                        phase = 2;
                    }
                    else if (phase == 2)
                    {
                        y += 4;
                        if (y == 48) { phase = 3; }
                    }
                    else if (phase == 3)
                    {
                        // Move within tile row 6 to Y 52 without crossing a row edge.
                        y = 52;
                        phase = 4;
                    }
                    else if (phase == 4)
                    {
                        // Request Y 56 so the next Camera.Apply crosses into tile row 7 and queues bottom row 25.
                        y = 56;
                        phase = 5;
                    }
                    else if (phase == 5)
                    {
                        // Camera.Apply just queued row 25 (bottom half of cell (0, 12)); change cell (0, 12) while row 25 waits.
                        Scene.SetTile(0, 192, "chest-open");
                        phase = 6;
                    }
                    else if (phase == 6)
                    {
                        // Move 4 pixels down to Y 60 without crossing a row edge so row 25 (Y 200-203) enters the 144-pixel screen.
                        y = 60;
                        phase = 7;
                    }
                    else if (phase == 7)
                    {
                        // Walk right to X 156 (tile column 19).
                        x += 4;
                        if (x == 156) { phase = 8; }
                    }
                    else if (phase == 8)
                    {
                        // Request X 164 so the next Camera.Apply crosses into tile column 20 and queues world column 0.
                        x = 164;
                        phase = 9;
                    }
                    else if (phase == 9)
                    {
                        // Camera.Apply just queued world column 0 in ColumnLists; change cell (0, 11) in the same frame.
                        Scene.SetTile(0, 176, "chest-open");
                        phase = 10;
                    }
                    else if (phase == 10)
                    {
                        done += 1;
                    }
                }
            }
            """;
        var profile = MasterSystemProfile.GameGear;
        var compiled = Compile(source, directory, profile);
        var vars = MasterSystemSampleObservation.Variables(compiled);
        var (phaseVar, doneVar) = (vars["phase"], vars["done"]);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        var tower = MasterSystemSampleObservation.TiledWorld(tallPath, profile, repeats: true);
        Func<int, int, int> Expected(bool heartTaken, params (int X, int Y)[] chests) => (x, y) =>
        {
            var wx = ((x % 20) + 20) % 20;
            if (heartTaken && (wx >> 1, y >> 1) == (0, 3))
            {
                return tower(4 + (wx & 1), 2 + (y & 1));
            }

            return chests.Contains((wx >> 1, y >> 1)) ? tower(2 + (wx & 1), 2 + (y & 1)) : tower(wx, y);
        };

        var before = Expected(false);
        var afterHeart = Expected(true);
        var afterRow10 = Expected(true, (0, 10));
        var afterRow12 = Expected(true, (0, 10), (0, 12));
        var afterAll = Expected(true, (0, 10), (0, 12), (0, 11));

        for (var frame = 0; machine.Peek(doneVar) < 5; frame++)
        {
            Assert.True(frame < 200, $"tall 20-col test did not finish in 200 frames, phase {machine.Peek(phaseVar)}.");
            machine.RunFrame();
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            var phase = machine.Peek(phaseVar);
            // A change made after WaitVBlank shows on the next frame; once settled (or after the phase advances past it) it must show at both places.
            (Func<int, int, int> Main, Func<int, int, int>? Prev) shows = phase switch
            {
                0 => (before, null),
                1 => (afterHeart, before),
                2 => (afterRow10, afterHeart),
                3 or 4 or 5 => (afterRow10, null),
                6 => (afterRow12, afterRow10),
                7 or 8 or 9 => (afterRow12, null),
                10 when machine.Peek(doneVar) <= 1 => (afterAll, afterRow12),
                _ => (afterAll, null),
            };
            AssertScreenShowsWorld(machine, compiled, shows.Main, $"tall frame {frame} phase {phase}", shows.Prev is null ? null : (x, y) => shows.Prev(x, y));
        }

        Assert.Equal((164, 60), AppliedCamera(machine, compiled));
        AssertScreenShowsWorld(machine, compiled, afterAll, "tall final");
    }

    // On the Master System (where repeating scenes are at least 32 columns wide and HoldsColumnCopies is false), a
    // camera standing past the seam of an 80-column repeating scene (camera X 560, LeftSource 71, span 71..79, 0..22)
    // must still patch changed cells past the seam (column 0 < LeftSource) both when their row streams in via
    // RowLists (SpanCountsRound) and when changed while that row is already queued (EmitJumpWhenCursorsHoldColumn).
    [Fact]
    public void A_streamed_row_crossing_a_repeating_scene_seam_keeps_changed_cells_on_the_master_system()
    {
        var (directory, _) = Rooms("sms");
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("field.tmj");
                Scene.RepeatHorizontally();
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                u8 done = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0)
                    {
                        // Walk right to X 560 (LeftSource 71) so the 32-column span crosses the 80->0 seam.
                        x += 8;
                        if (x == 560) { phase = 1; }
                    }
                    else if (phase == 1)
                    {
                        // Change cell (0, 15) (world Y 240, below the 192-px screen) at column 0 < LeftSource 71.
                        Scene.SetTile(0, 240, "chest-open");
                        phase = 2;
                    }
                    else if (phase == 2)
                    {
                        // Walk down to Y 64 so rows 30-31 (cell (0, 15)) stream in across the seam.
                        y += 4;
                        if (y == 64) { phase = 3; }
                    }
                    else if (phase == 3)
                    {
                        // Request a diagonal step (X 568 crosses into tile 71, Y 60 crosses up into tile 7, queuing top row 7).
                        x = 568;
                        y = 60;
                        phase = 4;
                    }
                    else if (phase == 4)
                    {
                        // Camera.Apply just queued both a column and top row 7 (so the next VBlank fills both jobs and defers
                        // collect_drain); change cell (0, 3) (rows 6-7) at column 0 < LeftSource so row 7 must patch via RowLists.
                        Scene.SetTile(0, 48, "chest-open");
                        phase = 5;
                    }
                    else if (phase == 5)
                    {
                        done += 1;
                    }
                }
            }
            """;
        var profile = MasterSystemProfile.MasterSystem;
        var compiled = Compile(source, directory, profile);
        var vars = MasterSystemSampleObservation.Variables(compiled);
        var (phaseVar, doneVar) = (vars["phase"], vars["done"]);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: false);
        var field = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "field.tmj"), profile, repeats: true);
        Func<int, int, int> Expected(params (int X, int Y)[] chests) => (x, y) =>
        {
            var wx = ((x % 80) + 80) % 80;
            return chests.Contains((wx >> 1, y >> 1)) ? field(2 + (wx & 1), 2 + (y & 1)) : field(wx, y);
        };

        var before = Expected();
        var afterRow15 = Expected((0, 15));
        var afterRow3 = Expected((0, 15), (0, 3));

        for (var frame = 0; machine.Peek(doneVar) < 5; frame++)
        {
            Assert.True(frame < 250, $"sms seam test did not finish in 250 frames, phase {machine.Peek(phaseVar)}.");
            machine.RunFrame();
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            var phase = machine.Peek(phaseVar);
            // At phase 5 (done == 1), top row 7 (world Y 60-63, screen Y 0-3) is already displayed by the committed
            // staged row even though collect_drain was deferred by the diagonal commit's 2 VBlank jobs.
            (Func<int, int, int> Main, Func<int, int, int>? Prev) shows = phase switch
            {
                0 or 1 => (before, null),
                2 => (afterRow15, before),
                3 or 4 => (afterRow15, null),
                _ => (afterRow3, null),
            };
            AssertScreenShowsWorld(machine, compiled, shows.Main, $"sms seam frame {frame} phase {phase}", shows.Prev is null ? null : (x, y) => shows.Prev(x, y));
        }

        Assert.Equal((568, 60), AppliedCamera(machine, compiled));
        AssertScreenShowsWorld(machine, compiled, afterRow3, "sms seam final");
    }

    // A non-repeating narrow Game Gear scene (18 columns, no Scene.RepeatHorizontally anywhere) must stay single-copy:
    // two 16x16 changes fit in one frame and changing column 0 at camera X -8 never leaks a copy into the blank border.
    [Fact]
    public void A_non_repeating_narrow_game_gear_scene_keeps_single_place_redraws()
    {
        var (directory, _) = Rooms("gg");
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("hall.tmj");
                Camera.SetPosition(-8, 0);
                Video.WaitVBlank();
                Camera.Apply();
                u8 first = Scene.SetTile(0, 32, "chest-open");
                u8 second = Scene.SetTile(16, 32, "chest-open");
                u8 done = 0;
                while (true)
                {
                    Camera.SetPosition(-8, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (done < 10) { done += 1; }
                }
            }
            """;
        var profile = MasterSystemProfile.GameGear;
        var compiled = Compile(source, directory, profile);
        var vars = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"), profile);
        var after = Narrow((x, y) => (x >> 1, y >> 1) is (0, 2) or (1, 2) ? hall(2 + (x & 1), 2 + (y & 1)) : hall(x, y), 18, 18);

        for (var frame = 0; machine.Peek(vars["done"]) < 3; frame++)
        {
            Assert.True(frame < 60, "narrow non-repeating test did not finish.");
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(vars["first"]));
        Assert.Equal(1, machine.Peek(vars["second"]));
        AssertScreenShowsWorld(machine, compiled, after, "non-repeating 18-col hall after two changes");
    }

    // In a mixed program with a 20-column repeating scene (Hall), an 18-column non-repeating scene (Narrow), and a
    // 260-column repeating scene (Wide, whose low width byte 4 is below 21 while its high byte is 1):
    // - On Narrow (shows once), changing column 0 draws ONLY its one place (never into the blank border) and two
    //   16x16 changes fit in one frame (EmitJumpWhenActiveWorldHeldOnce for MixesHorizontalRepeat).
    // - On Wide (width 260 >= 21 with WidthLow = 4), changing column 0 draws ONLY its one place (never a bogus copy
    //   4 columns over) and two 16x16 changes fit in one frame (high byte of active width checked).
    // - On Hall (20 columns repeating), one 16x16 change fits per frame (WritesPerTile == 2 reserves 8 of 8 slots so a
    //   second call in the same frame returns 0 instead of overflowing the queue) and draws both places (#3812).
    [Fact]
    public void A_mixed_program_with_a_20_column_repeating_scene_keeps_single_place_scenes_single_and_bounds_the_queue()
    {
        var (directory, _) = Rooms("gg");
        // Build a 260-column (130x9 authored cells) map from whole-hall.tmj so WidthLow = 4 (< 21) and WidthHigh = 1.
        var widePath = Path.Combine(directory, "wide-hall.tmj");
        var hallDoc = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "whole-hall.tmj")))!;
        var hallCells = hallDoc["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        var wideCells = new int[130 * 9];
        for (var row = 0; row < 9; row++)
        {
            for (var col = 0; col < 130; col++)
            {
                var cell = hallCells[(row * 10) + (col % 10)];
                wideCells[(row * 130) + col] = col < 10 ? cell : cell == 2 ? 2 : 1;
            }
        }

        hallDoc["width"] = 130;
        hallDoc["layers"]![0]!["width"] = 130;
        hallDoc["layers"]![0]!["data"] = new JsonArray(wideCells.Select(cell => (JsonNode)cell).ToArray());
        File.WriteAllText(widePath, hallDoc.ToJsonString());

        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("wide-hall.tmj");
            SceneAsset Narrow = Scene.Load("hall.tmj");
            SceneAsset Hall = Scene.Load("whole-hall.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Wide);
                Scene.RepeatHorizontally(Hall);

                // 1. Narrow (18 cols, non-repeating): two changes in one frame must both succeed and never leak into blank border.
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(-8, 0);
                Video.WaitVBlank();
                Camera.Apply();
                u8 narrowFirst = Scene.SetTile(0, 32, "chest-open");
                u8 narrowSecond = Scene.SetTile(16, 32, "chest-open");
                Video.WaitVBlank();
                Camera.Apply();
                u8 stage = 1;
                Video.WaitVBlank();
                Camera.Apply();

                // 2. Wide (260 cols, repeating): two changes in one frame must both succeed and draw only their own places.
                Scene.BeginActivate(Wide);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(4, 0);
                Video.WaitVBlank();
                Camera.Apply();
                u8 wideFirst = Scene.SetTile(0, 32, "chest-open");
                u8 wideSecond = Scene.SetTile(16, 32, "chest-open");
                Video.WaitVBlank();
                Camera.Apply();
                stage = 2;
                Video.WaitVBlank();
                Camera.Apply();

                // 3. Hall (20 cols, repeating): second 16x16 change in the same frame must return 0 (queue cap 8, WritesPerTile 2).
                Scene.BeginActivate(Hall);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.SetPosition(4, 0);
                Video.WaitVBlank();
                Camera.Apply();
                u8 hallFirst = Scene.SetTile(0, 32, "chest-open");
                u8 hallSecond = Scene.SetTile(16, 32, "chest-open");
                while (true)
                {
                    Camera.SetPosition(4, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    stage = 3;
                }
            }
            """;
        var profile = MasterSystemProfile.GameGear;
        var compiled = Compile(source, directory, profile);
        var vars = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);

        var narrow = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"), profile);
        var narrowAfter = Narrow((x, y) => (x >> 1, y >> 1) is (0, 2) or (1, 2) ? narrow(2 + (x & 1), 2 + (y & 1)) : narrow(x, y), 18, 18);
        var wide = MasterSystemSampleObservation.TiledWorld(widePath, profile, repeats: true);
        Func<int, int, int> wideAfter = (x, y) =>
        {
            var wx = ((x % 260) + 260) % 260;
            return (wx >> 1, y >> 1) is (0, 2) or (1, 2) ? wide(2 + (wx & 1), 2 + (y & 1)) : wide(wx, y);
        };
        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "whole-hall.tmj"), profile, repeats: true);
        Func<int, int, int> hallAfter = (x, y) =>
        {
            var wx = ((x % 20) + 20) % 20;
            return (wx >> 1, y >> 1) == (0, 2) ? hall(2 + (wx & 1), 2 + (y & 1)) : hall(wx, y);
        };

        for (var frame = 0; machine.Peek(vars["stage"]) < 1; frame++)
        {
            Assert.True(frame < 60, "did not reach stage 1 (Narrow).");
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(vars["narrowFirst"]));
        Assert.Equal(1, machine.Peek(vars["narrowSecond"]));
        AssertScreenShowsWorld(machine, compiled, narrowAfter, "Narrow after two changes in one frame");

        for (var frame = 0; machine.Peek(vars["stage"]) < 2; frame++)
        {
            Assert.True(frame < 60, "did not reach stage 2 (Wide).");
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(vars["wideFirst"]));
        Assert.Equal(1, machine.Peek(vars["wideSecond"]));
        AssertScreenShowsWorld(machine, compiled, wideAfter, "Wide (260 cols) after two changes in one frame");

        for (var frame = 0; machine.Peek(vars["stage"]) < 3; frame++)
        {
            Assert.True(frame < 60, "did not reach stage 3 (Hall).");
            machine.RunFrame();
        }

        machine.RunFrame();
        Assert.Equal(1, machine.Peek(vars["hallFirst"]));
        Assert.Equal(0, machine.Peek(vars["hallSecond"]));
        AssertScreenShowsWorld(machine, compiled, hallAfter, "Hall after one change showing at both places");
    }

    // A 20-column repeating Game Gear scene under a column-streaming camera shows a column up to twice, so cells
    // whose 2 copies exceed the 8-entry redraw queue (e.g. 32x16 = 8 tiles -> 16 redraws) are refused at compile time
    // by WorldRedrawTarget.ColumnCopies (#3812).
    [Fact]
    public void A_20_column_repeating_game_gear_scene_refuses_cells_whose_copies_overrun_the_redraw_queue()
    {
        var directory = MasterSystemTiledWorldTests.TempDirectory();
        var tilesetPng = Path.Combine(directory, "wide.png");
        TestPng.Write(tilesetPng, 64, 16, (x, _) => x < 32 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        File.WriteAllText(Path.Combine(directory, "wide.tsj"), """
            {
              "columns": 2,
              "image": "wide.png",
              "imageheight": 16,
              "imagewidth": 64,
              "margin": 0,
              "name": "wide",
              "spacing": 0,
              "tilecount": 2,
              "tiledversion": "1.10.2",
              "tileheight": 16,
              "tilewidth": 32,
              "tiles": [
                { "id": 0, "properties": [{ "name": "name", "type": "string", "value": "a" }] },
                { "id": 1, "properties": [{ "name": "name", "type": "string", "value": "b" }] }
              ],
              "type": "tileset",
              "version": "1.10"
            }
            """);
        File.WriteAllText(Path.Combine(directory, "scene.tmj"), $$"""
            {
              "height": 9,
              "infinite": false,
              "layers": [
                {
                  "data": [{{string.Join(",", Enumerable.Repeat(1, 5 * 9))}}],
                  "height": 9,
                  "id": 1,
                  "name": "scene",
                  "opacity": 1,
                  "type": "tilelayer",
                  "visible": true,
                  "width": 5,
                  "x": 0,
                  "y": 0
                }
              ],
              "nextlayerid": 2,
              "nextobjectid": 1,
              "orientation": "orthogonal",
              "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
              "renderorder": "right-down",
              "tiledversion": "1.10.2",
              "tileheight": 16,
              "tilesets": [{ "firstgid": 1, "source": "wide.tsj" }],
              "tilewidth": 32,
              "type": "map",
              "version": "1.10",
              "width": 5
            }
            """);
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("scene.tmj");
                Scene.RepeatHorizontally();
                i16 cameraX = 4;
                while (true)
                {
                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    Scene.SetTile(0, 0, "b");
                }
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory, MasterSystemProfile.GameGear),
            RetroSharp.Core.DiagnosticCodes.SdkOperationTarget,
            """Scene.SetTile(0, 0, "b")""");
        Assert.Contains("shows up to 2 times", error.Message);
        Assert.Contains("16 tiles to redraw", error.Message);
    }

    private static void PlaceCell(string path, int cellX, int cellY, int gid)
    {
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        var width = (int)map["width"]!;
        map["layers"]![0]!["data"]![(cellY * width) + cellX] = gid;
        File.WriteAllText(path, map.ToJsonString());
    }

    // The follow over the field, 80 columns, 640 pixels, whose target walks right past its last column: the camera
    // follows it past the scene's last screen, where the field shows again, only where the scene declares
    // Scene.RepeatHorizontally(Field); otherwise it stops at the scene's last screen, as it does at a scene's last row (#3900, #4016).
    [Theory]
    [InlineData("sms", "field.tmj", "Scene.RepeatHorizontally(Field);", 384, true)]
    [InlineData("gg", "field.tmj", "Scene.RepeatHorizontally(Field);", 480, true)]
    [InlineData("sms", "field.tmj", "", 384, false)]
    [InlineData("gg", "field.tmj", "", 480, false)]
    // The whole hall is as wide as the Game Gear's screen, so only a request with no bound on X moves the camera over it.
    [InlineData("gg", "whole-hall.tmj", "Scene.RepeatHorizontally(Field);", 0, true)]
    [InlineData("gg", "whole-hall.tmj", "", 0, false)]
    // A declaration in the arm a constant condition does not take is none, for the follow as for the scenes.
    [InlineData("sms", "field.tmj", "if (Viewport.Width == 0) { Scene.RepeatHorizontally(Field); }", 384, false)]
    // An unmodified SceneAsset local alias resolves identically for Camera.Follow and static setup (#4016), even when
    // a sibling scope writes an unrelated local of the same name.
    [InlineData("sms", "field.tmj", "SceneAsset s = Field; Scene.RepeatHorizontally(s);", 384, true)]
    [InlineData("sms", "field.tmj", "if (Viewport.Width != 0) { SceneAsset s = Field; Scene.RepeatHorizontally(s); } u8 i = 0; while (i < 2) { u8 s = i; s += 1; i = s; }", 384, true)]
    public void The_follow_takes_the_camera_past_the_scene_s_last_screen_only_where_the_scenes_repeat(string machineId, string map, string declaration, int lastScreen, bool passes)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("{{map}}");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct FollowGame : IGame
            {
                Target target;

                void Start() { Camera.Follow(target); }

                void Draw() { }

                void Update() { if (target.x < 1000) { target.x += 4; } }
            }

            void Main()
            {
                {{declaration}}
                FollowGame game;
                Game.Run(ref game);
            }
            """;
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var field = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, map), profile, repeats: passes);
        var farthest = 0;
        for (var frame = 0; frame < 400; frame++)
        {
            machine.RunFrame();
            if (machine.DisplayEnabled)
            {
                farthest = Math.Max(farthest, AssertScreenShowsWorld(machine, compiled, field, $"{machineId} frame {frame}").X);
            }
        }

        Assert.Equal(passes, farthest > lastScreen);
        Assert.True(farthest >= lastScreen, $"the camera reached X {farthest}, short of the scene's last screen at {lastScreen}.");
    }

    // A program whose scenes repeat horizontally (Scene.RepeatHorizontally) and whose camera walks right over the field,
    // 80 columns, until it stands a whole field past column 0, where the screen shows the field from its first column
    // again, at other name-table columns than those that held them at the start, 80 being no multiple of the name
    // table's 32. There it collects the gem at the field's cell (7, 13), which shows the floor of the cell (6, 13) from
    // the next frame on (#3509). So it does in a program that also loads a scene of another size, the whole hall, 20
    // columns, as wide as the Game Gear's screen, so the routines read the active scene's size.
    [Theory]
    [InlineData("sms", "")]
    [InlineData("gg", "")]
    [InlineData("sms", "SceneAsset Hall = Scene.Load(\"hall.tmj\");")]
    [InlineData("gg", "SceneAsset Hall = Scene.Load(\"hall.tmj\");")]
    [InlineData("gg", "SceneAsset Hall = Scene.Load(\"whole-hall.tmj\");")]
    public void A_tile_taken_while_the_camera_stands_a_whole_scene_past_column_0_shows_its_replacement(string machineId, string narrow)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Field = Scene.Load("field.tmj");
            {{narrow}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Field);
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 0;
                i16 y = 112;
                u8 rest = 0;
                u8 taken = 0;
                u8 returned = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (x < 640) { x += 4; }
                    else if (rest < 4) { rest += 1; }
                    else if (taken == 0) { taken += Scene.Collect(112, 208, 16, 16, TileKind.Gem); }
                    else if (returned == 0) { if (y > 0) { y -= 4; } else { returned = 1; } }
                    else if (y < 112) { y += 4; }
                }
            }
            """;
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var taken = variables["taken"];
        var returned = variables["returned"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var field = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "field.tmj"), profile, repeats: true);
        Func<int, int, int> collected = (x, y) => ((x % 80) >> 1, y >> 1) == (7, 13) ? field(12 + (x & 1), 26 + (y & 1)) : field(x, y);
        Assert.NotEqual(field(14, 26), collected(14, 26));

        for (var frame = 0; machine.Peek(taken) == 0; frame++)
        {
            Assert.True(frame < 400, $"the camera took more than 400 frames to stand a field past column 0 and collect, at {AppliedCamera(machine, compiled)}.");
            machine.RunFrame();
            if (machine.DisplayEnabled)
            {
                AssertScreenShowsWorld(machine, compiled, field, $"{machineId} frame {frame}", (x, y) => collected(x, y));
            }
        }

        machine.RunFrame();
        Assert.Equal(1, machine.Peek(taken));
        Assert.Equal((640, 112), AssertScreenShowsWorld(machine, compiled, collected, $"{machineId} after the collect"));

        // Scroll the collected row off screen and back on so EmitRowQueued streams it back while standing past width.
        var sawReturn = false;
        for (var frame = 0; frame < 200 && !sawReturn; frame++)
        {
            machine.RunFrame();
            var pos = AssertScreenShowsWorld(machine, compiled, collected, $"{machineId} scroll back frame {frame}");
            if (machine.Peek(returned) != 0 && pos == (640, 112))
            {
                sawReturn = true;
            }
        }

        Assert.True(sawReturn, "the camera did not scroll the collected row off screen and back on.");
    }

    // A program that activates both a repeating scene and a non-repeating scene of the same size (so WorldActivation
    // carries no size table) or of different sizes: over the repeating scene, scrolling past its right edge and
    // vertically repeats its columns and rows; after activating the non-repeating scene, scrolling past its right edge
    // and vertically shows the blank tile outside it (#4016).
    [Theory]
    [InlineData("sms", "field.tmj", 600, 160, 100)]
    [InlineData("sms", "hall.tmj", 96, 0, 0)]
    [InlineData("gg", "field.tmj", 600, 160, 100)]
    public void A_program_that_mixes_repeating_and_non_repeating_scenes_switches_behaviour_on_activation(
        string machineId, string boundedMap, int boundedRight, int boundedBottom, int boundedTop)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Repeating = Scene.Load("field.tmj");
            SceneAsset Bounded = Scene.Load("{{boundedMap}}");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Repeating);
                Scene.BeginActivate(Repeating);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 0;
                i16 y = 160;
                u8 hold = 0;
                u8 stage = 0;
                while (true)
                {
                    if (stage == 0)
                    {
                        Camera.SetPosition(x, y);
                        Video.WaitVBlank();
                        Camera.Apply();
                        if (x < 600) { x += 4; }
                        else if (y > 100) { y -= 4; }
                        else if (hold < 4) { hold += 1; }
                        else
                        {
                            Scene.BeginActivate(Bounded);
                            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                            x = 0;
                            y = {{boundedBottom}};
                            stage = 1;
                        }
                    }
                    else
                    {
                        Camera.SetPosition(x, y);
                        Video.WaitVBlank();
                        Camera.Apply();
                        if (x < {{boundedRight}}) { x += 4; }
                        else if (y > {{boundedTop}}) { y -= 4; }
                    }
                }
            }
            """;
        var rooms = Rooms(machineId);
        var (directory, _) = rooms;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var stageAddr = MasterSystemSampleObservation.Variables(compiled)["stage"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var repeating = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "field.tmj"), profile, repeats: true);
        var rawBounded = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, boundedMap), profile, repeats: false);
        var (_, _, hallWidth, hallHeight, _, _) = Hall(rooms);
        var bounded = boundedMap == "hall.tmj"
            ? Narrow(rawBounded, hallWidth, hallHeight)
            : rawBounded;
        var sawRepeatingEnd = false;
        var sawBoundedEnd = false;
        for (var frame = 0; frame < 800 && !sawBoundedEnd; frame++)
        {
            machine.RunFrame();
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            if (machine.Peek(stageAddr) == 0)
            {
                var pos = AssertScreenShowsWorld(machine, compiled, repeating, $"{machineId} repeating frame {frame}");
                sawRepeatingEnd |= pos == (600, 100);
            }
            else
            {
                var pos = AssertScreenShowsWorld(machine, compiled, bounded, $"{machineId} bounded frame {frame}");
                sawBoundedEnd |= pos == (boundedRight, boundedTop);
            }
        }

        Assert.True(sawRepeatingEnd, "the camera did not finish scrolling past the repeating scene's right edge.");
        Assert.True(sawBoundedEnd, "the camera did not finish scrolling past the non-repeating scene's right edge.");
    }

    // Camera.Follow over a program that activates both a repeating scene (declared through a setup helper) and a
    // non-repeating scene of the same size: over the repeating scene the follow crosses its last screen (X > 384) and
    // wraps; once the non-repeating scene is activated the follow stops at its last screen (X == 384) (#4016).
    [Theory]
    [InlineData("EnableRepeat(Repeating);")]
    [InlineData("SceneAsset s = Repeating; EnableRepeat(s);")]
    public void The_follow_clamps_x_only_on_non_repeating_scenes_when_a_program_mixes_both(string declaration)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Repeating = Scene.Load("field.tmj");
            SceneAsset Bounded = Scene.Load("field.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct MixedFollowGame : IGame
            {
                Target target;
                u8 switched;

                void Start()
                {
                    Scene.Activate(Repeating);
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (switched == 0)
                    {
                        if (target.x < 680) { target.x += 4; }
                        if (Camera.X() > 416)
                        {
                            switched = 1;
                            target.x = 320;
                            Scene.Activate(Bounded);
                        }
                    }
                    else if (target.x < 700)
                    {
                        target.x += 4;
                    }
                }
            }

            void EnableRepeat(SceneAsset scene) { Scene.RepeatHorizontally(scene); }

            void Main()
            {
                {{declaration}}
                MixedFollowGame game;
                Game.Run(ref game);
            }
            """;
        var (directory, _) = Rooms("sms");
        var profile = Profile("sms");
        var compiled = Compile(source, directory, profile);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: false);
        var repeating = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "field.tmj"), profile, repeats: true);
        var bounded = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "field.tmj"), profile, repeats: false);
        var repeatingMaxX = 0;
        var boundedMaxX = 0;
        var switchedAt = -1;
        for (var frame = 0; frame < 750; frame++)
        {
            machine.RunFrame();
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            var activeWorld = machine.Peek(compiled.RamAddress("world activation.ActiveWorld"));
            if (activeWorld == 1)
            {
                repeatingMaxX = Math.Max(repeatingMaxX, AssertScreenShowsWorld(machine, compiled, repeating, $"repeating frame {frame}").X);
            }
            else if (activeWorld == 2)
            {
                if (switchedAt < 0)
                {
                    switchedAt = frame;
                }

                boundedMaxX = Math.Max(boundedMaxX, AssertScreenShowsWorld(machine, compiled, bounded, $"bounded frame {frame}").X);
            }
        }

        Assert.True(switchedAt >= 0, "the game never activated the non-repeating scene.");
        Assert.True(repeatingMaxX > 384, $"repeating scene camera stopped at X {repeatingMaxX}, expected > 384.");
        Assert.Equal(384, boundedMaxX);
    }

    // A program whose camera, which never moves vertically, stands left of the hall, whose walls are solid: 16 pixels
    // on the Master System, whose screen blanks its first column, 8 on the Game Gear. It asks Camera.AabbTiles about a
    // box over each wall and a box over the column beside each wall outside the hall, where the scene's columns would
    // repeat its other wall: the walls are found, and nothing outside the hall, where the screen shows the blank tile
    // (#3330).
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_camera_query_finds_nothing_outside_a_narrow_scene(string machineId)
    {
        var (directory, columns) = Rooms(machineId);
        var left = machineId == "gg" ? 8 : 16;
        var right = left + (columns * 16);
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("hall.tmj");
                u8 leftOutside = 9;
                u8 leftWall = 9;
                u8 rightWall = 9;
                u8 rightOutside = 9;
                u8 frames = 0;
                i16 x = -{{left}};
                while (true)
                {
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    frames += 1;
                    if (frames == 30)
                    {
                        leftOutside = Camera.AabbTiles({{left - 8}}, 32, 8, 16, CollisionFlag.Solid);
                        leftWall = Camera.AabbTiles({{left}}, 32, 8, 16, CollisionFlag.Solid);
                        rightWall = Camera.AabbTiles({{right - 8}}, 32, 8, 16, CollisionFlag.Solid);
                        rightOutside = Camera.AabbTiles({{right}}, 32, 8, 16, CollisionFlag.Solid);
                    }
                }
            }
            """;
        var compiled = Compile(source, directory, Profile(machineId));
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: machineId == "gg");
        machine.RunFrames(60);

        var hall = Narrow(MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"), Profile(machineId)), columns * 2, 18);
        Assert.Equal((-left, 0), AssertScreenShowsWorld(machine, compiled, hall, machineId));
        Assert.Equal(
            (0, 1, 1, 0),
            (machine.Peek(variables["leftOutside"]), machine.Peek(variables["leftWall"]), machine.Peek(variables["rightWall"]), machine.Peek(variables["rightOutside"])));
    }

    // Camera.AabbTiles and Camera.AabbHitTop at a negative screen X, an i16, read the columns left of the camera (#4131):
    // the camera stands at `cameraX` over a scene with a solid wall down each side, a cell of 16 pixels wide (Rooms),
    // and a box 8 pixels wide at each screen X of `screenXs` finds the wall or not, as `hits` says; Camera.AabbHitTop at
    // the first finds the wall's top row at world Y 32, and Camera.AabbTiles at the first as a constant answers as at
    // the variable. Over the cropped hall ("hall.tmj"), which the screen shows once, the camera stands at X 34, two
    // pixels into a tile, so the camera's fine X counts: -34 finds the left wall, at world X 0; -38 reaches into it from
    // left of the scene; -42 lies wholly left of the scene; -18 lies over the floor. Over a scene that repeats, loaded or
    // activated, the camera stands at X 2 and the columns count round: -10 finds the right wall, -6 both walls, -26 and
    // -42 the floor. The Master System repeats only scenes as wide as its screen or wider, so there the scene is the
    // field ("field.tmj": 80 columns); the Game Gear's is the whole hall ("whole-hall.tmj": 20 columns), on which, past
    // the screen's right edge, 310 counts round to the right wall, and 250, whose box's last probe carries past 255, to
    // the floor. Over the field with the camera at X 380, past the screen's right edge, 260 counts round to the left
    // wall, at column 0, and 250 reaches the right wall from inside a byte. A screen X narrowed to its low byte, 222 for
    // -34, read a column past the scene instead, 246 for -10 the floor, and 4 for 260 the floor. A program that opens the
    // left wall's cell under the boxes with Scene.SetTile (at world X `openX`) reads the boxes from their world X, the
    // camera's X plus the signed screen X: the hall's left wall reads open, and over a repeating scene, activated or
    // single (#4136), the guard counts the box's columns round the scene's width so changes on wrapped columns (at a
    // negative screen X, straddling column 0, or past the right edge) are read through the guard. Over the hall's top wall (`y` 0) the box at -42, wholly left of the scene, still finds nothing, and the
    // others find the wall. A program with no constant screen X (`constant` false) reads the boxes at the variable
    // alone, whose word the routine serves without a constant's. The camera moves a few pixels a frame, so the boxes
    // are read once it stands still.
    [Theory]
    [InlineData("sms", "hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("gg", "hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("sms", "field.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("sms", "field.tmj", true, 380, new[] { -26, 260, 250, 200 }, new[] { 0, 1, 1, 0 }, -1, false)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -6, 310, 250, -26 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("sms", "hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 0, 0, 0, 0 }, 0, false)]
    [InlineData("gg", "hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 0, 0, 0, 0 }, 0, false)]
    [InlineData("sms", "field.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, 0, true)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, 0, true)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 0, 1, 0, 0 }, 144, true)]
    [InlineData("sms", "field.tmj", true, 2, new[] { -10, -6, 1270, 638 }, new[] { 0, 1, 0, 1 }, 624, false)]
    [InlineData("sms", "field.tmj", true, 380, new[] { -382, 260, 250, 200 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -10, -6, 310, 158 }, new[] { 0, 1, 0, 1 }, 144, false)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -6, 158, -10, 250 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("sms", "hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 1 }, -1, false, 0)]
    [InlineData("gg", "whole-hall.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false, 32, false)]
    public void A_camera_query_at_a_negative_screen_x_reads_the_columns_left_of_the_camera(
        string machineId, string map, bool repeats, int cameraX, int[] screenXs, int[] hits, int openX, bool activate, int y = 32, bool constant = true)
    {
        var scenes = activate ? $"SceneAsset Shown = Scene.Load(\"{map}\");" : "";
        var show = activate
            ? "Scene.RepeatHorizontally(Shown); Scene.BeginActivate(Shown); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }"
            : $"Scene.Load(\"{map}\"); {(repeats ? "Scene.RepeatHorizontally();" : "")}";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            {{scenes}}

            void Main()
            {
                Video.Init();
                {{show}}
                i16 hit0 = 9;
                i16 hit1 = 9;
                i16 hit2 = 9;
                i16 hit3 = 9;
                i16 top = 9;
                i16 constant = 9;
                i16 screenX = 0;
                u8 frames = 0;
                while (true)
                {
                    Camera.SetPosition({{cameraX}}, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (frames < 71) { frames += 1; }
                    {{(openX >= 0 ? $"if (frames == 20) {{ Scene.SetTile({openX}, 32, \"floor\"); }}" : "")}}
                    if (frames == 70)
                    {
                        screenX = {{screenXs[0]}};
                        hit0 = Camera.AabbTiles(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        top = Camera.AabbHitTop(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        {{(constant ? $"constant = Camera.AabbTiles({screenXs[0]}, {y}, 8, 16, CollisionFlag.Solid);" : "")}}
                        screenX = {{screenXs[1]}};
                        hit1 = Camera.AabbTiles(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        screenX = {{screenXs[2]}};
                        hit2 = Camera.AabbTiles(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        screenX = {{screenXs[3]}};
                        hit3 = Camera.AabbTiles(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                    }
                }
            }
            """;
        var (directory, _) = Rooms(machineId);
        var compiled = Compile(source, directory, Profile(machineId));
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: machineId == "gg");
        machine.RunFrames(120);

        (string Name, int Value)[] expected =
        [
            ("hit0", hits[0]), ("hit1", hits[1]), ("hit2", hits[2]), ("hit3", hits[3]), ("top", hits[0] == 1 ? y : -1),
            ("constant", constant ? hits[0] : 9),
        ];
        Assert.Equal(
            expected,
            expected.Select(probe => (probe.Name, (int)(short)(machine.Peek(variables[probe.Name]) | machine.Peek((ushort)(variables[probe.Name] + 1)) << 8))));
    }

    // A program over the hall, 20 columns wide, that takes its heart, at its cell (6, 2) of 16 pixels (Rooms), and then
    // starts the camera over with Camera.Init, which draws the boot's screen again with the changed cells, and moves the
    // camera 4 pixels right. The Master System's name table column 0, which the boot draws for world column 32, right
    // of the hall, shows the blank tile at the screen's right edge, not the floor of the heart's cell, whose world column
    // 32 mod 20 is (#3330).
    [Fact]
    public void A_camera_started_over_shows_no_changed_cell_right_of_a_narrow_scene()
    {
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("hall.tmj");
                Camera.Init(20, 0, 18);
                i16 x = 0;
                u8 frames = 0;
                while (true)
                {
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    frames += 1;
                    if (frames == 10)
                    {
                        Scene.Collect(96, 32, 16, 16, TileKind.Heart);
                        Camera.Init(20, 0, 18);
                    }

                    if (frames == 40) { x = 4; }
                }
            }
            """;
        var (directory, _) = Rooms("sms");
        var compiled = Compile(source, directory, MasterSystemProfile.MasterSystem);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(60);
        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"));
        var taken = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? hall(4 + (x & 1), 2 + (y & 1)) : hall(x, y), 20, 18);

        Assert.Equal((4, 0), AssertScreenShowsWorld(machine, compiled, taken, "after the restart"));
    }

    // samples/top-down-rooms on the Master System: Start activates the hall, 20 columns wide, and the follow holds the
    // camera at its start, 48 pixels left of it and 24 above its 18 rows, where the activation put it; the screen shows
    // the hall once, centred, with the blank tile either side and above and below, not a second hall (#3330, #3524,
    // #3635).
    [Fact]
    public void The_top_down_rooms_hall_shows_once_centred_on_the_master_system()
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        var compiled = Compile(File.ReadAllText(Path.Combine(directory, "src", "main.rcs")), directory, MasterSystemProfile.MasterSystem);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        for (var frame = 0; !machine.DisplayEnabled; frame++)
        {
            Assert.True(frame < 120, "The sample never showed the hall.");
            machine.RunFrame();
        }

        machine.RunFrames(4);
        var hall = Narrow(MasterSystemSampleObservation.TiledWorld("samples/top-down-rooms/assets/maps/hall.tmj"), 20, 18);
        Assert.Equal((-48, -24), AssertScreenShowsWorld(machine, compiled, hall, "the hall"));
    }

    // A scene narrower than the screen shows centred (#3524): the camera starts left of it by half the columns it leaves
    // free, rounded down, so the hall, 20 columns of the Master System's 32 and 18 of the Game Gear's 20 (Rooms), shows
    // from X -48 and -8, with the blank tile either side, under a camera that scrolls (a still one: the test below), and,
    // 18 rows of the Master System's 24, from Y -24 there (HallTop). A program
    // that keeps the camera where it stands starts there at boot ("load"); one that activates the hall from the field,
    // wider, of another size, at the commit ("activation"); one that moves the camera and starts it over with a second
    // Camera.Init, at the restart ("init"). Camera.X, which Sprite.DrawWorld subtracts, reads the start. A constant
    // negative X takes the camera there, and the constant Y 0 to the hall's first row ("constant").
    [Theory]
    [InlineData("sms", "load")]
    [InlineData("gg", "load")]
    [InlineData("sms", "activation")]
    [InlineData("gg", "activation")]
    [InlineData("sms", "init")]
    [InlineData("gg", "init")]
    [InlineData("sms", "constant")]
    public void A_narrow_scene_shows_centred_from_the_camera_start(string machineId, string how)
    {
        // A camera that scrolls, which the program keeps where it stands.
        const string Stays = "Camera.SetPosition(Camera.X(), Camera.Y());";
        var (directory, columns) = Rooms(machineId);
        var (scenes, start, before, after) = how switch
        {
            "load" => ("", "Scene.Load(\"hall.tmj\");", Stays, "Camera.Apply();"),
            "activation" => (
                "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"hall.tmj\");",
                "Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                Stays,
                "Camera.Apply();"),
            "init" => (
                "",
                $"Scene.Load(\"hall.tmj\");\n    Camera.Init({columns * 2}, 0, 18);",
                "if (frames < 8) { Camera.SetPosition(frames * 8, 0); }",
                $"Camera.Apply();\n        if (frames == 8) {{ Camera.Init({columns * 2}, 0, 18); }}"),
            _ => ("", "Scene.Load(\"hall.tmj\");", "Camera.SetPosition(-16, 0);", "Camera.Apply();"),
        };
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 cameraX = 0;
                u8 frames = 0;
                while (true)
                {
                    {{before}}
                    Video.WaitVBlank();
                    {{after}}
                    cameraX = Camera.X();
                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var cameraX = MasterSystemSampleObservation.Variables(compiled)["cameraX"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        var centred = how == "constant" ? -16 : -((profile.Capabilities.ScreenTiles.Width - (columns * 2)) / 2) * 8;
        var hall = Narrow(MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"), profile), columns * 2, 18);
        Assert.Equal((centred, how == "constant" ? 0 : -HallTop(profile)), AssertScreenShowsWorld(machine, compiled, hall, $"{machineId} {how}"));
        Assert.Equal(centred, (short)MasterSystemSampleObservation.Word(machine, cameraX));
    }

    // A narrow scene shows centred under a camera that never scrolls too (#3604): the hall, 20 columns of the Master
    // System's 32 and 18 of the Game Gear's 20 (Rooms), from X -48 and -8, and from Y -24 on the Master System
    // (HallTop), in a program with no camera call ("still"),
    // one that applies the camera ("apply"), one that also starts it over with Camera.Init, at boot and again at frame 8
    // ("init"), and one that activates the hall from the field, wider, of another size, with no camera call
    // ("activation") or applying the camera ("activation-apply"). A program whose Camera.Apply has not run yet
    // ("unapplied", "activation-unapplied") shows the registers the boot or the commit set. Camera.X, which
    // Sprite.DrawWorld subtracts, reads the start; the heart Scene.Collect takes at frame 10, at the hall's cell (6, 2),
    // shows taken where the screen shows the hall; Camera.AabbTiles finds the hall's walls at the screen X that shows
    // them, and nothing in the column outside each.
    [Theory]
    [InlineData("sms", "still")]
    [InlineData("gg", "still")]
    [InlineData("sms", "apply")]
    [InlineData("gg", "apply")]
    [InlineData("sms", "init")]
    [InlineData("gg", "init")]
    [InlineData("sms", "activation")]
    [InlineData("gg", "activation")]
    [InlineData("sms", "activation-apply")]
    [InlineData("gg", "activation-apply")]
    [InlineData("sms", "unapplied")]
    [InlineData("gg", "unapplied")]
    [InlineData("sms", "activation-unapplied")]
    [InlineData("gg", "activation-unapplied")]
    public void A_narrow_scene_shows_centred_under_a_still_camera(string machineId, string how)
    {
        // A camera the program applies, but only past the frames observed.
        const string Unapplied = "if (frames == 200) { Camera.Apply(); }";
        var (directory, columns) = Rooms(machineId);
        var profile = Profile(machineId);
        var left = ((profile.Capabilities.ScreenTiles.Width - (columns * 2)) / 2) * 8;
        var right = left + (columns * 16);
        var top = HallTop(profile);
        var (scenes, start, after) = how switch
        {
            "still" => ("", "Scene.Load(\"hall.tmj\");", ""),
            "apply" => ("", "Scene.Load(\"hall.tmj\");", "Camera.Apply();"),
            "unapplied" => ("", "Scene.Load(\"hall.tmj\");", Unapplied),
            "init" => (
                "",
                $"Scene.Load(\"hall.tmj\");\n    Camera.Init({columns * 2}, 0, 18);",
                $"Camera.Apply();\n        if (frames == 8) {{ Camera.Init({columns * 2}, 0, 18); }}"),
            _ => (
                "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"hall.tmj\");",
                "Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                how switch { "activation" => "", "activation-apply" => "Camera.Apply();", _ => Unapplied }),
        };
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 cameraX = 0;
                u8 frames = 0;
                u8 leftOutside = 9;
                u8 leftWall = 9;
                u8 rightWall = 9;
                u8 rightOutside = 9;
                while (true)
                {
                    Video.WaitVBlank();
                    {{after}}
                    cameraX = Camera.X();
                    if (frames == 10) { Scene.Collect(96, 32, 16, 16, TileKind.Heart); }
                    if (frames == 20)
                    {
                        leftOutside = Camera.AabbTiles({{left - 8}}, {{top + 32}}, 8, 16, CollisionFlag.Solid);
                        leftWall = Camera.AabbTiles({{left}}, {{top + 32}}, 8, 16, CollisionFlag.Solid);
                        rightWall = Camera.AabbTiles({{right - 8}}, {{top + 32}}, 8, 16, CollisionFlag.Solid);
                        rightOutside = Camera.AabbTiles({{right}}, {{top + 32}}, 8, 16, CollisionFlag.Solid);
                    }

                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var compiled = Compile(source, directory, profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "hall.tmj"), profile);
        var taken = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? hall(4 + (x & 1), 2 + (y & 1)) : hall(x, y), columns * 2, 18);
        AssertScreenShowsWorldFrom(machine, taken, (-left, -top), $"{machineId} {how}");
        Assert.Equal(
            (-left, 0, 1, 1, 0),
            ((short)MasterSystemSampleObservation.Word(machine, variables["cameraX"]),
                machine.Peek(variables["leftOutside"]),
                machine.Peek(variables["leftWall"]),
                machine.Peek(variables["rightWall"]),
                machine.Peek(variables["rightOutside"])));
    }

    // A scene shorter than the playfield shows centred (#3635): the camera starts above it by half the rows it leaves
    // free, rounded down, so short-hall (Rooms), 10 rows of the Master System's 24 and the Game Gear's 18, shows from Y
    // -56 and -32, with the blank tile above and below it, and centred across, under a camera a call moves, which the
    // program keeps where it stands: at boot ("load"), at the commit of an activation from the field, taller, of another
    // size ("activation"), and at the restart of a second Camera.Init after the camera moved on both axes ("init") or
    // only vertically, whose restart redraws its rows ("init-y"). Camera.Y, which Sprite.DrawWorld subtracts, reads the
    // start; the heart Scene.Collect takes at frame 4, at the hall's cell (6, 2), shows taken where the screen shows the
    // hall, the restart's redraw included.
    [Theory]
    [InlineData("sms", "load")]
    [InlineData("gg", "load")]
    [InlineData("sms", "activation")]
    [InlineData("gg", "activation")]
    [InlineData("sms", "init")]
    [InlineData("gg", "init")]
    [InlineData("sms", "init-y")]
    [InlineData("gg", "init-y")]
    public void A_short_scene_shows_centred_from_the_camera_start(string machineId, string how)
    {
        const string Stays = "Camera.SetPosition(Camera.X(), Camera.Y());";
        var (directory, columns) = Rooms(machineId);
        var (scenes, start, before, after) = how switch
        {
            "load" => ("", "Scene.Load(\"short-hall.tmj\");", Stays, "Camera.Apply();"),
            "activation" => (
                "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"short-hall.tmj\");",
                "Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                Stays,
                "Camera.Apply();"),
            "init" => (
                "",
                $"Scene.Load(\"short-hall.tmj\");\n    Camera.Init({columns * 2}, 0, 10);",
                "if (frames < 8) { Camera.SetPosition(frames * 8, frames * 8); }",
                $"Camera.Apply();\n        if (frames == 8) {{ Camera.Init({columns * 2}, 0, 10); }}"),
            _ => (
                "",
                $"Scene.Load(\"short-hall.tmj\");\n    Camera.Init({columns * 2}, 0, 10);",
                "if (frames < 8) { Camera.SetY(frames * 8); }",
                $"Camera.Apply();\n        if (frames == 8) {{ Camera.Init({columns * 2}, 0, 10); }}"),
        };
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 cameraY = 0;
                u8 frames = 0;
                while (true)
                {
                    {{before}}
                    Video.WaitVBlank();
                    {{after}}
                    cameraY = Camera.Y();
                    if (frames == 4) { Scene.Collect(96, 32, 16, 16, TileKind.Heart); }
                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var cameraY = MasterSystemSampleObservation.Variables(compiled)["cameraY"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        var (left, top) = ShortHallStart(profile, columns);
        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "short-hall.tmj"), profile);
        var taken = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? hall(4 + (x & 1), 2 + (y & 1)) : hall(x, y), columns * 2, 10);
        AssertScreenShowsWorldFrom(machine, taken, (-left, -top), $"{machineId} {how}");
        Assert.Equal(-top, (short)MasterSystemSampleObservation.Word(machine, cameraY));
    }

    // Camera.Follow holds short-hall (Rooms) centred too (#3635): its target starts on the hall's bottom row (Y 72),
    // below which the follow would settle the camera under the start, or on its top row (Y 8), above which it would
    // settle it above, walks up past the top row and back, and the camera stays at the start all the way, in a program
    // that loads the hall ("load") and in one that activates it from the field, taller ("activation"), or from a copy of
    // the hall, of its size ("same"), as Camera.Y reads on every step and at the end.
    [Theory]
    [InlineData("sms", "load", 72)]
    [InlineData("gg", "load", 72)]
    [InlineData("sms", "load", 8)]
    [InlineData("gg", "load", 8)]
    [InlineData("sms", "activation", 72)]
    [InlineData("gg", "activation", 72)]
    [InlineData("sms", "same", 72)]
    [InlineData("gg", "same", 72)]
    public void A_follow_camera_holds_a_short_scene_centred(string machineId, string how, int startY)
    {
        var (directory, columns) = Rooms(machineId);
        File.Copy(Path.Combine(directory, "short-hall.tmj"), Path.Combine(directory, "short-hall-copy.tmj"));
        var (scenes, activate) = how switch
        {
            "load" => ("SceneAsset Hall = Scene.Load(\"short-hall.tmj\");", ""),
            "activation" => ("SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"short-hall.tmj\");", "Scene.Activate(Hall);"),
            _ => ("SceneAsset Copy = Scene.Load(\"short-hall-copy.tmj\");\nSceneAsset Hall = Scene.Load(\"short-hall.tmj\");", "Scene.Activate(Hall);"),
        };
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct Walk : IGame
            {
                Target target;
                i16 cameraY;
                i16 deepest;
                i16 highest;
                u8 frames;

                void Start()
                {
                    {{activate}}
                    target.x = 80;
                    target.y = {{startY}};
                    Camera.Follow(target);
                }

                void Update()
                {
                    cameraY = Camera.Y();
                    if (frames == 0 || cameraY > deepest) { deepest = cameraY; }
                    if (frames == 0 || cameraY < highest) { highest = cameraY; }
                    if (frames < 60) { target.y -= 2; }
                    else if (frames < 120) { target.y += 2; }
                    if (frames < 150) { frames += 1; }
                }

                void Draw() { }
            }

            void Main()
            {
                Walk game;
                Game.Run(ref game);
            }
            """;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(200);

        var (left, top) = ShortHallStart(profile, columns);
        var hall = Narrow(MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "short-hall.tmj"), profile), columns * 2, 10);
        AssertScreenShowsWorldFrom(machine, hall, (-left, -top), $"{machineId} {how} {startY}");
        Assert.Equal(-top, (short)MasterSystemSampleObservation.Word(machine, variables["game.cameraY"]));
        Assert.Equal(-top, (short)MasterSystemSampleObservation.Word(machine, variables["game.deepest"]));
        Assert.Equal(-top, (short)MasterSystemSampleObservation.Word(machine, variables["game.highest"]));
    }

    // A short scene that repeats vertically fills the playfield with its rows, so the follow starts the camera at row 0
    // over it, not above it (#3635): short-hall (Rooms), repeated, under a target on its bottom row.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_follow_camera_starts_at_row_0_over_a_short_scene_that_repeats(string machineId)
    {
        var (directory, _) = Rooms(machineId);
        var source = """
            import RetroSharp.Portable2D;

            SceneAsset Hall = Scene.Load("short-hall.tmj");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct Walk : IGame
            {
                Target target;
                i16 first;
                u8 frames;

                void Start()
                {
                    target.x = 80;
                    target.y = 72;
                    Camera.Follow(target);
                }

                void Update()
                {
                    i16 cameraY = Camera.Y();
                    if (frames == 0) { first = cameraY; }
                    if (frames < 100) { frames += 1; }
                }

                void Draw() { }
            }

            void Main()
            {
                Scene.RepeatVertically();
                Walk game;
                Game.Run(ref game);
            }
            """;
        var profile = Profile(machineId);
        var compiled = Compile(source, directory, profile);
        var first = MasterSystemSampleObservation.Variables(compiled)["game.first"];
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        Assert.Equal(0, (short)MasterSystemSampleObservation.Word(machine, first));
    }

    // The same short scene under a camera no call moves vertically (#3635): the image holds the start, so register 9 stays
    // at the window's Y and the name table shows the scene from the row below the start, in a program with no camera call
    // ("still"), one that applies the camera ("apply"), one that starts it over with Camera.Init at frame 8 ("init"), one
    // that activates the scene from the field, taller, of another size ("activation", "activation-apply"), and one that
    // walks the camera 32 pixels right, whose streamed columns hold the scene's rows from there too, alone ("columns")
    // and after an activation ("activation-columns"). Camera.Y reads the start; the heart Scene.Collect takes at frame
    // 10, at the hall's cell (6, 2), shows taken where the screen shows the hall; Camera.AabbTiles finds the hall's top
    // wall at the screen column that shows it, and nothing in the row above the scene.
    [Theory]
    [InlineData("sms", "still")]
    [InlineData("gg", "still")]
    [InlineData("sms", "apply")]
    [InlineData("gg", "apply")]
    [InlineData("sms", "init")]
    [InlineData("gg", "init")]
    [InlineData("sms", "activation")]
    [InlineData("gg", "activation")]
    [InlineData("sms", "activation-apply")]
    [InlineData("gg", "activation-apply")]
    [InlineData("sms", "columns")]
    [InlineData("gg", "columns")]
    [InlineData("sms", "activation-columns")]
    [InlineData("gg", "activation-columns")]
    public void A_short_scene_shows_centred_under_a_camera_no_call_moves_vertically(string machineId, string how)
    {
        const string Activates = "Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }";
        const string Walks = "if (frames < 4) { Camera.SetX(Camera.X() + 8); }\n        Camera.Apply();";
        var (directory, columns) = Rooms(machineId);
        var profile = Profile(machineId);
        var (left, top) = ShortHallStart(profile, columns);
        var activates = how.StartsWith("activation", StringComparison.Ordinal);
        var scenes = activates ? "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"short-hall.tmj\");" : "";
        var start = activates ? Activates : how == "init" ? $"Scene.Load(\"short-hall.tmj\");\n    Camera.Init({columns * 2}, 0, 10);" : "Scene.Load(\"short-hall.tmj\");";
        var after = how switch
        {
            "still" or "activation" => "",
            "init" => $"Camera.Apply();\n        if (frames == 8) {{ Camera.Init({columns * 2}, 0, 10); }}",
            "columns" or "activation-columns" => Walks,
            _ => "Camera.Apply();",
        };
        var walked = how.EndsWith("columns", StringComparison.Ordinal) ? 32 : 0;
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                i16 cameraY = 0;
                u8 frames = 0;
                u8 above = 9;
                u8 wall = 9;
                i16 aboveY = -8;
                while (true)
                {
                    Video.WaitVBlank();
                    {{after}}
                    cameraY = Camera.Y();
                    if (frames == 10) { Scene.Collect(96, 32, 16, 16, TileKind.Heart); }
                    if (frames == 20)
                    {
                        above = Camera.AabbTiles({{left + 64 - walked}}, aboveY, 8, 8, CollisionFlag.Solid);
                        wall = Camera.AabbTiles({{left + 64 - walked}}, 0, 8, 8, CollisionFlag.Solid);
                    }

                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var compiled = Compile(source, directory, profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        var hall = MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "short-hall.tmj"), profile);
        var taken = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? hall(4 + (x & 1), 2 + (y & 1)) : hall(x, y), columns * 2, 10);
        AssertScreenShowsWorldFrom(machine, taken, (walked - left, -top), $"{machineId} {how}");
        Assert.Equal(
            (MasterSystemRomBuilder.WindowScrollY(profile), -top, 0, 1),
            (machine.VdpRegister(9),
                (short)MasterSystemSampleObservation.Word(machine, variables["cameraY"]),
                machine.Peek(variables["above"]),
                machine.Peek(variables["wall"])));
    }

    // A short scene wider than the screen, short-field (Rooms: the field's first 5 rows, 10 of the screen's), shows the
    // cells a walking camera brings in at its centred rows (#3635): under a camera only Camera.SetX moves ("columns"), the
    // image holds the start and each streamed column writes the scene from its image row; under one that walks down too
    // ("rows"), register 9 shows the start and the streamed rows come from the cursors the start set. At boot ("load"),
    // after the activation of the scene from the field, taller, so its start row comes from the activation
    // ("activation"), and after the activation of the field from it, whose start row 0 comes from the activation too
    // ("tall": the field shows from its top).
    [Theory]
    [InlineData("sms", "tall", "columns")]
    [InlineData("gg", "tall", "columns")]
    [InlineData("sms", "tall", "rows")]
    [InlineData("gg", "tall", "rows")]
    [InlineData("sms", "load", "columns")]
    [InlineData("gg", "load", "columns")]
    [InlineData("sms", "activation", "columns")]
    [InlineData("gg", "activation", "columns")]
    [InlineData("sms", "load", "rows")]
    [InlineData("gg", "load", "rows")]
    [InlineData("sms", "activation", "rows")]
    [InlineData("gg", "activation", "rows")]
    public void A_short_wide_scene_shows_what_a_walking_camera_brings_in_at_its_centred_rows(string machineId, string how, string walk)
    {
        var (directory, _) = Rooms(machineId);
        var profile = Profile(machineId);
        var (scenes, start, shown, rows) = how switch
        {
            "load" => ("", "Scene.Load(\"short-field.tmj\");", "short-field.tmj", 10),
            "activation" => (
                "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Short = Scene.Load(\"short-field.tmj\");",
                "Scene.BeginActivate(Short);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                "short-field.tmj",
                10),
            _ => (
                "SceneAsset Short = Scene.Load(\"short-field.tmj\");\nSceneAsset Field = Scene.Load(\"field.tmj\");",
                "Scene.BeginActivate(Field);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                "field.tmj",
                60),
        };
        var top = Math.Max(0, (profile.Capabilities.ScreenTiles.Height - rows) / 2) * 8;
        var (step, down) = walk == "columns"
            ? ("Camera.SetX(Camera.X() + 8);", 0)
            : ("Camera.SetPosition(Camera.X() + 8, Camera.Y() + 8);", 48);
        var source = $$"""
            import RetroSharp.Portable2D;

            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                u8 frames = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    if (frames < 6) { {{step}} }
                    Camera.Apply();
                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var compiled = Compile(source, directory, profile);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);

        var field = Narrow(MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, shown), profile), 80, rows);
        AssertScreenShowsWorldFrom(machine, field, (48, down - top), $"{machineId} {how} {walk}");
    }

    // How many pixels the camera starts above the hall (Rooms), 18 rows: half the rows it leaves free of the playfield, the
    // screen less a HUD's rows, rounded down to a tile; 0 where it fills the playfield (#3635).
    private static int HallTop(MasterSystemProfile profile, int hudRows = 0) =>
        Math.Max(0, (profile.Capabilities.ScreenTiles.Height - hudRows - 18) / 2) * 8;

    // Where the camera starts over short-hall (Rooms), as pixels left of and above it: half the columns and the rows it
    // leaves free, rounded down to a tile.
    private static (int Left, int Top) ShortHallStart(MasterSystemProfile profile, int columns) =>
        (((profile.Capabilities.ScreenTiles.Width - (columns * 2)) / 2) * 8, ((profile.Capabilities.ScreenTiles.Height - 10) / 2) * 8);

    // The cells written at a screen column keep it over the hall (Rooms), narrower than the screen, centred under a
    // still camera (#3604): the background HUD's row, which Hud.Print writes at setup, a setup Text.Print, and a run-time
    // Text.Print and Tilemap.Set near the screen's right edge, which a scroll of the background would wrap to its left.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Screen_cells_keep_their_columns_over_a_narrow_scene_under_a_still_camera(string machineId)
    {
        var (machine, profile, columns) = RunScreenCells(machineId, "", "Scene.Load(\"hall.tmj\");", "Text.Print(Ui, {0}, 1, \"LIN\");");
        var width = profile.Capabilities.ScreenTiles.Width;

        var glyphs = AssertScreenCellsKeepTheirColumns(machine, profile, columns);
        Assert.Equal(glyphs[..3], ScreenCells(machine, Enumerable.Range(width - 3, 3).Select(column => (column, 1))));
    }

    // The same cells over the hall, which the program activates from the field, wider, of another size: the HUD's row,
    // which the activation's commit writes again, and the run-time writes made after it (#3604).
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Screen_cells_keep_their_columns_after_an_activation_between_widths_under_a_still_camera(string machineId)
    {
        var (machine, profile, columns) = RunScreenCells(
            machineId,
            "SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"hall.tmj\");",
            "Scene.BeginActivate(Hall);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
            "");

        AssertScreenCellsKeepTheirColumns(machine, profile, columns);
    }

    // A camera that only sets a computed Y, over the tower (Rooms), narrower than the screen and taller, holds the start in
    // the name table's image as a still camera does (#3629, #3631): register 8 stays at the window's X in every picture,
    // and wherever the camera rests on its walk down and back the screen shows the tower centred from X -56 on the
    // Master System and -8 on the Game Gear, the rows it streamed written from the image's start, with the heart it
    // collected at its cell (6, 2) taken. Back at the top, a Tilemap.Set near the screen's right edge shows the heart at
    // the screen cells it names.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_camera_that_sets_only_its_y_holds_a_narrow_scene_s_start_in_the_image(string machineId)
    {
        var profile = Profile(machineId);
        var width = profile.Capabilities.ScreenTiles.Width;
        var start = -((width - 18) / 2) * 8;
        Func<int, int, int>? tower = null;
        var rests = 0;
        var machine = RunRowsOnlyWalk(machineId, "", "Tilemap.Set(column / 2 + 1, 2, 6);", (machine, compiled, directory, frame, phase, frames) =>
        {
            tower ??= MasterSystemSampleObservation.TiledWorld(Path.Combine(directory, "tower.tmj"), profile);
            Assert.Equal(profile.WindowX, machine.VdpRegister(8));

            // The camera rests from the second frame of a pause, which shows the position the first applied.
            if (phase is 2 or 4 && frames >= 2)
            {
                var taken = Narrow((x, y) => (x >> 1, y >> 1) == (6, 2) ? tower(4 + (x & 1), 2 + (y & 1)) : tower(x, y), 18, 60);
                AssertScreenShowsWorldFrom(machine, taken, (start, AppliedCamera(machine, compiled).Y), $"{machineId} frame {frame} phase {phase}");
                rests++;
            }
        });

        Assert.True(rests >= 10, $"{machineId}: the camera rested in {rests} pictures.");
        Assert.Equal(
            new[] { tower!(12, 4), tower(13, 4), tower(12, 5), tower(13, 5) },
            ScreenCells(machine, [(width - 4, 4), (width - 3, 4), (width - 4, 5), (width - 3, 5)]));
    }

    // The same camera's Text.Print near the screen's right edge, back at the top, shows at the screen cells it names
    // (#3629).
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_camera_that_sets_only_its_y_keeps_a_print_at_its_screen_columns_over_a_narrow_scene(string machineId)
    {
        var width = Profile(machineId).Capabilities.ScreenTiles.Width;

        var machine = RunRowsOnlyWalk(
            machineId,
            "FontAsset Ui = Font.Asset(\"font.png\", \"0123456789LINES\");",
            "Text.Print(Ui, column, 2, \"LINES\");",
            (_, _, _, _, _, _) => { });

        Assert.Equal(5, ScreenCells(machine, Enumerable.Range(width - 6, 5).Select(column => (column, 2))).Distinct().Count(glyph => glyph != 0));
    }

    // A program over the tower (Rooms), with the font of samples/hud and `declarations`, whose camera only sets a computed
    // Y: it collects the heart at the tower's cell (6, 2), walks down to Y 256, rests, walks back up to 0, rests, and
    // then runs `atTop`, which may name `column`, the screen's sixth last. Each frame the display shows, `check` reads
    // the machine, its build, the copy's directory, the frame, the phase (2 and 4 the rests) and the frames of the rest. Returns
    // the machine 10 frames after `atTop` ran.
    private static MasterSystemTestMachine RunRowsOnlyWalk(
        string machineId, string declarations, string atTop, Action<MasterSystemTestMachine, MasterSystemCompileResult, string, int, int, int> check)
    {
        var (directory, _) = Rooms(machineId);
        File.Copy(TestRepository.Path("samples/hud/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        var profile = Profile(machineId);
        var source = $$"""
            import RetroSharp.Portable2D;

            {{declarations}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("tower.tmj");
                u8 column = {{profile.Capabilities.ScreenTiles.Width - 6}};
                i16 y = 0;
                u8 phase = 0;
                u8 frames = 0;
                while (true)
                {
                    Camera.SetY(y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { Scene.Collect(96, 32, 16, 16, TileKind.Heart); phase = 1; }
                    else if (phase == 1) { y += 4; if (y == 256) { phase = 2; } }
                    else if (phase == 2) { frames += 1; if (frames == 10) { phase = 3; } }
                    else if (phase == 3) { y -= 4; if (y == 0) { phase = 4; frames = 0; } }
                    else if (phase == 4) { frames += 1; if (frames == 10) { phase = 5; } }
                    else if (phase == 5) { {{atTop}} phase = 6; }
                }
            }
            """;
        var compiled = Compile(source, directory, profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var (phase, frames) = (variables["phase"], variables["frames"]);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        for (var frame = 0; machine.Peek(phase) != 6; frame++)
        {
            Assert.True(frame < 400, $"{machineId}: the camera did not walk down and back in 400 frames.");
            machine.RunFrame();
            if (machine.DisplayEnabled)
            {
                check(machine, compiled, directory, frame, machine.Peek(phase), machine.Peek(frames));
            }
        }

        machine.RunFrames(10);
        return machine;
    }

    // A program over the hall that prints "LINES" in the HUD's row at setup, then the setup print `print` names at the
    // screen's third last column, and at frame 10 prints "LINES" from the screen's sixth last column of row 2 and sets the
    // grid cell of 16x16 tiles that covers its fourth and third last columns of rows 4 and 5 to the heart, tile 6.
    // Returns the machine 60 frames on, and the hall's columns of 16 pixels.
    private static (MasterSystemTestMachine Machine, MasterSystemProfile Profile, int Columns) RunScreenCells(
        string machineId, string scenes, string start, string print)
    {
        var (directory, columns) = Rooms(machineId);
        File.Copy(TestRepository.Path("samples/hud/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        var profile = Profile(machineId);
        var width = profile.Capabilities.ScreenTiles.Width;
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "0123456789LINES");
            {{scenes}}

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                {{start}}
                Hud.Print(Ui, 0, 0, "LINES");
                {{string.Format(print, width - 3)}}
                u8 column = {{width - 6}};
                u8 frames = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    if (frames == 10)
                    {
                        Text.Print(Ui, column, 2, "LINES");
                        Tilemap.Set(column / 2 + 1, 2, 6);
                    }

                    if (frames < 100) { frames += 1; }
                }
            }
            """;
        var machine = new MasterSystemTestMachine(Compile(source, directory, profile).Rom, gameGear: profile == MasterSystemProfile.GameGear);
        machine.RunFrames(60);
        return (machine, profile, columns);
    }

    // The run-time print's glyphs show from its column, the HUD's row shows the same glyphs from column 0 and the blank
    // tile in the rest, and the set grid cell shows the heart the centred hall shows at its cell (6, 2), of 16 pixels,
    // below the rows the camera starts above it, over the playfield the HUD's row leaves (HallTop). Returns the glyphs.
    private static int[] AssertScreenCellsKeepTheirColumns(MasterSystemTestMachine machine, MasterSystemProfile profile, int columns)
    {
        var (width, height) = (profile.Capabilities.ScreenTiles.Width, profile.Capabilities.ScreenTiles.Height);
        var heartColumn = ((width - (columns * 2)) / 2) + 12;
        var heartRow = 4 + (HallTop(profile, hudRows: 1) / 8);
        var glyphs = ScreenCells(machine, Enumerable.Range(width - 6, 5).Select(column => (column, 2)));
        int[] hudRow = [.. glyphs, .. Enumerable.Repeat(0, width - 5)];
        var heart = ScreenCells(machine, [(heartColumn, heartRow), (heartColumn + 1, heartRow), (heartColumn, heartRow + 1), (heartColumn + 1, heartRow + 1)]);
        Assert.Equal(5, glyphs.Distinct().Count(glyph => glyph != 0));
        Assert.Equal(4, heart.Distinct().Count());
        Assert.Equal(hudRow, ScreenCells(machine, Enumerable.Range(0, width).Select(column => (column, height - 1))));
        Assert.Equal(heart, ScreenCells(machine, [(width - 4, 4), (width - 3, 4), (width - 4, 5), (width - 3, 5)]));
        return glyphs;
    }

    // The name table entries, tile and attributes as one word, that the screen shows at the cells.
    private static int[] ScreenCells(MasterSystemTestMachine machine, IEnumerable<(int Column, int Row)> cells) =>
        [.. cells.Select(cell => MasterSystemCameraTests.ScreenEntry(machine, cell.Column * 8, cell.Row * 8))
            .Select(entry => entry.Tile | (entry.Attributes << 8))];

    // A copy of samples/top-down-rooms whose hall and tower have a heart at their cell (6, 2), the tileset's tile 6. The
    // hall has no door. It is as wide as the Game Gear's screen, so there it loses its column 8 too, left of its right
    // wall, and is narrower; whole-hall.tmj keeps it whole, short-hall.tmj keeps the narrower hall's first 5 rows,
    // and slit.tmj its first 3 cells. The tower keeps its first 9 columns, narrower than both screens. Returns the copy's
    // directory and the hall's columns of 16 pixels.
    private static (string Directory, int Columns) Rooms(string machineId)
    {
        var directory = MasterSystemTiledWorldTests.TempDirectory();
        TopDownRoomsReference.CopyTo(directory);
        var columns = machineId == "gg" ? 9 : 10;
        File.Copy(Path.Combine(directory, "hall.tmj"), Path.Combine(directory, "whole-hall.tmj"));
        Crop(Path.Combine(directory, "whole-hall.tmj"), _ => true, clearsObjects: true);
        Crop(Path.Combine(directory, "hall.tmj"), column => columns == 10 || column != 8, clearsObjects: true);
        Crop(Path.Combine(directory, "tower.tmj"), column => column < 9, clearsObjects: false);
        var shortHall = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "hall.tmj")))!;
        var layer = shortHall["layers"]![0]!;
        layer["data"] = new JsonArray(layer["data"]!.AsArray().Take(5 * columns).Select(cell => (JsonNode)(int)cell!).ToArray());
        layer["height"] = 5;
        shortHall["height"] = 5;
        File.WriteAllText(Path.Combine(directory, "short-hall.tmj"), shortHall.ToJsonString());
        var shortField = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "field.tmj")))!;
        var fieldLayer = shortField["layers"]![0]!;
        fieldLayer["data"] = new JsonArray(fieldLayer["data"]!.AsArray().Take(5 * (int)shortField["width"]!).Select(cell => (JsonNode)(int)cell!).ToArray());
        fieldLayer["height"] = 5;
        shortField["height"] = 5;
        shortField["layers"]![1]!["objects"] = new JsonArray();
        shortField["layers"]![2]!["objects"] = new JsonArray();
        File.WriteAllText(Path.Combine(directory, "short-field.tmj"), shortField.ToJsonString());
        File.Copy(Path.Combine(directory, "hall.tmj"), Path.Combine(directory, "slit.tmj"));
        Crop(Path.Combine(directory, "slit.tmj"), column => column < 3, clearsObjects: false);
        return (directory, columns);
    }

    // The hall of a Rooms copy, as the walk shows it: no row past its 18, so the camera stays at Y 0.
    private static (string, string, int, int, int, int) Hall((string Directory, int Columns) rooms) =>
        (rooms.Directory, "hall.tmj", rooms.Columns * 2, 18, 0, 0);

    // Keeps the map's columns that `keeps` names, with a heart at its cell (6, 2).
    private static void Crop(string path, Func<int, bool> keeps, bool clearsObjects)
    {
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        var width = (int)map["width"]!;
        var cells = map["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        cells[(2 * width) + 6] = 7;
        var kept = cells.Where((_, index) => keeps(index % width)).ToArray();
        var columns = Enumerable.Range(0, width).Count(keeps);
        map["width"] = columns;
        map["layers"]![0]!["width"] = columns;
        map["layers"]![0]!["data"] = new JsonArray(kept.Select(cell => (JsonNode)cell).ToArray());
        if (clearsObjects)
        {
            map["layers"]![1]!["objects"] = new JsonArray();
        }

        File.WriteAllText(path, map.ToJsonString());
    }

    // The scene's tiles inside it and the blank tile outside it, on both axes.
    private static Func<int, int, int> Narrow(Func<int, int, int> scene, int width, int height) =>
        (x, y) => x < 0 || x >= width || y < 0 || y >= height ? 0 : scene(x, y);

    private static MasterSystemProfile Profile(string machineId) =>
        machineId == "gg" ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    private static MasterSystemCompileResult Compile(string source, string directory, MasterSystemProfile profile) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
}

/// <summary>The follow over a narrow scene on the Master System: the cases every target shares come from <see cref="NarrowSceneFollowTests"/>.</summary>
public sealed class MasterSystemNarrowSceneFollowTests : NarrowSceneFollowTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>The follow over a narrow scene on the Game Gear: the cases every target shares come from <see cref="NarrowSceneFollowTests"/>.</summary>
public sealed class GameGearNarrowSceneFollowTests : NarrowSceneFollowTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

/// <summary>Camera positions on the Master System: the cases every target shares come from <see cref="CameraPlacementTests"/>.</summary>
public sealed class MasterSystemCameraPlacementTests : CameraPlacementTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // The 18 rows leave 6 of the 24 free: the camera starts 3 above them (#3635).
    protected override int NarrowTop => -24;
}

/// <summary>Camera positions on the Game Gear: the cases every target shares come from <see cref="CameraPlacementTests"/>.</summary>
public sealed class GameGearCameraPlacementTests : CameraPlacementTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
