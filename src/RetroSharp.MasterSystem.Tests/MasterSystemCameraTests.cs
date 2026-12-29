namespace RetroSharp.MasterSystem.Tests;

using System.Collections.Concurrent;
using RetroSharp.Core;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

[LongRunning]
public sealed class MasterSystemCameraTests
{
    private const ushort NameTable = MasterSystemSampleObservation.NameTable;
    private const int NameTableRows = MasterSystemSampleObservation.NameTableRows;
    private const int BlankedColumnPixels = 8;
    private const int WarmUpFrames = 20;
    // Boot clears VRAM and RAM with the display off, which takes about seven frames.
    private const int BootFrames = 10;

    // cross-target-camera moves only on input, so only its scenario drives it.
    public static TheoryData<string, string> ScenarioSamples => new()
    {
        { "source-free-scroll", "samples/source-free-scroll/freescroll.rcs" },
        { "source-vscroll", "samples/source-vscroll/vscroll.rcs" },
        { "cross-target-camera", "samples/cross-target-camera/camera.rcs" },
        { "tiled-hscroll-full", "samples/tiled-hscroll/hscroll-full.rcs" },
        { "tiled-hscroll-offset", "samples/tiled-hscroll/hscroll-offset.rcs" },
        { "tiled-hscroll-short", "samples/tiled-hscroll/hscroll-short.rcs" },
        { "tiled-vertical-scroll", "samples/tiled-vertical-scroll/vertical-scroll.rcs" },
        { "tiled-cross-target-2d-scroll", "samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs" },
        { "tiled-stage1-diagonal-speed-sweep", "samples/tiled-hscroll/stage1-diagonal-speed-sweep.rcs" },
        { "tiled-tall", "samples/tiled-tall/tall.rcs" },
        { "deadzone-follow", "samples/deadzone-follow/deadzone.rcs" },
        { "tiled-animation", "samples/tiled-animation/animation.rcs" },
    };

    // The samples whose camera only scrolls vertically over a scene narrower than the Master System's 32 columns, whose
    // image holds the start (#3631): source-vscroll's 2 columns and tiled-tall's 16, centred.
    private static readonly Dictionary<string, int> ImageStartsX = new(StringComparer.Ordinal)
    {
        ["source-vscroll"] = -120,
        ["tiled-tall"] = -64,
    };

    // The Tiled maps the Scene.Load samples declare.
    private static readonly Dictionary<string, string> TiledMaps = new(StringComparer.Ordinal)
    {
        ["tiled-hscroll-full"] = "samples/tiled-hscroll/assets/maps/stage1-full.tmj",
        ["tiled-hscroll-offset"] = "samples/tiled-hscroll/assets/maps/stage1-full.tmj",
        ["tiled-hscroll-short"] = "samples/tiled-hscroll/assets/maps/stage1-short.tmj",
        ["tiled-vertical-scroll"] = "samples/tiled-vertical-scroll/assets/maps/vertical-scroll.tmj",
        ["tiled-cross-target-2d-scroll"] = "samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj",
        ["tiled-stage1-diagonal-speed-sweep"] = "samples/shared/platformer-assets/maps/stage1.tmx",
        ["tiled-tall"] = "samples/tiled-tall/assets/maps/tall.tmj",
        ["deadzone-follow"] = "samples/deadzone-follow/assets/maps/deadzone.tmj",
        ["tiled-animation"] = "samples/tiled-animation/assets/maps/animated.tmj",
    };

    [Theory]
    [MemberData(nameof(ScenarioSamples))]
    public void Scroll_sample_passes_its_functional_scenario(string sampleId, string sourcePath)
    {
        var build = CompileFile(sourcePath);
        var rom = build.Rom;
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path($"validation/scenarios/{sampleId}.sms.json"));
        var factory = new CameraSampleMachineFactory(build, SourceCameraSignals(sampleId, build), ImageStartsX.GetValueOrDefault(sampleId));
        var adapter = new MasterSystemFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true, CameraLifecycle: true, Background: true, BankRestoration: true, VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(sourcePath, rom),
            adapter,
            new AuthoredWorldOracle(AuthoredWorld(sampleId), factory));

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }

        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
    }

    // Camera.Init alone only checks the world's geometry: a program that never places or applies the
    // camera has no camera routines, with one world or with activated ones.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Camera_init_without_camera_moves_builds_and_shows_its_world(bool activatesWorlds)
    {
        var source = activatesWorlds
            ? $$"""
                import RetroSharp.Portable2D;

                SceneAsset Stage1 = Scene.Load("{{TestRepository.Path("samples/shared/world-activation/stage1.tmj")}}");
                SceneAsset Stage2 = Scene.Load("{{TestRepository.Path("samples/shared/world-activation/stage2.tmj")}}");

                void Main()
                {
                    Video.Init();
                    Camera.Init(20, 0, 18);
                    Scene.BeginActivate(Stage1);
                    while (true)
                    {
                        Video.WaitVBlank();
                        bool ready = Scene.AdvanceActivation();
                    }
                }
                """
            : """
              import RetroSharp.Portable2D;

              void Main()
              {
                  Video.Init();
                  Scene.Column(0, 1, 2);
                  Scene.Map(1, 0, 2);
                  Camera.Init(1, 0, 2);
                  while (true)
                  {
                      Video.WaitVBlank();
                  }
              }
              """;
        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);

        machine.RunFrames(BootFrames + 20);

        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Cross_target_camera_marker_stays_on_screen_while_the_camera_moves()
    {
        // The 8x8 marker at (72, 72) is one hardware sprite: its SAT Y is the line before it, and
        // the list ends after it. The draw site may flip, so it goes through the flip branch.
        var build = CompileFile("samples/cross-target-camera/camera.rcs");
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(WarmUpFrames);
        for (var frame = 0; frame < 162; frame++)
        {
            machine.Held.Clear();
            machine.Held.Add(frame < 80 ? "right" : "left");
            machine.RunFrame();
            Assert.Equal([71, 0xD0], machine.Vram(0x3F00, 2));
            Assert.Equal([72, 0], machine.Vram(0x3F80, 2));
        }

        Assert.Equal(0, ShownCamera(machine, build).X);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_horizontal_camera_scrolls_the_world_band_and_keeps_the_rows_around_it()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Tilemap.Set(3, 2, 5);
                                  Scene.Column(0, 1, 2, 3, 4);
                                  Scene.Column(1, 2, 3, 4, 5);
                                  Scene.Column(2, 3, 4, 5, 1);
                                  Scene.Column(3, 4, 5, 1, 2);
                                  Scene.Column(5, 5, 1, 2, 3);
                                  Scene.Column(39, 1, 1, 1, 1);
                                  Scene.Map(40, 10, 4);
                                  Scene.RepeatHorizontally();
                                  Camera.Init(40, 10, 4);

                                  u8 cameraX = 0;
                                  u8 direction = 1;
                                  while (true)
                                  {
                                      Camera.SetPosition(cameraX, 0);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      if (direction == 1)
                                      {
                                          if (cameraX < 200) { cameraX += 3; } else { direction = 0; }
                                      }
                                      else
                                      {
                                          if (cameraX > 0) { cameraX -= 1; } else { direction = 1; }
                                      }
                                  }
                              }
                              """;

        int[][] columns = [[1, 2, 3, 4], [2, 3, 4, 5], [3, 4, 5, 1], [4, 5, 1, 2], [0, 0, 0, 0], [5, 1, 2, 3]];
        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);
        Assert.Equal(BlankLeftColumnRegister, machine.VdpRegister(0) & BlankLeftColumnRegister);
        machine.RunFrames(WarmUpFrames);
        for (var frame = 0; frame < 340; frame++)
        {
            machine.RunFrame();
            Assert.Equal(0, AssertScreenShowsWorld(machine, build, Band, $"frame {frame}").Y);
        }

        // The static tile outside the band stays where the source drew it.
        Assert.Equal(5, NameTableTile(machine, 3, 2));

        int Band(int column, int row)
        {
            if (row is < 10 or >= 14)
            {
                // The static tile scrolls with the name table, repeating every 32 columns.
                return row == 2 && column % 32 == 3 ? 5 : 0;
            }

            var source = column % 40;
            return source == 39 ? 1 : source < columns.Length ? columns[source][row - 10] : 0;
        }
    }

    [Fact]
    public void A_far_camera_target_is_reached_eight_pixels_per_frame_with_the_world_resident()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5);
                                  Scene.Column(7, 5, 4, 3, 2, 1, 5, 4, 3, 2, 1);
                                  Scene.Column(50, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3);
                                  Scene.Map(80, 0, 10);
                                  Camera.Init(80, 0, 10);

                                  i16 cameraX = 400;
                                  i16 cameraY = 300;
                                  u8 frames = 0;
                                  while (true)
                                  {
                                      Camera.SetPosition(cameraX, cameraY);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      frames += 1;
                                      if (frames == 100) { cameraY = 260; }
                                  }
                              }
                              """;

        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(BootFrames);
        var previous = ShownCamera(machine, build);
        for (var frame = 0; frame < 70; frame++)
        {
            machine.RunFrame();
            var camera = AssertScreenShowsWorld(machine, build, Tile, $"frame {frame}");
            Assert.InRange(camera.X - previous.X, 0, 8);
            Assert.InRange(camera.Y - previous.Y, 0, 8);
            previous = camera;
        }

        Assert.Equal((400, 300), previous);

        // From its 100th frame the program asks for Y 260, still below the scene: the rows a step up brings into view
        // are blank too.
        for (var frame = 70; frame < 130; frame++)
        {
            machine.RunFrame();
            var camera = AssertScreenShowsWorld(machine, build, Tile, $"frame {frame}");
            Assert.InRange(previous.Y - camera.Y, 0, 8);
            previous = camera;
        }

        Assert.Equal((400, 260), previous);

        // Above the scene, where the camera starts over its 10 rows (#3635), and past its last row the blank tile shows (#3374).
        static int Tile(int column, int row) => row is < 0 or >= 10 ? 0 : (column % 80) switch
        {
            0 => (row % 5) + 1,
            7 => 5 - (row % 5),
            50 => 3,
            _ => 0,
        };
    }

    // A camera over a world wider and taller than the name table walks diagonally to a far stop at its full step. Both
    // axes walk to the stop, the screen shows the world under the camera on every frame, and the edges are written
    // outside the picture (#1791).
    [Fact]
    public void A_camera_walking_diagonally_at_its_full_step_walks_both_axes()
    {
        var build = Compile("import RetroSharp.Portable2D;\n" + DiagonalCameraWalkProgram.Source());
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(BootFrames);
        var cameras = new List<(int X, int Y)>();
        for (var frame = 0; frame < 200; frame++)
        {
            machine.RunFrame();
            cameras.Add(AssertScreenShowsWorld(machine, build, DiagonalCameraWalkProgram.Tile, $"frame {frame}"));
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline}"));
        }

        DiagonalCameraWalkProgram.AssertBothAxesWalk(cameras, "Master System");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_vertical_camera_over_a_world_wider_than_the_screen_keeps_every_column()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5);
                                  Scene.Column(1, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5);
                                  Scene.Column(32, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3);
                                  Scene.Column(39, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2);
                                  Scene.Map(40, 0, 30);
                                  Camera.Init(40, 0, 30);

                                  u8 cameraY = 0;
                                  while (true)
                                  {
                                      Camera.SetPosition(0, cameraY);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      if (cameraY < 200) { cameraY += 1; }
                                  }
                              }
                              """;

        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(BootFrames);
        for (var frame = 0; frame < 220; frame++)
        {
            machine.RunFrame();
            Assert.Equal(0, AssertScreenShowsWorld(machine, build, Tile, $"frame {frame}").X);
        }

        // Past the scene's last row the blank tile shows (#3374).
        static int Tile(int column, int row) => row >= 30 ? 0 : (column % 40) switch
        {
            0 => (row % 5) + 1,
            1 => 5,
            32 => 3,
            39 => 2,
            _ => 0,
        };
    }

    // A program whose camera scrolls a scene of 40 rows vertically, so it streams rows, and then activates a room of 18 and
    // moves over it to (32, 16), up to (32, -16), where a column shows rows above the room and past it, right, further up
    // to (48, -56), right, and back down to (64, 16): the activation draws the room with the blank tile past its last row,
    // not its first rows again, and so do the columns and the rows the camera then writes, counted at the room's height,
    // with the blank tile above its first row too (#3374).
    [Fact]
    public void A_scene_shorter_than_the_screen_shows_the_blank_tile_past_its_last_row_under_a_camera_that_streams_rows()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Tall = Scene.Load("assets/maps/scrolling-hud.tmj");
            SceneAsset Room = Scene.Load("../shared/tiled-triggers/room-b.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Tall);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 y = 0;
                u8 stage = 0;
                while (y < 16)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    y += 4;
                }

                Scene.BeginActivate(Room);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                stage = 1;
                i16 x = 0;
                i16 cy = 0;
                u8 phase = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(x, cy);
                    Camera.Apply();
                    if (phase == 0) { if (x < 32) { x += 4; } if (cy < 16) { cy += 4; } if (x == 32 && cy == 16) { phase = 1; } }
                    else if (phase == 1) { cy -= 4; if (cy == -16) { phase = 2; } }
                    else if (phase == 2) { x += 4; if (x == 48) { phase = 3; } }
                    else if (phase == 3) { cy -= 4; if (cy == -56) { phase = 4; } }
                    else if (phase == 4) { x += 4; if (x == 64) { phase = 5; } }
                    else if (cy < 16) { cy += 4; }
                }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path("samples/scrolling-hud"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var stage = MasterSystemSampleObservation.Variables(compiled)["stage"];
        var machine = new MasterSystemTestMachine(compiled.Rom);
        for (var frame = 0; machine.Peek(stage) != 1 || !machine.DisplayEnabled; frame++)
        {
            Assert.True(frame < 600, "The program never showed the room.");
            machine.RunFrame();
        }

        var room = MasterSystemSampleObservation.TiledWorld("samples/shared/tiled-triggers/room-b.tmj");
        (int X, int Y)[] stops = [(32, 16), (32, -16), (48, -16), (48, -56), (64, -56), (64, 16)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 100, $"the camera took more than 100 frames to reach {stops[reached]}.");
            machine.RunFrame();
            var camera = AssertScreenShowsWorld(machine, compiled, (x, y) => y is >= 0 and < 18 ? room(x, y) : 0, $"the room, frame {frame}");
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A program whose camera goes 16 pixels above a scene of 40 rows that streams rows, right while there, up until the
    // whole screen lies above the scene, right again, and back down into it: the rows above the scene show the blank tile,
    // and every row of the scene shows its tiles, in the columns written while the camera was above it too (#3374).
    [Fact]
    public void A_camera_above_the_scene_shows_the_blank_tile_above_its_first_row_and_every_row_of_it()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (phase == 0) { y -= 4; if (y == -16) { phase = 1; } }
                    else if (phase == 1) { x += 4; if (x == 64) { phase = 2; } }
                    else if (phase == 2) { y -= 8; if (y == -208) { phase = 3; } }
                    else if (phase == 3) { x += 4; if (x == 96) { phase = 4; } }
                    else if (y < 8) { y += 8; }
                }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path("samples/scrolling-hud"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);
        var scene = MasterSystemSampleObservation.TiledWorld("samples/scrolling-hud/assets/maps/scrolling-hud.tmj");
        (int X, int Y)[] stops = [(0, -16), (64, -16), (64, -208), (96, -208), (96, 8)];
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 120, $"the camera took more than 120 frames to reach {stops[reached]}.");
            machine.RunFrame();
            var camera = AssertScreenShowsWorld(machine, compiled, (x, y) => y is < 0 or >= 40 ? 0 : scene(x, y), $"frame {frame}");
            reached += camera == stops[reached] ? 1 : 0;
        }
    }

    // A vertically streaming program with Scene.SetTile (StagesColumns = true) scrolls columns across every staged-column
    // path: in-scene without wrap (TopSlot 0), exact wrap boundary (TopSlot 3, 25 + 3 = 28), wrapped destination
    // (TopSlot 10), partial-below (y = 320, 20 scene + 5 blank), all-below (y = 480), partial-above (y = -16),
    // all-above exact zero (y = -200, topRow = -25) and strictly negative (y = -208, topRow = -26), a changed cell
    // streaming in via ColumnLists, and a short 18-row room where one column spans blank above, scene, and blank below.
    [Fact]
    public void Staged_column_streaming_stays_accurate_across_wraps_edges_and_changed_tiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-vstage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var fieldMap = TestRepository.Path("samples/top-down-rooms/assets/maps/field.tmj").Replace("\\", "/", StringComparison.Ordinal);
            var tileset = TestRepository.Path("samples/top-down-rooms/assets/tilesets/rooms.tsj");
            var shortWideMap = Path.Combine(directory, "short-wide.tmj");
            // 40x18 8x8 tiles: wider than 32 columns so stepping right from x = 0 stages an in-scene column right
            // after Field leaves non-zero tiles in CameraStage.Column (proving aboveAndBelow clears bottom blanks).
            File.WriteAllText(shortWideMap, BuildRoomsMapJson(20, 9, tileset));

            var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Field = Scene.Load("{{fieldMap}}");
            SceneAsset ShortWide = Scene.Load("short-wide.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.SetTile(288, 0, "floor");
                u8 stage = 1;
                i16 x = 0;
                i16 y = 0;
                u8 phase = 0;
                while (stage == 1)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(x, y);
                    Camera.Apply();
                    if (phase == 0) { x += 8; if (x == 48) { phase = 1; } }
                    else if (phase == 1) { y += 8; if (y == 24) { phase = 2; } }
                    else if (phase == 2) { x += 8; if (x == 64) { phase = 3; } }
                    else if (phase == 3) { y += 8; if (y == 80) { phase = 4; } }
                    else if (phase == 4) { x += 8; if (x == 96) { phase = 5; } }
                    else if (phase == 5) { y += 8; if (y == 320) { phase = 6; } }
                    else if (phase == 6) { x += 8; if (x == 128) { phase = 7; } }
                    else if (phase == 7) { y += 8; if (y == 480) { phase = 8; } }
                    else if (phase == 8) { x += 8; if (x == 144) { phase = 9; } }
                    else if (phase == 9) { y -= 8; if (y == -16) { phase = 10; } }
                    else if (phase == 10) { x += 8; if (x == 176) { phase = 11; } }
                    else if (phase == 11) { y -= 8; if (y == -200) { phase = 12; } }
                    else if (phase == 12) { x += 8; if (x == 192) { phase = 13; } }
                    else if (phase == 13) { y -= 8; if (y == -208) { phase = 14; } }
                    else if (phase == 14) { x += 8; if (x == 208) { phase = 15; } }
                    else if (phase == 15) { y += 8; if (y == 0) { phase = 16; } }
                    else if (phase == 16) { x -= 8; if (x == 32) { phase = 17; } }
                    else if (phase == 17) { phase = 18; }
                    else if (phase == 18) { phase = 19; }
                    else if (phase == 19) { stage = 2; }
                }

                Scene.BeginActivate(ShortWide);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                stage = 3;
                x = 0;
                y = -16;
                while (true)
                {
                    Video.WaitVBlank();
                    if (x < 40) { x += 8; }
                    Camera.SetPosition(x, y);
                    Camera.Apply();
                }
            }
            """;
            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
            Assert.True(compiled.LibraryRam.Any(block => block.Name == "camera_staged_column"), "Setup precondition failed: program must stage columns.");

            var stage = MasterSystemSampleObservation.Variables(compiled)["stage"];
            var machine = new MasterSystemTestMachine(compiled.Rom);
            for (var frame = 0; machine.Peek(stage) != 1 || !machine.DisplayEnabled; frame++)
            {
                Assert.True(frame < 600, "The program never showed Field.");
                machine.RunFrame();
            }

            var field = MasterSystemSampleObservation.TiledWorld("samples/top-down-rooms/assets/maps/field.tmj");
            int ExpectedField(int x, int y) =>
                y is < 0 or >= 60 ? 0 :
                x is 36 or 37 && y is 0 or 1 ? field(2 + (x & 1), 2 + (y & 1)) :
                field(x, y);

            (int X, int Y)[] fieldStops =
            [
                (48, 0), (48, 24), (64, 24), (64, 80), (96, 80),
                (96, 320), (128, 320), (128, 480), (144, 480),
                (144, -16), (176, -16), (176, -200), (192, -200),
                (192, -208), (208, -208), (208, 0), (32, 0),
            ];
            var reached = 0;
            for (var frame = 0; reached < fieldStops.Length; frame++)
            {
                Assert.True(frame < 400, $"Field camera took more than 400 frames to reach {fieldStops[reached]}.");
                var displayOnAtStart = machine.DisplayEnabled;
                machine.RunFrame();
                foreach (var write in machine.LastFrameVramWrites)
                {
                    Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, displayOnAtStart), $"Unsafe VDP write on Field frame {frame}.");
                }

                if (machine.DisplayEnabled)
                {
                    var camera = AssertScreenShowsWorld(machine, compiled, ExpectedField, $"Field frame {frame}");
                    if (camera == fieldStops[reached])
                    {
                        reached++;
                    }
                }
            }

            for (var frame = 0; machine.Peek(stage) != 3 || !machine.DisplayEnabled; frame++)
            {
                Assert.True(frame < 600, "The program never showed ShortWide.");
                machine.RunFrame();
            }

            var shortWide = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, shortWideMap).World;
            int ExpectedShortWide(int x, int y) =>
                y is < 0 or >= 18 || x < 0 || x >= shortWide.Width ? 0 : shortWide.TileAt(x, y);
            (int X, int Y)[] shortWideStops = [(40, -16)];
            reached = 0;
            for (var frame = 0; reached < shortWideStops.Length; frame++)
            {
                Assert.True(frame < 120, $"ShortWide camera took more than 120 frames to reach {shortWideStops[reached]}.");
                var displayOnAtStart = machine.DisplayEnabled;
                machine.RunFrame();
                foreach (var write in machine.LastFrameVramWrites)
                {
                    Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, displayOnAtStart), $"Unsafe VDP write on ShortWide frame {frame}.");
                }

                var camera = AssertScreenShowsWorld(machine, compiled, ExpectedShortWide, $"ShortWide frame {frame}");
                if (camera == shortWideStops[reached])
                {
                    reached++;
                }
            }

            Assert.Equal(0, machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Staging a scrolled column in RAM (Camera.Apply across a column edge with vertical wrap) runs in a bounded T-state
    // budget (#4801: LDIR chunked copy drops camera_stage_column_body from ~2,547 T to ~907 T, bringing the full
    // Camera.Apply span with camera_step_x and ColumnLists from ~4,805 T down to ~3,200 T).
    [Fact]
    public void Staged_column_apply_across_vertical_wrap_stays_within_fast_budget()
    {
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SceneAsset Field = Scene.Load("assets/maps/field.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Field);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.SetTile(288, 0, "floor");
                u8 mark = 0;
                u8 done = 0;
                i16 y = 0;
                while (y < 80)
                {
                    Video.WaitVBlank();
                    y += 8;
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                }

                Video.WaitVBlank();
                Camera.SetPosition(8, 80);
                mark = 1;
                Camera.Apply();
                mark = 2;
                Video.WaitVBlank();
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path("samples/top-down-rooms"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        Assert.True(compiled.LibraryRam.Any(block => block.Name == "camera_staged_column"), "Setup precondition failed: program must stage columns.");

        var run = MasterSystemCodegenRun.Run(compiled, maxFrames: 120);
        // Setup precondition: the measured Camera.Apply must have stepped to (8, 80) with TopSlot == 10 (10 + 25 > 28,
        // wrapping across row 27 -> 0) and staged column 33 of Field into the staged column.
        Assert.Equal((8, 80), AppliedCamera(run.Machine, compiled));
        var topSlot = run.Machine.Peek(compiled.RamAddress("camera.TopSlot"));
        Assert.Equal(10, topSlot);
        var field = MasterSystemSampleObservation.TiledWorld("samples/top-down-rooms/assets/maps/field.tmj");
        for (var offset = 0; offset < 25; offset++)
        {
            var slot = (topSlot + offset) % NameTableRows;
            var actual = run.Machine.Peek((ushort)(compiled.RamAddress("camera staged column.Tiles") + slot));
            var expected = field(33, 10 + offset);
            Assert.True(
                actual == expected,
                $"Setup precondition failed: staged column slot {slot} (row {10 + offset}) holds tile {actual}, expected {expected}.");
        }

        // Byte-by-byte camera_stage_column_body + camera_step_x + ColumnLists costs ~4,805 T; LDIR staging sits ~3,200 T.
        run.AssertSpanWithin(3600, "Camera.Apply staging a column with vertical wrap on Master System");
        Assert.Equal(0, run.Machine.ResetCount);
    }

    // Horizontal-only staged column streaming (!Features.StreamsRows) copies the full band via LDIR, both with a
    // compile-time band height (single world) and with WorldActivation.BandRows (worlds of differing heights). The
    // bottom row varies across columns so losing even one row leaves a stale tile in CameraStage.Column.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Staged_horizontal_only_column_streaming_shows_every_band_row(bool multipleWorldSizes)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-honly-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var tileset = TestRepository.Path("samples/top-down-rooms/assets/tilesets/rooms.tsj");
            var wideMap = Path.Combine(directory, "wide.tmj");
            File.WriteAllText(wideMap, BuildRoomsMapJson(24, 10, tileset)); // 48x20 8x8 tiles (bandRows = 20)
            var shortMap = Path.Combine(directory, "short.tmj");
            File.WriteAllText(shortMap, BuildRoomsMapJson(20, 8, tileset)); // 40x16 8x8 tiles (bandRows = 16)

            var source = multipleWorldSizes
                ? """
                    import RetroSharp.Portable2D;

                    enum TileKind { None, Chest, Bush, Heart, Gem }

                    SceneAsset Wide = Scene.Load("wide.tmj");
                    SceneAsset Short = Scene.Load("short.tmj");

                    void Main()
                    {
                        Video.Init();
                        Scene.BeginActivate(Wide);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        Scene.SetTile(288, 0, "floor");
                        u8 stage = 1;
                        i16 x = 0;
                        while (x < 64)
                        {
                            Video.WaitVBlank();
                            x += 8;
                            Camera.SetX(x);
                            Camera.Apply();
                        }

                        Video.WaitVBlank();
                        Camera.SetX(64);
                        Camera.Apply();
                        Video.WaitVBlank();

                        Scene.BeginActivate(Short);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        stage = 2;
                        x = 0;
                        while (true)
                        {
                            Video.WaitVBlank();
                            if (x < 64) { x += 8; }
                            Camera.SetX(x);
                            Camera.Apply();
                        }
                    }
                    """
                : """
                    import RetroSharp.Portable2D;

                    enum TileKind { None, Chest, Bush, Heart, Gem }

                    SceneAsset Wide = Scene.Load("wide.tmj");

                    void Main()
                    {
                        Video.Init();
                        Scene.BeginActivate(Wide);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        Scene.SetTile(288, 0, "floor");
                        u8 stage = 1;
                        i16 x = 0;
                        while (true)
                        {
                            Video.WaitVBlank();
                            if (x < 64) { x += 8; }
                            Camera.SetX(x);
                            Camera.Apply();
                        }
                    }
                    """;

            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
            Assert.True(compiled.LibraryRam.Any(block => block.Name == "camera_staged_column"), "Setup precondition failed: program must stage columns.");
            Assert.True(!compiled.LibraryCapacityNotes.Any(note => note.StartsWith("camera rows:", StringComparison.Ordinal)), "Setup precondition failed: program must be horizontal-only (no row streaming).");

            var stage = MasterSystemSampleObservation.Variables(compiled)["stage"];
            var machine = new MasterSystemTestMachine(compiled.Rom);
            for (var frame = 0; machine.Peek(stage) != 1 || !machine.DisplayEnabled; frame++)
            {
                Assert.True(frame < 600, "The program never showed Wide.");
                machine.RunFrame();
            }

            var wideWorld = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, wideMap).World;
            int ExpectedWide(int x, int y) =>
                y is < 0 or >= 20 || x < 0 || x >= wideWorld.Width ? 0 :
                x is 36 or 37 && y is 0 or 1 ? wideWorld.TileAt(2 + (x & 1), 2 + (y & 1)) :
                wideWorld.TileAt(x, y);

            var reachedWide = false;
            for (var frame = 0; frame < 40; frame++)
            {
                var displayOnAtStart = machine.DisplayEnabled;
                machine.RunFrame();
                foreach (var write in machine.LastFrameVramWrites)
                {
                    Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, displayOnAtStart), $"Unsafe VDP write on Wide frame {frame}.");
                }

                if (machine.Peek(stage) != 1 || !machine.DisplayEnabled)
                {
                    break;
                }

                var camera = AssertScreenShowsWorld(machine, compiled, ExpectedWide, $"Wide frame {frame}", imageStartY: ImageStartY(machine, compiled));
                if (camera.X == 64)
                {
                    reachedWide = true;
                    if (!multipleWorldSizes)
                    {
                        break;
                    }
                }
            }

            Assert.True(reachedWide, "Wide world camera never reached X = 64.");

            if (multipleWorldSizes)
            {
                for (var frame = 0; machine.Peek(stage) != 2 || !machine.DisplayEnabled; frame++)
                {
                    Assert.True(frame < 600, "The program never showed Short.");
                    machine.RunFrame();
                }

                var shortWorld = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, shortMap).World;
                int ExpectedShort(int x, int y) =>
                    y is < 0 or >= 16 || x < 0 || x >= shortWorld.Width ? 0 : shortWorld.TileAt(x, y);

                var reachedShort = false;
                for (var frame = 0; frame < 40; frame++)
                {
                    var displayOnAtStart = machine.DisplayEnabled;
                    machine.RunFrame();
                    foreach (var write in machine.LastFrameVramWrites)
                    {
                        Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, displayOnAtStart), $"Unsafe VDP write on Short frame {frame}.");
                    }

                    var camera = AssertScreenShowsWorld(machine, compiled, ExpectedShort, $"Short frame {frame}", imageStartY: ImageStartY(machine, compiled));
                    if (camera.X == 64)
                    {
                        reachedShort = true;
                        break;
                    }
                }

                Assert.True(reachedShort, "Short world camera never reached X = 64.");
            }

            Assert.Equal(0, machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Builds a 16x16-metatile Tiled map over rooms.tsj whose bottom row repeats every 3 metatiles (period 6 tiles,
    // not dividing the 32-column name table) so dropping the last band row leaves a visibly stale tile.
    private static string BuildRoomsMapJson(int metaWidth, int metaHeight, string tilesetPath)
    {
        var data = new int[metaWidth * metaHeight];
        for (var row = 0; row < metaHeight; row++)
        {
            for (var col = 0; col < metaWidth; col++)
            {
                data[(row * metaWidth) + col] = row == metaHeight - 1
                    ? (col % 3 == 0 ? 2 : 1)
                    : (row == 0 ? 2 : 1);
            }
        }

        return $$"""
            {"type":"map","orientation":"orthogonal","infinite":false,"width":{{metaWidth}},"height":{{metaHeight}},"tilewidth":16,"tileheight":16,"properties":[{"name":"retrosharpStreamY","type":"int","value":0}],"tilesets":[{"firstgid":1,"source":"{{tilesetPath.Replace("\\", "/", StringComparison.Ordinal)}}"}],"layers":[{"type":"tilelayer","name":"scene","width":{{metaWidth}},"height":{{metaHeight}},"data":[{{string.Join(",", data)}}]}]}
            """;
    }

    [Fact]
    public void The_camera_without_a_world_map_fails_with_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  u8 x = 0;
                                  while (true)
                                  {
                                      Camera.SetPosition(x, 0);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      x += 1;
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => Compile(source), DiagnosticCodes.SdkOperationTarget, "Camera.SetPosition(x, 0)");
        Assert.Equal(
            "Camera.SetPosition needs a scene. Load one with Scene.Load or Scene.Strip.",
            exception.Message);
    }

    [Fact]
    public void A_vertical_camera_over_a_world_below_the_top_row_fails_with_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2, 3, 4);
                                  Scene.Map(2, 5, 4);
                                  Camera.Init(2, 5, 4);
                                  u8 y = 0;
                                  while (true)
                                  {
                                      Camera.SetPosition(0, y);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      y += 1;
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => Compile(source), DiagnosticCodes.SdkOperationTarget, "Camera.SetPosition(0, y)");
        Assert.Contains("vertically only when it starts at the top row", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Camera_init_that_differs_from_the_world_map_fails_with_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2, 3, 4);
                                  Scene.Map(40, 10, 4);
                                  Camera.Init(32, 10, 4);
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => Compile(source), DiagnosticCodes.SdkArgumentOutOfRange, "Camera.Init(32, 10, 4)");
        Assert.Contains("Camera.Init(40, 10, height) must match its width and stream row", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_world_without_a_camera_is_drawn_as_its_band()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Column(1, 3, 4);
                                  Scene.Map(2, 20, 2);
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(BootFrames);

        // The world is narrower than the screen: it shows centred, from screen column 15 of 32, which the name table
        // holds with register 8 at 0, and the blank tile either side of it (#3330, #3604).
        Assert.Equal(1, NameTableTile(machine, 15, 20));
        Assert.Equal(4, NameTableTile(machine, 16, 21));
        Assert.Equal(0, NameTableTile(machine, 14, 20));
        Assert.Equal(0, NameTableTile(machine, 17, 20));
        Assert.Equal(0, NameTableTile(machine, 15, 19));
        Assert.Equal(0, machine.VdpRegister(8));
        Assert.Equal(0, machine.VdpRegister(0) & BlankLeftColumnRegister);
        Assert.Equal([0x3F, 0x0B, 0x03, 0x00], machine.Cram(0, 4));
    }

    // A scene one column narrower than the screen starts at X 0, centred as far as whole columns allow, so a camera set to
    // its corner stays where it starts: it scrolls no column, and the screen shows the scene's left column (#3609).
    [Fact]
    public void A_camera_set_to_the_corner_of_a_scene_one_column_narrower_than_the_screen_shows_its_left_column()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1, 2);
                                  Scene.Map(31, 20, 2);
                                  while (true)
                                  {
                                      Camera.SetPosition(0, 0);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                  }
                              }
                              """;

        var build = Compile(source);
        var machine = new MasterSystemTestMachine(build.Rom);
        machine.RunFrames(BootFrames);

        Assert.Equal((1, 0, 0), (NameTableTile(machine, 0, 20), machine.VdpRegister(8), machine.VdpRegister(0) & BlankLeftColumnRegister));
    }

    private const int BlankLeftColumnRegister = 0x20;

    // Camera.Apply moves the camera at most 8 pixels per axis (Portable2DMasterSystemCamera).
    private const int MaximumCameraStep = 8;

    // Every world tile the screen shows, read the way the VDP reads it: screen pixel (px, py) shows name table pixel
    // (WindowX + px - register 8, WindowY + py + register 9 mod 224), where the Game Gear's LCD window starts in the
    // VDP's image. Sampling every 8 pixels, past the column the Master System blanks while the camera scrolls, plus the
    // last pixel, reaches every visible world tile; each sample must hold the tile of the camera the registers show, or
    // the alternative's tile for that cell when it gives one. Returns that camera. `imageStartX` and `imageStartY` are
    // the world X and Y the name table's column 0 and row 0 show (ShownCamera).
    internal static (int X, int Y) AssertScreenShowsWorld(MasterSystemTestMachine machine, MasterSystemCompileResult build, Func<int, int, int> world, string context, Func<int, int, int?>? alternative = null, int imageStartX = 0, int imageStartY = 0)
    {
        if (!Profile(machine).IsGameGear)
        {
            Assert.Equal(BlankLeftColumnRegister, machine.VdpRegister(0) & BlankLeftColumnRegister);
        }

        var camera = ShownCamera(machine, build, context, imageStartX, imageStartY);
        AssertScreenShowsWorldFrom(machine, world, camera, context, alternative);
        return camera;
    }

    // Every world tile the screen shows, as AssertScreenShowsWorld reads them, for a camera at the given position: the
    // screen pixel (px, py) shows the world pixel (camera X + px, camera Y + py), past the column register 0 blanks.
    internal static void AssertScreenShowsWorldFrom(MasterSystemTestMachine machine, Func<int, int, int> world, (int X, int Y) camera, string context, Func<int, int, int?>? alternative = null)
    {
        var blanked = (machine.VdpRegister(0) & BlankLeftColumnRegister) != 0 ? BlankedColumnPixels : 0;
        var screen = Profile(machine).Capabilities.ScreenPixels;
        var xs = Enumerable.Range(blanked / 8, (screen.Width - blanked) / 8).Select(column => column * 8).Append(screen.Width - 1);
        var ys = Enumerable.Range(0, screen.Height / 8).Select(row => row * 8).Append(screen.Height - 1);
        foreach (var (px, py) in xs.SelectMany(x => ys.Select(y => (x, y))))
        {
            var (tile, attributes) = ScreenEntry(machine, px, py);
            var expected = world((camera.X + px) >> 3, (camera.Y + py) >> 3);
            if ((tile != expected && tile != alternative?.Invoke((camera.X + px) >> 3, (camera.Y + py) >> 3)) || attributes != 0)
            {
                Assert.Fail(
                    $"{context}: camera ({camera.X}, {camera.Y}) screen ({px}, {py}) shows tile {tile} (attributes {attributes}), scene tile ({(camera.X + px) >> 3}, {(camera.Y + py) >> 3}) is {expected}");
            }
        }
    }

    // The name table entry the screen pixel (px, py) shows: the VDP shifts the background right by register 8 and up by
    // register 9, from the Game Gear's window corner.
    internal static (int Tile, int Attributes) ScreenEntry(MasterSystemTestMachine machine, int px, int py)
    {
        var profile = Profile(machine);
        var column = ((profile.WindowX + px - machine.VdpRegister(8)) & 0xFF) >> 3;
        var row = ((profile.WindowY + py + machine.VdpRegister(9)) % (NameTableRows * 8)) >> 3;
        var entry = machine.Vram(NameTable + (((row * 32) + column) * 2), 2);
        return (entry[0], entry[1]);
    }

    // The camera word the program last applied: only the camera the scroll registers show is checked against it. A
    // build that reserves no camera block keeps its camera at the scene's origin.
    internal static (int X, int Y) AppliedCamera(MasterSystemTestMachine machine, MasterSystemCompileResult build) =>
        build.LibraryRam.Any(block => block.Name == "camera")
            ? ((short)MasterSystemSampleObservation.Word(machine, build.RamAddress("camera.XLow")), (short)MasterSystemSampleObservation.Word(machine, build.RamAddress("camera.YLow")))
            : (0, 0);

    /// <summary>
    /// The world Y the name table's row 0 shows: 0, or the camera's start where the image holds a start above a scene
    /// shorter than the playfield, which register 9 then leaves at the screen's corner while the camera rests there
    /// (#3635). A camera whose scroll shows a Y above the scene has register 9 off the corner.
    /// </summary>
    internal static int ImageStartY(MasterSystemTestMachine machine, MasterSystemCompileResult build)
    {
        var scroll = (machine.VdpRegister(9) + Profile(machine).WindowY) % (NameTableRows * 8);
        var y = AppliedCamera(machine, build).Y;
        return scroll == 0 && y < 0 ? y : 0;
    }

    /// <summary>
    /// The tile of the name-table entry that holds the world's cell at <paramref name="column"/>, <paramref name="row"/>:
    /// column c in column c mod 32, and row r in row r mod 28, less the rows of the image's start (ImageStartY).
    /// </summary>
    internal static int WorldCellTile(MasterSystemTestMachine machine, MasterSystemCompileResult build, int column, int row) =>
        NameTableTile(machine, column % 32, (row - (ImageStartY(machine, build) / 8)) % NameTableRows);

    /// <summary>
    /// The camera the scroll registers show: the frame wait writes the registers of the camera the loop applied
    /// before it, with its edges and the sprites drawn for it (#1571), so it is at most a step from the camera now
    /// applied, which gives the world column and row the registers' low byte stands for. The name table's column 0 shows world X
    /// <paramref name="imageStartX"/>: 0, modulo 256, for a camera whose scroll shows its start, or that start where the
    /// image holds it, a camera no call moves horizontally over a scene narrower than the screen (#3604, #3631); its row 0
    /// shows world Y <paramref name="imageStartY"/> the same way, the start above a scene shorter than the playfield under
    /// a camera no call moves vertically (#3635).
    /// </summary>
    internal static (int X, int Y) ShownCamera(MasterSystemTestMachine machine, MasterSystemCompileResult build, string context = "", int imageStartX = 0, int imageStartY = 0)
    {
        var applied = AppliedCamera(machine, build);
        var (stepX, stepY) = RegisterStep(machine, (applied.X - imageStartX, applied.Y - imageStartY));
        Assert.True(
            Math.Abs(stepX) <= MaximumCameraStep && Math.Abs(stepY) <= MaximumCameraStep,
            $"{context}: the scroll registers {machine.VdpRegister(8)}, {machine.VdpRegister(9)} show a camera {stepX}, {stepY} pixels from the applied camera ({applied.X}, {applied.Y}), more than a step.");
        return (applied.X - stepX, applied.Y - stepY);
    }

    // How far the camera the scroll registers stand for lies from the applied camera, X counted from the image's start:
    // register 8 holds the window's corner less X, and register 9 Y less the corner's line, modulo the name table's
    // lines, for a Y read as signed.
    private static (int X, int Y) RegisterStep(MasterSystemTestMachine machine, (int X, int Y) applied)
    {
        const int lines = NameTableRows * 8;
        var profile = Profile(machine);
        var stepX = (sbyte)(byte)(applied.X - (profile.WindowX - machine.VdpRegister(8)));
        var stepY = (((short)applied.Y - (machine.VdpRegister(9) + profile.WindowY)) % lines + lines + (lines / 2)) % lines - (lines / 2);
        return (stepX, stepY);
    }

    private static MasterSystemProfile Profile(MasterSystemTestMachine machine) =>
        machine.GameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    private static int NameTableTile(MasterSystemTestMachine machine, int x, int y) =>
        machine.Vram(NameTable + (((y * 32) + x) * 2), 1)[0];

    // The worlds the samples declare, as Scene.Map repeats them every width columns, or, narrower than the screen, with
    // the blank tile past their last column (#3330), and with the blank tile past their last row (#3374).
    internal static Func<int, int, int> AuthoredWorld(string sampleId) => sampleId switch
    {
        "source-free-scroll" => (x, y) => FreeScrollTile(x % 64, y % 60),
        "source-vscroll" => (x, y) => y >= 24 || x is < 0 or >= 2 ? 0 : x == 0 ? (y % 5) + 1 : 5 - (y % 5),
        "cross-target-camera" => CrossTargetCameraTile,
        _ when TiledMaps.TryGetValue(sampleId, out var map) => MasterSystemSampleObservation.TiledWorld(map),
        _ => throw new ArgumentOutOfRangeException(nameof(sampleId), sampleId, null),
    };

    // A band of 4 rows from row 10; the column pattern repeats every 8 columns, each column starting
    // one tile later than the previous up to 5.
    private static int CrossTargetCameraTile(int x, int y)
    {
        if (y is < 10 or > 13)
        {
            return 0;
        }

        var start = x % 48 % 8 % 5;
        return ((start + y - 10) % 5) + 1;
    }

    private static int FreeScrollTile(int x, int y)
    {
        var offset = x switch
        {
            0 or 63 => 0,
            15 => 1,
            31 => 2,
            32 => 3,
            47 => 4,
            _ => -1,
        };
        return offset < 0 ? 0 : ((y / 3 + offset) % 5) + 1;
    }

    private static IReadOnlyDictionary<string, ushort> SourceCameraSignals(string sampleId, MasterSystemCompileResult build) => sampleId switch
    {
        "source-free-scroll" => new Dictionary<string, ushort>
        {
            ["sourceCameraX"] = (ushort)build.UserVariables.Single(v => v.Name == "cameraX").Address,
            ["sourceCameraY"] = (ushort)build.UserVariables.Single(v => v.Name == "cameraY").Address,
        },
        "source-vscroll" => new Dictionary<string, ushort> { ["sourceCameraY"] = (ushort)build.UserVariables.Single(v => v.Name == "cameraY").Address },
        "cross-target-camera" => new Dictionary<string, ushort> { ["sourceCameraX"] = (ushort)build.UserVariables.Single(v => v.Name == "cameraX").Address },
        _ when TiledMaps.ContainsKey(sampleId) => Enumerable.Range(0, 6).ToDictionary(index => $"user{index}", index => (ushort)(Layout.UserLocals.Start + index)),
        _ => throw new ArgumentOutOfRangeException(nameof(sampleId), sampleId, null),
    };

    private sealed class AuthoredWorldOracle(Func<int, int, int> world, CameraSampleMachineFactory factory) : IFunctionalFrameOracle
    {
        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            return new FunctionalFrameExpectation(
                frame,
                MasterSystemSampleObservation.ExpectedBackground(world, factory.VisibleCameraByFrame[frame]));
        }
    }

    private sealed class CameraSampleMachineFactory(MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> sourceSignals, int imageStartX) : IFunctionalRomMachineFactory
    {
        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
            new CameraSampleMachine(new MasterSystemTestMachine(exactRom.ToArray()), build, sourceSignals, VisibleCameraByFrame, imageStartX);
    }

    // A gameplay tick is one loop, which waits for a frame once: the wait clears the frame flag. Each
    // observation is taken at the first active line.
    private sealed class CameraSampleMachine(
        MasterSystemTestMachine machine,
        MasterSystemCompileResult build,
        IReadOnlyDictionary<string, ushort> sourceSignals,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame,
        int imageStartX) : IFunctionalRomMachine
    {
        private readonly FunctionalCameraLifecycleTracker camera = new();
        private long gameplayTicks;
        private bool watching;

        public FunctionalFrameObservation ObserveInitial() => Observe(0, displayOnAtStart: false);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (!watching)
            {
                machine.TraceWritesTo(Layout.Interrupts.FramePending);
                watching = true;
            }

            machine.Held.Clear();
            machine.Held.UnionWith(heldInputs);
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            gameplayTicks += machine.LastFrameTracedWrites.Count(write => write.Value == 0);
            return Observe(frame, displayOnAtStart);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame, bool displayOnAtStart)
        {
            var requested = MasterSystemSampleObservation.RequestedCamera(machine, build);
            // Until the boot shows its first picture the camera may not stand at its start yet: it holds 0, as the
            // registers do.
            var visible = ShownCamera(machine, build, $"frame {frame}", machine.DisplayEnabled ? imageStartX : 0);
            visibleCameraByFrame[frame] = visible;
            var signals = sourceSignals.ToDictionary(signal => signal.Key, signal => (long)machine.Peek(signal.Value));
            signals["requestedCameraX"] = requested.X;
            signals["requestedCameraY"] = requested.Y;
            signals["visibleCameraX"] = visible.X;
            signals["visibleCameraY"] = visible.Y;
            return new FunctionalFrameObservation(
                frame,
                gameplayTicks,
                AudioServiceTicks: 0,
                machine.ResetCount,
                signals,
                camera.Observe(requested, visible),
                Bank: MasterSystemSampleObservation.Bank(machine),
                Background: MasterSystemSampleObservation.ScrolledBackground(machine),
                VideoWrites: MasterSystemSampleObservation.VideoWrites(machine, frame, displayOnAtStart),
                OamWrites: []);
        }
    }

    // Several tests play or compare the same sample, so each compiles once.
    private static readonly ConcurrentDictionary<string, Lazy<MasterSystemCompileResult>> CompiledSamples = new(StringComparer.Ordinal);

    private static MasterSystemCompileResult CompileFile(string relativePath) =>
        CompiledSamples.GetOrAdd(relativePath, _ => new(() =>
        {
            var path = TestRepository.Path(relativePath);
            return Compile(File.ReadAllText(path), Path.GetDirectoryName(path));
        })).Value;

    private static MasterSystemCompileResult Compile(string source, string? baseDirectory = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
