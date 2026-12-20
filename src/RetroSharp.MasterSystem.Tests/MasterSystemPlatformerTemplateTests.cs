namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The platformer template on the Master System and the Game Gear, built from its content as a
/// generated game builds, though the template declares only the Game Boy and the NES: two walkers
/// patrol, landing on one bounces the player with a sound effect, the walker holds its defeated pose
/// for about 30 frames and never comes back, and the game never resets and writes video memory and
/// registers only off the picture (<see cref="PlatformerTemplateScenario"/>).
/// </summary>
public sealed class MasterSystemPlatformerTemplateTests
{
    private const ushort SatY = 0x3F00;
    private const ushort SatXPattern = 0x3F80;
    private const byte EndOfList = 0xD0;

    [Theory]
    [InlineData("platformer", false)]
    [InlineData("platformer", true)]
    [InlineData("basic", false)]
    [InlineData("basic", true)]
    public void The_first_picture_shows_a_sprite_with_the_camera_already_on_the_start(string template, bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = Compile(profile, template);
        var machine = NewMachine(compiled, gameGear);
        var (screenWidth, screenHeight) = gameGear ? (160, 144) : (ScreenWidth, ScreenHeight);
        PlatformerTemplateScenario.AssertFirstPictureIsAtStart(
            () => AssertSafe(Step(machine, QuietLine), "the first frames"),
            () => machine.DisplayEnabled,
            () => MasterSystemCameraTests.ShownCamera(machine, compiled, "the template"),
            () => Shown(machine, profile, screenWidth, screenHeight).Count > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Walkers_patrol_and_a_stomped_walker_bounces_the_player_holds_its_pose_and_stays_defeated(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = Compile(profile);
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        machine.TraceWritesTo(Layout.Interrupts.FramePending, Slot2Register, Layout.ProgramBank.Current, compiled.RamAddress("audio.SfxMask"));
        var sfxStarted = false;
        var screenWidth = gameGear ? 160 : ScreenWidth;
        var screenHeight = gameGear ? 144 : ScreenHeight;
        var scenario = new PlatformerTemplateScenario(
            word: name => SignedWord(machine, variables[name]),
            @byte: name => machine.Peek(variables[name]),
            effectStarted: () => sfxStarted,
            shownCamera: () => MasterSystemCameraTests.ShownCamera(machine, compiled, "the template"),
            screenWidth,
            screenHeight);
        // From the first picture: the walkers set out with it, and the scenario reaches the first before it has walked
        // out of its spawn's reach. The picture comes sooner after power-on since the boot places its camera (#3331).
        for (var frame = 0; frame < 60 && !machine.DisplayEnabled; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
        }

        Assert.True(machine.DisplayEnabled, "the template shows no picture within 60 frames");
        scenario.Start();
        for (var frame = 0; frame < PlatformerTemplateScenario.MaximumFrames && !scenario.Finished; frame++)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(scenario.Pad().Select(PadButton));
            var step = Step(machine, QuietLine);
            AssertSafe(step, $"frame {frame}");
            sfxStarted = step.CpuWrites.Any(write => write.Address == compiled.RamAddress("audio.SfxMask") && write.Value != 0);
            scenario.Observe(Shown(machine, profile, screenWidth, screenHeight));
        }

        scenario.AssertSeen();
    }

    [Theory]
    [MemberData(nameof(CameraFollowTests.BeforeFollow), MemberType = typeof(CameraFollowTests))]
    public void A_program_shows_the_followed_scene_once_the_follow_has_placed_the_camera(string beforeRegistration) =>
        CameraFollowTests.AssertShowsTheFollowedSceneOnce(MasterSystemUnderTest.MasterSystem, beforeRegistration);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_placed_before_the_follow_shows_its_placement_and_walks_to_the_target(bool gameGear)
    {
        var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
        CameraFollowTests.AssertPlacedStartShowsAndWalksToTarget(target, "", "Camera.SetPosition(32, 0);", "", 32, 0);
        CameraFollowTests.AssertPlacedStartShowsAndWalksToTarget(target, "", "Camera.SetY(48);", "", 0, 48);
        CameraFollowTests.AssertPlacedBeforeAndAfterFollow(target);
    }

    private static MasterSystemCompileResult Compile(MasterSystemProfile profile, string template = "platformer")
    {
        var directory = PlatformerTemplateScenario.TemplateDirectory(template);
        return MasterSystemRomCompiler.CompileSourceWithReport(
            PlatformerTemplateScenario.ComposedSource(directory),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
    }

    // The SAT entries up to the end of the list, cut into the 8x8 cells that lie on the program's
    // screen, with their pattern bits: a sprite shows from the line after its Y, and on the Game Gear
    // the LCD window's offset is taken away.
    private static List<ShownSpriteCell> Shown(MasterSystemTestMachine machine, MasterSystemProfile profile, int screenWidth, int screenHeight)
    {
        var height = (machine.VdpRegister(1) & 0x02) != 0 ? 16 : 8;
        var patterns = (machine.VdpRegister(6) & 0x04) != 0 ? 0x2000 : 0;
        var shift = (machine.VdpRegister(0) & 0x08) != 0 ? 8 : 0;
        var ys = machine.Vram(SatY, 64);
        var xs = machine.Vram(SatXPattern, 128);
        var cells = new List<ShownSpriteCell>();
        for (var entry = 0; entry < 64 && ys[entry] != EndOfList; entry++)
        {
            var top = ys[entry] + 1 - profile.WindowY;
            var left = xs[entry * 2] - shift - profile.WindowX;
            var tile = height == 16 ? xs[(entry * 2) + 1] & 0xFE : xs[(entry * 2) + 1];
            var pattern = machine.Vram(patterns + (tile * 32), height * 4);
            for (var cell = 0; cell < height / 8; cell++)
            {
                var rows = Enumerable.Range(0, 8)
                    .Select(row => Enumerable.Range(0, 4).Aggregate(0, (bits, plane) => bits | pattern[(((cell * 8) + row) * 4) + plane]))
                    .ToArray();
                var y = top + (cell * 8);
                if (left >= 0 && left + 8 <= screenWidth && y >= 0 && y + 8 <= screenHeight)
                {
                    cells.Add(new ShownSpriteCell(left, y, rows));
                }
            }
        }

        return cells;
    }
}
