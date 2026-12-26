namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

// A scene narrower than the Game Boy's 20 screen columns shows once: every column the camera shows outside it holds the
// blank tile, never the scene's columns again, wherever the camera stands (#3523).
[LongRunning]
public sealed class GameBoyNarrowSceneTests
{
    // A program whose camera walks left of a narrow scene until none of it shows and down; on left, so the columns it
    // writes are the tilemap columns of the scene's own; back right to X -144, where the screen holds the scene's first
    // three columns, and up four rows; right to X -16, where the screen holds the whole scene and blank columns either
    // side, and up; right to X 24, over the scene, and down; right past its right end until none of it shows; and back
    // left and up at once, to a negative X, a pixel a frame up and 1, 1, 1 and 2 left, the uneven pace that drifts off a
    // diagonal row's predicted column as samples/tiled-gb-irregular-diagonal does; and, a few frames later, starts the
    // camera over at its start, X -16 (a second Camera.Init, #3603), and walks it down and right: every frame the screen
    // shows the scene once and the blank tile around it, the columns the boot drew and the columns and rows the camera
    // writes as it walks, the rows of each kind of window among them. The tower of samples/top-down-rooms cropped to 8 cells of 16 pixels
    // (Rooms): "tall.tmj", its 60 rows, which the packed camera streams, and "short.tmj", its first 32, which the camera
    // streams from the resident map, once as it is and once repeating vertically, where the camera walks down to a Y
    // that is no multiple of 8, so the screen's last row is the tilemap's first.
    [Theory]
    [InlineData("tall.tmj", 60, 336, false)]
    [InlineData("short.tmj", 32, 112, false)]
    [InlineData("short.tmj", 32, 180, true)]
    public void Columns_outside_a_narrow_scene_show_the_blank_tile_wherever_the_camera_walks(string map, int rows, int bottom, bool repeats)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                {{(repeats ? "Scene.RepeatVertically();" : "")}}
                Camera.Init(16, 0, {{rows}});
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                u8 tick = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { x -= 4; if (x == -184) { phase = 1; } }
                    else if (phase == 1) { if (y < {{bottom}}) { y += 4; } else { phase = 2; } }
                    else if (phase == 2) { x -= 4; if (x == -264) { phase = 3; } }
                    else if (phase == 3) { x += 4; if (x == -144) { phase = 4; } }
                    else if (phase == 4) { y -= 4; if (y == {{bottom - 32}}) { phase = 5; } }
                    else if (phase == 5) { x += 4; if (x == -16) { phase = 6; } }
                    else if (phase == 6) { if (y > 8) { y -= 4; } else { phase = 7; } }
                    else if (phase == 7) { x += 4; if (x == 24) { phase = 8; } }
                    else if (phase == 8) { if (y < {{bottom}}) { y += 4; } else { phase = 9; } }
                    else if (phase == 9) { x += 4; if (x == 152) { phase = 10; } }
                    else if (phase == 10)
                    {
                        x -= 1;
                        tick += 1;
                        if (tick == 4 && x > -24) { x -= 1; tick = 0; }
                        if (y > 8) { y -= 1; }
                        if (x == -24) { phase = 11; }
                    }
                    else if (phase == 11) { tick += 1; if (tick == 8) { phase = 12; } }
                    else if (phase == 12) { Camera.Init(16, 0, {{rows}}); x = 0; y = 0; phase = 13; }
                    else if (y < 16) { y += 4; }
                    else if (x < 16) { x += 4; }
                }
            }
            """;
        var directory = Rooms();
        var (build, cpu, _, scene) = Run(source, directory);
        (int X, int Y)[] stops =
        [
            (-184, 0), (-184, bottom), (-264, bottom), (-144, bottom), (-144, bottom - 32), (-16, bottom - 32), (-16, 8),
            (24, 8), (24, bottom), (152, bottom), (-24, Math.Max(8, bottom - 141)), (-16, 0), (0, 16), (16, 16),
        ];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 1500, $"the camera took more than 1500 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var camera = GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"{map} frame {frame}");
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A camera that a call puts above a scene shows the blank tile in the rows above the scene and the scene's rows below
    // them, never its rows again, and below the scene the blank tile too (#3640, #3651), except over a scene that repeats
    // vertically, which repeats above its first row and below its last: it walks up from the scene's top until none of
    // the scene shows; right, so the columns it writes start above the scene; down and left at once, a diagonal that
    // crosses rows and columns in one step; down until none of the scene shows; and up and left at once, 25 rows above
    // the scene, where the columns it writes lie wholly above it, and back down. Every picture shows the scene once, and
    // the camera streams the rows over every scene, so it walks the whole way (-200 to 160) whatever the scene's height
    // and the program's other scenes (#3651). The scenes: the
    // cropped tower's first 7 cells of rows (Rooms, "low.tmj": 16 columns, 14 rows), loaded alone, repeating vertically,
    // or activated after the cropped hall (16 rows) or the gallery (24 rows); the field's first 7 cells of rows, 80
    // columns ("strip.tmj"); those rows four times over, 320 columns ("long.tmj"), which the packed camera streams; and
    // the hall as tall as the screen ("wide.tmj": 18 rows); and the field's first 9 cells of rows, as tall as the screen
    // and 80 columns ("plain.tmj"), with its map in a switchable bank, whose columns the camera reads from there; and
    // those rows four times over, 320 columns ("tallong.tmj"), whose rows the packed camera streams, loaded alone or
    // activated before the cropped tower, which the packed camera then walks; and the tower's first 16 cells of rows
    // twenty times over ("towers.tmj": 320 columns, 32 rows), whose columns the packed camera copies from its plane, with
    // blank cells where they reach past the scene, and which it walks 320 pixels right of the others, right of the
    // scene's origin (a diagonal walk to a negative X is #3597); and those rows eight times over, the 256 rows a scene
    // that scrolls vertically holds at most ("towers256.tmj"), and its first 10 cells of rows twenty times over, the
    // lowest scene whose columns the plane copies ("towers20.tmj") (#3644).
    // The camera sets both axes from variables, or its Y alone, which leaves the image holding the narrow scene's start.
    [Theory]
    [InlineData("low.tmj", "Camera.SetPosition(x, y);", "")]
    [InlineData("low.tmj", "Camera.SetY(y);", "")]
    [InlineData("strip.tmj", "Camera.SetPosition(x, y);", "")]
    [InlineData("long.tmj", "Camera.SetPosition(x, y);", "")]
    [InlineData("low.tmj", "Camera.SetPosition(x, y);", "Scene.RepeatVertically(); Camera.Init(16, 0, 14);")]
    [InlineData("Low", "Camera.SetPosition(x, y);", "hall.tmj")]
    [InlineData("Low", "Camera.SetPosition(x, y);", "gallery.tmj")]
    [InlineData("wide.tmj", "Camera.SetPosition(x, y);", "")]
    [InlineData("plain.tmj", "Camera.SetPosition(x, y);", "", true)]
    [InlineData("tallong.tmj", "Camera.SetPosition(x, y);", "")]
    [InlineData("Low", "Camera.SetPosition(x, y);", "tallong.tmj")]
    [InlineData("towers.tmj", "Camera.SetPosition(x + 320, y);", "")]
    [InlineData("towers256.tmj", "Camera.SetPosition(x + 320, y);", "")]
    [InlineData("towers20.tmj", "Camera.SetPosition(x + 320, y);", "")]
    public void Rows_outside_a_scene_show_the_blank_tile(string scene, string placement, string setup, bool banked = false)
    {
        var activates = !scene.EndsWith(".tmj", StringComparison.Ordinal);
        var declarations = activates ? $"SceneAsset First = Scene.Load(\"{setup}\");\nSceneAsset Low = Scene.Load(\"low.tmj\");" : "";
        var show = activates
            ? "Scene.BeginActivate(First); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }\nScene.BeginActivate(Low); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }"
            : $"Scene.Load(\"{scene}\"); {setup}";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            {{declarations}}

            void Main()
            {
                Video.Init();
                {{show}}
                i16 x = Camera.X();
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    {{placement}}
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y -= 4; if (y == -160) { phase = 1; } }
                    else if (phase == 1) { y += 4; if (y == -96) { phase = 2; } }
                    else if (phase == 2) { x += 4; if (x == 48) { phase = 3; } }
                    else if (phase == 3) { x -= 1; y += 1; if (y == -8) { phase = 4; } }
                    else if (phase == 4) { y += 4; if (y == 160) { phase = 5; } }
                    else if (phase == 5) { x -= 1; y -= 2; if (y == -200) { phase = 6; } }
                    else if (phase == 6) { y += 4; if (y == 0) { phase = 7; } }
                }
            }
            """;
        var directory = Rooms();
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var low = program.LibraryImage.Scenes?.Maps.Single(world => world.Name == "Low");
        var (build, cpu, variables, shown) = Run(source, directory, banked ? GameBoyBankCrossing.DataBanks : null);
        var (pictures, top, bottom) = (0, 0, 0);
        (int X, int Y)? previous = null;
        for (var frame = 0; cpu.Wram(variables["phase"]) != 7; frame++)
        {
            Assert.True(frame < 1500, $"{scene}: the camera took more than 1500 frames to walk.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu) || (low is not null && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) != low.RuntimeId))
            {
                previous = null;
                continue;
            }

            var context = $"{scene} {placement} {setup} frame {frame} phase {cpu.Wram(variables["phase"])}";
            var camera = GameBoyShownCamera.Read(cpu, build, context, previous ?? ((low?.OriginTileX ?? 0) * 8, 0));
            previous = camera;
            if (placement.StartsWith("Camera.SetY", StringComparison.Ordinal))
            {
                camera = (-16, camera.Y);
            }

            if (low is null)
            {
                GameBoyShownCamera.AssertScreenShowsScene(cpu, build, shown, context, shown: camera);
            }
            else
            {
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, low, context, camera);
            }

            (pictures, top, bottom) = (pictures + 1, Math.Min(top, camera.Y), Math.Max(bottom, camera.Y));
        }

        Assert.True(pictures > 100, $"{scene}: the screen showed the scene in {pictures} frames.");
        Assert.Equal((-200, 160), (top, bottom));
    }

    // A program over a cropped tower (Rooms) whose camera walks to X -124, where the screen shows the tower's first five
    // columns, and there, a change a frame, takes the heart at cell (5, 2), right of the screen, and opens chests at cell
    // (1, 3), on the screen, (6, 2), right of it, and (2, 12), below it. It walks down, so that row streams in; right past
    // the tower's end, where it opens a chest at cell (3, 10), which the screen does not show; up and back left, so its
    // columns stream in; and right to X 4096, past the columns 512 and more whose cell, counted in a byte, is a changed
    // cell's, where it opens a chest at cell (2, 8), on the rows the screen shows, and walks up, so the rows stream in
    // there too. Each changed cell shows its new tile where the screen shows the tower, never in the blank columns
    // beside it.
    // The tower is short.tmj: the Game Boy changes no tiles of a scene taller than 32 rows whose columns it does not
    // stream, as tall.tmj's.
    [Fact]
    public void A_changed_cell_of_a_narrow_scene_shows_where_the_screen_shows_it_and_nowhere_else()
    {
        const string map = "short.tmj";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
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
                        if (change == 0) { Scene.Collect(80, 32, 16, 16, TileKind.Heart); }
                        else if (change == 1) { Scene.SetTile(16, 48, "chest-open"); }
                        else if (change == 2) { Scene.SetTile(96, 32, "chest-open"); }
                        else { Scene.SetTile(32, 192, "chest-open"); phase = 2; }
                        change += 1;
                    }
                    else if (phase == 2) { change += 1; if (change == 6) { phase = 3; } }
                    else if (phase == 3) { y += 4; if (y == 112) { phase = 4; } }
                    else if (phase == 4) { x += 4; if (x == 152) { phase = 5; } }
                    else if (phase == 5) { Scene.SetTile(48, 160, "chest-open"); phase = 6; }
                    else if (phase == 6) { y -= 4; if (y == 64) { phase = 7; } }
                    else if (phase == 7) { x -= 4; if (x == -48) { phase = 8; } }
                    else if (phase == 8) { x += 4; if (x == 4096) { phase = 9; } }
                    else if (phase == 9) { Scene.SetTile(32, 128, "chest-open"); phase = 10; }
                    else if (y > 0) { y -= 4; }
                }
            }
            """;
        var directory = Rooms();
        var (build, cpu, variables, before) = Run(source, directory);

        // The heart's cell takes the tiles of the floor at cell (2, 2), and each opened chest's those of the open chest
        // at cell (1, 1).
        Func<int, int, int> Changed(params (int X, int Y)[] chests) =>
            (x, y) => (x >> 1, y >> 1) == (5, 2) ? before(4 + (x & 1), 4 + (y & 1))
                : chests.Contains((x >> 1, y >> 1)) ? before(2 + (x & 1), 2 + (y & 1))
                : before(x, y);

        var leftChanged = Changed((1, 3), (6, 2), (2, 12));
        var allChanged = Changed((1, 3), (6, 2), (2, 12), (3, 10));
        (int X, int Y)[] stops = [(-124, 0), (-124, 112), (152, 112), (152, 64), (-48, 64), (4096, 64), (4096, 0)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 2000, $"the camera took more than 2000 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            // A change shows from the frame after the one that made it.
            var phase = cpu.Wram(variables["phase"]);
            (Func<int, int, int> Expected, Func<int, int, int>? Alternative) shows = phase switch
            {
                0 => (before, null),
                1 or 2 => (leftChanged, before),
                3 or 4 or 5 => (leftChanged, null),
                6 => (allChanged, leftChanged),
                _ => (allChanged, null),
            };
            var camera = GameBoyShownCamera.AssertScreenShowsScene(cpu, build, shows.Expected, $"{map} frame {frame} phase {phase}", shows.Alternative);
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program over the cropped tower (Rooms, "short.tmj") whose camera walks up to Y -2048, where the screen shows the
    // blank tile only and its top row lies 256 rows above the tower's first, so that a row counted in a byte from the
    // camera's is one the screen shows, and there opens a chest at cell (1, 3); walks right and back left, so the chest's
    // column streams in; walks down to Y -1984, right and back left there, so columns that start far above the tower
    // stream in, and back up, so the rows 256 above the chest's stream in again; walks down to Y -40, five rows above
    // the tower, and opens a chest at cell (2, 4); walks right and
    // back left again; and walks down to Y 0. The screen shows the blank tile above the tower, never an open chest, and
    // each chest where the tower's cell is, once its row or column streams in or the change is made (#3640), under the
    // packed camera too, over the tower twenty times over ("towers.tmj", 320 columns, #3644).
    [Theory]
    [InlineData("short.tmj")]
    [InlineData("towers.tmj")]
    public void A_cell_changed_with_the_camera_above_a_scene_shows_only_where_the_scene_is(string map)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y -= 8; if (y == -2048) { phase = 1; } }
                    else if (phase == 1) { Scene.SetTile(16, 48, "chest-open"); phase = 2; }
                    else if (phase == 2) { x += 4; if (x == 64) { phase = 3; } }
                    else if (phase == 3) { x -= 4; if (x == 0) { phase = 4; } }
                    else if (phase == 4) { y += 8; if (y == -1984) { phase = 5; } }
                    else if (phase == 5) { x += 4; if (x == 64) { phase = 6; } }
                    else if (phase == 6) { x -= 4; if (x == 0) { phase = 7; } }
                    else if (phase == 7) { y -= 8; if (y == -2048) { phase = 8; } }
                    else if (phase == 8) { y += 8; if (y == -40) { phase = 9; } }
                    else if (phase == 9) { Scene.SetTile(32, 64, "chest-open"); phase = 10; }
                    else if (phase == 10) { x += 4; if (x == 64) { phase = 11; } }
                    else if (phase == 11) { x -= 4; if (x == 0) { phase = 12; } }
                    else if (phase == 12) { y += 4; if (y == 0) { phase = 13; } }
                }
            }
            """;
        var (build, cpu, variables, before) = Run(source, Rooms());

        // Each opened chest's cell takes the tiles of the open chest at cell (1, 1).
        Func<int, int, int> Changed(params (int X, int Y)[] chests) =>
            (x, y) => chests.Contains((x >> 1, y >> 1)) ? before(2 + (x & 1), 2 + (y & 1)) : before(x, y);
        var first = Changed((1, 3));
        var both = Changed((1, 3), (2, 4));
        (int X, int Y)[] stops = [(0, -2048), (64, -2048), (0, -2048), (0, -1984), (64, -1984), (0, -1984), (0, -2048), (0, -40), (64, -40), (0, -40), (0, 0)];
        var reached = 0;
        var seen = 0;
        (int X, int Y) previous = (0, 0);
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 1200, $"the camera took more than 1200 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            // A change shows from the frame after the one that made it, the first that shows the phase after it.
            var phase = cpu.Wram(variables["phase"]);
            var entered = phase != seen;
            seen = phase;
            (Func<int, int, int> Expected, Func<int, int, int>? Alternative) shows = phase switch
            {
                0 => (before, null),
                1 => (first, before),
                2 => (first, entered ? before : null),
                < 10 => (first, null),
                10 => (both, entered ? first : null),
                _ => (both, null),
            };
            var context = $"{map} frame {frame} phase {phase}";
            var camera = GameBoyShownCamera.Read(cpu, build, context, previous);
            previous = camera;
            GameBoyShownCamera.AssertScreenShowsScene(cpu, build, shows.Expected, context, shows.Alternative, shown: camera);
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A camera over a scene the packed camera streams, the tower twenty times over ("towers.tmj": 320 columns, 32 rows),
    // its first 10 cells of rows twenty times over, one row lower than the column the plane copies ("towers20.tmj": 20
    // rows), or the field's first 7 cells of rows four times over ("long.tmj": 320 columns, 14 rows), walks right and back left
    // at Y -1984 and -800, where the columns it prepares lie wholly above the scene, and at Y -160, -80 and -40, where
    // they start as far above it as the column plane takes them or one row more (the camera over the lower scene stops
    // at Y -144): each preparation writes only the cells of the payload it stores, none past its slot (#3644).
    [Theory]
    [InlineData("towers.tmj")]
    [InlineData("towers20.tmj")]
    [InlineData("long.tmj")]
    public void Columns_prepared_above_a_packed_scene_stay_inside_their_slot(string map)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 x = 0;
                i16 y = 0;
                i16 to = -1984;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { if (y > to) { y -= 8; } else if (y < to) { y += 8; } else { phase = 1; } }
                    else if (phase == 1) { x += 4; if (x == 64) { phase = 2; } }
                    else if (phase == 2)
                    {
                        x -= 4;
                        if (x == 0)
                        {
                            phase = 0;
                            if (to == -1984) { to = -800; } else if (to == -800) { to = -160; } else if (to == -160) { to = -80; } else if (to == -80) { to = -40; } else { phase = 3; }
                        }
                    }
                }
            }
            """;
        var directory = Rooms();
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var (build, cpu, variables, _) = Run(source, directory);
        var writes = PackedEdgePayloadWrites.Watch(cpu, program, build);
        for (var frame = 0; cpu.Wram(variables["phase"]) != 3; frame++)
        {
            Assert.True(frame < 1500, $"{map}: the camera took more than 1500 frames to walk.");
            cpu.RunPhysicalFrame();
        }

        var prepared = writes.AssertInsidePayloads();
        Assert.True(prepared > 60, $"{map}: the walk prepared {prepared} edges, too few to judge.");
    }

    // A program over a scene as tall as the screen and wider than the tilemap (Rooms, "plain.tmj": 18 rows, 80 columns),
    // whose rows and columns the camera streams, walks down to Y 40, opens a chest at cell (1, 5), which the screen shows
    // five rows below its top, and walks right until the chest's column has left the tilemap and back: the chest shows
    // where the scene's cell is, when it opens and when its column streams in again (#3640).
    [Fact]
    public void A_cell_changed_in_a_scene_as_tall_as_the_screen_shows_where_the_scene_is()
    {
        const string map = "plain.tmj";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y += 4; if (y == 40) { phase = 1; } }
                    else if (phase == 1) { Scene.SetTile(16, 80, "chest-open"); phase = 2; }
                    else if (phase == 2) { x += 4; if (x == 160) { phase = 3; } }
                    else if (phase == 3) { x -= 4; if (x == 0) { phase = 4; } }
                }
            }
            """;
        var (build, cpu, variables, before) = Run(source, Rooms());

        // The opened chest's cell takes the tiles of the open chest at cell (1, 1).
        Func<int, int, int> changed = (x, y) => (x >> 1, y >> 1) == (1, 5) ? before(2 + (x & 1), 2 + (y & 1)) : before(x, y);
        (int X, int Y)[] stops = [(0, 40), (160, 40), (0, 40)];
        var reached = 0;
        var seen = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 400, $"the camera took more than 400 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            // A change shows from the frame after the one that made it, the first that shows the phase after it.
            var phase = cpu.Wram(variables["phase"]);
            var entered = phase != seen;
            seen = phase;
            var camera = GameBoyShownCamera.AssertScreenShowsScene(
                cpu, build, phase == 0 ? before : changed, $"{map} frame {frame} phase {phase}", phase == 1 || (phase == 2 && entered) ? before : null);
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program opens a chest at cell (1, 3) of a scene no taller than the screen, whose rows the camera streams, and walks
    // up until the chest's rows have left the screen and back, then down until they have left it again and back: the
    // chest shows open every time its rows stream in again (#3645, #3651). The scenes: the cropped tower's first 7 cells
    // of rows (Rooms, "low.tmj": 14 rows), the field's first 7 cells of rows four times over, which the packed camera
    // streams ("long.tmj": 14 rows, 320 columns), and the hall as tall as the screen ("wide.tmj": 18 rows).
    [Theory]
    [InlineData("low.tmj")]
    [InlineData("long.tmj")]
    [InlineData("wide.tmj")]
    public void A_changed_cell_shows_when_its_row_streams_in_again(string map)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 x = Camera.X();
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { Scene.SetTile(16, 48, "chest-open"); phase = 1; }
                    else if (phase == 1) { y -= 4; if (y == -160) { phase = 2; } }
                    else if (phase == 2) { y += 4; if (y == 160) { phase = 3; } }
                    else if (phase == 3) { y -= 4; if (y == 0) { phase = 4; } }
                }
            }
            """;
        var (build, cpu, variables, before) = Run(source, Rooms());

        // The opened chest's cell takes the tiles of the open chest at cell (1, 1).
        Func<int, int, int> changed = (x, y) => (x >> 1, y >> 1) == (1, 3) ? before(2 + (x & 1), 2 + (y & 1)) : before(x, y);
        int[] stops = [-160, 160, 0];
        var reached = 0;
        var seen = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 400, $"{map}: the camera took more than 400 frames to reach Y {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            // The change shows from the frame after the one that made it, the first that shows the phase after it.
            var phase = cpu.Wram(variables["phase"]);
            var entered = phase != seen;
            seen = phase;
            var camera = GameBoyShownCamera.AssertScreenShowsScene(
                cpu, build, phase == 0 ? before : changed, $"{map} frame {frame} phase {phase}", phase == 1 && entered ? before : null);
            reached += phase > 1 && camera.Y == stops[reached] ? 1 : 0;
        }
    }

    // A scene activated while the camera stands above the active one, its row cursors below 0, counts its rows from its
    // own first: over the gallery (Rooms, 24 rows) the camera walks up to Y -8; the cropped tower's first 16 cells of rows
    // ("short.tmj": 32 rows) is activated, and the camera walks down from its start, so the rows it writes are the
    // tower's, and right and back, so the columns it writes hold the tower's rows. Every frame shows the tower (#3640).
    [Fact]
    public void A_scene_activated_with_the_camera_above_the_last_counts_its_rows_from_its_first()
    {
        var source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset First = Scene.Load("gallery.tmj");
            SceneAsset Tower = Scene.Load("short.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(First);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = Camera.X();
                i16 y = Camera.Y();
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y -= 4; if (y == -8) { phase = 1; } }
                    else if (phase == 1)
                    {
                        Scene.BeginActivate(Tower);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        x = Camera.X();
                        y = Camera.Y();
                        phase = 2;
                    }
                    else if (phase == 2) { y += 4; if (y == 64) { phase = 3; } }
                    else if (phase == 3) { x += 4; if (x == 144) { phase = 4; } }
                    else if (phase == 4) { x -= 4; if (x == -16) { phase = 5; } }
                }
            }
            """;
        var directory = Rooms();
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var tower = program.LibraryImage.Scenes!.Maps.Single(world => world.Name == "Tower");
        var (build, cpu, variables, _) = Run(source, directory);
        (int X, int Y)[] stops = [(-16, 64), (144, 64), (-16, 64)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 600, $"the program took more than 600 frames to ask for {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu) || cpu.Wram(variables["phase"]) < 2)
            {
                continue;
            }

            var context = $"frame {frame} phase {cpu.Wram(variables["phase"])}";
            var camera = GameBoyShownCamera.Read(cpu, build, context);
            GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, tower, context, camera);
            reached += (Signed(cpu, variables, "x"), Signed(cpu, variables, "y")) == stops[reached] ? 1 : 0;
        }
    }

    // A camera started over by a second Camera.Init while it stands above a scene (Rooms, "plain.tmj": 18 rows, 80
    // columns), its row cursors below 0, counts its rows from the scene's first again: it walks up to Y -8, starts over
    // at its start, and walks right, so the columns it writes hold the scene's rows, and down, so the rows it writes are
    // the scene's. Every frame shows the scene (#3640).
    [Fact]
    public void A_camera_started_over_above_a_scene_counts_its_rows_from_the_scene_s_first()
    {
        const string map = "plain.tmj";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y -= 4; if (y == -8) { phase = 1; } }
                    else if (phase == 1) { Camera.Init(80, 0, 18); x = 0; y = 0; phase = 2; }
                    else if (phase == 2) { x += 4; if (x == 160) { phase = 3; } }
                    else if (phase == 3) { y += 4; if (y == 40) { phase = 4; } }
                }
            }
            """;
        var (build, cpu, _, scene) = Run(source, Rooms());
        (int X, int Y)[] stops = [(0, -8), (0, 0), (160, 0), (160, 40)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 400, $"the camera took more than 400 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var camera = GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"{map} frame {frame}");
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program over a narrow scene lower than it is wide, the cropped tower's first 7 cells of rows (Rooms, "low.tmj":
    // 16 columns, 14 rows), whose camera walks left until its right wall's columns, 14 and 15, are no longer on the
    // screen, opens a chest on that wall at cell (7, 1) and walks back: the columns stream in with the change, which is
    // bounded by the scene's width, not its height.
    [Fact]
    public void A_changed_cell_in_a_column_past_a_narrow_scene_s_height_shows_when_its_column_streams_in()
    {
        var source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("low.tmj");
                i16 x = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { x -= 4; if (x == -160) { phase = 1; } }
                    else if (phase == 1) { Scene.SetTile(112, 16, "chest-open"); phase = 2; }
                    else if (x < 0) { x += 4; }
                }
            }
            """;
        var (build, cpu, variables, before) = Run(source, Rooms());

        // The chest's cell takes the tiles of the open chest at cell (1, 1).
        Func<int, int, int> changed = (x, y) => (x >> 1, y >> 1) == (7, 1) ? before(2 + (x & 1), 2 + (y & 1)) : before(x, y);
        (int X, int Y)[] stops = [(-160, 0), (0, 0)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 200, $"the camera took more than 200 frames to reach {stops[reached]}.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var phase = cpu.Wram(variables["phase"]);
            var camera = GameBoyShownCamera.AssertScreenShowsScene(
                cpu, build, phase == 0 ? before : changed, $"frame {frame} phase {phase}", phase == 0 ? null : before);
            reached += camera == stops[reached] ? 1 : 0;
        }

        Assert.Equal(changed(14, 2), cpu.Vram(0x9800 + 2 * 32 + 14));
    }

    // A scene at least as wide as the screen repeats its columns either side of it, a negative X included, as it did
    // before #3523: a program walks the camera to X -40, a pixel a frame. The hall of samples/top-down-rooms (Rooms,
    // "wide.tmj": 20 columns, 18 rows), which the camera streams from the resident map, and its tower ("tower.tmj": 40
    // columns, 60 rows), which the packed camera streams, also while it walks down at once, left of the scene's origin
    // and, four pixels a frame, past its width (#3597). Over the tower seven times over ("towerwide.tmj": 280
    // columns), whose columns the camera counts as words, it walks down alone to Y 6 and then right too, so it brings a
    // row in from the scene's first column. The tower a program activates, declared after the cropped hall so that it
    // lies past the first column of the map that holds both, shows the same on both walks.
    [Theory]
    [InlineData("wide.tmj", -1, -40, 0, 0, false)]
    [InlineData("tower.tmj", -1, -40, 0, 0, false)]
    [InlineData("tower.tmj", -1, -40, 40, 0, false)]
    [InlineData("tower.tmj", 4, 360, 90, 0, false)]
    [InlineData("towerwide.tmj", 1, 40, 46, 6, false)]
    [InlineData("tower.tmj", -1, -40, 40, 0, true)]
    [InlineData("tower.tmj", 1, 40, 46, 6, true)]
    public void A_scene_as_wide_as_the_screen_repeats_its_columns_either_side_of_it(string map, int step, int to, int down, int lead, bool activate)
    {
        var scenes = activate ? $"SceneAsset Hall = Scene.Load(\"hall.tmj\"); SceneAsset Tower = Scene.Load(\"{map}\");" : "";
        var show = activate
            ? "Scene.RepeatHorizontally(Tower); Scene.BeginActivate(Tower); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }"
            : $"Scene.Load(\"{map}\"); Scene.RepeatHorizontally();";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            {{scenes}}

            void Main()
            {
                Video.Init();
                {{show}}
                i16 x = 0;
                i16 y = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (y >= {{lead}} && x != {{to}}) { x += {{step}}; }
                    if (y < {{down}}) { y += 1; }
                }
            }
            """;
        var directory = Rooms();
        var (build, cpu, _, scene) = Run(source, directory);
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).LibraryImage.Scenes;
        var tower = plan?.Maps.Single(world => world.Name == "Tower");
        Assert.True(tower is null || tower.OriginTileX > 0, "The tower sits at the first column of the map that holds both scenes: the test no longer walks left of an active scene's origin into another scene's columns.");
        var reached = false;
        for (var frame = 0; !reached; frame++)
        {
            Assert.True(frame < 200, $"the camera took more than 200 frames to reach ({to}, {down}).");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            if (tower is null)
            {
                reached = GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"{map} frame {frame}") == (to, down);
            }
            else if (cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == tower.RuntimeId && cpu.Wram(build.RamAddress("world activation.PendingWorld")) == 0)
            {
                var shown = GameBoyShownCamera.Read(cpu, build, $"{map} frame {frame}");
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, tower, $"the active {map} frame {frame}", shown, repeats: tower.RepeatsHorizontally);
                reached = (shown.X - tower.OriginTileX * 8, shown.Y) == (to, down);
            }
        }
    }

    // A program that activates a narrow scene, the cropped tower (Rooms), and another, the hall, which it declares first,
    // so the tower is the last scene of the map that holds both, at column 32: the gallery ("gallery.tmj": 20 columns,
    // 24 rows), which repeats, or the attic ("attic.tmj": 16 columns, 24 rows), narrow too. Over the tower its camera walks left until none of it shows and down, right to X -144, where the screen holds
    // its first three columns, and up, right past its right end until none of it shows, and back left and up at once, a
    // pixel a frame. It then activates the gallery, walks left to X -40, down to its last row and back up, a pixel a
    // frame; activates the tower again and walks left of it. Every frame the screen shows the active scene: the tower
    // once, with the blank tile beside it, the gallery repeating its columns either side of it, its rows streamed as
    // the tower's are, and the attic once. The tower cropped to "short.tmj", 32 rows, makes a map that holds both small
    // enough for the camera that streams from the resident map; "tall.tmj", 60 rows, makes the camera the packed one.
    [Theory]
    [InlineData("short.tmj", 112, "gallery.tmj")]
    [InlineData("tall.tmj", 336, "gallery.tmj")]
    [InlineData("short.tmj", 112, "attic.tmj")]
    public void Columns_outside_an_active_narrow_scene_show_the_blank_tile_and_a_wide_one_repeats(string narrow, int bottom, string hall)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Hall = Scene.Load("{{hall}}");
            SceneAsset Tower = Scene.Load("{{narrow}}");

            void Main()
            {
                Video.Init();
                {{(hall == "gallery.tmj" ? "Scene.RepeatHorizontally(Hall);" : "")}}
                Camera.Init(20, 0, {{(bottom + 144) / 8}});
                Scene.BeginActivate(Tower);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { x -= 4; if (x == -184) { phase = 1; } }
                    else if (phase == 1) { if (y < {{bottom}}) { y += 4; } else { phase = 2; } }
                    else if (phase == 2) { x += 4; if (x == -144) { phase = 3; } }
                    else if (phase == 3) { y -= 4; if (y == {{bottom - 32}}) { phase = 4; } }
                    else if (phase == 4) { x += 4; if (x == 152) { phase = 5; } }
                    else if (phase == 5) { x -= 1; if (y > 8) { y -= 1; } if (x == -24) { phase = 6; } }
                    else if (phase == 6)
                    {
                        Scene.BeginActivate(Hall);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        x = 0;
                        y = 0;
                        phase = 7;
                    }
                    else if (phase == 7) { x -= 1; if (x == -40) { phase = 8; } }
                    else if (phase == 8) { y += 1; if (y == 48) { phase = 9; } }
                    else if (phase == 9) { y -= 1; if (y == 0) { phase = 10; } }
                    else if (phase == 10)
                    {
                        Scene.BeginActivate(Tower);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        x = 0;
                        y = 0;
                        phase = 11;
                    }
                    else if (phase == 11) { x -= 4; if (x == -64) { phase = 12; } }
                }
            }
            """;
        var directory = Rooms();
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).LibraryImage.Scenes!;
        var tower = plan.Maps.Single(world => world.Name == "Tower");
        Assert.True(
            tower.OriginTileX > 0 && plan.Maps.All(world => world.OriginTileX <= tower.OriginTileX),
            $"The tower sits at column {tower.OriginTileX} of the map that holds both scenes: the test no longer puts the narrow scene past column 0 as the map's last.");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        (string Scene, int X, int Y)[] stops =
        [
            ("Tower", -184, 0), ("Tower", -184, bottom), ("Tower", -144, bottom), ("Tower", -144, bottom - 32), ("Tower", 152, bottom - 32),
            ("Hall", -40, 0), ("Hall", -40, 48), ("Hall", -40, 8), ("Tower", -64, 0),
        ];
        var reached = 0;
        var last = ("", 0, 0);
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 2000, $"the camera took more than 2000 frames to reach {stops[reached]}; it last stood at {last}.");
            cpu.RunPhysicalFrame();
            var active = cpu.Wram(build.RamAddress("world activation.ActiveWorld"));
            if (!GameBoyShownCamera.LcdOn(cpu) || active == 0 || cpu.Wram(build.RamAddress("world activation.PendingWorld")) != 0)
            {
                continue;
            }

            var world = plan.Maps.Single(scene => scene.RuntimeId == active);
            // The held position may be between its two byte stores when the frame ends.
            var origin = world.OriginTileX * 8;
            var previous = last.Item1 == world.Name ? (last.Item2 + origin, last.Item3) : (origin, 0);
            var shown = GameBoyShownCamera.Read(cpu, build, $"{narrow} frame {frame}", previous);
            GameBoyShownCamera.AssertScreenShowsWorld(
                cpu, build, world, $"{narrow} frame {frame}, {world.Name}", shown, repeats: world.RepeatsHorizontally);
            last = (world.Name!, shown.X - world.OriginTileX * 8, shown.Y);
            reached += last == stops[reached] ? 1 : 0;
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A program whose camera stands two columns left of a narrow scene with a solid wall down each side and along its
    // top: the hall of samples/top-down-rooms cropped to 8 cells, which the camera streams from the resident map, and
    // the cropped tower, which the packed camera streams (Rooms). It asks Camera.AabbTiles and Camera.AabbHitTop about a
    // box over each wall, a box over the column beside each wall outside the scene, where the scene's columns used to
    // repeat its other wall, a box over the floor and one over the top wall above the floor: the walls are found, and
    // nothing over the floor or outside the scene, where the screen shows the blank tile. Then the program sets X 2048,
    // 256 columns right of the scene, and once the camera stands there the screen is blank and a box over its first
    // column, whose low byte is the scene's first column's, finds nothing.
    [Theory]
    [InlineData("hall.tmj")]
    [InlineData("tall.tmj")]
    public void A_camera_query_finds_nothing_outside_a_narrow_scene(string map)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                i16 leftOutside = 9;
                i16 leftWall = 9;
                i16 rightWall = 9;
                i16 rightOutside = 9;
                i16 leftOutsideTop = 9;
                i16 rightWallTop = 9;
                i16 floor = 9;
                i16 floorTop = 9;
                i16 topWall = 9;
                i16 farOutside = 9;
                u8 frames = 0;
                i16 x = -16;
                while (true)
                {
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (frames < 31) { frames += 1; }
                    if (frames == 30)
                    {
                        leftOutside = Camera.AabbTiles(8, 32, 8, 16, CollisionFlag.Solid);
                        leftWall = Camera.AabbTiles(16, 32, 8, 16, CollisionFlag.Solid);
                        rightWall = Camera.AabbTiles(136, 32, 8, 16, CollisionFlag.Solid);
                        rightOutside = Camera.AabbTiles(144, 32, 8, 16, CollisionFlag.Solid);
                        leftOutsideTop = Camera.AabbHitTop(8, 32, 8, 16, CollisionFlag.Solid);
                        rightWallTop = Camera.AabbHitTop(136, 32, 8, 16, CollisionFlag.Solid);
                        floor = Camera.AabbTiles(48, 32, 8, 16, CollisionFlag.Solid);
                        floorTop = Camera.AabbHitTop(48, 32, 8, 16, CollisionFlag.Solid);
                        topWall = Camera.AabbTiles(48, 0, 8, 8, CollisionFlag.Solid);
                        x = 2048;
                    }
                    if (frames == 31)
                    {
                        farOutside = Camera.AabbTiles(0, 32, 8, 16, CollisionFlag.Solid);
                    }
                }
            }
            """;
        var (build, cpu, variables, scene) = Run(source, Rooms());
        for (var frame = 0; frame < 32; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.Equal((-16, 0), GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, map));
        for (var frame = 32; frame < 400; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.Equal((2048, 0), GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, map));
        (string Name, int Value)[] expected =
        [
            ("leftOutside", 0), ("leftWall", 1), ("rightWall", 1), ("rightOutside", 0), ("leftOutsideTop", -1),
            ("rightWallTop", 32), ("floor", 0), ("floorTop", -1), ("topWall", 1), ("farOutside", 0),
        ];
        Assert.Equal(
            expected,
            expected.Select(probe => (probe.Name, (int)(short)(cpu.Wram(variables[probe.Name]) | cpu.Wram((ushort)(variables[probe.Name] + 1)) << 8))));
    }

    // Camera.AabbTiles and Camera.AabbHitTop at a negative screen X, an i16, read the columns left of the camera (#4030):
    // the camera stands at `cameraX` over a scene with a solid wall down each side, a cell of 16 pixels wide, and a box
    // 8 pixels wide at each screen X of `screenXs` finds the wall or not, as `hits` says; Camera.AabbHitTop at the first
    // finds the wall's top row at world Y 32, and Camera.AabbTiles at the first as a constant answers as at the variable.
    // Over the cropped hall (Rooms, "hall.tmj": 16 columns), which the screen shows once, and the cropped tower
    // ("tall.tmj"), which the packed camera streams, the camera stands at X 34, two pixels into a tile, so the camera's
    // fine X counts: -34 finds the left wall, at world X 0; -38 reaches into it from left of the scene; -42 lies wholly
    // left of the scene; -18 lies over the floor. Over the hall as wide as the screen ("wide.tmj": 20 columns), which
    // repeats, loaded or activated, the camera stands at X 2 and the columns count round: -10
    // finds the right wall, -6 both walls, -26 and -42 the floor; past the screen's right edge, 310 counts round to the
    // right wall, and 250, whose box's last probe carries past 255, to the floor. A screen X narrowed to its low byte,
    // 222 for -34, read a column past the camera's right edge instead, and 54 for 310 a column on the screen. A program that opens a wall's cell under the boxes with
    // Scene.SetTile (at world X `openX`) reads the boxes from their world X, the camera's X plus the signed screen X:
    // the hall's left wall reads open, and over a repeating scene, activated or single ("wide.tmj", 20 columns, or
    // "towerwide.tmj", 280 columns, #4136), the guard counts the box's columns round the camera's width so changes on
    // wrapped columns (at a negative screen X, straddling column 0, or past the right edge) are read through the guard,
    // including under a camera 16 columns wide. A program that initializes the camera (`init`) reads the boxes with its
    // camera: over the wide hall, 16 columns wide, its columns count round at 16, so -10 reads column 15, the floor, not
    // the right wall, and -6 still finds the left wall. Over the hall's top wall (`y` 0) the box at -42, wholly left of the scene, still finds nothing, and the others find the wall.
    [Theory]
    [InlineData("hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("tall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("wide.tmj", true, 2, new[] { -6, 310, 250, -26 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 0, 0, 0, 0 }, 0, false)]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, true)]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, 0, true)]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 0, 1, 0, 0 }, 144, true)]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, 310, 158 }, new[] { 0, 1, 0, 1 }, 144, false)]
    [InlineData("wide.tmj", true, 2, new[] { -6, 158, -10, 250 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("wide.tmj", true, 2, new[] { 126, -6, -10, -26 }, new[] { 0, 0, 0, 0 }, 0, false, "Camera.Init(16, 0, 18);")]
    [InlineData("wide.tmj", true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, 0, true, "Camera.Init(16, 0, 18);")]
    [InlineData("towerwide.tmj", true, 2, new[] { -10, -6, 2238, -26 }, new[] { 1, 1, 0, 0 }, 0, false)]
    [InlineData("towerwide.tmj", true, 2, new[] { -10, -6, 2222, 2238 }, new[] { 0, 1, 0, 1 }, 2224, false)]
    [InlineData("wide.tmj", true, 2, new[] { -6, -10, -26, -42 }, new[] { 1, 0, 0, 0 }, -1, false, "Camera.Init(16, 0, 18);")]
    [InlineData("hall.tmj", false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 1 }, -1, false, "", 0)]
    public void A_camera_query_at_a_negative_screen_x_reads_the_columns_left_of_the_camera(string map, bool repeats, int cameraX, int[] screenXs, int[] hits, int openX, bool activate, string init = "", int y = 32)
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
                {{init}}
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
                    if (frames < 31) { frames += 1; }
                    {{(openX >= 0 ? $"if (frames == 20) {{ Scene.SetTile({openX}, 32, \"floor\"); }}" : "")}}
                    if (frames == 30)
                    {
                        screenX = {{screenXs[0]}};
                        hit0 = Camera.AabbTiles(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        top = Camera.AabbHitTop(screenX, {{y}}, 8, 16, CollisionFlag.Solid);
                        constant = Camera.AabbTiles({{screenXs[0]}}, {{y}}, 8, 16, CollisionFlag.Solid);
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
        var (build, cpu, variables, scene) = Run(source, Rooms());
        for (var frame = 0; frame < 80; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        if (!activate && init == "" && (openX < 0 || !repeats))
        {
            Assert.Equal((cameraX, 0), GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, map));
        }

        (string Name, int Value)[] expected =
        [
            ("hit0", hits[0]), ("hit1", hits[1]), ("hit2", hits[2]), ("hit3", hits[3]), ("top", hits[0] == 1 ? y : -1),
            ("constant", hits[0]),
        ];
        Assert.Equal(
            expected,
            expected.Select(probe => (probe.Name, (int)(short)(cpu.Wram(variables[probe.Name]) | cpu.Wram((ushort)(variables[probe.Name] + 1)) << 8))));
    }

    // A camera that a call moves horizontally starts centred over a narrow scene (#3524, #3603): left of it by half the
    // 4 columns the 16-column cropped hall (Rooms, "hall.tmj"), which the camera streams from the resident map, or the
    // cropped tower ("tall.tmj"), which the packed camera streams, leaves free of the screen's 20, so X -16. The scene
    // loads alone (no `beside`), or is the one scene the program declares, the startup scene, which the boot shows
    // (`beside` ""), or activates after the gallery ("gallery.tmj"), so that it sits at column 32 of the map that holds
    // both. The first picture at boot, or after the scene's activation, shows the camera there and the scene centred,
    // the blank tile beside it; Camera.X() reads the start, a sprite drawn at world X 0 shows at the scene's left edge,
    // screen X 16, and a box there finds the left wall and none left of it. The program walks the camera to X 8 and
    // starts it over with Camera.Init: it reads the start again and the screen shows it there. Under activation the
    // Init does not draw the screen again, and the scroll shows the start a frame later: X 8 keeps that within the step
    // GameBoyShownCamera.Read allows between the shown and the held camera. It walks the camera right of the scene, to
    // X 64, and back to X 8, whose steps left write the scene's columns where the Init's ring cursors put them, and
    // then activates the gallery, which repeats and starts at 0, and the scene again, or the startup scene again, or
    // starts the scene loaded alone over again: the camera reads the start, and each first picture after the screen was
    // off or showed another scene, as many as `firstPictureCount` says, shows it.
    // A Camera.SetY that never runs makes the camera stream rows, so that the tower's 60 rows, and the map that holds it
    // with the gallery, may be taller than the tilemap. Vertically the hall, 16 rows, loaded alone, starts the camera 8
    // pixels above it, which Camera.Y reads, SCY shows from each first picture and the sprite agrees with (#3636), and
    // so does each activation of it, alone or beside the gallery, 24 rows, whose camera streams rows (#3662).
    [Theory]
    [InlineData("hall.tmj", 16, null, 0, 3, -8)]
    [InlineData("tall.tmj", 60, null, 0, 3, 0)]
    [InlineData("hall.tmj", 16, "", 0, 2, -8)]
    [InlineData("hall.tmj", 16, "gallery.tmj", 32, 2, -8)]
    [InlineData("tall.tmj", 60, "gallery.tmj", 32, 2, 0)]
    public void A_camera_that_a_call_moves_starts_centred_over_a_narrow_scene(string narrow, int rows, string? beside, int origin, int firstPictureCount, int startY)
    {
        const int start = -16;
        const string activateNarrow = "Scene.BeginActivate(Narrow); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } ";
        var scenes = beside is null ? "" : $"{(beside == "" ? "" : $"SceneAsset Beside = Scene.Load(\"{beside}\");")}\nSceneAsset Narrow = Scene.Load(\"{narrow}\");";
        var show = beside switch
        {
            null => $"Scene.Load(\"{narrow}\");",
            "" => "",
            _ => activateNarrow,
        };
        var reactivate = beside switch
        {
            null => $"Camera.Init(16, 0, {rows}); ",
            "" => activateNarrow,
            _ => "Scene.BeginActivate(Beside); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } " + activateNarrow,
        } + "activatedX = Camera.X();";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SpriteAsset Hero = Sprite.Asset("hero.png", 8, 16);
            {{scenes}}

            void Main()
            {
                Video.Init();
                {{show}}
                Camera.Init(16, 0, {{rows}});
                i16 startX = Camera.X();
                i16 startY = Camera.Y();
                i16 wall = 9;
                i16 outside = 9;
                i16 initX = 99;
                i16 activatedX = 99;
                u8 frames = 0;
                while (true)
                {
                    if (frames >= 10 && frames < 20) { Camera.SetX(8); }
                    if (frames >= 24 && frames < 36) { Camera.SetX(64); }
                    if (frames >= 36 && frames < 50) { Camera.SetX(8); }
                    if (frames > 250) { Camera.SetY(8); }
                    Video.WaitVBlank();
                    Camera.Apply();
                    Sprite.DrawWorld(Hero, 0, 64, 0);
                    if (frames == 2)
                    {
                        wall = Camera.AabbTiles(16, 32, 8, 16, CollisionFlag.Solid);
                        outside = Camera.AabbTiles(8, 32, 8, 16, CollisionFlag.Solid);
                    }
                    if (frames == 20) { Camera.Init(16, 0, {{rows}}); initX = Camera.X(); }
                    if (frames == 50) { {{reactivate}} }
                    if (frames < 250) { frames += 1; }
                }
            }
            """;
        var directory = Rooms();
        TestPng.Write(Path.Combine(directory, "hero.png"), 8, 16, (_, _) => ((byte R, byte G, byte B)?)(0, 0, 0));
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var plan = program.LibraryImage.Scenes;
        var world = plan?.Maps.Single(scene => scene.Name == "Narrow");
        Assert.Equal(origin, world?.OriginTileX ?? 0);
        var shownScene = plan is null ? SceneTiles(program) : null;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        int Signed(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);
        var narrowId = world?.RuntimeId ?? 0;

        // Each picture of the narrow scene, by the frame count the program had reached: the camera it shows, from the
        // scene's origin, once the screen is checked to show the scene there; the commit's or boot's first picture first.
        var pictures = new List<(int Frames, int X, int Y, bool FirstAfterOff)>();
        var lcdWasOn = false;
        for (var frame = 0; frame < 400; frame++)
        {
            cpu.RunPhysicalFrame();
            var lcdOn = GameBoyShownCamera.LcdOn(cpu);
            var showsNarrow = !build.TryRamAddress("world activation.ActiveWorld", out var activeAddr)
                              || (cpu.Wram(activeAddr) == narrowId
                                  && cpu.Wram(build.RamAddress("world activation.PendingWorld")) == 0);
            if (lcdOn && showsNarrow)
            {
                var context = $"{narrow}, frame {frame}";
                var shown = GameBoyShownCamera.Read(cpu, build, context);
                if (shownScene is { } scene)
                {
                    GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, context, shown: shown);
                }
                else
                {
                    GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, world!, context, shown);
                }

                pictures.Add((cpu.Wram(variables["frames"]), shown.X - origin * 8, shown.Y, !lcdWasOn));
            }

            lcdWasOn = lcdOn && showsNarrow;
        }

        // The first picture after the screen was off, or showed another scene: at boot or after the first commit, and
        // after each start over of the scene loaded alone (Camera.Init) or after the scene's second commit.
        var firstPictures = pictures.Where(picture => picture.FirstAfterOff).ToArray();
        Assert.Equal(firstPictureCount, firstPictures.Length);
        Assert.All(firstPictures, picture => Assert.Equal((start, startY), (picture.X, picture.Y)));
        Assert.Contains(pictures, picture => picture.Frames == 19 && picture.X == 8);
        Assert.Contains(pictures, picture => picture.Frames == 35 && picture.X == 64);
        Assert.Contains(pictures, picture => picture.Frames == 49 && picture.X == 8);
        Assert.Equal(start, pictures.First(picture => picture.Frames == 23).X);
        Assert.Equal(
            (start, startY, start, start, 1, 0),
            (Signed("startX"), Signed("startY"), Signed("initX"), Signed("activatedX"), Signed("wall"), Signed("outside")));
        var oam = Enumerable.Range(0, 40).Select(sprite => (Y: cpu.Oam((ushort)(0xFE00 + sprite * 4)), X: cpu.Oam((ushort)(0xFE01 + sprite * 4))));
        Assert.Contains((64 - startY + 16, 16 + 8), oam.Select(sprite => ((int)sprite.Y, (int)sprite.X)));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A camera that only applies, and a program with no camera call, show the cropped tower's first 7 cells of rows
    // ("low.tmj", 16 columns), narrower and shorter than the screen, centred from the boot's first picture, the image
    // holding the start on both axes (#3626, #3636): every picture has SCX and SCY at 0, and screen cell (c, r) shows the
    // scene's cell (c - 2, r - 2), so a print stays at the screen cells it names. Camera.X and Camera.Y read the start,
    // (-16, -16), and a sprite drawn at world (0, 64) shows at the scene's left edge, 16 lines lower than the world Y.
    // A cell the program sets and a heart it collects show where the screen shows them.
    [Theory]
    [InlineData("")]
    [InlineData("Camera.Apply();")]
    public void A_camera_that_does_not_scroll_shows_a_narrow_scene_centred_from_the_image(string camera)
    {
        var (build, cpu, variables, scene) = Run(StillScene("", "Scene.Load(\"low.tmj\");", camera, ""), StillRooms());

        RunShowingImage(cpu, build, 60, scene, "at the start");
        Assert.Equal((-16, -16), (Signed(cpu, variables, "startX"), Signed(cpu, variables, "startY")));
        Assert.Contains((64 + 16 + 16, 16 + 8), Sprites(cpu));
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, scene));
        cpu.SetWram(variables["change"], 1);
        RunShowingImage(cpu, build, 4, scene, "the frame of the change", Changed(scene, (7, 3), (5, 2)));
        RunShowingImage(cpu, build, 30, Changed(scene, (7, 3), (5, 2)), "after the change");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // The same still camera over the same scene, which a camera box and a Camera.Init that starts it again also read: the
    // box finds the scene's left wall at screen X 16 and nothing at screen X 8, outside the scene, and after the Init the
    // screen shows the scene centred again, with the changed cells in place, and Camera.X and Camera.Y read the start
    // (#3626, #3636).
    [Fact]
    public void A_camera_that_does_not_scroll_keeps_the_image_s_start_for_its_boxes_and_after_camera_init()
    {
        var (build, cpu, variables, scene) = Run(
            StillScene(
                "",
                "Scene.Load(\"low.tmj\"); Camera.Init(16, 0, 14);",
                "Camera.Apply(); if (frames == 2) { wall = Camera.AabbTiles(16, 32, 8, 16, CollisionFlag.Solid); outside = Camera.AabbTiles(8, 32, 8, 16, CollisionFlag.Solid); }",
                "Camera.Init(16, 0, 14);"),
            StillRooms());
        var changed = Changed(scene, (7, 3), (5, 2));

        RunShowingImage(cpu, build, 30, scene, "at the start");
        cpu.SetWram(variables["change"], 1);
        RunShowingImage(cpu, build, 4, scene, "the frame of the change", changed);
        cpu.SetWram(variables["restart"], 1);
        RunShowingImage(cpu, build, 60, changed, "after Camera.Init");
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, changed));

        Assert.Equal(
            (1, 0, 2, -16, -16),
            (Signed(cpu, variables, "wall"), Signed(cpu, variables, "outside"), (int)cpu.Wram(variables["restart"]), Signed(cpu, variables, "restartX"), Signed(cpu, variables, "restartY")));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // The scene activated beside the cropped tower 16 cells high (Rooms, "short.tmj"), narrow and taller than the screen,
    // in a program with no camera call, under a camera that only applies, and under one that walks up and down past the
    // scene with Camera.SetY, which streams the tower's rows and the scene's, its camera as the activation
    // starts it or as a Camera.Init a few frames after the commit starts it again: each activation of the scene shows it
    // centred from its first picture, X and Y -16, the image holding the start column, and the start row too unless the
    // camera streams rows, where SCY shows it (#3662); Camera.X and Camera.Y read the start, and a camera box finds the
    // scene's left wall at screen X 16 and nothing left of it at screen X 8, from the start's column; a cell set and a
    // heart collected show where the screen shows them, while the camera walks, which reaches `top` and `bottom` and ends
    // there; the tower
    // activated in between starts at X -16, and activating the scene again shows it centred, with the heart taken, which
    // the sample marks to stay, and the chest closed again (#3329).
    [Theory]
    [InlineData("", false, 9, 9, -16, -16)]
    [InlineData(StillBoxes + "Camera.Apply();", false, 1, 0, -16, -16)]
    [InlineData(StillBoxes + WalkDownUpAndDown, true, 1, 0, -32, 224)]
    [InlineData(StillBoxes + InitAtFrame3 + WalkDownUpAndDown, true, 1, 0, -32, 224)]
    public void A_camera_shows_an_activated_short_narrow_scene_centred(string camera, bool scrollsVertically, int wall, int outside, int top, int bottom)
    {
        const string activateNarrow = "Scene.BeginActivate(Narrow); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }";
        var source = StillScene(
            "SceneAsset Beside = Scene.Load(\"short.tmj\");\nSceneAsset Narrow = Scene.Load(\"low.tmj\");",
            activateNarrow,
            camera,
            $"Scene.BeginActivate(Beside); while (!Scene.AdvanceActivation()) {{ Video.WaitVBlank(); }} besideX = Camera.X(); {activateNarrow} y = Camera.Y();");
        var directory = StillRooms();
        var (narrowId, scene) = SceneOf(source, directory, "Narrow");
        var (build, cpu, variables, _) = Run(source, directory);
        var changed = Changed(scene, (7, 3), (5, 2));

        RunShowingImage(cpu, build, 60, scene, "at the first activation", narrowId: narrowId, scrollsVertically: scrollsVertically, rows: 14);
        Assert.Equal(-16, GameBoyShownCamera.Read(cpu, build, "at the first activation", image: (-16, scrollsVertically ? 0 : -16)).Y);
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, scene));
        // The print, in tilemap row 16, shows where SCY puts that row while the camera walks.
        var (a, b) = (cpu.Vram(0x9800 + 16 * 32 + 8), cpu.Vram(0x9800 + 16 * 32 + 9));
        int Printed(int x, int y) => (x, y % 32) == (6, 16) ? a : (x, y % 32) == (7, 16) ? b : changed(x, y);
        cpu.SetWram(variables["change"], 1);
        RunShowingImage(cpu, build, 4, scene, "the frame of the change", Printed, narrowId, scrollsVertically, rows: 14);
        var walked = RunShowingImage(cpu, build, 150, changed, "after the change", Printed, narrowId, scrollsVertically, rows: 14);
        Assert.Equal((top, bottom, bottom), (walked.Min(), walked.Max(), walked[^1]));
        cpu.SetWram(variables["restart"], 1);
        for (var frame = 0; cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == narrowId; frame++)
        {
            Assert.True(frame < 60, "the gallery did not activate in 60 frames.");
            cpu.RunPhysicalFrame();
        }

        RunShowingImage(cpu, build, 120, Changed(scene, null, (5, 2)), "after the second activation", narrowId: narrowId, scrollsVertically: scrollsVertically, rows: 14);
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, scene));

        Assert.Equal(
            (-16, -16, 2, -16, -16, -16, wall, outside),
            (Signed(cpu, variables, "startX"), Signed(cpu, variables, "startY"), (int)cpu.Wram(variables["restart"]), Signed(cpu, variables, "besideX"),
                Signed(cpu, variables, "restartX"), Signed(cpu, variables, "restartY"), Signed(cpu, variables, "wall"), Signed(cpu, variables, "outside")));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A program of three scenes with a heart at cell (5, 2): the cropped tower ("low.tmj"), which the screen shows once,
    // a gallery of 20 columns ("hearts.tmj"), which the camera's columns hold at two places (#1786), and a row of towers
    // of 276 columns ("row.tmj"), whose width's low byte is the gallery's. It activates one and, under a camera that
    // applies, opens a chest at cell (1, 3) and collects the heart in one frame, when the test asks, and collects again
    // each frame until it takes the heart. A frame's queue holds the redraws of two cells of a scene the tilemap holds
    // at one place, so the frame takes both and the next picture shows both (#3628); it holds those of one cell at two
    // places, so over the gallery the heart waits for the next call, and then shows taken too.
    [Theory]
    [InlineData("Narrow", 1)]
    [InlineData("Gallery", 0)]
    [InlineData("Row", 1)]
    public void A_cell_set_and_a_cell_collected_in_one_frame_of_an_activated_scene_both_show(string active, int takenThatFrame)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Narrow = Scene.Load("low.tmj");
            SceneAsset Gallery = Scene.Load("hearts.tmj");
            SceneAsset Row = Scene.Load("row.tmj");

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Gallery);
                Scene.BeginActivate({{active}}); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                i16 startX = Camera.X();
                i16 startY = Camera.Y();
                u8 change = 0;
                u8 set = 0;
                i16 first = 9;
                i16 taken = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (change == 1)
                    {
                        if (Scene.SetTile(16, 48, "chest-open")) { set = 1; }
                        first = Scene.Collect(80, 32, 16, 16, TileKind.Heart);
                        taken = first;
                        change = 2;
                    }
                    else if (change == 2 && taken == 0) { taken = Scene.Collect(80, 32, 16, 16, TileKind.Heart); }
                }
            }
            """;
        var directory = Rooms();
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "hearts.tmj"), rows: 12, heart: true, leftColumns: 9);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "row.tmj"), rows: 12, heart: false, leftColumns: 5);
        Repeat(Path.Combine(directory, "row.tmj"), Path.Combine(directory, "row.tmj"), times: 23);
        Crop(Path.Combine(directory, "row.tmj"), Path.Combine(directory, "row.tmj"), rows: 12, heart: true, leftColumns: 137);
        var (id, scene) = SceneOf(source, directory, active);
        var (build, cpu, variables, _) = Run(source, directory);
        var changed = Changed(scene, (1, 3), (5, 2));

        // Each picture of the active scene shows it from the camera's start, its cells as `expected` gives them or as
        // `alternative` does.
        void RunShowing(int frames, Func<int, int, int> expected, string context, Func<int, int, int>? alternative = null)
        {
            var pictures = 0;
            for (var frame = 0; frame < frames; frame++)
            {
                cpu.RunPhysicalFrame();
                if (!GameBoyShownCamera.LcdOn(cpu)
                    || cpu.Wram(build.RamAddress("world activation.ActiveWorld")) != id
                    || cpu.Wram(build.RamAddress("world activation.PendingWorld")) != 0)
                {
                    continue;
                }

                pictures++;
                var start = (Signed(cpu, variables, "startX"), Signed(cpu, variables, "startY"));
                GameBoyShownCamera.AssertScreenShowsScene(cpu, build, expected, $"{active} {context}, frame {frame}", alternative, shown: start, rows: 14);
            }

            Assert.True(pictures >= frames / 2, $"{active} {context}: the screen showed the scene in {pictures} of {frames} frames.");
        }

        RunShowing(60, scene, "at the activation");
        cpu.SetWram(variables["change"], 1);
        RunShowing(4, scene, "the frames of the changes", changed);
        Assert.Equal((1, takenThatFrame, 1), ((int)cpu.Wram(variables["set"]), Signed(cpu, variables, "first"), Signed(cpu, variables, "taken")));
        RunShowing(30, changed, "after the changes");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // The camera boxes the still camera's tests read at frame 2: the scene's left wall at screen X 16, and nothing left of
    // it at screen X 8, at screen Y 32.
    private const string StillBoxes = "if (frames == 2) { wall = Camera.AabbTiles(16, 32, 8, 16, CollisionFlag.Solid); outside = Camera.AabbTiles(8, 32, 8, 16, CollisionFlag.Solid); } ";

    // A Camera.Init over the cropped tower, 16 columns and 14 rows, at frame 3, after the activation committed.
    private const string InitAtFrame3 = "if (frames == 3) { Camera.Init(16, 0, 14); } ";

    // Once the cells change, Camera.SetY walks the camera from Y -16 down to 64, past the scene's bottom, back up to -32,
    // so that the top edge streams the scene's rows, with the changed cells, back in (#3677), and down to 224, past the
    // scene's bottom by more than the tilemap holds, so that the rows it brings in are the scene's, then rows past it over
    // the snapshot's.
    private const string WalkDownUpAndDown = "Camera.SetY(y); Camera.Apply(); if (change == 3) { if (down == 0) { if (y < 64) { y += 4; } else { down = 1; } } else if (down == 1) { if (y > -32) { y -= 4; } else { down = 2; } } else if (down == 2) { if (y < 224) { y += 4; } else { down = 3; } } }";

    private const string ActivateWide = "Scene.BeginActivate(Wide); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }";

    // A camera no call moves horizontally, whose Camera.SetY takes a computed Y, over the cropped tower 7 cells high
    // ("low.tmj") and 16 high ("short.tmj", Rooms), which the tilemap's 32 rows hold whole: the image holds the start too
    // (#3626), so every picture has SCX 0 and shows the scene centred, from X -16, which Camera.X reads, and AB prints at
    // screen columns 8 and 9. Vertically SCY shows the start, Y -16 above the scene shorter than the screen, from which
    // the program's Y starts too (#3636). Once the program sets a cell and collects a heart, the camera walks to the scene's bottom
    // and back, and every picture shows the scene from the start with those cells, and the print where the background
    // carries it, in tilemap row 16. The rows such a camera streams are the repeating strip's (GameBoyRepeatingWorldTests)
    // and, from the packed camera, samples/tiled-tall's (PackedTiledFunctionalAcceptanceTests).
    [Theory]
    [InlineData("low.tmj", "", 14, 0, -16)]
    [InlineData("short.tmj", "Camera.Init(16, 0, 32);", 18, 112, 0)]
    public void A_camera_that_scrolls_only_vertically_shows_a_narrow_scene_centred_from_the_image(string map, string init, int rows, int bottom, int startY)
    {
        var camera = $"Camera.SetY(y); Camera.Apply(); if (change == 3) {{ if (down == 0) {{ if (y < {bottom}) {{ y += 4; }} else {{ down = 1; }} }} else if (y > 0) {{ y -= 4; }} }}";
        var (build, cpu, variables, scene) = Run(StillScene("", $"Scene.Load(\"{map}\"); {init}", camera, ""), StillRooms());
        var changed = Changed(scene, (7, 3), (5, 2));

        RunShowingImage(cpu, build, 30, scene, "at the start, above the print", scrollsVertically: true, rows: Math.Min(rows, 16));
        Assert.Equal((startY, startY), (GameBoyShownCamera.Read(cpu, build, "at the start").Y, Signed(cpu, variables, "startY")));
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, scene));
        var (a, b) = (cpu.Vram(0x9800 + 16 * 32 + 8), cpu.Vram(0x9800 + 16 * 32 + 9));
        int Printed(int x, int y) => (x, y % 32) == (6, 16) ? a : (x, y % 32) == (7, 16) ? b : changed(x, y);
        cpu.SetWram(variables["change"], 1);
        RunShowingImage(cpu, build, 4, scene, "the frame of the change", Printed, scrollsVertically: true, rows: rows);
        RunShowingImage(cpu, build, bottom / 2 + 30, changed, "the walk down and back", Printed, scrollsVertically: true, rows: rows);

        Assert.Equal((0, 1, -16), (Signed(cpu, variables, "y"), (int)cpu.Wram(variables["down"]), Signed(cpu, variables, "startX")));
        Assert.Equal(new[] { 8, 9 }, PrintedColumns(cpu, changed));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A camera whose Camera.SetY walks it past a scene shorter than the screen and back, over the cropped tower 7 cells
    // high ("low.tmj"): from the start, Y -16, up to `up`, down to `bottom`, past the scene by more than the start leaves
    // free above it, and back up to the start; and over the tower 16 cells high ("short.tmj"), from its start, Y 0, up
    // above it and down past the playfield and back. The program applies the camera right after the frame wait and then
    // walks it, or, `applyFirst`, walks it after it applies it. The camera follows the request the whole way, though the
    // vertical blank left after the frame wait's jobs and the walk cannot hold a scene row (#3677): the pictures reach
    // `up` and `bottom`, each showing the scene from the camera SCY shows, with the cells the program changed, and the
    // last ends where the walk does.
    [Theory]
    [InlineData("low.tmj", -16, -32, 160, -16, false)]
    [InlineData("low.tmj", -16, -48, 224, -16, false)]
    [InlineData("short.tmj", 0, -32, 160, -16, false)]
    [InlineData("low.tmj", -16, -32, 160, -16, true)]
    public void A_camera_that_walks_past_a_short_scene_and_back_ends_where_it_asks(string map, int start, int up, int bottom, int end, bool applyFirst)
    {
        var walk = $"if (change == 3) {{ if (down == 0) {{ if (y > {up}) {{ y -= 4; }} else {{ down = 1; }} }} else if (down == 1) {{ if (y < {bottom}) {{ y += 4; }} else {{ down = 2; }} }} else if (y > {end}) {{ y -= 4; }} }}";
        var camera = applyFirst ? $"Camera.Apply(); {walk} Camera.SetY(y);" : $"Camera.SetY(y); Camera.Apply(); {walk}";
        var (build, cpu, variables, scene) = Run(StillScene("", $"Scene.Load(\"{map}\");", camera, ""), StillRooms());
        var changed = Changed(scene, (7, 3), (5, 2));

        RunShowingImage(cpu, build, 30, scene, "at the start", scrollsVertically: true);
        var (a, b) = (cpu.Vram(0x9800 + 16 * 32 + 8), cpu.Vram(0x9800 + 16 * 32 + 9));
        int Printed(int x, int y) => (x, y % 32) == (6, 16) ? a : (x, y % 32) == (7, 16) ? b : changed(x, y);
        cpu.SetWram(variables["change"], 1);
        RunShowingImage(cpu, build, 4, scene, "the frame of the change", Printed, scrollsVertically: true);
        var shown = RunShowingImage(cpu, build, (start - up + bottom - up + bottom - end) / 4 + 20, changed, "the walk", Printed, scrollsVertically: true);

        Assert.Equal(
            (start, up, bottom, end, end, 2),
            (Signed(cpu, variables, "startY"), shown.Min(), shown.Max(), shown[^1], Signed(cpu, variables, "y"), (int)cpu.Wram(variables["down"])));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A camera that a call moves horizontally over the cropped tower 7 cells high and three times as wide as it
    // ("lowwide.tmj", Rooms), wider than the screen and shorter than it: no call moves it vertically, so the image holds
    // the vertical start (#3636), SCY stays 0 and every picture shows the scene from Y -16, which Camera.Y reads. Once
    // the program sets a cell and collects a heart, the camera walks right until those cells leave the screen and back,
    // so the columns it streams, and the changed cells in them, land in the rows that show the scene: the program's one
    // scene, and the scene it activates, which shows from boot, before the program activates it (`restart`, which the
    // test never asks for), and again after the activation's commit, and under a Camera.Init a few frames after the
    // commit, which starts the camera there again (#3662).
    [Theory]
    [InlineData("", "Scene.Load(\"lowwide.tmj\");", "", "")]
    [InlineData("SceneAsset Wide = Scene.Load(\"lowwide.tmj\");", "", "", ActivateWide)]
    [InlineData("SceneAsset Wide = Scene.Load(\"lowwide.tmj\");", ActivateWide, "", "")]
    [InlineData("SceneAsset Wide = Scene.Load(\"lowwide.tmj\");", ActivateWide, "if (frames == 3) { Camera.Init(48, 0, 14); } ", "")]
    public void A_camera_that_scrolls_only_horizontally_shows_a_short_scene_centred_from_the_image(string scenes, string show, string init, string restart)
    {
        var camera = init + "Camera.SetX(x); Camera.Apply(); if (change == 3) { if (down == 0) { if (x < 160) { x += 4; } else { down = 1; } } else if (x > 0) { x -= 4; } }";
        var source = StillScene(scenes, show, camera, restart);
        var directory = StillRooms();
        var (_, scene) = SceneOf(source, directory, "Wide");
        var (build, cpu, variables, _) = Run(source, directory);
        var changed = Changed(scene, (7, 3), (5, 2));

        RunShowingColumns(cpu, build, 30, scene, "at the start");
        cpu.SetWram(variables["change"], 1);
        RunShowingColumns(cpu, build, 4, scene, "the frame of the change", changed);
        RunShowingColumns(cpu, build, 120, changed, "the walk right and back");

        Assert.Equal((0, 1, 0, -16), (Signed(cpu, variables, "x"), (int)cpu.Wram(variables["down"]), Signed(cpu, variables, "startX"), Signed(cpu, variables, "startY")));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Theory]
    [InlineData("Camera.Follow(enemy);", -1)]
    [InlineData("if (false) { Scene.Activate(Shown); }", 32)]
    [InlineData("active = Scene.IsActive(Shown);", 32)]
    public void Changing_a_cell_preserves_the_managed_cameras_repeat_width(string setup, int top)
    {
        var source = ScriptedGame.Source(
            """
            enum TileKind { None, Chest, Bush, Heart, Gem }
            SceneAsset Shown = Scene.Load("wide.tmj");
            class Enemy : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            """,
            "Enemy enemy; i16 first; i16 second; u8 done; bool active;",
            $"Scene.RepeatHorizontally(Shown); Camera.Init(16, 0, 18); enemy.x = 80; enemy.y = 40; {setup}",
            "first = Camera.AabbHitTop(-8 - Camera.X(), 32, 8, 16, 1);",
            "Scene.SetTile(0, 32, \"floor\");",
            "second = Camera.AabbHitTop(-8 - Camera.X(), 32, 8, 16, 1); done = 1;");
        var (_, cpu, variables, _) = Run(source, Rooms());
        cpu.RunFrames(60);
        Assert.Equal(1, cpu.Wram(variables["done"]));
        Assert.Equal((top, top), (Signed(cpu, variables, "first"), Signed(cpu, variables, "second")));
    }

    // A game whose camera follows a target over the cropped tower 7 cells high ("low.tmj", Rooms), narrower and shorter
    // than the screen, the program's one scene or one it activates: the follow keeps the camera within the scene, so it
    // never moves it there (#3654), the image holds the start column, and every picture, while the target walks, shows
    // the scene centred from (-16, -16), which Camera.X and Camera.Y read (#3636, #3662), the scene it activates from
    // boot too, where it is the only one. The image holds the start row too, unless the program activates the gallery
    // as well, taller than the screen, over which the follow moves the camera vertically, so SCY shows the start (SCY 240).
    [Theory]
    [InlineData("", "", 0)]
    [InlineData("", "Scene.Activate(Low);", 0)]
    [InlineData("SceneAsset Gallery = Scene.Load(\"gallery.tmj\");", "Scene.Activate(Low);", 240)]
    public void A_follow_camera_holds_a_short_scene_centred(string beside, string activate, int scrollY)
    {
        var source = ScriptedGame.Source(
            $$"""
            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Low = Scene.Load("low.tmj");
            {{beside}}

            class Enemy : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            """,
            "Enemy enemy; i16 startX; i16 startY; i16 walkedX; i16 walkedY; u8 done;",
            $"{activate} enemy.x = 40; enemy.y = 40; Camera.Follow(enemy);",
            "startX = Camera.X(); startY = Camera.Y();",
            ScriptedGame.EachFrame(60, "enemy.x += 1; enemy.y += 1;", ""),
            "walkedX = Camera.X(); walkedY = Camera.Y(); done = 1;");
        var directory = Rooms();
        var (lowId, scene) = SceneOf(source, directory, "Low");
        var (build, cpu, variables, _) = Run(source, directory);
        var pictures = 0;
        for (var frame = 0; cpu.Wram(variables["done"]) == 0; frame++)
        {
            Assert.True(frame < 600, "the game did not end its script in 600 frames.");
            cpu.RunPhysicalFrame();
            if (GameBoyShownCamera.LcdOn(cpu)
                && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == lowId
                && cpu.Wram(build.RamAddress("world activation.PendingWorld")) == 0)
            {
                pictures++;
                Assert.Equal((0, scrollY), ((int)cpu.IoRegister(0xFF43), (int)cpu.IoRegister(0xFF42)));
                GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"frame {frame}", shown: (-16, -16));
            }
        }

        Assert.True(pictures >= 60, $"the screen showed the scene in {pictures} frames.");
        Assert.Equal(
            (-16, -16, -16, -16),
            (Signed(cpu, variables, "startX"), Signed(cpu, variables, "startY"), Signed(cpu, variables, "walkedX"), Signed(cpu, variables, "walkedY")));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // The redraw after a Camera.Init that starts the camera again over a scene wider than the tilemap, the field of
    // samples/top-down-rooms, 80 columns: it covers the tilemap's 32 columns only, so a cell changed off screen in
    // column 66, which the tilemap's column 2 would show, stays off it, and the screen shows the field's start (#3626).
    [Fact]
    public void A_camera_initialized_again_over_a_wide_scene_redraws_only_the_columns_the_tilemap_holds()
    {
        var (build, cpu, variables, scene) = Run(
            StillScene(
                "",
                "Scene.Load(\"field.tmj\"); Camera.Init(80, 0, 60);",
                "Camera.SetY(y); Camera.Apply(); if (frames == 3) { Scene.SetTile(528, 48, \"chest-open\"); }",
                "Camera.Init(80, 0, 60);"),
            StillRooms());

        cpu.RunFrames(20);
        cpu.SetWram(variables["restart"], 1);
        cpu.RunFrames(60); // the 60th frame wait since the boot

        Assert.Equal(2, cpu.Wram(variables["restart"]));
        Assert.Equal((0, 0), GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, "after Camera.Init", shown: (0, 0), rows: 16));
    }

    // A game over a narrow scene whose camera, if any, no call moves horizontally: it reads Camera.X and Camera.Y once the
    // scene shows, and starts its own Y there;
    // each frame it draws a sprite at world X 0 and prints AB at screen cell (8, 16), below the scene; it sets the cell at
    // (112, 48), in the scene's last columns, to the open chest and collects the heart at (80, 32) when the test asks,
    // and when asked to restart runs `restart` and reads Camera.X and Camera.Y again.
    private static string StillScene(string scenes, string show, string camera, string restart) => $$"""
        import RetroSharp.Portable2D;

        enum TileKind { None, Chest, Bush, Heart, Gem }

        SpriteAsset Hero = Sprite.Asset("hero.png", 8, 16);
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        {{scenes}}

        void Main()
        {
            Video.Init();
            {{show}}
            i16 startX = Camera.X();
            i16 startY = Camera.Y();
            i16 wall = 9;
            i16 outside = 9;
            i16 besideX = 99;
            i16 restartX = 99;
            i16 restartY = 99;
            i16 x = startX;
            i16 y = startY;
            u8 frames = 0;
            u8 change = 0;
            u8 restart = 0;
            u8 down = 0;
            while (true)
            {
                Video.WaitVBlank();
                {{camera}}
                Sprite.DrawWorld(Hero, 0, 64, 0);
                if (change == 2) { Scene.Collect(80, 32, 16, 16, TileKind.Heart); change = 3; }
                if (change == 1) { Scene.SetTile(112, 48, "chest-open"); change = 2; }
                Text.Print(Ui, 8, 16, "AB");
                if (restart == 1) { {{restart}} restartX = Camera.X(); restartY = Camera.Y(); restart = 2; }
                if (frames < 250) { frames += 1; }
            }
        }
        """;

    // The scenes of Rooms, with the font of samples/text-print and an 8x16 sprite.
    private static string StillRooms()
    {
        var directory = Rooms();
        File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        TestPng.Write(Path.Combine(directory, "hero.png"), 8, 16, (_, _) => ((byte R, byte G, byte B)?)(0, 0, 0));
        return directory;
    }

    // Runs `frames` frames: each picture of the narrow scene (the one loaded alone, or the world `narrowId` while it is
    // active), at least half of them, has SCX at 0, and SCY too unless the camera `scrollsVertically`, and shows, in the
    // screen's first `rows` rows, the scene centred from the image, two columns left of its column 0 and, unless SCY
    // shows the camera, `startY` pixels above its row 0, its cells as `scene` gives them or as `alternative` does.
    // Returns the camera Y each picture shows.
    private static List<int> RunShowingImage(GameBoyTestCpu cpu, GameBoyRomBuildResult build, int frames, Func<int, int, int> scene, string context, Func<int, int, int>? alternative = null, int narrowId = 0, bool scrollsVertically = false, int rows = 16, int startY = -16)
    {
        var pictures = new List<int>();
        for (var frame = 0; frame < frames; frame++)
        {
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu)
                || (build.TryRamAddress("world activation.ActiveWorld", out var activeAddr)
                    && (cpu.Wram(activeAddr) != narrowId
                        || cpu.Wram(build.RamAddress("world activation.PendingWorld")) != 0)))
            {
                continue;
            }

            var shownY = scrollsVertically ? GameBoyShownCamera.Read(cpu, build, context).Y : startY;
            Assert.Equal((0, scrollsVertically ? shownY & 0xFF : 0), ((int)cpu.IoRegister(0xFF43), (int)cpu.IoRegister(0xFF42)));
            GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"{context}, frame {frame}", alternative, shown: (-16, shownY), rows: rows);
            pictures.Add(shownY);
        }

        Assert.True(pictures.Count >= frames / 2, $"{context}: the screen showed the scene in {pictures.Count} of {frames} frames.");
        return pictures;
    }

    // Runs `frames` frames: each picture, at least half of them, has SCY at 0 and shows, in the screen's first 16 rows,
    // the scene from the camera's X, which SCX shows, and 16 pixels above its row 0, which the image holds, its cells as
    // `scene` gives them or as `alternative` does.
    private static void RunShowingColumns(GameBoyTestCpu cpu, GameBoyRomBuildResult build, int frames, Func<int, int, int> scene, string context, Func<int, int, int>? alternative = null)
    {
        var pictures = 0;
        for (var frame = 0; frame < frames; frame++)
        {
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            pictures++;
            Assert.Equal(0, cpu.IoRegister(0xFF42));
            var shown = GameBoyShownCamera.Read(cpu, build, context, image: (0, -16));
            GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, $"{context}, frame {frame}", alternative, shown: shown, rows: 16);
        }

        Assert.True(pictures >= frames / 2, $"{context}: the screen showed the scene in {pictures} of {frames} frames.");
    }

    // The columns of tilemap row 16, which the screen shows from column 0 under SCX 0, that hold another tile than the
    // scene's there, which shows two columns left of its column 0.
    private static int[] PrintedColumns(GameBoyTestCpu cpu, Func<int, int, int> scene) =>
        [.. Enumerable.Range(0, 20).Where(column => cpu.Vram((ushort)(0x9800 + 16 * 32 + column)) != scene(column - 2, 16))];

    // The scene with the floor of cell (2, 2) where its heart was, at cell `heart`, and the open chest of cell (1, 1) at
    // cell `chest`, if any.
    private static Func<int, int, int> Changed(Func<int, int, int> before, (int X, int Y)? chest, (int X, int Y) heart) =>
        (x, y) => (x >> 1, y >> 1) == heart ? before(4 + (x & 1), 4 + (y & 1))
            : (x >> 1, y >> 1) == chest ? before(2 + (x & 1), 2 + (y & 1))
            : before(x, y);

    private static int Signed(GameBoyTestCpu cpu, IReadOnlyDictionary<string, ushort> variables, string name) =>
        (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);

    private static IEnumerable<(int Y, int X)> Sprites(GameBoyTestCpu cpu) =>
        Enumerable.Range(0, 40).Select(sprite => ((int)cpu.Oam((ushort)(0xFE00 + sprite * 4)), (int)cpu.Oam((ushort)(0xFE01 + sprite * 4))));

    // A game whose camera follows an enemy over the field (Rooms), then activates the cropped tower ("tall.tmj"),
    // which the packed camera streams, and walks the enemy right and down: the follow, which places the camera after the
    // commit (world_place), holds it at the tower's start, X -16, which, the tower declared first at the map's column 0,
    // is a target left of the map's first column (#3603), and every picture shows the tower centred. The field is wider
    // than the screen, so the follow moves the camera horizontally (#3654).
    [Fact]
    public void A_followed_packed_narrow_scene_holds_the_camera_at_its_start_after_its_commit()
    {
        var source = ScriptedGame.Source(
            """
            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Tower = Scene.Load("tall.tmj");
            SceneAsset Field = Scene.Load("field.tmj");

            class Enemy : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            """,
            "Enemy enemy; i16 startX; i16 walkedX; u8 done;",
            "Scene.Activate(Field); enemy.x = 80; enemy.y = 64; Camera.Follow(enemy);",
            "Scene.Activate(Tower);",
            "startX = Camera.X();",
            ScriptedGame.EachFrame(60, "enemy.x += 1; enemy.y += 1;", ""),
            "walkedX = Camera.X(); done = 1;");
        var directory = Rooms();
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).LibraryImage.Scenes!;
        var tower = plan.Maps.Single(world => world.Name == "Tower");
        Assert.Equal(0, tower.OriginTileX);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        int Signed(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);
        for (var frame = 0; cpu.Wram(variables["done"]) == 0; frame++)
        {
            Assert.True(frame < 600, "the game did not end its script in 600 frames.");
            cpu.RunPhysicalFrame();
            if (GameBoyShownCamera.LcdOn(cpu)
                && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == tower.RuntimeId
                && cpu.Wram(build.RamAddress("world activation.PendingWorld")) == 0)
            {
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, tower, $"frame {frame}");
            }
        }

        Assert.Equal((-16, -16), (Signed("startX"), Signed("walkedX")));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A wide scene (unpacked 20x24 gallery.tmj, packed 80-column field.tmj, or packed 320-column towers.tmj >= 256
    // columns) repeats horizontally only when it declares Scene.RepeatHorizontally() (#3901): without the declaration,
    // columns and rows streamed left of column 0 or past the last column show the blank tile (0) and Camera.AabbOverlaps
    // finds nothing there while still finding the solid wall inside the scene (including columns >= 256 on towers.tmj);
    // with the declaration, columns and rows repeat the scene and Camera.AabbOverlaps finds its solid wall past both
    // edges. On gallery.tmj (unpacked camera), the vertical walk at X = 120 (column 15) streams rows whose 21 columns
    // wrap across tilemap column 32 and overwrite non-blank cells with trailing blanks.
    [Theory]
    [InlineData("gallery.tmj", 160, false)]
    [InlineData("gallery.tmj", 160, true)]
    [InlineData("field.tmj", 640, false)]
    [InlineData("field.tmj", 640, true)]
    [InlineData("towers.tmj", 2560, false)]
    [InlineData("towers.tmj", 2560, true)]
    public void A_wide_scene_repeats_horizontally_only_when_it_declares_Scene_RepeatHorizontally(string map, int widthPx, bool repeats)
    {
        var declaration = repeats ? "Scene.RepeatHorizontally();" : "";
        var rightStart = widthPx - 128;
        var rightEnd = widthPx + 48;
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("{{map}}");
                {{declaration}}
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                u8 leftOutsideHit = 9;
                u8 rightInsideHit = 9;
                u8 rightOutsideHit = 9;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0)
                    {
                        if (x > -48) { x -= 4; }
                        if (y < 24) { y += 2; }
                        if (Camera.X() == -48 && Camera.Y() == 24) { phase = 1; }
                    }
                    else if (phase == 1)
                    {
                        // screenX 32 at Camera.X -48 probes worldX -16 (last column's solid right wall when repeating).
                        leftOutsideHit = Camera.AabbOverlaps(32, 32, 16, 16, CollisionFlag.Solid) ? 1 : 0;
                        x = {{rightStart}};
                        y = 0;
                        phase = 2;
                    }
                    else if (phase == 2)
                    {
                        if (Camera.X() >= {{rightStart}} && Camera.Y() == 0) { phase = 3; }
                    }
                    else if (phase == 3)
                    {
                        if (x < {{widthPx - 40}}) { x += 4; }
                        if (y < 48) { y += 4; }
                        if (Camera.X() == {{widthPx - 40}} && Camera.Y() == 48) { phase = 4; }
                    }
                    else if (phase == 4)
                    {
                        // At Camera.X (widthPx - 40), screenX 24 probes worldX (widthPx - 16) (last column's solid wall,
                        // column 318 >= 256 on towers.tmj), and screenX 40 probes worldX widthPx (past the right edge).
                        rightInsideHit = Camera.AabbOverlaps(24, 32, 16, 16, CollisionFlag.Solid) ? 1 : 0;
                        rightOutsideHit = Camera.AabbOverlaps(40, 32, 16, 16, CollisionFlag.Solid) ? 1 : 0;
                        phase = 5;
                    }
                    else if (phase == 5)
                    {
                        // Walk back up while straddling the right edge and column 32 wrap, then walk past rightEnd.
                        if (y > 0) { y -= 4; }
                        else if (x < {{rightEnd}}) { x += 4; }
                        else if (Camera.X() >= {{rightEnd}} && Camera.Y() == 0) { phase = 6; }
                    }
                    else if (phase == 6)
                    {
                        phase = 7;
                    }
                }
            }
            """;
        var (build, cpu, variables, scene) = Run(source, Rooms());
        var sawLeft = false;
        var sawRight = false;
        (int X, int Y)? previous = null;
        for (var frame = 0; cpu.Wram(variables["phase"]) != 7; frame++)
        {
            Assert.True(frame < 1200, $"{map} (repeats={repeats}): did not finish in 1200 frames.");
            cpu.RunPhysicalFrame();
            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var context = $"{map} (repeats={repeats}) frame {frame} phase {cpu.Wram(variables["phase"])}";
            var camera = GameBoyShownCamera.Read(cpu, build, context, previous);
            previous = camera;
            GameBoyShownCamera.AssertScreenShowsScene(cpu, build, scene, context, shown: camera);
            sawLeft |= camera.X <= -48;
            sawRight |= camera.X >= rightEnd;
        }

        Assert.True(sawLeft && sawRight, $"{map} (repeats={repeats}): camera did not walk both edges.");
        Assert.Equal(repeats ? 1 : 0, cpu.Wram(variables["leftOutsideHit"]));
        Assert.Equal(1, cpu.Wram(variables["rightInsideHit"]));
        Assert.Equal(repeats ? 1 : 0, cpu.Wram(variables["rightOutsideHit"]));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // A program that activates both a repeating scene and a non-repeating scene — of the same size (field.tmj and
    // field.tmj) or of different sizes (field.tmj and gallery.tmj) — switches horizontal repeat on activation (#3901):
    // over the repeating scene, scrolling past its right edge and vertically repeats its columns and rows; after
    // activating the non-repeating scene, scrolling past its right edge and vertically shows the blank tile outside it.
    [Theory]
    [InlineData("field.tmj", 600, 32, 0)]
    [InlineData("gallery.tmj", 120, 32, 0)]
    public void A_program_that_mixes_repeating_and_non_repeating_scenes_switches_behaviour_on_activation(
        string boundedMap, int boundedRight, int boundedBottom, int boundedTop)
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
                i16 x = 520;
                i16 y = 32;
                u8 stage = 0;
                u8 hold = 0;
                u8 repeatingHit = 9;
                u8 boundedHit = 9;
                while (true)
                {
                    if (stage == 0)
                    {
                        Camera.SetPosition(x, y);
                        Video.WaitVBlank();
                        Camera.Apply();
                        if (x < 600) { x += 4; }
                        else if (y > 0) { y -= 4; }
                        else if (Camera.X() == 600 && Camera.Y() == 0)
                        {
                            if (hold < 2) { hold += 1; }
                            else
                            {
                                // screenX 40 at Camera.X 600 probes worldX 640 (column 0's solid left wall when repeating).
                                repeatingHit = Camera.AabbOverlaps(40, 16, 16, 16, CollisionFlag.Solid) ? 1 : 0;
                                Scene.BeginActivate(Bounded);
                                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                x = {{boundedRight - 80}};
                                y = {{boundedBottom}};
                                hold = 0;
                                stage = 1;
                            }
                        }
                    }
                    else if (stage == 1)
                    {
                        Camera.SetPosition(x, y);
                        Video.WaitVBlank();
                        Camera.Apply();
                        if (x < {{boundedRight}}) { x += 4; }
                        else if (y > {{boundedTop}}) { y -= 4; }
                        else if (Camera.X() == {{boundedRight}} && Camera.Y() == {{boundedTop}})
                        {
                            if (hold < 2) { hold += 1; }
                            else
                            {
                                // screenX 40 at Camera.X (widthPx - 40) probes worldX widthPx (outside the bounded scene).
                                boundedHit = Camera.AabbOverlaps(40, 16, 16, 16, CollisionFlag.Solid) ? 1 : 0;
                                stage = 2;
                            }
                        }
                    }
                    else
                    {
                        Video.WaitVBlank();
                    }
                }
            }
            """;
        var directory = Rooms();
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var plan = program.LibraryImage.Scenes!;
        var repeating = plan.Maps.Single(world => world.Name == "Repeating");
        var bounded = plan.Maps.Single(world => world.Name == "Bounded");
        var (build, cpu, variables, _) = Run(source, directory);
        var sawRepeating = false;
        var sawBounded = false;
        (int X, int Y)? previous = null;
        byte lastActive = 0;
        for (var frame = 0; cpu.Wram(variables["stage"]) != 2; frame++)
        {
            Assert.True(frame < 1200, $"{boundedMap}: did not finish in 1200 frames.");
            cpu.RunPhysicalFrame();
            var active = cpu.Wram(build.RamAddress("world activation.ActiveWorld"));
            if (!GameBoyShownCamera.LcdOn(cpu)
                || cpu.Wram(build.RamAddress("world activation.PendingWorld")) != 0
                || active == 0)
            {
                previous = null;
                continue;
            }

            if (active != lastActive)
            {
                previous = null;
                lastActive = active;
            }

            var stage = cpu.Wram(variables["stage"]);
            var context = $"{boundedMap} stage {stage} frame {frame}";
            var camera = GameBoyShownCamera.Read(cpu, build, context, previous);
            previous = camera;
            if (active == repeating.RuntimeId)
            {
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, repeating, context, camera, repeats: true);
                sawRepeating |= camera == (repeating.OriginTileX * 8 + 600, 0);
            }
            else if (active == bounded.RuntimeId)
            {
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, bounded, context, camera, repeats: false);
                sawBounded |= camera == (bounded.OriginTileX * 8 + boundedRight, boundedTop);
            }
        }

        Assert.True(sawRepeating && sawBounded, $"{boundedMap}: did not reach both stage endpoints.");
        Assert.Equal(1, cpu.Wram(variables["repeatingHit"]));
        Assert.Equal(0, cpu.Wram(variables["boundedHit"]));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // Compiles the program and boots it, with its variables and the scene its tilemap shows (SceneTiles).
    // A capacity of switchable banks puts the map in one of them.
    private static (GameBoyRomBuildResult Build, GameBoyTestCpu Cpu, IReadOnlyDictionary<string, ushort> Variables, Func<int, int, int> Scene) Run(
        string source,
        string directory,
        RetroSharp.Z80Family.Z80FamilyProgramCapacity? capacity = null)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import], programCapacity: capacity);
        if (capacity is not null)
        {
            GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");
        }

        // A script exposes its fields under game. Keep nested fields qualified
        // so two instances of the same type can coexist in the report.
        var variables = build.Report.UserVariables.ToDictionary(
            variable => variable.Name.StartsWith("game.", StringComparison.Ordinal) ? variable.Name[5..] : variable.Name,
            variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        return (build, cpu, variables, SceneTiles(program));
    }

    // The runtime id of the scene the program declares as `name`, and its tiles, by column and row from its origin in the
    // map that holds the program's scenes, with the blank tile outside it; in a program that activates no scene, id 0 and
    // the scene its tilemap shows (SceneTiles).
    private static (byte RuntimeId, Func<int, int, int> Scene) SceneOf(string source, string directory, string name)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        if (program.LibraryImage.Scenes is not { } activations)
        {
            return (0, SceneTiles(program));
        }

        var world = activations.Maps.Single(scene => scene.Name == name);
        return (world.RuntimeId, (x, y) => x >= 0 && x < world.Width && y >= 0 && y < world.Height ? world.TileIds[y * world.Width + x] : 0);
    }

    // The scene a program's tilemap shows, by world column and row: the scene's tiles inside it, its rows in turn down a
    // scene that repeats vertically, and the blank tile outside it, beside a scene narrower than the screen, or its
    // columns in turn beside a wider one.
    private static Func<int, int, int> SceneTiles(GameBoyVideoProgram program)
    {
        var image = program.LibraryImage;
        var columns = image.Columns.Map;
        var (width, height) = (image.FlagMapSize!.Value.Width, image.FlagMapSize.Value.Height);
        var repeatsX = image.RepeatsHorizontally;
        var repeatsY = image.RepeatsVertically;
        return (x, y) =>
        {
            var column = repeatsX ? (x % width + width) % width : x;
            var row = repeatsY ? (y % height + height) % height : y;
            return column < 0 || column >= width || row < 0 || row >= height ? 0 : columns[column][row];
        };
    }

    // A copy of samples/top-down-rooms whose tower keeps its columns 0 to 6 and its right wall, 8 cells, with a heart at
    // its cell (5, 2): tall.tmj, its 30 cells of rows, short.tmj, its first 16, and low.tmj, its first 7; and whose hall
    // keeps its columns 0 to 6 and its right wall, 8 cells, and its first 8 cells of rows; and gallery.tmj, the tower's
    // columns 0 to 8 and its right wall, 10 cells, and its first 12 rows, and attic.tmj, its first 12 rows of 8 cells.
    // Their doors go. Each keeps an open chest at its cell (1, 1) (TopDownRoomsReference).
    private static string Rooms()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-narrow-scene-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TopDownRoomsReference.CopyTo(directory);

        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "tall.tmj"), rows: 30, heart: true);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "short.tmj"), rows: 16, heart: true);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "low.tmj"), rows: 7, heart: true);
        Repeat(Path.Combine(directory, "low.tmj"), Path.Combine(directory, "lowwide.tmj"), times: 3);
        File.Copy(Path.Combine(directory, "hall.tmj"), Path.Combine(directory, "wide.tmj"));
        Crop(Path.Combine(directory, "hall.tmj"), Path.Combine(directory, "hall.tmj"), rows: 8, heart: false);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "gallery.tmj"), rows: 12, heart: false, leftColumns: 9);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "attic.tmj"), rows: 12, heart: false);
        Crop(Path.Combine(directory, "field.tmj"), Path.Combine(directory, "strip.tmj"), rows: 7, heart: false, leftColumns: 39);
        Crop(Path.Combine(directory, "field.tmj"), Path.Combine(directory, "plain.tmj"), rows: 9, heart: false, leftColumns: 39);
        Repeat(Path.Combine(directory, "strip.tmj"), Path.Combine(directory, "long.tmj"), times: 4);
        Repeat(Path.Combine(directory, "plain.tmj"), Path.Combine(directory, "tallong.tmj"), times: 4);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "towers.tmj"), rows: 16, heart: false);
        Repeat(Path.Combine(directory, "towers.tmj"), Path.Combine(directory, "towers.tmj"), times: 20);
        Crop(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "towers20.tmj"), rows: 10, heart: false);
        Repeat(Path.Combine(directory, "towers20.tmj"), Path.Combine(directory, "towers20.tmj"), times: 20);
        Repeat(Path.Combine(directory, "towers.tmj"), Path.Combine(directory, "towers256.tmj"), times: 1, rowTimes: 8);
        Repeat(Path.Combine(directory, "tower.tmj"), Path.Combine(directory, "towerwide.tmj"), times: 7);
        return directory;
    }

    // The map's columns `times` times over, side by side, and its rows `rowTimes` times over, one below the other.
    private static void Repeat(string from, string to, int times, int rowTimes = 1)
    {
        var map = JsonNode.Parse(File.ReadAllText(from))!;
        var (width, height) = ((int)map["width"]!, (int)map["height"]!);
        var cells = map["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        var repeated = Enumerable.Range(0, height * rowTimes)
            .SelectMany(row => Enumerable.Range(0, width * times).Select(column => cells[((row % height) * width) + (column % width)]))
            .ToArray();
        map["width"] = width * times;
        map["height"] = height * rowTimes;
        map["layers"]![0]!["width"] = width * times;
        map["layers"]![0]!["height"] = height * rowTimes;
        map["layers"]![0]!["data"] = new JsonArray(repeated.Select(cell => (JsonNode)cell).ToArray());
        File.WriteAllText(to, map.ToJsonString());
    }

    // Keeps the map's first `leftColumns` columns and its last, and its first `rows` rows, with no objects.
    private static void Crop(string from, string to, int rows, bool heart, int leftColumns = 7)
    {
        var map = JsonNode.Parse(File.ReadAllText(from))!;
        var width = (int)map["width"]!;
        var cells = map["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        int[] columns = [.. Enumerable.Range(0, leftColumns), width - 1];
        var kept = Enumerable.Range(0, rows).SelectMany(row => columns.Select(column => cells[(row * width) + column])).ToArray();
        if (heart)
        {
            kept[(2 * columns.Length) + 5] = 7;
        }

        map["width"] = columns.Length;
        map["height"] = rows;
        map["layers"]![0]!["width"] = columns.Length;
        map["layers"]![0]!["height"] = rows;
        map["layers"]![0]!["data"] = new JsonArray(kept.Select(cell => (JsonNode)cell).ToArray());
        foreach (var layer in map["layers"]!.AsArray().Skip(1))
        {
            layer!["objects"] = new JsonArray();
        }

        File.WriteAllText(to, map.ToJsonString());
    }
}

/// <summary>The follow over a narrow scene on the Game Boy: the cases every target shares come from <see cref="NarrowSceneFollowTests"/>.</summary>
public sealed class GameBoyNarrowSceneFollowTests : NarrowSceneFollowTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

/// <summary>Camera positions on the Game Boy: the cases every target shares come from <see cref="CameraPlacementTests"/>.</summary>
public sealed class GameBoyCameraPlacementTests : CameraPlacementTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
