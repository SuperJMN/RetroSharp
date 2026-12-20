namespace RetroSharp.GameBoy.Tests;

using RetroSharp.FunctionalAcceptance;
using Xunit;

// The input-response sample answers the shared input timeline with the same counters on every
// target; this is the Game Boy run.
public sealed class InputResponseFunctionalAcceptanceTests
{
    // The signals the scenario reads, besides the sample's tick count.
    private static readonly string[] Signals = ["rightFrames", "aPresses", "aReleases", "aHeld", "bPresses", "otherDirectionFrames"];

    [Fact]
    public void Input_response_sample_passes_the_shared_input_scenario()
    {
        var sourcePath = TestRepository.File("samples/input-response/input.rcs");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var addresses = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.File("validation/scenarios/input-response.gb.json"));
        var adapter = new GameBoyFunctionalRomAdapter(
            new InputMachineFactory(addresses["ticks"], Signals.ToDictionary(signal => signal, signal => addresses[signal])),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("samples/input-response/input.gb", build.Rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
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
