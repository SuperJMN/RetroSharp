namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The cells a program changes with Scene.SetTile show where it put them on every frame, under a camera that streams
/// the scene's rows and columns and passes its edges (#3402): the cases of the Master System and Game Gear oracle
/// (<c>MasterSystemSpriteHudTests.A_cell_the_program_changes_*</c>) on the Game Boy, which shares their redraw queue
/// and edge lists (<c>Z80FamilyRedrawQueue</c>, <c>Z80FamilyRowLists</c>, <c>Z80FamilyColumnLists</c>) and has a
/// camera of its own.
/// </summary>
public sealed class ChangedCellsOnScreenTests
{
    private const int Width = 160;
    private const int Height = 144;

    // A scene of 30 rows in which the program changes to a coin a tile on its first row, one past the screen's right
    // edge, one on its last rows and one in the middle of the screen, then one on the row the bottom strip brings in,
    // under a camera that goes down to 12 pixels below the scene, where the program changes a tile of its last rows on
    // screen, back up, right until the coins' columns leave the tilemap and back left, so that it writes those columns
    // again, then 12 pixels above the scene, where the program changes a tile of its top rows on screen, and right and
    // left again: every coin shows where the program put it, also the one in the middle of the screen, which the camera
    // above the scene scrolling sideways writes again. An authored column and row each hold two changed cells
    // (SetTileTests), so the changes lie where they fit.
    [Fact]
    public void A_cell_the_program_changes_shows_in_its_cell_under_a_camera_that_passes_the_scene_edges()
    {
        var below = 252 - Height;
        AssertScreenShowsTheScene(
            $"Scene.Load(\"settile.tmj\");\n    Scene.SetTile(32, 0, \"coin\");\n    Scene.SetTile({Width + 32}, 0, \"coin\");\n    Scene.SetTile(16, 224, \"coin\");\n    Scene.SetTile(16, 96, \"coin\");\n    u8 made = 4;\n    u8 phase = 0;",
            $"if (phase == 0) {{ if (y == 16) {{ bool bottom = Scene.SetTile(48, {16 + Height}, \"coin\"); made += 1; }} y += 4; if (y == {below}) {{ bool low = Scene.SetTile(64, 224, \"coin\"); made += 1; phase = 1; }} }}\n" +
            "        else if (phase == 1) { y -= 4; if (y == 0) { phase = 2; } }\n" +
            "        else if (phase == 2) { x += 4; if (x == 64) { phase = 3; } }\n" +
            "        else if (phase == 3) { x -= 4; if (x == 0) { phase = 4; } }\n" +
            "        else if (phase == 4) { y -= 4; if (y == -12) { bool high = Scene.SetTile(80, 16, \"coin\"); made += 1; phase = 5; } }\n" +
            "        else if (phase == 5) { x += 4; if (x == 64) { phase = 6; } }\n" +
            "        else if (x > 0) { x -= 4; }",
            SetTilePrograms.RowWorldDirectory,
            [(0, below), (0, 0), (64, 0), (0, 0), (0, -12), (64, -12), (0, -12)],
            [(4, 0), ((Width / 8) + 4, 0), (2, 28), (2, 12), (6, (16 + Height) / 8), (8, 28), (10, 2)]);
    }

    // The same scene of 30 rows, under a camera that goes down, up, right and left: on the frame the camera queues the
    // strip that brings a cell into view, at the bottom, the top, the right and the left edge, the program changes that
    // cell, and the strip shows it no later than on the Master System, from the second picture after that step.
    [Fact]
    public void A_cell_the_program_changes_on_the_frame_its_strip_is_queued_shows_on_every_edge()
    {
        const int left = 12;
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            $"if (phase == 0) {{ if (y == 16) {{ bool bottom = Scene.SetTile(16, {16 + Height}, \"coin\"); made += 1; }} y += 4; if (y == 32) {{ phase = 1; }} }}\n" +
            "        else if (phase == 1) { if (y == 12) { bool top = Scene.SetTile(48, 8, \"coin\"); made += 1; } y -= 4; if (y == 0) { phase = 2; } }\n" +
            $"        else if (phase == 2) {{ if (x == 48) {{ bool right = Scene.SetTile({48 + Width}, 64, \"coin\"); made += 1; }} x += 4; if (x == 64) {{ phase = 3; }} }}\n" +
            $"        else if (x > 0) {{ if (x == {left}) {{ bool left = Scene.SetTile({left}, 64, \"coin\"); made += 1; }} x -= 4; }}",
            SetTilePrograms.RowWorldDirectory,
            [(0, 32), (0, 0), (64, 0), (0, 0)],
            [(4, 0), (2, (16 + Height) / 8), (6, 0), ((48 + Width) / 16 * 2, 8), (left / 16 * 2, 8)]);
    }

    // A scene of 18 rows, no taller than the screen, whose camera streams its rows only: the program changes a cell, the
    // camera goes 24 pixels down, past the scene, and back up to 12 above it, where the program changes another cell
    // on screen, then down again, and a second Camera.Init starts it over at (0, 0), where both coins show. The screen
    // shows the camera a step behind the one the program sets (GameBoyShownCamera), so it shows 12 pixels down last
    // before the restart.
    [Fact]
    public void A_cell_the_program_changes_shows_after_a_restart_over_a_scene_no_taller_than_the_screen() =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Camera.Init(32, 0, 18);\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            "if (phase == 0) { y += 4; if (y == 24) { phase = 1; } }\n" +
            "        else if (phase == 1) { y -= 4; if (y == -12) { bool high = Scene.SetTile(80, 0, \"coin\"); made += 1; phase = 2; } }\n" +
            "        else if (phase == 2) { y += 4; if (y == 16) { phase = 3; } }\n" +
            "        else if (phase == 3) { phase = 4; }\n" +
            "        else if (phase == 4) { Camera.Init(32, 0, 18); y = 0; phase = 5; }\n" +
            "        else if (y < 8) { y += 4; }",
            SetTilePrograms.ShortRowWorldDirectory,
            [(0, 24), (0, -12), (0, 12), (0, 0), (0, 8)],
            [(4, 0), (10, 0)]);

    // A program whose camera starts at (0, 0) and moves by step on every frame through stops, in order: on every frame
    // from the first step the screen shows the scene of directory, with the 16x16 tiles changed at the cells of changed
    // showing what the boot drew for the first, and above its first row and past its last the blank tile, with no unsafe
    // video write and the tile patterns as the boot left them. The program counts the changes it has made in `made`,
    // in the order of changed: the load's show from the first frame, and a step's from the second picture after it,
    // either tile in the first, as on the Master System. A step runs in the vertical blank that ends a frame, so the
    // first picture after it is that frame's: the frame wait that follows the step commits the strip the camera has
    // queued and writes the queued cells in what is left of that vertical blank, and the next frame wait what it had
    // no room for. A frame that leaves the display off, as a restart does, shows nothing to check.
    private static void AssertScreenShowsTheScene(string load, string step, string directory, (int X, int Y)[] stops, (int X, int Y)[] changed)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                {{load}}
                i16 x = 0;
                i16 y = 0;
                u8 ticks = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(x, y);
                    Camera.Apply();
                    ticks += 1;
                    {{step}}
                }
            }
            """,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var map = GameBoyTiledMapImporter.Load(Path.Combine(directory, SetTilePrograms.MapFileName));
        int SceneTile(int column, int row) => map.WorldTileIds[(row * map.Width) + column];
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.FillRamAtPowerOn(0x99);
        void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn.");
        }

        Frame("power-on");
        var ticks = variables["ticks"];
        for (var frame = 0; cpu.Wram(ticks) == 0; frame++)
        {
            Assert.True(frame < 60, "the program took more than 60 frames to reach its first step.");
            Frame($"boot frame {frame}");
        }

        // The first changed tile's cells as the boot drew them, with the camera at (0, 0), where the tilemap holds the
        // scene's rows and columns, and every changed tile's alike.
        var cells = Enumerable.Range(0, 4).Select(cell => (X: cell % 2, Y: cell / 2)).ToArray();
        var coin = cells.Select(cell => (int)cpu.Vram((ushort)(0x9800 + ((changed[0].Y + cell.Y) * 32) + changed[0].X + cell.X))).ToArray();
        // These programs upload no tile at run time, so the patterns below the tilemap stay as the boot left them.
        var patterns = Enumerable.Range(0x8000, 0x1800).Select(address => cpu.Vram((ushort)address)).ToArray();
        var changes = changed.Select(tile => cells.Select((cell, index) => (Cell: (X: tile.X + cell.X, Y: tile.Y + cell.Y), Tile: coin[index])).ToArray()).ToArray();
        Assert.All(changes.SelectMany(change => change), change => Assert.NotEqual(SceneTile(change.Cell.X, change.Cell.Y), change.Tile));
        int Made() => cpu.Wram(variables["made"]);
        var due = changes.Select((_, index) => index < Made() ? 0 : int.MaxValue).ToArray();
        Dictionary<(int X, int Y), int> Due(Func<int, bool> when) => changes
            .Where((_, index) => when(due[index]))
            .SelectMany(change => change)
            .ToDictionary(change => change.Cell, change => change.Tile);
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 240, $"the camera took more than 240 frames to reach {stops[reached]}.");
            Frame($"frame {frame}");
            Assert.True(Enumerable.Range(0x8000, 0x1800).Select(address => cpu.Vram((ushort)address)).SequenceEqual(patterns), $"frame {frame}: the tile patterns are not those the boot uploaded.");
            for (var change = 0; change < Made(); change++)
            {
                due[change] = Math.Min(due[change], frame + 1);
            }

            if (!GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var shown = Due(from => from <= frame);
            var settling = Due(from => from == frame + 1);
            var camera = GameBoyShownCamera.AssertScreenShowsScene(
                cpu,
                build,
                (column, row) => row < 0 || row >= map.Height ? 0 : shown.TryGetValue((column, row), out var tile) ? tile : SceneTile(column, row),
                $"frame {frame}",
                (column, row) => settling.TryGetValue((column, row), out var tile) ? tile : -1);
            reached += camera == stops[reached] ? 1 : 0;
        }
    }
}
