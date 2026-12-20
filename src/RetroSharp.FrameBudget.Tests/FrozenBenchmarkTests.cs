namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The frozen copies of the reference games under <c>benchmarks/</c>, each played on every target
/// with its own input script, as <c>python3 tools/perf/frame_budget.py --benchmarks</c> measures
/// them, and judged by <see cref="BenchmarkVerdict"/>: no step overruns its frame and the heaviest one
/// keeps the minimum margin to its frame (or, for a copy with a minimum of steps in 60 displayed
/// frames, every 60 frames of its play hold that many), the mean and heaviest work stay within the tolerance over
/// the baseline, the run neither resets nor writes video memory while the picture is drawn, and the
/// script drives gameplay through every measured step. The copies do not change, so a failure is the
/// compiler's, the SDK's or the runtime's.
/// </summary>
[LongRunning]
public sealed class FrozenBenchmarkTests(ITestOutputHelper output)
{
    private static readonly Lazy<BenchmarkManifest> Manifest = new(() => BenchmarkManifest.Load(TestRepository.Root()));

    public static TheoryData<string, string> Benchmarks()
    {
        var data = new TheoryData<string, string>();
        foreach (var target in FrameBudgetBuilds.Targets)
        {
            foreach (var benchmark in Manifest.Value.Benchmarks.Where(benchmark => benchmark.Targets.Contains(target)))
            {
                data.Add(benchmark.Id, target);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Benchmarks))]
    public void A_frozen_benchmark_keeps_its_frame_budget(string benchmark, string target) => KeepsItsFrameBudget(benchmark, target, output);

    private static void KeepsItsFrameBudget(string id, string target, ITestOutputHelper output)
    {
        var root = TestRepository.Root();
        var manifest = Manifest.Value;
        var benchmark = manifest.Benchmarks.Single(entry => entry.Id == id);
        var script = InputScript.Load(Path.Combine(root, benchmark.Script));
        var limits = manifest.LimitsOf(root, id, target);

        var report = FrameBudgetBuilds.Project(benchmark.Project, target).Measure(script, checkInput: true);

        var table = FrameBudgetComparison.Table(id, report, limits);
        output.WriteLine(table);
        foreach (var improvement in BenchmarkVerdict.Improvements(report, limits))
        {
            output.WriteLine($"Lower {benchmark.Baseline} for {target}: {improvement}.");
        }

        Assert.Equal(script.MeasuredSteps, report.Steps.Count);
        var failures = BenchmarkVerdict.Failures(report, limits);
        Assert.True(
            failures.Count == 0,
            $"{id} on {target}:\n  {string.Join("\n  ", failures)}\nMeasured with {benchmark.Script}:\n{table}" +
            $"Measure it again with: python3 tools/perf/frame_budget.py --benchmarks {id} --target {target} --profile");
        if (target == "nes")
        {
            output.WriteLine($"NES stack low-water mark: ${report.Safety.StackLowWaterAddress:X4}");
            Assert.True(
                report.Safety.StackLowWaterAddress is { } lowWater && lowWater > 0x01C0,
                $"{id} on nes: stack low-water mark ${report.Safety.StackLowWaterAddress:X4} did not stay above $01C0.");
        }
    }
}
