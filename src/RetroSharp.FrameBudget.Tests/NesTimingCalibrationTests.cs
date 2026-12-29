namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The cycles and pictures <see cref="NesFrameTarget"/> reports, against those of an emulator written by others that plays the same ROM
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
    [InlineData("platformer-showcase", true)]
    public void Another_emulator_reports_the_same_steps(string id, bool playsSamples)
    {
        var root = TestRepository.Root();
        var benchmark = BenchmarkManifest.Load(root).Benchmarks.SingleOrDefault(entry => entry.Id == id);
        var script = InputScript.Load(Path.Combine(root, benchmark?.Script ?? $"samples/{id}/budget-script.json"));
        // Give the asynchronous sample reader more than one phase of the pad loop.
        if (playsSamples)
        {
            script = script with { MeasuredSteps = script.MeasuredSteps * 3 };
        }
        var build = benchmark is null ? FrameBudgetBuilds.Sample(id, "nes") : FrameBudgetBuilds.Project(benchmark.Project, "nes");
        List<string> states = [];
        List<string> otherStates = [];

        var target = new NesFrameTarget(build.RuntimeAbi) { StepObserver = (cpu, _) => states.Add(State(cpu.Ram, cpu.StackPointer)) };
        var measured = Measure(target);
        var other = Measure(new AprNesFrameTarget(target.FramePendingAddress(), nes => otherStates.Add(State(nes.Ram, nes.StackPointer))));

        output.WriteLine($"{id}, NesTestCpu: {measured.Summary}");
        output.WriteLine($"{id}, AprNes: {other.Summary}");
        Assert.Equal(states, otherStates);
        // #358: and both show the same frame, pixel by pixel, as each step ends, but for the boot's, which ends with no
        // frame drawn with the picture on: AprNes leaves its screen as it was at power-on.
        Assert.Equal(other.WarmupPictures.Skip(1), measured.WarmupPictures.Skip(1));
        Assert.Equal(other.Steps.Select(step => step.Picture), measured.Steps.Select(step => step.Picture));
        Assert.Equal(
            (measured.Summary.Overruns, measured.Summary.FewestStepsIn60Frames),
            (other.Summary.Overruns, other.Summary.FewestStepsIn60Frames));
        // The cycles each step costs more than its sprite DMA and the bytes of its samples explain: another read of the pad.
        var unexplained = measured.Steps.Zip(other.Steps, (ours, theirs) =>
        {
            Assert.True(theirs.Cycles >= ours.Cycles, $"NesTestCpu counts {ours.Cycles} cycles in a step of {theirs.Cycles}.");
            var samples = playsSamples ? ((theirs.Cycles / SampleBytePeriod) + 1) * SampleByteCycles : 0;
            return theirs.Cycles - ours.Cycles - DmaAlignment - samples;
        }).ToArray();
        Assert.All(unexplained, cycles => Assert.InRange(cycles, long.MinValue, playsSamples ? PadReadAgain : 0));
        // Equal RAM proves nothing about a spoiled read unless there was one.
        Assert.True(
            playsSamples == unexplained.Any(cycles => cycles > 0),
            playsSamples
                ? "No fetch spoiled a pad read, so this run no longer exercises the protection."
                : "A run without samples read the pad again.");

        FrameBudgetReport Measure(FrameTarget played) =>
            FrameBudgetMeasurement.Measure(played, build.Rom, buildReportPath: null, script, profiledSteps: 0, checkInput: false);
    }

    /// <summary>The console's work RAM, but for the bytes below the stack pointer, which hold no value of the program.</summary>
    private static string State(Func<ushort, byte> ram, byte stackPointer) =>
        Convert.ToHexString([.. Enumerable.Range(0, 0x800).Select(at => at >= 0x100 && at <= 0x100 + stackPointer ? (byte)0 : ram((ushort)at))]);
}
