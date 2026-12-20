namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// <see cref="CameraSpriteScenario"/> on the Master System (#1571) and the Game Gear (#1566): the frame wait writes
/// the camera's scroll registers, and the edge its step brought into view, in the VBlank that uploads the sprites
/// drawn with that camera, so a sprite at a world place stays on it while the view pans, the screen shows the
/// world under that scroll with no column ahead of it, and nothing changes on a line the VDP draws.
/// </summary>
[LongRunning]
public sealed class MasterSystemCameraSpriteTests
{
    private const string RoomMap = "samples/shared/managed-world/room.tmx";

    // The follow eases the camera 2 pixels a frame toward its target.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_followed_camera_pans(bool gameGear) =>
        Run(CameraSpriteScenario.Follow(2), gameGear);

    [Theory]
    [InlineData(2, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    [InlineData(8, true)]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_game_pans_the_camera(int speed, bool gameGear) =>
        Run(CameraSpriteScenario.SetPosition(speed), gameGear);

    // A loop of the game's own applies the camera after each frame wait, draws, then sets the next position.
    [Theory]
    [InlineData(2, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    [InlineData(8, true)]
    public void A_sprite_at_a_world_place_stays_on_it_while_its_own_loop_pans_the_camera(int speed, bool gameGear) =>
        Run(CameraSpriteScenario.OwnLoop(speed), gameGear);

    // Camera.X() and Camera.Y() read the camera the screen shows with no Camera.Follow and no Camera.Init (#1717).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sprite_drawn_where_the_camera_reads_stays_on_its_world_place(bool gameGear) =>
        Run(CameraSpriteScenario.ReadsCamera(8), gameGear);

    // A loop of the game's own updates the game after each frame wait, then sets and applies the camera while
    // the picture is drawn, and draws (#1582): the application only steps the camera, and the next frame wait
    // writes its edge and its scroll with the sprites drawn after it.
    [Theory]
    [InlineData(2, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    [InlineData(8, true)]
    public void A_sprite_at_a_world_place_stays_on_it_while_its_own_loop_sets_and_applies_the_camera_after_the_wait(int speed, bool gameGear)
    {
        var machine = Run(CameraSpriteScenario.OwnLoopSetPositionFirst(speed), gameGear);
        machine.AssertSetTheCameraWhileDrawn();
    }

    // A world's commit resets the camera, and the frames after it show the new world's camera; the camera walks
    // at most 8 pixels a frame.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_world_change_shows_the_new_worlds_camera_from_its_first_frames(bool gameGear) =>
        CameraSpriteWorldChangeScenario.Run(Machine.Compile(CameraSpriteWorldChangeScenario.Program, Profile(gameGear), world: null), Profile(gameGear).DisplayName, cameraStep: 8);

    // The camera pans over the frozen games' worlds (#1676), 4 pixels a frame across and 4 up and down, where both
    // axes move their whole step on every running frame, and at its top speed, 8 pixels a frame across, where the
    // picture may stutter (#1821). The markers stay on their world places and the screen shows the world under the
    // scroll.
    [Theory]
    [InlineData("runner", false, 4, 4)]
    [InlineData("runner", false, 8, 0)]
    [InlineData("runner-lift", false, 8, 0)]
    [InlineData("runner", true, 4, 4)]
    [InlineData("runner", true, 8, 0)]
    [InlineData("runner-lift", true, 8, 0)]
    public void Sprites_at_world_places_stay_on_them_while_the_camera_pans_a_frozen_world_at_its_top_speed(string game, bool gameGear, int speed, int rise)
    {
        var profile = Profile(gameGear);
        var screen = profile.Capabilities.ScreenPixels;
        var program = CameraSpriteTopSpeedScenario.Program(game, speed, (screen.Width, screen.Height), rise);
        var machine = Machine.Compile(program.Source, profile, TiledWorld(program.MapPath, profile), program.Directory);
        CameraSpriteTopSpeedScenario.Run(machine, profile.DisplayName, program);
        machine.AssertCheckedTheBackground();
    }

    // A sprite the game does not draw leaves the screen, and a pose shown never shows again (#1684).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sprite_the_game_does_not_draw_leaves_the_screen_while_the_camera_pans(bool gameGear) =>
        SpriteHideScenario.Run(Machine.Compile(SpriteHideScenario.Program, Profile(gameGear), world: null), Profile(gameGear).DisplayName);

    // A jump walks at most one column and one row a frame, 8 pixels on each axis (#1790).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_set_far_away_walks_there_within_its_step(bool gameGear)
    {
        var profile = Profile(gameGear);
        var screen = profile.Capabilities.ScreenPixels;
        var (source, targets) = CameraJumpScenario.Program((screen.Width, screen.Height));
        CameraJumpScenario.Run(Machine.Compile(source, profile, world: null), profile.DisplayName, targets, (8, 8));
    }

    private static Machine Run(CameraSpriteProgram program, bool gameGear)
    {
        var profile = Profile(gameGear);
        var machine = Machine.Compile(program.Source, profile, TiledWorld(RoomMap, profile));
        CameraSpriteScenario.Run(machine, profile.DisplayName, program);
        machine.AssertCheckedTheBackground();
        return machine;
    }

    private static MasterSystemProfile Profile(bool gameGear) => gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    private sealed class Machine(MasterSystemTestMachine machine, MasterSystemCompileResult build, MasterSystemProfile profile, Func<int, int, int>? world) : CameraSpriteMachine
    {
        // Frames with the display on that wrote the camera's requested position on a line the VDP draws.
        private int setWhileDrawn;

        // Frames whose background was checked against the world while the view moved.
        private int checkedWhileMoving;

        private int? previousScrollX;

        public static Machine Compile(string source, MasterSystemProfile profile, Func<int, int, int>? world, string? directory = null)
        {
            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                source,
                directory ?? TestRepository.Path(CameraSpriteScenario.BaseDirectory),
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile);
            var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear: profile == MasterSystemProfile.GameGear);
            machine.TraceWritesTo(compiled.RamAddress("camera.TargetXLow"));
            return new Machine(machine, compiled, profile, world);
        }

        /// <summary>
        /// Asserts that the program set the camera, and applied it right after, while the VDP drew the picture:
        /// otherwise the test no longer applies the camera outside the vertical blank.
        /// </summary>
        public void AssertSetTheCameraWhileDrawn() =>
            Assert.True(setWhileDrawn > 0, "The program no longer sets and applies the camera while the picture is drawn, so the test does not exercise it.");

        /// <summary>Asserts that the background was checked on frames whose view moved, so a column shown early fails.</summary>
        public void AssertCheckedTheBackground() =>
            Assert.True(checkedWhileMoving >= 32, $"The background was checked on {checkedWhileMoving} frames whose view moved, so a column shown ahead of its scroll could pass.");

        // The background pixel the scroll registers put at the screen's corner, the LCD window's on the Game Gear.
        public override (int X, int Y) Scroll => ((profile.WindowX - machine.VdpRegister(8)) & 0xFF, (machine.VdpRegister(9) + profile.WindowY) % 224);

        public override bool DisplayOn => machine.DisplayEnabled;

        public override (int X, int Y) ShownCamera(string context) => MasterSystemCameraTests.ShownCamera(machine, build, context);

        public override (int Width, int Height) Screen => (profile.Capabilities.ScreenPixels.Width, profile.Capabilities.ScreenPixels.Height);

        public override IReadOnlyList<PixelBox> Pieces => ScreenSprites(machine, profile);

        public override void Frame(string context)
        {
            var displayOn = machine.DisplayEnabled;
            var resets = machine.ResetCount;
            machine.RunFrame();
            Assert.True(machine.ResetCount == resets, $"{context}: the game reset.");
            if (displayOn && machine.LastFrameTracedWrites.Any(write => MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline)))
            {
                setWhileDrawn++;
            }

            foreach (var write in machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites).OrderBy(write => write.Cycle))
            {
                Assert.True(MasterSystemVideoWriteSafety.IsSafe(write.Scanline, displayOn),
                    $"{context}: {write.Space} ${write.Address:X4} written on line {write.Scanline} with the display on.");
                if (write.Space == "vdp" && write.Address == 1)
                {
                    displayOn = (write.Value & 0x40) != 0;
                }
            }

            if (world is not null && machine.DisplayEnabled)
            {
                AssertScreenShowsWorld(context);
            }
        }

        // The screen shows the world under the scroll registers; counts the frames whose view moved.
        private void AssertScreenShowsWorld(string context)
        {
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, build, world!, context);
            var scrollX = Scroll.X;
            if (previousScrollX is { } previous && previous != scrollX)
            {
                checkedWhileMoving++;
            }

            previousScrollX = scrollX;
        }
    }
}
