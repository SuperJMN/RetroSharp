namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemTestMachineTests
{
    [Fact]
    public void Minimal_rom_runs_one_program_tick_per_frame()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(5);
        var before = machine.Peek(MinimalMasterSystemRom.TickAddress);

        machine.RunFrames(30);

        Assert.Equal(30, (byte)(machine.Peek(MinimalMasterSystemRom.TickAddress) - before));
    }

    [Fact]
    public void A_frame_ends_on_the_first_active_line_after_the_vertical_blank()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(3);

        Assert.Equal(MasterSystemTestMachine.FirstActiveLine, machine.Vdp.Scanline);
        Assert.False(MasterSystemTestMachine.IsActiveDisplayLine(MasterSystemTestMachine.FirstActiveLine - 1));
        Assert.True(MasterSystemTestMachine.IsActiveDisplayLine(MasterSystemTestMachine.FirstActiveLine));
        Assert.True(MasterSystemTestMachine.IsActiveDisplayLine(MasterSystemTestMachine.FirstActiveLine + MasterSystemTestMachine.ActiveLines - 1));
        Assert.False(MasterSystemTestMachine.IsActiveDisplayLine(MasterSystemTestMachine.FirstActiveLine + MasterSystemTestMachine.ActiveLines));
    }

    [Fact]
    public void Watched_writes_are_counted_per_frame()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(5);
        machine.WatchWrites(MinimalMasterSystemRom.TickAddress);

        machine.RunFrame();

        Assert.Equal(1, machine.LastFrameWatchedWrites);
    }

    [Fact]
    public void Held_buttons_reach_the_controller_port()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(3);
        Assert.Equal(0, machine.Peek(MinimalMasterSystemRom.InputAddress));

        machine.Held.Add("right");
        machine.RunFrames(2);

        Assert.Equal(MinimalMasterSystemRom.RightBit, machine.Peek(MinimalMasterSystemRom.InputAddress));
    }

    [Fact]
    public void Screen_vdp_and_video_memory_are_observable()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(3);

        var vdp = machine.Vdp;
        var pixels = machine.ScreenPixels();

        Assert.True(vdp.Mode4);
        Assert.True(vdp.DisplayEnabled);
        Assert.Equal(0xFF, machine.VdpRegister(2));
        Assert.Equal(new[] { MinimalMasterSystemRom.Blue, MinimalMasterSystemRom.Red }, machine.Cram(0, 2));
        Assert.Equal(new byte[] { 0x01, 0x00 }, machine.Vram(0x3800, 2));
        Assert.Equal(0xFF0000u, pixels[0]);                 // tile 1 at the top-left corner
        Assert.Equal(0x0000FFu, pixels[8]);                 // tile 0 beside it, drawn in CRAM color 0
        Assert.Equal(0x0000FFu, pixels[(100 * vdp.Width) + 100]);
        Assert.NotEmpty(machine.CaptureScreenPng());
        Assert.Equal((byte)0x01, machine.Debugger.FindLastWriter(0x3800, "vram")?.Value);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void The_rom_is_debugged_with_the_operations_of_the_sms_debugger()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());
        machine.RunFrames(2);
        var debugger = machine.Debugger;

        var breakpoint = debugger.SetBreakpoint(MinimalMasterSystemRom.FrameLoopAddress);
        var stop = debugger.Continue();
        Assert.Equal("breakpoint", stop.Reason);
        Assert.Equal(MinimalMasterSystemRom.FrameLoopAddress, debugger.ReadRegisters().PC);
        var instruction = debugger.Disassemble(MinimalMasterSystemRom.FrameLoopAddress, 1)[0];
        Assert.Equal(new byte[] { 0xDB, 0xBF }, instruction.Bytes);
        Assert.StartsWith("IN", instruction.Mnemonic, StringComparison.OrdinalIgnoreCase);
        debugger.ClearBreakpoint(breakpoint.Id);

        var watchpoint = debugger.SetWatchpoint(MinimalMasterSystemRom.TickAddress, space: "cpu", access: "write");
        var write = debugger.Continue();
        Assert.Equal("watchpoint", write.Reason);
        Assert.Equal(MinimalMasterSystemRom.TickAddress, write.Access!.Address);
        debugger.ClearWatchpoint(watchpoint.Id);

        Assert.Equal(1, debugger.DumpTilemap()[0].Tile);
        Assert.Equal(64, debugger.DumpSprites().Length);
    }

    [Fact]
    public void An_address_is_watched_for_writes_once()
    {
        // The emulator reports one write watchpoint per address, so a second one would never fire.
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build());

        Assert.Throws<ArgumentException>(() => machine.TraceWritesTo(MinimalMasterSystemRom.TickAddress, MinimalMasterSystemRom.TickAddress));
        machine.WatchWrites(MinimalMasterSystemRom.TickAddress);
        Assert.Throws<ArgumentException>(() => machine.TraceWritesTo(MinimalMasterSystemRom.TickAddress));
    }

    [Fact]
    public void Returning_to_the_reset_vector_after_boot_counts_as_a_reset()
    {
        var machine = new MasterSystemTestMachine(MinimalMasterSystemRom.Build(resetEveryFrame: true));

        machine.RunFrames(4);

        Assert.InRange(machine.ResetCount, 2, 4);
    }

    // Boot sets the colors with the display off; a scrolling camera writes the scroll register in
    // each VBlank. Both reach the frame's video register writes, with their lines, once watched.
    [Fact]
    public void Video_register_and_color_writes_are_recorded_per_frame_once_watched()
    {
        var rom = ScrollingCameraRom(MasterSystemProfile.MasterSystem);
        var unwatched = new MasterSystemTestMachine(rom);
        unwatched.RunFrames(20);
        Assert.Empty(unwatched.LastFrameVideoRegisterWrites);

        var machine = new MasterSystemTestMachine(rom);
        machine.WatchVideoRegisterWrites();
        var writes = new List<Zafiro.MasterSystem.Debug.Core.BusAccess>();
        var scrollFrames = 0;
        for (var frame = 0; frame < 30; frame++)
        {
            machine.RunFrame();
            writes.AddRange(machine.LastFrameVideoRegisterWrites);
            scrollFrames += machine.LastFrameVideoRegisterWrites.Any(write => write.Space == "vdp" && write.Address == 8) ? 1 : 0;
        }

        Assert.Contains(writes, write => write.Space == "cram");
        Assert.Contains(writes, write => write.Space == "vdp" && write.Address == 1);
        Assert.InRange(scrollFrames, 15, 30);
        Assert.All(
            writes.Where(write => write.Space == "vdp" && write.Address == 8),
            write => Assert.False(MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline), $"the scroll was written on line {write.Scanline}"));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Functional_acceptance_runs_a_master_system_scenario_on_the_exact_rom()
    {
        var rom = MinimalMasterSystemRom.Build();
        var adapter = new MasterSystemFunctionalRomAdapter(
            new MasterSystemFunctionalRomMachineFactory(
                MinimalMasterSystemRom.TickAddress,
                new Dictionary<string, ushort> { ["input"] = MinimalMasterSystemRom.InputAddress }),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));
        var scenario = new FunctionalScenario(
            Id: "sms-minimal-rom",
            SampleId: "minimal-rom",
            Target: FunctionalTarget.MasterSystem,
            WarmUpFrames: 5,
            ObservationFrames: 20,
            Inputs: [new FunctionalInputSpan("right", StartFrame: 10, DurationFrames: 5, Buttons: ["right"], ResponseSignal: "input")],
            Checkpoints: [new FunctionalCheckpoint("right-held", Frame: 14, new Dictionary<string, long> { ["input"] = MinimalMasterSystemRom.RightBit }, FrameTolerance: 2)],
            ExpectedFeatures: new(GameplayTicks: true),
            Audio: new(ServiceExpectedByDefault: false, AuthoredSilence: []),
            BudgetEvidence: new("Hand-assembled tooling ROM polling the VDP frame flag", "One tick per rendered frame"),
            Budgets: new(MinimumGameplayTickRatio: 1.0, MaximumConsecutiveMissedGameplayTicks: 0, MaximumInputToStateFrames: 2));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("minimal.sms", rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
    }

    // The machine's frames start after boot, so this one runs from power-on: boot sets up the VDP,
    // resets the camera's scroll registers and turns the display on, then the loop scrolls in each
    // vertical blank. Not one of those writes may land on a line the VDP draws with the display on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Boot_and_the_first_frames_write_the_vdp_only_where_the_picture_is_not_drawn(bool gameGear)
    {
        var session = new Zafiro.MasterSystem.Debug.Emulator.SmsDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(ScrollingCameraRom(gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem), system: gameGear ? "gg" : "sms", fm: false);
        var watch = new MasterSystemVideoWriteWatch(session, gameGear);
        long? displayOnFrame = null;
        var scrollFrames = new HashSet<long>();
        while (true)
        {
            var run = session.RunUntilCondition("FRAME == 20");
            if (run.Reason == "condition")
            {
                break;
            }

            Assert.True(watch.Observe(run) || run.Reason == "instruction_limit", $"the run stopped on {run.Reason}");
            if (run.Access is { Space: "vdp" } write)
            {
                if (write.Address == 1 && (write.Value & 0x40) != 0)
                {
                    displayOnFrame ??= write.Frame;
                }
                else if (write.Address == 8)
                {
                    scrollFrames.Add(write.Frame);
                }
            }
        }

        Assert.True(
            displayOnFrame is { } on && scrollFrames.Any(frame => frame <= on) && scrollFrames.Any(frame => frame > on),
            "boot no longer resets the scroll before turning the display on and scrolling in the loop: the test does not cover it");
        Assert.True(
            watch.UnsafeWrites.Count == 0,
            $"wrote {string.Join(", ", watch.UnsafeWrites.Take(4).Select(write => $"{write.Space} ${write.Address:X4} on scanline {write.Scanline} of frame {write.Frame}"))} while the picture was drawn");
    }

    // A scrolling camera: boot resets it, and each loop moves it one pixel and applies it.
    private static byte[] ScrollingCameraRom(MasterSystemProfile profile) =>
        MasterSystemRomCompiler.CompileSource(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4);
                Scene.Map(40, 10, 4);
                Camera.Init(40, 10, 4);
                u8 cameraX = 0;
                while (true)
                {
                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    cameraX += 1;
                }
            }
            """,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
}
