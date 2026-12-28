namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>A Camera.Init that runs after the boot's own starts the camera over at (0, 0) with a redraw (#2125).</summary>
[LongRunning]
public sealed class MasterSystemCameraRestartTests
{
    private const int Frames = 40;

    // Over runner's stage1 (312x40 cells), whose camera streams columns, the program sets tiles on the first screen, one
    // of them in the column the Master System blanks, walks to x 1200 or 2000 and settles, or is still walking 8 pixels a
    // frame, and initializes the camera again, in the middle of a frame, keeping it at 0.
    // On every frame after that the screen shows the world at (0, 0) in every cell, the set tiles as dirt, and on a
    // walk from there; nothing reaches the VDP with the display on, and the display comes back on outside the picture.
    // The second initialization is written where it runs, or runs in a function the target emits once, which a call
    // that never runs reaches too (#3849).
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_camera_initialized_again_shows_the_world_at_its_start(bool gameGear, bool throughSharedFunction)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = RunnerStage1WithDirt();
        var again = throughSharedFunction ? "StartAgain(spin);" : "Camera.Init(312, 0, 40);";
        var source = $$"""
            static class Tally { static u16 sum; static u8 starts; }
            void StartAgain(u8 spin)
            {
                Camera.Init(312, 0, 40);
                Tally.sum += spin;
                Tally.sum += spin;
                Tally.sum += spin;
                Tally.sum += spin;
                Tally.sum += spin;
                Tally.sum += spin;
                Tally.starts += 1;
            }
            void Main()
            {
                u16 targetX = 0;
                u8 again = 0;
                u8 spin = 0;
                Video.Init();
                Scene.Load("stage1.tmx");
                Camera.Init(312, 0, 40);
                bool near = Scene.SetTile(32, 96, "dirt");
                bool blanked = Scene.SetTile(256, 96, "dirt");
                while (true)
                {
                    if (again == 1)
                    {
                        spin = 0;
                        while (spin < 200)
                        {
                            spin = spin + 1;
                        }

                        {{again}}
                        again = 2;
                    }

                    if (again == 9)
                    {
                        StartAgain(spin);
                    }

                    Camera.SetPosition((i16)targetX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\n" + source, directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = Variables(compiled);
        var tiles = TiledWorld(Path.Combine(directory, "stage1.tmx"), profile);
        // Each changed 16x16 cell turns into the dirt of tile (93, 18).
        var World = WithDirt(tiles, 186, (4, 12), (32, 12), (260, 8));

        var machine = NewMachine(compiled, gameGear);
        var frame = 0;

        void SetTarget(int x)
        {
            machine.Poke(variables["targetX"], (byte)x);
            machine.Poke((ushort)(variables["targetX"] + 1), (byte)(x >> 8));
        }

        void Next(string context)
        {
            var step = Step(machine, QuietLine);
            frame++;
            AssertSafe(step, $"{context}, frame {frame}");
            AssertDisplayComesOnOutsideThePicture(step, $"{context}, frame {frame}");
        }

        void Walk(int from, int to, int pixelsPerFrame, bool check, string context)
        {
            for (var x = from; x != to;)
            {
                x += Math.Clamp(to - x, -pixelsPerFrame, pixelsPerFrame);
                SetTarget(x);
                Next(context);
                if (check)
                {
                    MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, World, $"{context}, frame {frame}");
                }
            }
        }

        void Restart(string context)
        {
            SetTarget(0);
            machine.Poke(variables["again"], 1);
            for (var i = 0; i < 10 && machine.Peek(variables["again"]) != 2; i++)
            {
                Next(context);
            }

            Assert.True(machine.Peek(variables["again"]) == 2, $"{context}: the program no longer initializes its camera again.");
            for (var i = 0; i < Frames; i++)
            {
                Next(context);
                Assert.True(machine.DisplayEnabled, $"{context}, frame {frame}: the display is off.");
                Assert.Equal((0, 0), MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, World, $"{context}, frame {frame}"));
            }
        }

        for (var i = 0; i < 12; i++)
        {
            Next("boot");
        }

        MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, World, "before the walk");
        Walk(0, 1200, 8, check: false, "the walk");
        for (var i = 0; i < Frames; i++)
        {
            Next("the walk");
        }

        Restart("after the camera settled at x 1200");
        Walk(0, 480, 4, check: true, "the walk after the restart");
        Walk(480, 2000, 8, check: false, "the second walk");
        for (var i = 0; i < Frames; i++)
        {
            Next("the second walk");
        }

        Restart("after the camera settled at x 2000");
        Walk(0, 480, 4, check: true, "the walk after the second restart");
        Walk(480, 800, 8, check: false, "the third walk");
        Restart("from a walk at 8 pixels a frame");
        Assert.Equal(0, machine.ResetCount);
    }

    // Over the first 16 cells of stage1 the camera streams rows only. The program sets a tile on the first screen and walks
    // down 128 pixels, so that the ring holds other rows; its second Camera.Init paints the first screen again with the tile.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_streaming_rows_only_initialized_again_shows_the_changed_cell(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = NarrowStage1(RunnerStage1WithDirt());
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                u16 targetY = 0;
                u8 again = 0;
                Video.Init();
                Scene.Load("stage1.tmx");
                Camera.Init(32, 0, 40);
                bool changed = Scene.SetTile(32, 96, "dirt");
                while (true)
                {
                    if (again == 1)
                    {
                        Camera.Init(32, 0, 40);
                        again = 2;
                    }

                    Camera.SetPosition(0, (i16)targetY);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """, directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = Variables(compiled);
        var world = WithDirt(TiledWorld(Path.Combine(directory, "stage1.tmx"), profile), 14, (4, 12));
        var machine = NewMachine(compiled, gameGear);

        void Next(string context)
        {
            var step = Step(machine, QuietLine);
            AssertSafe(step, context);
            AssertDisplayComesOnOutsideThePicture(step, context);
        }

        for (var i = 0; i < 12; i++)
        {
            Next("boot");
        }

        for (var y = 8; y <= 128; y += 8)
        {
            machine.Poke(variables["targetY"], (byte)y);
            Next($"the walk to y {y}");
        }

        for (var i = 0; i < Frames; i++)
        {
            Next("settled");
        }

        machine.Poke(variables["targetY"], 0);
        machine.Poke(variables["again"], 1);
        for (var i = 0; i < 10 && machine.Peek(variables["again"]) != 2; i++)
        {
            Next("the restart");
        }

        Assert.Equal(2, machine.Peek(variables["again"]));
        for (var i = 0; i < Frames; i++)
        {
            Next($"after the restart, frame {i}");
            Assert.True(machine.DisplayEnabled, $"after the restart, frame {i}: the display is off.");
            Assert.Equal((0, 0), MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"after the restart, frame {i}"));
        }
    }

    [Fact]
    public void Restarting_a_camera_twice_while_boot_holds_the_display_keeps_it_off_until_follow_shows_it() =>
        CameraFollowTests.AssertShowsTheFollowedSceneOnce(
            MasterSystemUnderTest.MasterSystem,
            "Camera.Init(64, 0, 48); Camera.Init(64, 0, 48); Camera.Init(64, 0, 48);");

    // Each changed 16x16 cell, given by its first 8x8 tile, turns into the dirt of tile (93, 18).
    internal static Func<int, int, int> WithDirt(Func<int, int, int> tiles, int dirtColumn, params (int Column, int Row)[] cells)
    {
        (int Column, int Row)[] changed = [.. cells.SelectMany(cell => new[] { cell, (cell.Column + 1, cell.Row), (cell.Column, cell.Row + 1), (cell.Column + 1, cell.Row + 1) })];
        int World(int x, int y) => changed.Contains((x, y)) ? tiles(dirtColumn + (x % 2), 36 + (y % 2)) : tiles(x, y);
        Assert.All(changed, cell => Assert.NotEqual(tiles(cell.Column, cell.Row), World(cell.Column, cell.Row)));
        return World;
    }

    // Cells 86 to 101 of runner's stage1, 32 tiles wide and 40 tall: a world the camera streams rows of only.
    private static string NarrowStage1(string directory)
    {
        var map = Path.Combine(directory, "stage1.tmx");
        var lines = File.ReadAllLines(map).ToList();
        var first = lines.FindIndex(line => line.Contains("<data", StringComparison.Ordinal)) + 1;
        for (var i = first; i < first + 20; i++)
        {
            lines[i] = string.Join(',', lines[i].Split(',').Skip(86).Take(16)) + (i == first + 19 ? "" : ",");
        }

        var text = string.Join('\n', lines).Replace("width=\"156\"", "width=\"16\"", StringComparison.Ordinal);
        var actors = text.IndexOf(" <objectgroup", StringComparison.Ordinal);
        File.WriteAllText(map, text[..actors] + "</map>\n");
        return directory;
    }

    // runner's stage1, with its tile 103, the dirt of tile (93, 18), named "dirt".
    internal static string RunnerStage1WithDirt()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-runner-dirt-").FullName;
        var maps = TestRepository.Path("benchmarks/runner/assets/maps");
        File.Copy(Path.Combine(maps, "stage1.png"), Path.Combine(directory, "stage1.png"));
        File.Copy(Path.Combine(maps, "stage1.tmx"), Path.Combine(directory, "stage1.tmx"));
        var tileset = File.ReadAllText(Path.Combine(maps, "stage1.tsx"));
        const string dirt = " <tile id=\"103\">\n";
        Assert.Contains(dirt, tileset, StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(directory, "stage1.tsx"),
            tileset.Replace(dirt, dirt + "  <properties>\n   <property name=\"name\" value=\"dirt\"/>\n  </properties>\n", StringComparison.Ordinal));
        return directory;
    }
}
