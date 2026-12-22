namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The cycles <see cref="NesFrameTarget"/> reports, against those of an emulator written by others that plays the same ROM
/// with the same script (<see cref="AprNesFrameTarget"/>). Both reach the same game state in every step; what is left
/// between their cycles is what <c>NesTestCpu</c> leaves out: the cycle a sprite DMA may wait to align, and the time the
/// sound's sample channel takes from the CPU.
/// </summary>
[LongRunning]
public sealed class NesTimingCalibrationTests(ITestOutputHelper output)
{
    // A sprite DMA takes 513 cycles, or 514 when it starts on an odd cycle; NesTestCpu counts 513.
    private const long DmaAlignment = 1;

    // At the fastest rate the channel takes a byte every 432 cycles, and at most 4 cycles from the CPU for each.
    private const long SampleBytePeriod = 432;
    private const long SampleByteCycles = 4;

    // A byte taken while the program reads the pad spoils that read, as it does on the console, and the runtime reads the pad again.
    private const long PadReadAgain = 250;

    [Theory]
    [InlineData("emberwick", false)]
    [InlineData("runner-hud", true)]
    public void Another_emulator_reports_the_same_steps(string id, bool playsSamples)
    {
        var root = TestRepository.Root();
        var benchmark = BenchmarkManifest.Load(root).Benchmarks.Single(entry => entry.Id == id);
        var script = InputScript.Load(Path.Combine(root, benchmark.Script));
        var build = FrameBudgetBuilds.Project(benchmark.Project, "nes");
        List<string> states = [];
        List<string> otherStates = [];

        var target = new NesFrameTarget(build.RuntimeAbi) { StepObserver = (cpu, _) => states.Add(State(cpu.Ram, cpu.StackPointer)) };
        var measured = Measure(target);
        var other = Measure(new AprNesFrameTarget(target.FramePendingAddress(), nes => otherStates.Add(State(nes.Ram, nes.StackPointer))));

        output.WriteLine($"{id}, NesTestCpu: {measured.Summary}");
        output.WriteLine($"{id}, AprNes: {other.Summary}");
        Assert.Equal(states, otherStates);
        Assert.Equal(
            (measured.Summary.Overruns, measured.Summary.FewestStepsIn60Frames),
            (other.Summary.Overruns, other.Summary.FewestStepsIn60Frames));
        Assert.All(measured.Steps.Zip(other.Steps), step =>
        {
            var (ours, theirs) = (step.First.Cycles, step.Second.Cycles);
            var samples = playsSamples ? ((theirs / SampleBytePeriod) + 1) * SampleByteCycles + PadReadAgain : 0;
            Assert.InRange(theirs - ours, 0, DmaAlignment + samples);
        });

        FrameBudgetReport Measure(FrameTarget played) =>
            FrameBudgetMeasurement.Measure(played, build.Rom, buildReportPath: null, script, profiledSteps: 0, checkInput: false);
    }

    /// <summary>The console's work RAM, but for the bytes below the stack pointer, which hold no value of the program.</summary>
    private static string State(Func<ushort, byte> ram, byte stackPointer) =>
        Convert.ToHexString([.. Enumerable.Range(0, 0x800).Select(at => at >= 0x100 && at <= 0x100 + stackPointer ? (byte)0 : ram((ushort)at))]);
}
