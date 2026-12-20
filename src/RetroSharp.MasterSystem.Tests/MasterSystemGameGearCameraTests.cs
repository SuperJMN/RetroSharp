namespace RetroSharp.MasterSystem.Tests;

using System.Collections.Concurrent;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static MasterSystemSampleObservation;

// The camera on the Game Gear (ADR 0013): the scroll registers carry the LCD window's offset, the
// name table holds what the 160x144 window shows, and the camera reaches the world's far edges.
[LongRunning]
public sealed class MasterSystemGameGearCameraTests
{
    internal const int WindowX = 48;
    internal const int WindowY = 24;
    internal const int WindowWidth = 160;
    internal const int WindowHeight = 144;
    private const int WarmUpFrames = 20;

    // source-vscroll's camera only scrolls vertically over 2 columns, which the image shows centred from X -72 (#3631).
    [Theory]
    [InlineData("source-free-scroll", "samples/source-free-scroll/freescroll.rcs", 600, "", 0)]
    [InlineData("source-vscroll", "samples/source-vscroll/vscroll.rcs", 260, "", -72)]
    [InlineData("cross-target-camera", "samples/cross-target-camera/camera.rcs", 400, "right", 0)]
    [InlineData("deadzone-follow", "samples/deadzone-follow/deadzone.rcs", 400, "right", 0)]
    public void Scroll_sample_shows_its_world_in_the_window_on_every_frame(string sampleId, string sourcePath, int frames, string held, int imageStartX)
    {
        var compiled = CompileFile(sourcePath);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        var world = MasterSystemCameraTests.AuthoredWorld(sampleId);
        machine.RunFrames(WarmUpFrames);
        var positions = new HashSet<(int X, int Y)>();
        for (var frame = 0; frame < frames; frame++)
        {
            // Held buttons go down for the first half and the other way for the second.
            machine.Held.Clear();
            if (held.Length != 0)
            {
                machine.Held.Add(frame < frames / 2 ? held : "left");
            }

            machine.RunFrame();
            positions.Add(MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"{sampleId} frame {frame}", imageStartX: imageStartX));
            AssertSafeVideoWrites(machine, $"{sampleId} frame {frame}");
        }

        Assert.True(positions.Count > 40, $"{sampleId} visited only {positions.Count} camera positions");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Platformer_landing_scrolls_to_the_far_wall_and_back_with_its_world_under_the_camera()
    {
        const string map = "samples/platformer-landing/assets/maps/platformer-landing.tmj";
        var directory = TestRepository.Path("samples/platformer-landing");
        var compiled = Compile(File.ReadAllText(Path.Combine(directory, "src", "main.rcs")), directory);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        // The Game Gear's 12-bit colors may number the world's tiles apart from the Master System's.
        var world = TiledWorld(map, MasterSystemProfile.GameGear);
        var widthPixels = TiledMapWidthPixels(map);
        machine.RunFrames(WarmUpFrames);
        var largestX = 0;
        for (var frame = 0; frame < 1000; frame++)
        {
            machine.Held.Clear();
            if (frame is >= 100 and < 600)
            {
                machine.Held.Add("right");
            }
            else if (frame >= 600)
            {
                machine.Held.Add("left");
            }

            machine.RunFrame();
            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"platformer-landing frame {frame}");
            largestX = Math.Max(largestX, camera.X);
            Assert.InRange(camera.X, 0, widthPixels - WindowWidth);
            AssertSafeVideoWrites(machine, $"platformer-landing frame {frame}");
        }

        // The Game Gear's narrower window lets the camera go past where the Master System's stops.
        Assert.True(largestX > widthPixels - 256, $"the camera reached x {largestX} of {widthPixels - WindowWidth}");
        Assert.Equal(0, machine.ResetCount);
    }

    // An input-driven camera over source-free-scroll's 64x60 world reaches its right edge at
    // 512 - 160 and, with Camera.Init naming 40 rows, Camera.VerticalScrollMax at (40 - 18) x 8,
    // showing the world in the window the whole way out and back.
    [Fact]
    public void The_camera_reaches_the_far_right_and_the_vertical_scroll_max_of_the_window()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                              Scene.Column(0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5);
                              Scene.Column(15, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1);
                              Scene.Column(31, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2);
                              Scene.Column(32, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3);
                              Scene.Column(47, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4);
                              Scene.Column(63, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5);
                                  Scene.Map(64, 0, 60);
                                  Camera.Init(64, 0, 40);
                                  i16 maxX = 512 - Viewport.Width;
                                  u8 maxY = (u8)Camera.VerticalScrollMax();
                                  i16 cameraX = 0;
                                  i16 cameraY = 0;
                                  while (true)
                                  {
                                      Camera.SetPosition(cameraX, cameraY);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                      Input.Poll();
                                      if (Input.IsDown(Button.Right)) { cameraX = cameraX + 3; }
                                      if (Input.IsDown(Button.Left)) { cameraX = cameraX - 3; }
                                      if (Input.IsDown(Button.Down)) { cameraY = cameraY + 3; }
                                      if (Input.IsDown(Button.Up)) { cameraY = cameraY - 3; }
                                      if (cameraX > maxX) { cameraX = maxX; }
                                      if (cameraX < 0) { cameraX = 0; }
                                      if (cameraY > maxY) { cameraY = maxY; }
                                      if (cameraY < 0) { cameraY = 0; }
                                  }
                              }
                              """;
        var compiled = Compile(source, null);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: true);
        var world = MasterSystemCameraTests.AuthoredWorld("source-free-scroll");
        machine.RunFrames(WarmUpFrames);
        var reached = new HashSet<(int X, int Y)>();
        foreach (var (held, frames) in new[] { (new[] { "right", "down" }, 200), (["left", "up"], 200) })
        {
            for (var frame = 0; frame < frames; frame++)
            {
                machine.Held.Clear();
                machine.Held.UnionWith(held);
                machine.RunFrame();
                reached.Add(MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, $"{string.Join('+', held)} frame {frame}"));
                AssertSafeVideoWrites(machine, $"{string.Join('+', held)} frame {frame}");
            }
        }

        Assert.Contains((512 - WindowWidth, (40 - 18) * 8), reached);
        Assert.Equal((0, 0), MasterSystemCameraTests.ShownCamera(machine, compiled));
        Assert.Equal(0, machine.ResetCount);
    }

    // Tilemap.SetScroll(x, y) gives register 8 the screen's corner less x and register 9 y below the corner's
    // line, mod 224: the whole picture on the Master System, the LCD window on the Game Gear. The next
    // frame wait writes them, in its VBlank (#1183).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tilemap_set_scroll_puts_the_background_pixel_at_the_screen_corner(bool gameGear)
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  u8 x = 0;
                                  u8 y = 0;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Tilemap.SetScroll(x, y);
                                      x = x + 3;
                                      y = y + 1;
                                  }
                              }
                              """;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var machine = new MasterSystemTestMachine(
            MasterSystemRomCompiler.CompileSource(
                source,
                null,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile),
            gameGear);
        machine.RunFrames(WarmUpFrames);
        machine.WatchVideoRegisterWrites();
        var ys = new HashSet<int>();
        for (var frame = 0; frame < 600; frame++)
        {
            machine.RunFrame();
            AssertSafeVideoWrites(machine, $"frame {frame}");
            Assert.All(
                machine.LastFrameVideoRegisterWrites.Where(write => write.Space == "vdp" && write.Address is 8 or 9),
                write => Assert.False(
                    MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                    $"frame {frame} wrote register {write.Address} on visible line {write.Scanline}"));
            var x = machine.Peek(0xC000);
            var y = machine.Peek(0xC001);

            // The loop has set the next scroll and stepped since this frame's wait wrote the one it set
            // a step before: the registers hold the values two steps back.
            var (shownX, shownY) = ((byte)(x - 6), (byte)(y - 2));
            ys.Add(shownY);
            Assert.Equal((byte)(profile.WindowX - shownX), machine.VdpRegister(8));
            Assert.Equal((shownY + 224 - profile.WindowY) % 224, machine.VdpRegister(9));
        }

        Assert.Equal(256, ys.Count);
        Assert.Equal(0, machine.ResetCount);
    }

    // The camera box queries read the world under the window, so the player stops at the
    // same wall, stands on the same floor, jumps as high and lands as on the Master System. The two
    // may take a game step on different frames, so the runs are compared by where they collide.
    [Fact]
    public void Platformer_landing_player_collides_with_the_world_where_it_does_on_the_master_system()
    {
        var directory = TestRepository.Path("samples/platformer-landing");
        var source = File.ReadAllText(Path.Combine(directory, "src", "main.rcs"));
        var runs = new[] { MasterSystemProfile.MasterSystem, MasterSystemProfile.GameGear }
            .Select(profile => PlayerTrajectory(source, directory, profile))
            .Select(states => new
            {
                WallX = states.Max(state => state.X),
                FloorYs = states.Where(state => state.Grounded == 1).Select(state => state.Y).Distinct().Order().ToArray(),
                JumpPeakY = states.Skip(846).Take(150).Min(state => state.Y),
                Final = states[^1] with { X = 0, WallContacts = 0 },
                TouchedWall = states.Any(state => state.WallContacts > 0),
            })
            .ToArray();

        Assert.True(runs[0].TouchedWall);
        Assert.Equal(1, runs[0].Final.Landings);
        Assert.Equal(runs[0].WallX, runs[1].WallX);
        Assert.Equal(runs[0].FloorYs, runs[1].FloorYs);
        Assert.Equal(runs[0].JumpPeakY, runs[1].JumpPeakY);
        Assert.Equal(runs[0].Final, runs[1].Final);
        Assert.True(runs[1].TouchedWall);
    }

    private static IReadOnlyList<PlayerState> PlayerTrajectory(string source, string directory, MasterSystemProfile profile)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile == MasterSystemProfile.GameGear);
        var states = new List<PlayerState>();
        for (var frame = 1; frame <= 1240; frame++)
        {
            machine.Held.Clear();
            if (frame is >= 161 and <= 560) machine.Held.Add("right");
            if (frame is >= 561 and <= 826) machine.Held.Add("left");
            if (frame is >= 847 and <= 886) machine.Held.Add(PadButton("a"));
            if (frame is >= 997 and <= 1155) machine.Held.Add("left");
            machine.RunFrame();
            states.Add(new PlayerState(
                SignedWord(machine, variables["player.x"]),
                SignedWord(machine, variables["player.y"]),
                machine.Peek(variables["player.grounded"]),
                machine.Peek(variables["player.wallContactCount"]),
                machine.Peek(variables["player.landingCount"]),
                machine.Peek(variables["player.gameplayResetCount"])));
        }

        Assert.Equal(0, machine.ResetCount);
        return states;
    }

    private sealed record PlayerState(int X, int Y, int Grounded, int WallContacts, int Landings, int GameplayResets);

    private static void AssertSafeVideoWrites(MasterSystemTestMachine machine, string context) =>
        Assert.All(machine.LastFrameVramWrites, write => Assert.True(
            !MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
            $"{context} wrote VRAM ${write.Address:X4} on visible line {write.Scanline}"));

    private static int TiledMapWidthPixels(string map)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(TestRepository.Path(map)));
        return document.RootElement.GetProperty("width").GetInt32() * document.RootElement.GetProperty("tilewidth").GetInt32();
    }

    // Several tests play the same sample, so each compiles once.
    private static readonly ConcurrentDictionary<string, Lazy<MasterSystemCompileResult>> CompiledSamples = new(StringComparer.Ordinal);

    private static MasterSystemCompileResult CompileFile(string relativePath) =>
        CompiledSamples.GetOrAdd(relativePath, _ => new(() =>
        {
            var path = TestRepository.Path(relativePath);
            return Compile(File.ReadAllText(path), Path.GetDirectoryName(path));
        })).Value;

    private static MasterSystemCompileResult Compile(string source, string? baseDirectory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: MasterSystemProfile.GameGear);
}
