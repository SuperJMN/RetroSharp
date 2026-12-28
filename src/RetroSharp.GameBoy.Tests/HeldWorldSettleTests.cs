namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Under Camera.Follow a world's commit leaves the LCD off and the camera moves to the player with it off,
/// without waiting for frames, before the LCD comes on again (#1507). An entry far into runner-lift's
/// 320-column level jumps the packed camera to a screen short of the player and streams the columns of the
/// rest of the walk with the LCD off (#1509).
/// </summary>
public sealed class HeldWorldSettleTests
{
    private const int MaximumDarkFrames = FarEntryScenario.MaximumDarkFrames;

    [Theory]
    [InlineData(FarEntryScenario.NearX)]
    [InlineData(FarEntryScenario.PlayerX)]
    [InlineData(FarEntryScenario.EndX)]
    public void An_entry_shows_the_level_soon_with_the_camera_on_the_player_and_every_tile_in_place(int playerX)
    {
        var centredX = FarEntryScenario.CentredX(playerX, 160, 320 * 8);
        var directory = FarEntryScenario.WriteStillWideWorlds();
        try
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(FarEntryScenario.Source(playerX), directory);
            // The columns of the map that holds every world side by side, in whose columns the packed camera's X counts.
            var columns = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                FarEntryScenario.Source(playerX),
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null).BackgroundImage.Columns;

            void AssertShowsLevel(GameBoyTestCpu machine, string context) => GameBoyShownCamera.AssertScreenShowsWorld(machine, build, columns, context);

            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            var cpu = NewCpu(build);
            var phase = variables["game.phase"];
            void Frame(string what)
            {
                cpu.RunPhysicalFrame();
                Assert.True(cpu.ResetCount <= 1, $"{what}: the game reset.");
                Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{what}: a VRAM write reached the picture while it was drawn.");
            }

            for (var i = 0; i < 3_000 && cpu.Wram(phase) == 0; i++)
            {
                Frame("before the door");
            }

            Assert.True(cpu.Wram(phase) == 1, "the game never reached the far entry: Stage2's activation at boot did not end");
            Assert.True((cpu.IoRegister(0xFF40) & 0x80) != 0, "Stage2 does not show before the far entry, so the test does not see the LCD go off for Stage1.");
            var dark = 0;
            var activeWorld = build.RamAddress("world activation.ActiveWorld");
            while (dark < MaximumDarkFrames && !(LcdOn(cpu) && cpu.Wram(activeWorld) == 1))
            {
                Assert.True(cpu.Wram(phase) == 1, "the game ran before the level showed");
                Frame("entering the level");
                dark++;
            }

            Assert.True(LcdOn(cpu), $"the level did not show within {MaximumDarkFrames} frames of the request: the camera's walk with the LCD off does not end");
            var camera = GameBoyShownCamera.Read(cpu, build).X;
            Assert.True(camera == centredX, $"after {dark} dark frames the level's first picture has the camera at x {camera}, not at {centredX}, which centres the player at x {playerX} within the level");
            Assert.True(Scroll(cpu, build) == (centredX & 0xFF), $"the level's first picture scrolls to {Scroll(cpu, build)}, not to the camera's x {centredX} modulo 256");

            // Every tile the first picture shows is the level's, and nothing it shows changes while the camera stands still.
            AssertShowsLevel(cpu, $"the level's first picture, after {dark} dark frames");
            var first = VisibleTiles(cpu);
            for (var i = 0; i < FarEntryScenario.StandFrames - 1; i++)
            {
                Frame("standing in the level");
                Assert.True(LcdOn(cpu), "the level went dark again after it showed");
                Assert.True(Scroll(cpu, build) == (centredX & 0xFF), $"the camera moved to {Scroll(cpu, build)} while the player stood still");
            }

            Assert.Equal(first, VisibleTiles(cpu));
            AssertShowsLevel(cpu, "standing in the level");

            // The columns the camera streams from there, walking right and then left, are the level's.
            var leftmost = camera;
            for (var i = 0; i < FarEntryScenario.RightFrames + FarEntryScenario.LeftFrames + 8; i++)
            {
                Frame("walking in the level");
                Assert.True(LcdOn(cpu), "the level went dark again after it showed");
                AssertShowsLevel(cpu, $"walking in the level, frame {i}");
                leftmost = Math.Min(leftmost, GameBoyShownCamera.Read(cpu, build).X);
            }

            Assert.True(leftmost <= camera - 16, $"the camera went no further left than x {leftmost} from {camera}, so the test does not watch it stream leftward from the entry");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // No frame comes to tick the music while the commit holds the LCD off, so the commit routes no channel to the
    // speakers until the world shows (#1509): no note the music was playing hangs through the change, and the music
    // sounds again from the first picture. A door between tiled-triggers' rooms, with a theme playing.
    private static string DoorSource(string asset, string play) => $$"""
                                       import RetroSharp.Portable2D;

                                       SceneAsset RoomA = Scene.Load("../shared/tiled-triggers/room-a.tmj");
                                       SceneAsset RoomB = Scene.Load("../shared/tiled-triggers/room-b.tmj");
                                       {{asset}}

                                       struct Player : ICameraTarget
                                       {
                                           i16 x;
                                           i16 y;

                                           pure i16 X() => x;
                                           pure i16 Y() => y;
                                       }

                                       struct DoorGame : IGame
                                       {
                                           Player player;
                                           u8 phase;
                                           u8 wait;

                                           void Start()
                                           {
                                               player.x = 16;
                                               player.y = 40;
                                               Scene.Activate(RoomA);
                                               Camera.Follow(player);
                                               {{play}}
                                           }

                                           void Update()
                                           {
                                               if (phase == 0) { wait += 1; if (wait == 60) { phase = 1; player.x = 240; Scene.Activate(RoomB); } return; }
                                               if (phase == 1) { phase = 2; }
                                           }

                                           void Draw()
                                           {
                                           }
                                       }

                                       void Main()
                                       {
                                           DoorGame game;
                                           Game.Run(ref game);
                                       }
                                       """;

    [Fact]
    public void A_door_leaves_no_note_hanging_while_the_LCD_is_off()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(DoorSource("""MusicAsset Theme = Music.Asset("../shared/managed-audio/theme.vgz");""", "Music.Play(Theme);"), TestRepository.Path("samples/tiled-triggers"));
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
        var cpu = NewCpu(build);
        for (var i = 0; i < 3_000 && cpu.Wram(phase) == 0; i++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.True(cpu.Wram(phase) == 1 && LcdOn(cpu), "the game never reached the door with room A shown");
        var panning = cpu.IoRegister(0xFF25);
        Assert.True(panning != 0, "the music routes no channel to the speakers before the door, so the test does not hear it stop");
        var dark = 0;
        var held = 0;
        while (dark < MaximumDarkFrames && !(LcdOn(cpu) && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == 2))
        {
            cpu.RunPhysicalFrame();
            dark++;
            if (!LcdOn(cpu))
            {
                held++;
                Assert.True(cpu.IoRegister(0xFF25) == 0, $"dark frame {dark}: the LCD is off and no frame ticks the music, but NR51 routes {cpu.IoRegister(0xFF25):X2} to the speakers, so the notes playing hang");
            }
        }

        Assert.True(held > 0, "the LCD never went off for room B, so the test does not watch the change");
        Assert.True(LcdOn(cpu), $"room B did not show within {MaximumDarkFrames} frames of the request");
        Assert.True(cpu.IoRegister(0xFF25) == panning, $"room B shows with NR51 at {cpu.IoRegister(0xFF25):X2}, not the {panning:X2} the music had before the door");

        // The commit saves NR51 beside the LCDC it restores, and still turns the LCD off only in a vertical blank.
        var lcdOff = cpu.IoWrites.Where(write => write.Register == 0xFF40 && (write.Value & 0x80) == 0 && write.LcdEnabled).ToArray();
        Assert.True(lcdOff.Length > 0, "no commit turned the LCD off, so the test does not watch when it does");
        Assert.All(lcdOff, write => Assert.True(write.Ly >= 144, $"a commit turned the LCD off on line {write.Ly}, while the picture was drawn"));
    }

    // The music's and a standalone effect's own NR51 writes go through the routing a commit holds and restores, so a
    // door shows the next room with the routing the trace last wrote, not the one Music.Play or Sfx.Play set.
    [Fact]
    public void A_door_shows_the_next_room_with_the_routing_the_music_last_wrote() =>
        AssertDoorShowsTheRoutingTheTraceWrote(
            "theme",
            [
                [[0x15, 0xED], [0x01, 0x80], [0x02, 0xF0], [0x04, 0x87]],
                .. Enumerable.Range(0, 120).Select(frame => (IReadOnlyList<byte[]>)[[0x03, (byte)frame]]),
            ],
            """MusicAsset Theme = Music.Asset("{0}");""",
            "Music.Play(Theme);");

    [Fact]
    public void A_door_shows_the_next_room_with_the_routing_a_standalone_effect_last_wrote() =>
        AssertDoorShowsTheRoutingTheTraceWrote(
            "chime",
            [
                [[0x15, 0xED], [0x11, 0xF1], [0x13, 0x80]],
                [[0x11, 0xA1]],
                [[0x11, 0x91]],
            ],
            """SfxAsset Chime = Sfx.Asset("{0}");""",
            "Sfx.Play(Chime);");

    private static void AssertDoorShowsTheRoutingTheTraceWrote(string name, IReadOnlyList<IReadOnlyList<byte[]>> frames, string assetFormat, string play)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-held-routing-").FullName;
        try
        {
            GameBoyMusicTests.WriteVgmGzipFrames(Path.Combine(directory, $"{name}.gb.vgz"), frames);
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                DoorSource(string.Format(assetFormat, Path.Combine(directory, $"{name}.vgz")), play),
                TestRepository.Path("samples/tiled-triggers"));
            var phase = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var cpu = NewCpu(build);
            for (var i = 0; i < 3_000 && cpu.Wram(phase) == 0; i++)
            {
                cpu.RunPhysicalFrame();
            }

            Assert.True(cpu.Wram(phase) == 1 && LcdOn(cpu), "the game never reached the door with room A shown");
            Assert.True(cpu.IoRegister(0xFF25) == 0xED, $"the {name}'s routing did not reach NR51 before the door: {cpu.IoRegister(0xFF25):X2}");
            for (var dark = 0; dark < MaximumDarkFrames && !(LcdOn(cpu) && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == 2); dark++)
            {
                cpu.RunPhysicalFrame();
            }

            Assert.True(LcdOn(cpu), $"room B did not show within {MaximumDarkFrames} frames of the request");
            Assert.Equal(0xED, cpu.IoRegister(0xFF25));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // LY reads 0 while the LCD is off, as on the DMG, so a frame wait while a commit holds the LCD off
    // would never end; the boot ROM hands over with the LCD on.
    private static GameBoyTestCpu NewCpu(GameBoyRomBuildResult build)
    {
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        return cpu;
    }

    private static bool LcdOn(GameBoyTestCpu cpu) => (cpu.IoRegister(0xFF40) & 0x80) != 0;

    // SCX, less the active world's origin in the map that holds every world.
    private static int Scroll(GameBoyTestCpu cpu, GameBoyRomBuildResult build) =>
        (cpu.IoRegister(0xFF43) - cpu.Wram(build.RamAddress("world activation.OriginPixelXLow"))) & 0xFF;

    // The background map cells under the screen, from SCX and SCY.
    private static string VisibleTiles(GameBoyTestCpu cpu)
    {
        var scx = cpu.IoRegister(0xFF43);
        var scy = cpu.IoRegister(0xFF42);
        var cells = new List<string>();
        for (var row = 0; row < 19; row++)
        {
            var line = new System.Text.StringBuilder();
            for (var column = 0; column < 21; column++)
            {
                var address = (ushort)(0x9800 + (scy / 8 + row) % 32 * 32 + (scx / 8 + column) % 32);
                line.Append(cpu.Vram(address).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }

            cells.Add(line.ToString());
        }

        return string.Join('\n', cells);
    }
}
