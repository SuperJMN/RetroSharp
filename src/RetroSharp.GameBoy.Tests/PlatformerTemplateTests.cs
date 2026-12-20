namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The platformer template on the Game Boy, built from its content as a generated game builds:
/// two walkers patrol, landing on one bounces the player with a sound effect, the walker holds its
/// defeated pose for about 30 frames and never comes back, and the game never resets and writes
/// video memory only while the picture is not drawn (<see cref="PlatformerTemplateScenario"/>).
/// </summary>
public sealed class PlatformerTemplateTests
{
    private const ushort Lcdc = 0xFF40;
    private const int ScreenWidth = 160;
    private const int ScreenHeight = 144;

    [Theory]
    [InlineData("platformer")]
    [InlineData("basic")]
    public void The_first_picture_shows_a_sprite_with_the_camera_already_on_the_start(string template)
    {
        // A DMG shows no picture in the frame it turns its LCD on in: the first picture is the first frame the LCD
        // draws whole, from a frame boundary it was already on at.
        var build = Build(template);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        var onAtFrameStart = false;
        PlatformerTemplateScenario.AssertFirstPictureIsAtStart(
            () =>
            {
                onAtFrameStart = GameBoyShownCamera.LcdOn(cpu);
                cpu.RunPhysicalFrame();
            },
            () => onAtFrameStart && GameBoyShownCamera.LcdOn(cpu),
            () => GameBoyShownCamera.Read(cpu, build, "the template"),
            () => Shown(cpu).Count > 0);
    }

    [Fact]
    public void Walkers_patrol_and_a_stomped_walker_bounces_the_player_holds_its_pose_and_stays_defeated()
    {
        var build = Build();
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var scenario = new PlatformerTemplateScenario(
            word: name => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8),
            @byte: name => cpu.Wram(variables[name]),
            effectStarted: PlatformerTemplateScenario.CursorJumped(() => cpu.Wram(build.RamAddress("audio.SfxActive")) == 0
                ? null
                : cpu.Wram(build.RamAddress("audio.SfxCurrentPointerLow")) | cpu.Wram(build.RamAddress("audio.SfxCurrentPointerHigh")) << 8),
            shownCamera: () => GameBoyShownCamera.Read(cpu, build, "the template"),
            ScreenWidth,
            ScreenHeight);
        cpu.RunFrames(30);
        scenario.Start();
        for (var frame = 0; frame < PlatformerTemplateScenario.MaximumFrames && !scenario.Finished; frame++)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(scenario.Pad());
            cpu.RunPhysicalFrame();
            scenario.Observe(Shown(cpu));
        }

        scenario.AssertSeen();
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    private static GameBoyRomBuildResult Build(string template = "platformer")
    {
        var directory = PlatformerTemplateScenario.TemplateDirectory(template);
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            PlatformerTemplateScenario.ComposedSource(directory),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }

    // The 40 OAM entries cut into the 8x8 cells that lie on the screen, with their pattern bits.
    private static List<ShownSpriteCell> Shown(GameBoyTestCpu cpu)
    {
        var height = (cpu.IoRegister(Lcdc) & 0x04) != 0 ? 16 : 8;
        var cells = new List<ShownSpriteCell>();
        for (var entry = 0; entry < 40; entry++)
        {
            var address = (ushort)(0xFE00 + (entry * 4));
            var top = cpu.Oam(address) - 16;
            var left = cpu.Oam((ushort)(address + 1)) - 8;
            var tile = height == 16 ? cpu.Oam((ushort)(address + 2)) & 0xFE : cpu.Oam((ushort)(address + 2));
            var flags = cpu.Oam((ushort)(address + 3));
            for (var cell = 0; cell < height / 8; cell++)
            {
                var rows = Enumerable.Range(0, 8).Select(row =>
                {
                    var line = (cell * 8) + row;
                    var source = (flags & 0x40) != 0 ? height - 1 - line : line;
                    var pattern = (ushort)(0x8000 + (tile * 16) + (source * 2));
                    var bits = cpu.Vram(pattern) | cpu.Vram((ushort)(pattern + 1));
                    return (flags & 0x20) != 0 ? Mirrored(bits) : bits;
                }).ToArray();
                var y = top + (cell * 8);
                if (left >= 0 && left + 8 <= ScreenWidth && y >= 0 && y + 8 <= ScreenHeight)
                {
                    cells.Add(new ShownSpriteCell(left, y, rows));
                }
            }
        }

        return cells;
    }

    private static int Mirrored(int bits) => Enumerable.Range(0, 8).Sum(bit => (bits >> bit & 1) << (7 - bit));
}
