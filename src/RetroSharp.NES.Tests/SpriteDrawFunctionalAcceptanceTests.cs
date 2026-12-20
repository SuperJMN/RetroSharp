namespace RetroSharp.NES.Tests;

using RetroSharp.FunctionalAcceptance;
using Xunit;

// The sprite-draw sample walks its face with the shared input timeline to the same position on
// every target; this is the NES run.
public sealed class SpriteDrawFunctionalAcceptanceTests
{
    // The signals the scenario reads, besides the sample's tick count.
    private static readonly string[] Signals = ["x"];

    [Fact]
    public void Sprite_draw_sample_passes_the_shared_sprite_scenario()
    {
        var sourcePath = TestRepository.File("samples/sprite-draw/sprite.rcs");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var addresses = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.File("validation/scenarios/sprite-draw.nes.json"));
        var adapter = new NesFunctionalRomAdapter(
            new InputMachineFactory(addresses["ticks"], Signals.ToDictionary(signal => signal, signal => addresses[signal])),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("samples/sprite-draw/sprite.nes", build.Rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
    }

    [Fact]
    public void The_walking_face_is_drawn_where_the_scenario_moves_it()
    {
        var sourcePath = TestRepository.File("samples/sprite-draw/sprite.rcs");
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(20);
        cpu.Held.Add("right");
        cpu.RunFrames(30);
        cpu.Held.Clear();
        cpu.RunFrames(32);

        // The face walked from x 40 to 50 at y 80; its OAM Y is the line before it.
        Assert.Contains((Y: (byte)(80 - 1), X: (byte)50), Enumerable.Range(0, 64).Select(entry => (Y: cpu.Oam((byte)(entry * 4)), X: cpu.Oam((byte)((entry * 4) + 3)))));
    }

    private sealed class InputMachineFactory(ushort ticksAddress, Dictionary<string, ushort> signals) : IFunctionalRomMachineFactory
    {
        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) => new InputMachine(exactRom.ToArray(), ticksAddress, signals);
    }

    private sealed class InputMachine(byte[] rom, ushort ticksAddress, Dictionary<string, ushort> signals) : IFunctionalRomMachine
    {
        private readonly NesTestCpu cpu = new(rom);
        private long ticks;
        private byte lastTick;

        public FunctionalFrameObservation ObserveInitial()
        {
            // Start the CPU, which enters the reset vector once, before the baseline observation.
            cpu.RunFrames(0);
            lastTick = cpu.Ram(ticksAddress);
            return Observe(0);
        }

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(heldInputs.Select(button => button.ToLowerInvariant()));
            cpu.RunFrames(frame);
            var tick = cpu.Ram(ticksAddress);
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
            StateSignals: signals.ToDictionary(signal => signal.Key, signal => (long)cpu.Ram(signal.Value)));
    }
}
