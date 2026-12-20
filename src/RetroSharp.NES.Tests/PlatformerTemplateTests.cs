namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The platformer template on the NES, built from its content as a generated game builds: two
/// walkers patrol, landing on one bounces the player with a sound effect, the walker holds its
/// defeated pose for about 30 frames and never comes back, and the game never resets and writes
/// video memory only in vertical blank (<see cref="PlatformerTemplateScenario"/>).
/// </summary>
public sealed class PlatformerTemplateTests
{
    private const int ScreenWidth = 256;
    private const int ScreenHeight = 240;

    [Theory]
    [InlineData("platformer")]
    [InlineData("basic")]
    public void The_first_picture_shows_a_sprite_with_the_camera_already_on_the_start(string template)
    {
        var build = Build(template);
        var cpu = new NesTestCpu(build.Rom);
        PlatformerTemplateScenario.AssertFirstPictureIsAtStart(
            () => cpu.RunFrames(cpu.PhysicalFrames + 1),
            () => cpu.RenderingEnabled,
            () => NesShownCamera.Read(cpu, build.Report),
            () => Shown(cpu).Count > 0);
    }

    [Fact]
    public void Walkers_patrol_and_a_stomped_walker_bounces_the_player_holds_its_pose_and_stays_defeated()
    {
        var build = Build();
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        var scenario = new PlatformerTemplateScenario(
            word: name => (short)(cpu.Ram(variables[name]) | cpu.Ram((ushort)(variables[name] + 1)) << 8),
            @byte: name => cpu.Ram(variables[name]),
            effectStarted: PlatformerTemplateScenario.CursorJumped(() => cpu.Ram(build.RamAddress("audio.SfxActive")) == 0
                ? null
                : cpu.Ram(build.RamAddress("audio.SfxPointerLow")) | cpu.Ram(build.RamAddress("audio.SfxPointerHigh")) << 8),
            shownCamera: () => NesShownCamera.Read(cpu, build.Report),
            ScreenWidth,
            ScreenHeight);
        // From the first picture: the walkers set out with it, and the scenario reaches the first before it has walked
        // out of its spawn's reach. The picture comes a few frames after power-on (#3429).
        for (var boot = 0; boot < 60 && !cpu.RenderingEnabled; boot++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.RenderingEnabled, "the template shows no picture within 60 frames");
        scenario.Start();
        for (var frame = 0; frame < PlatformerTemplateScenario.MaximumFrames && !scenario.Finished; frame++)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(scenario.Pad());
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            scenario.Observe(Shown(cpu));
        }

        scenario.AssertSeen();
        Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }

    private static NesRomBuildResult Build(string template = "platformer")
    {
        var directory = PlatformerTemplateScenario.TemplateDirectory(template);
        return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            PlatformerTemplateScenario.ComposedSource(directory),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }

    // The 64 OAM entries cut into the 8x8 cells that lie on the screen, with their pattern bits: a
    // sprite shows from the line after its Y.
    private static List<ShownSpriteCell> Shown(NesTestCpu cpu)
    {
        var height = (cpu.PpuControl & 0x20) != 0 ? 16 : 8;
        var cells = new List<ShownSpriteCell>();
        for (var entry = 0; entry < 64; entry++)
        {
            var top = cpu.Oam((byte)(entry * 4)) + 1;
            var index = cpu.Oam((byte)((entry * 4) + 1));
            var attributes = cpu.Oam((byte)((entry * 4) + 2));
            var left = cpu.Oam((byte)((entry * 4) + 3));
            var table = height == 16 ? (index & 1) * 0x1000 : (cpu.PpuControl & 0x08) != 0 ? 0x1000 : 0;
            var tile = height == 16 ? index & 0xFE : index;
            for (var cell = 0; cell < height / 8; cell++)
            {
                var rows = Enumerable.Range(0, 8).Select(row =>
                {
                    var line = (cell * 8) + row;
                    var source = (attributes & 0x80) != 0 ? height - 1 - line : line;
                    var pattern = (ushort)(table + ((tile + (source / 8)) * 16) + (source % 8));
                    var bits = cpu.PpuVram(pattern) | cpu.PpuVram((ushort)(pattern + 8));
                    return (attributes & 0x40) != 0 ? Mirrored(bits) : bits;
                }).ToArray();
                var y = top + (cell * 8);
                if (left + 8 <= ScreenWidth && y + 8 <= ScreenHeight)
                {
                    cells.Add(new ShownSpriteCell(left, y, rows));
                }
            }
        }

        return cells;
    }

    private static int Mirrored(int bits) => Enumerable.Range(0, 8).Sum(bit => (bits >> bit & 1) << (7 - bit));
}
