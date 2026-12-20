namespace RetroSharp.GameBoy.Tests;

using RetroSharp.FunctionalAcceptance;
using Xunit;

// The sprite-draw sample walks its face with the shared input timeline to the same position on
// every target; this is the Game Boy run.
public sealed class SpriteDrawFunctionalAcceptanceTests
{
    // The signals the scenario reads, besides the sample's tick count.
    private static readonly string[] Signals = ["x"];

    [Fact]
    public void Sprite_draw_sample_passes_the_shared_sprite_scenario()
    {
        var sourcePath = TestRepository.File("samples/sprite-draw/sprite.rcs");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var addresses = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.File("validation/scenarios/sprite-draw.gb.json"));
        var adapter = new GameBoyFunctionalRomAdapter(
            new InputMachineFactory(addresses["ticks"], Signals.ToDictionary(signal => signal, signal => addresses[signal])),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("samples/sprite-draw/sprite.gb", build.Rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
    }

    [Fact]
    public void The_walking_face_is_drawn_where_the_scenario_moves_it()
    {
        var sourcePath = TestRepository.File("samples/sprite-draw/sprite.rcs");
        var rom = GameBoyRomCompiler.CompileSource(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        cpu.RunFrames(20);
        cpu.Held.Add("right");
        cpu.RunFrames(30);
        cpu.Held.Clear();
        cpu.RunFrames(32);

        // The face walked from x 40 to 50 at y 80; its OAM Y is 16 lines and its X 8 pixels ahead of the screen.
        Assert.Contains((Y: (byte)(80 + 16), X: (byte)(50 + 8)), Enumerable.Range(0, 40).Select(entry => (Y: cpu.Oam((ushort)(0xFE00 + (entry * 4))), X: cpu.Oam((ushort)(0xFE01 + (entry * 4))))));
    }

    private sealed class InputMachineFactory(ushort ticksAddress, Dictionary<string, ushort> signals) : IFunctionalRomMachineFactory
    {
        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) => new InputMachine(exactRom.ToArray(), ticksAddress, signals);
    }

    private sealed class InputMachine(byte[] rom, ushort ticksAddress, Dictionary<string, ushort> signals) : IFunctionalRomMachine
    {
        // Cycle-accurate LY makes each VBlank wait last a real frame.
        private readonly GameBoyTestCpu cpu = new(rom) { CycleAccurateLy = true };
        private long ticks;
        private byte lastTick;

        public FunctionalFrameObservation ObserveInitial()
        {
            lastTick = cpu.Wram(ticksAddress);
            return Observe(0);
        }

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(heldInputs.Select(button => button.ToLowerInvariant()));
            cpu.RunFrames(frame);
            var tick = cpu.Wram(ticksAddress);
            ticks += (byte)(tick - lastTick);
            lastTick = tick;
            return Observe(frame);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame) => new(
            frame,
            ticks,
            AudioServiceTicks: 0,
            cpu.ResetCount,
            StateSignals: signals.ToDictionary(signal => signal.Key, signal => (long)cpu.Wram(signal.Value)));
    }
}
