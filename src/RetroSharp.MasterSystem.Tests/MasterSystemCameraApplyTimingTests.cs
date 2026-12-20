namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Where a camera application runs in a program that waits for frames (#1582, #1571): it only steps the camera, once
/// between two frame waits, and the next frame wait writes what that step brought into view with its scroll, so an
/// application right after the frame wait, late in the frame or before the loop shows the same thing, and never
/// writes the video while the picture is drawn.
/// </summary>
public sealed class MasterSystemCameraApplyTimingTests
{
    // An application late in every frame, after an update that takes the rest of the vertical blank, shows the same
    // scroll on every frame as one right after the frame wait.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_application_late_in_the_frame_shows_what_one_right_after_the_wait_shows(bool gameGear)
    {
        var late = LoopFrames(LateLoop(late: true), gameGear);
        var early = LoopFrames(LateLoop(late: false), gameGear);
        Assert.True(early.Distinct().Count() > 50, "The loop no longer pans the camera, so the test does not compare its scroll.");
        Assert.Equal(early, late);
    }

    private static string LateLoop(bool late) => $$"""
        import RetroSharp.Portable2D;

        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);

        void Main()
        {
            Video.Init();
            {{BandWorld}}
            i16 x = 0;
            u8 busy = 0;
            while (true)
            {
                Video.WaitVBlank();
                for (u8 work = 0; work < {{(late ? 150 : 0)}}; work++) { busy += work; }
                Camera.Apply();
                x += 2;
                if (x > 200) { x = 0; }
                Camera.SetPosition(x, 0);
            }
        }
        """;

    // A loop that sets and applies the camera right after each frame wait shows the same scroll whether or not it
    // applied the camera once before the loop: the first frame wait writes that application's step, and the loop's
    // steps follow, one each frame.
    [Fact]
    public void An_application_before_the_loop_leaves_the_loop_applying_as_without_it()
    {
        var withSetup = LoopFrames(SetupLoop(setup: true));
        var without = LoopFrames(SetupLoop(setup: false));
        Assert.Equal(without, withSetup);
        Assert.True(without.Distinct().Count() > 50, "The loop no longer pans the camera, so the test does not compare its scroll.");
    }

    // An application before the loop over a world that streams columns and rows, then a loop that sets the same
    // position and applies it right after each frame wait: the camera takes one step a frame toward the far position,
    // and no frame writes the video on a line the VDP draws.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_application_before_the_loop_steps_the_camera_once_a_frame(bool gameGear)
    {
        var frames = LoopFrames(RowsAndColumnsSetupLoop, gameGear, RowsAndColumnsDirectory, vertical: true);
        Assert.True(frames.Distinct().Count() >= 8, "The camera no longer walks to the far position, so the test does not step it.");
        Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.True(
            Math.Abs((((pair.Second - pair.First) % 224) + 224 + 112) % 224 - 112) <= 8,
            $"The scroll moved from {pair.First} to {pair.Second}, more than a camera step."));
    }

    // An application before a loop that never applies the camera: the first frame wait writes its step of 8 pixels
    // toward the position, which the screen then shows on every frame.
    [Fact]
    public void An_application_before_a_loop_that_does_not_apply_is_shown_by_the_next_frame_wait()
    {
        var frames = LoopFrames(SetupOnlyLoop);
        Assert.All(frames, scroll => Assert.Equal(0x100 - 8, scroll));
    }

    private static string SetupOnlyLoop => $$"""
        import RetroSharp.Portable2D;

        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);

        void Main()
        {
            Video.Init();
            {{BandWorld}}
            Camera.SetPosition(64, 0);
            Camera.Apply();
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    private const string RowsAndColumnsDirectory = "samples/tiled-cross-target-2d-scroll";

    // The sample's world, 50 columns of 60 rows, whose camera streams columns and rows.
    private const string RowsAndColumnsSetupLoop = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("assets/maps/cross-target-2d-scroll.tmj");
            Camera.Init(50, 0, 60);
            Camera.SetPosition(144, 240);
            Camera.Apply();
            while (true)
            {
                Video.WaitVBlank();
                Camera.SetPosition(144, 240);
                Camera.Apply();
            }
        }
        """;

    // Register 8, or register 9 with vertical, at the end of each frame from the 10th to the 210th, asserting that no
    // frame writes the video on a line the VDP draws with the display on.
    private static List<int> LoopFrames(string source, bool gameGear = false, string? baseDirectory = null, bool vertical = false)
    {
        var rom = Compile(source, gameGear ? MasterSystemProfile.GameGear : null, baseDirectory).Rom;
        var machine = MasterSystemManagedGame.NewMachine(rom, gameGear);
        var frames = new List<int>();
        for (var frame = 0; frame < 210; frame++)
        {
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            foreach (var write in machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites))
            {
                Assert.True(
                    MasterSystemVideoWriteSafety.IsSafe(write.Scanline, displayOn),
                    $"frame {frame}: {write.Space} ${write.Address:X4} written on line {write.Scanline} with the display on.");
            }

            if (frame >= 10)
            {
                frames.Add(machine.VdpRegister(vertical ? 9 : 8));
            }
        }

        return frames;
    }

    private static string SetupLoop(bool setup) => $$"""
        import RetroSharp.Portable2D;

        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);

        void Main()
        {
            Video.Init();
            {{BandWorld}}
            {{(setup ? "Camera.SetPosition(64, 0);\n    Camera.Apply();" : string.Empty)}}
            i16 x = 0;
            while (true)
            {
                Video.WaitVBlank();
                Camera.SetPosition(x, 0);
                Camera.Apply();
                x += 2;
                if (x > 200) { x = 0; }
            }
        }
        """;

    // A loop of the game's own applies the camera right after each frame wait, and again after an update that
    // takes the rest of the vertical blank: the first application steps the camera and the second does nothing, so
    // the camera walks toward a far position 8 pixels a frame, never 16, on either axis, and its frame wait writes
    // the edge of one step with its scroll, never on a line the VDP draws.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_loop_that_applies_the_camera_twice_steps_it_once_a_frame(bool gameGear, bool vertical)
    {
        var setLines = vertical
            ? Pan(TwiceAppliedLoop("0", "y", RowsAndColumnsWorld), gameGear, vertical, RowsAndColumnsDirectory)
            : Pan(TwiceAppliedLoop("y", "0", BandWorld), gameGear, vertical);
        Assert.True(setLines.Any(MasterSystemTestMachine.IsActiveDisplayLine), "The program no longer applies the camera while the picture is drawn, so the test does not exercise it.");
    }

    // Runs the loop for 400 frames: no frame writes VRAM, CRAM or a VDP register on a line the VDP draws, and the scroll
    // moves at most 8 pixels a frame on the axis, and by 8 pixels on some frame, so a second step in a frame would show.
    // Above 4 pixels a frame the walk may stutter (#1821).
    // Returns the lines, in the emulator's numbering, the program set the camera's position on with the display on.
    private static IReadOnlyList<int> Pan(string source, bool gameGear, bool vertical, string? baseDirectory = null)
    {
        const int lines = 224;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = Compile(source, profile, baseDirectory);
        var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear);
        machine.TraceWritesTo(compiled.RamAddress(vertical ? "camera.TargetYLow" : "camera.TargetXLow"));
        var setLines = new List<int>();
        var fullSteps = 0;
        int? previous = null;
        for (var frame = 0; frame < 400; frame++)
        {
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            foreach (var write in machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites))
            {
                Assert.True(
                    MasterSystemVideoWriteSafety.IsSafe(write.Scanline, displayOn),
                    $"frame {frame}: {write.Space} ${write.Address:X4} written on line {write.Scanline} with the display on.");
            }

            if (displayOn)
            {
                setLines.AddRange(machine.LastFrameTracedWrites.Select(write => write.Scanline));
            }

            var (scroll, range) = vertical
                ? (machine.VdpRegister(9), lines)
                : ((profile.WindowX - machine.VdpRegister(8)) & 0xFF, 256);
            if (previous is { } last)
            {
                var step = Math.Abs((((scroll - last) % range) + range + (range / 2)) % range - (range / 2));
                Assert.True(step <= 8, $"frame {frame}: the scroll moved {step} pixels, from {last} to {scroll}, more than a camera step.");
                fullSteps += step == 8 ? 1 : 0;
            }

            previous = scroll;
        }

        Assert.True(fullSteps > 0, "The camera took no step of 8 pixels, so a second step in a frame would not show.");
        return setLines;
    }

    // A loop of the game's own whose requested position jumps between 0 and 248 every 80 frames on one axis, which
    // the camera walks in 31 steps of 8 pixels, as it never steps more than 8. It applies the camera right after the
    // frame wait, updates the game for the rest of the vertical blank, then sets and applies it.
    private static string TwiceAppliedLoop(string x, string y, string world) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        void Main()
        {
            Video.Init();
            {{world}}
            i16 y = 0;
            u8 step = 0;
            u8 busy = 0;
            while (true)
            {
                Video.WaitVBlank();
                Camera.Apply();
                Sprite.DrawWorld(Hero, 60, 64, 0);
                for (u8 work = 0; work < 150; work++) { busy += work; }
                step += 1;
                if (step >= 80) { step = 0; y = 248 - y; }
                Camera.SetPosition({{x}}, {{y}});
                Camera.Apply();
            }
        }
        """;

    // The sample's world, 50 columns of 60 rows, whose camera streams columns and rows.
    private const string RowsAndColumnsWorld = """
        Scene.Load("assets/maps/cross-target-2d-scroll.tmj");
        Camera.Init(50, 0, 60);
        """;

    // A program that never waits for a frame commits the camera where it calls Camera.Apply(): each application waits
    // for the next vertical blank and writes in it the edges its step brought into view and the scroll registers at
    // once, never while the picture is drawn (#1807). The camera walks right to x 200, then back left to x 100, and
    // the screen shows the world under it at each stop.
    [Fact]
    public void A_program_that_never_waits_applies_the_camera_edges_and_scroll_at_once()
    {
        const string source = """
            import RetroSharp.Portable2D;

            BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);

            void Main()
            {
                Video.Init();
                WORLD
                u8 stage = 0;
                Camera.SetPosition(200, 0);
                for (u8 step = 0; step < 30; step++) { Camera.Apply(); }
                stage = 1;
                for (u16 spin = 0; spin < 20000; spin++) { }
                Camera.SetPosition(100, 0);
                for (u8 step = 0; step < 30; step++) { Camera.Apply(); }
                stage = 2;
                while (true) { }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source.Replace("WORLD", BandWorld, StringComparison.Ordinal),
            TestRepository.Path(CameraSpriteScenario.BaseDirectory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var stage = Variables(compiled)["stage"];
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        foreach (var (expected, camera) in new[] { (1, 200), (2, 100) })
        {
            for (var frame = 0; machine.Peek(stage) != expected; frame++)
            {
                Assert.True(frame < 600, $"The program never reached stage {expected}.");
                MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
            }

            Assert.Equal((byte)-camera, machine.VdpRegister(8));
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, BandTile, $"stage {expected}");
        }
    }

    // A loop that applies the camera, which marks the column its step brought into view, then begins another world's
    // activation and advances it twice before its next frame wait: the first advance copies the new world's patterns
    // and the second the start of its name table, so the frame wait falls while the name table is copied. It writes
    // no column of the old world into the new one, and the new world shows whole once it is active.
    [Fact]
    public void An_activation_advanced_several_times_before_the_frame_wait_drops_the_old_worlds_marked_column()
    {
        const string directory = "samples/tiled-triggers";
        const string roomB = "samples/shared/tiled-triggers/room-b.tmj";
        Assert.True(
            MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(roomB)).Patterns.Length <= Portable2DMasterSystemWorldActivationEmitter.BytesPerAdvance,
            "Room B's patterns take more than one advance, so the frame wait no longer falls while the name table is copied and the test no longer exercises the stale column.");
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("../shared/tiled-triggers/room-a.tmj");
            SceneAsset RoomB = Scene.Load("../shared/tiled-triggers/room-b.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(RoomA);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.Init(64, 0, 18);
                u8 stage = 0;
                for (u8 rest = 0; rest < 10; rest++) { Video.WaitVBlank(); }
                Camera.SetPosition(8, 0);
                Camera.Apply();
                Scene.BeginActivate(RoomB);
                u8 calls = 0;
                while (!Scene.AdvanceActivation())
                {
                    calls += 1;
                    if (calls >= 2) { Video.WaitVBlank(); }
                }
                stage = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path(directory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var stage = Variables(compiled)["stage"];
        var machine = new MasterSystemTestMachine(compiled.Rom);
        for (var frame = 0; machine.Peek(stage) != 1 || !machine.DisplayEnabled; frame++)
        {
            Assert.True(frame < 600, "The program never showed the second scene.");
            machine.RunFrame();
        }

        machine.RunFrames(2);
        // The room is 18 rows tall, which the camera starts above (#3635); the name table rows above and below it hold no
        // world.
        var room = TiledWorld(roomB);
        MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => y is >= 0 and < 18 ? room(x, y) : 0, "the second scene");
    }

    // BandWorld's tiles: the band of 4 rows from row 10, empty above and below it.
    private static int BandTile(int column, int row) =>
        row is >= 10 and < 14 ? 1 + ((column % 64 + row - 10) % 5) : 0;

    // 64 columns of 4 rows from row 10, written in source.
    private static string BandWorld =>
        string.Concat(Enumerable.Range(0, 64).Select(column => $"Scene.Column({column}, {1 + (column % 5)}, {1 + ((column + 1) % 5)}, {1 + ((column + 2) % 5)}, {1 + ((column + 3) % 5)});\n"))
        + "Scene.Map(64, 10, 4);\nCamera.Init(64, 10, 4);";

    private static MasterSystemCompileResult Compile(string source, MasterSystemProfile? profile = null, string? baseDirectory = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path(baseDirectory ?? CameraSpriteScenario.BaseDirectory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile ?? MasterSystemProfile.MasterSystem);
}
