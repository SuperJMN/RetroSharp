namespace RetroSharp.FrameBudget.Tests;

using Xunit;

/// <summary>
/// Each rule of <see cref="BenchmarkVerdict"/> on its own, from a Game Boy report that passes every
/// rule against its baseline; and the data of <c>benchmarks/</c>: every benchmark has its copy, its
/// README, a valid script and a baseline for each target it runs on.
/// </summary>
public sealed class BenchmarkVerdictTests
{
    private const double Frame = 70_224;
    private const double Line = 456;
    private const string BaselinePath = "benchmarks/game/baseline.json";

    private static readonly BenchmarkThresholds Thresholds = new(5, new Dictionary<string, double> { ["gb"] = 2 });

    private static readonly BenchmarkBaseline Baseline = new(40_000, 60_000);

    private static BenchmarkLimits Limits(BenchmarkBaseline? baseline, int? minimumSteps) => new(baseline, Thresholds, BaselinePath, minimumSteps);

    [Fact]
    public void A_measurement_within_every_rule_passes()
    {
        Assert.Empty(BenchmarkVerdict.Failures(Report(), Limits(Baseline, null)));
    }

    [Fact]
    public void A_step_that_overruns_its_frame_fails()
    {
        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(overruns: 1), Limits(Baseline, null)));

        Assert.Contains("1 of 300 steps overran their frame", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_heaviest_step_closer_to_its_frame_than_the_minimum_margin_fails()
    {
        // 1.5 scanlines left: within the frame, but under the Game Boy's minimum of 2.
        var heaviest = (long)(Frame - (1.5 * Line));
        var failures = BenchmarkVerdict.Failures(Report(max: heaviest), Limits(new BenchmarkBaseline(40_000, heaviest), null));

        var failure = Assert.Single(failures);
        Assert.Contains("leaves 1.5 scanlines before its frame ends, under the minimum of 2 for gb", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_with_a_minimum_of_steps_may_overrun_while_every_60_frames_hold_that_many()
    {
        // Three steps of 60 overran: 57 began in the 60 frames. The heaviest has no margin, which this rule replaces.
        var slow = Report(max: 80_000, overruns: 3, fewestSteps: 57);

        Assert.Empty(BenchmarkVerdict.Failures(slow, Limits(new BenchmarkBaseline(40_000, 80_000), 57)));

        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(max: 80_000, overruns: 4, fewestSteps: 56), Limits(new BenchmarkBaseline(40_000, 80_000), 57)));
        Assert.Contains("60 displayed frames of the measured play hold 56 steps, under the minimum of 57 for gb", failure, StringComparison.Ordinal);
        Assert.Contains("4 of 300 steps overran their frame", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_with_a_minimum_of_steps_fails_when_its_script_measures_no_60_frames_of_play()
    {
        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(fewestSteps: null), Limits(Baseline, 57)));

        Assert.Contains("measures no 60 displayed frames of play in a row", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_that_keep_their_frame_are_60_in_every_60_frames()
    {
        Assert.Equal(60, FrameBudgetSummary.FewestStepsIn60FramesOf(Steps(Enumerable.Repeat(1, 90)), Frame));
        // Exactly 60 frames of play are one window.
        Assert.Equal(60, FrameBudgetSummary.FewestStepsIn60FramesOf(Steps(Enumerable.Repeat(1, 60)), Frame));
    }

    [Fact]
    public void Each_step_that_takes_a_second_frame_leaves_one_step_less_in_the_60_frames_around_it()
    {
        // 100 steps; the 21st, 22nd and 41st take two frames each. The worst 60 frames hold all three.
        var frames = Enumerable.Range(0, 100).Select(step => step is 20 or 21 or 40 ? 2 : 1);

        Assert.Equal(57, FrameBudgetSummary.FewestStepsIn60FramesOf(Steps(frames), Frame));
    }

    [Theory]
    [InlineData(2, 58)]
    [InlineData(3, 57)]
    public void The_worst_60_frames_begin_on_the_frame_an_overrun_wastes(int framesOfALongStep, int fewest)
    {
        // Two long steps that begin 59 frames apart: the 60 frames from the first one's second frame hold the 57
        // short steps between them and the second long one, and of a step of three frames one frame less.
        int[] frames = [.. Enumerable.Repeat(1, 10), framesOfALongStep, .. Enumerable.Repeat(1, 59 - framesOfALongStep), framesOfALongStep, .. Enumerable.Repeat(1, 70)];

        Assert.Equal(fewest, FrameBudgetSummary.FewestStepsIn60FramesOf(Steps(frames), Frame));
    }

    [Fact]
    public void Frame_waits_that_end_a_few_cycles_apart_do_not_change_the_count()
    {
        var steps = Steps(Enumerable.Repeat(1, 90)).Select((step, index) => step with { Start = step.Start + (index % 3 * 40) }).ToArray();

        Assert.Equal(60, FrameBudgetSummary.FewestStepsIn60FramesOf(steps, Frame));
    }

    [Fact]
    public void Fewer_than_60_frames_of_play_in_a_row_give_no_count()
    {
        Assert.Null(FrameBudgetSummary.FewestStepsIn60FramesOf(Steps(Enumerable.Repeat(1, 59)), Frame));
        Assert.Null(FrameBudgetSummary.FewestStepsIn60FramesOf([], Frame));

        // A scene load every 40 steps: no 60 frames without one.
        var loads = Steps(Enumerable.Repeat(1, 100)).Select((step, index) => step with { DisplayOff = index % 40 == 39 }).ToArray();
        Assert.Null(FrameBudgetSummary.FewestStepsIn60FramesOf(loads, Frame));
    }

    [Fact]
    public void A_window_with_a_scene_load_is_left_out_of_the_count()
    {
        // The load, step 10, takes 30 frames; the 60 frames of play after it lose one step.
        var frames = Enumerable.Range(0, 100).Select(step => step == 10 ? 30 : step == 50 ? 2 : 1);
        var steps = Steps(frames).Select((step, index) => step with { DisplayOff = index == 10 }).ToArray();

        Assert.Equal(59, FrameBudgetSummary.FewestStepsIn60FramesOf(steps, Frame));
    }

    [Theory]
    [InlineData(42_100, 60_000, "mean")]
    [InlineData(40_000, 63_100, "heaviest")]
    public void Work_over_the_tolerance_above_its_baseline_fails_and_names_the_baseline_file(double mean, long max, string which)
    {
        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(mean, max), Limits(Baseline, null)));

        Assert.Contains($"the {which} step work", failure, StringComparison.Ordinal);
        Assert.Contains("(tolerance 5%)", failure, StringComparison.Ordinal);
        Assert.Contains(BaselinePath, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Work_within_the_tolerance_or_under_the_baseline_passes_and_a_large_saving_is_reported()
    {
        Assert.Empty(BenchmarkVerdict.Failures(Report(41_900, 62_900), Limits(Baseline, null)));
        Assert.Empty(BenchmarkVerdict.Improvements(Report(41_900, 62_900), Limits(Baseline, null)));
        // A saving within the tolerance is not worth a baseline change.
        Assert.Empty(BenchmarkVerdict.Improvements(Report(38_500, 57_500), Limits(Baseline, null)));

        var cheaper = Report(30_000, 50_000);
        Assert.Empty(BenchmarkVerdict.Failures(cheaper, Limits(Baseline, null)));
        Assert.Equal(2, BenchmarkVerdict.Improvements(cheaper, Limits(Baseline, null)).Count);
    }

    [Fact]
    public void A_reset_or_an_unsafe_video_write_fails()
    {
        var reset = Assert.Single(BenchmarkVerdict.Failures(Report(safety: FrameBudgetSafety.Of(1, [])), Limits(Baseline, null)));
        Assert.Contains("reset 1 times", reset, StringComparison.Ordinal);

        var write = Assert.Single(BenchmarkVerdict.Failures(Report(safety: FrameBudgetSafety.Of(0, ["VRAM $9800 on line 12"])), Limits(Baseline, null)));
        Assert.Contains("1 video writes landed while the picture was drawn: VRAM $9800 on line 12", write, StringComparison.Ordinal);
    }

    [Fact]
    public void A_script_that_no_longer_drives_gameplay_fails()
    {
        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(inputEffectFrom: 300), Limits(Baseline, null)));
        Assert.Contains("no longer drives gameplay", failure, StringComparison.Ordinal);

        var late = Assert.Single(BenchmarkVerdict.Failures(Report(inputEffectFrom: 12), Limits(Baseline, null)));
        Assert.Contains("only from measured step 12", late, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_without_a_baseline_fails_with_the_measured_numbers()
    {
        var failure = Assert.Single(BenchmarkVerdict.Failures(Report(), Limits(null, null)));

        Assert.Contains($"{BaselinePath} has no baseline for gb: measured mean 40000, heaviest 60000", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_benchmark_has_its_copy_readme_script_and_a_baseline_per_target()
    {
        var root = TestRepository.Root();
        var manifest = BenchmarkManifest.Load(root);

        Assert.NotEmpty(manifest.Benchmarks);
        Assert.Equal(
            manifest.Benchmarks.Select(benchmark => benchmark.Id).Order(StringComparer.Ordinal),
            Directory.EnumerateDirectories(Path.Combine(root, "benchmarks")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var benchmark in manifest.Benchmarks)
        {
            Assert.True(File.Exists(Path.Combine(root, benchmark.Project)), benchmark.Project);
            Assert.True(File.Exists(Path.Combine(root, benchmark.Readme)), benchmark.Readme);
            var script = InputScript.Load(Path.Combine(root, benchmark.Script));
            Assert.Contains(Enumerable.Range(0, script.TotalSteps), step => script.Held(step).Count > 0);
            foreach (var target in benchmark.Targets)
            {
                Assert.True(manifest.Thresholds.MinimumMarginLines.ContainsKey(target), $"benchmarks/manifest.json has no minimum margin for {target}.");
                Assert.True(benchmark.BaselineOf(root, target) is not null, $"{benchmark.Baseline} has no baseline for {target}.");
            }
        }
    }

    [Fact]
    public void A_frozen_copy_reads_no_file_outside_its_directory_but_the_sdk()
    {
        // Only the SDK it is measured with lies outside the copy: a shared asset that changed would
        // change the benchmark.
        var root = TestRepository.Root();
        var outside = BenchmarkManifest.Load(root).Benchmarks
            .SelectMany(benchmark => Directory.EnumerateFiles(Path.GetDirectoryName(Path.Combine(root, benchmark.Project))!, "*", SearchOption.AllDirectories))
            .Where(path => Path.GetExtension(path) is ".rcs" or ".json" or ".tmx" or ".tsx")
            .SelectMany(path => File.ReadLines(path).Select((text, index) => (Path: Path.GetRelativePath(root, path), Line: index + 1, Text: text)))
            .Where(line => line.Text.Contains("../", StringComparison.Ordinal) && !line.Text.Contains("../../sdk/", StringComparison.Ordinal))
            .Select(line => $"{line.Path}:{line.Line}: {line.Text.Trim()}")
            .ToArray();

        Assert.Empty(outside);
    }

    // Steps that take the given frames each, one after another: a step of two frames worked a frame and a third.
    private static StepWork[] Steps(IEnumerable<int> frames)
    {
        var steps = new List<StepWork>();
        var start = 1_000_000L;
        foreach (var taken in frames)
        {
            steps.Add(new StepWork((long)((taken - 0.7) * Frame), 100, start, 0, false));
            start += (long)(taken * Frame);
        }

        return [.. steps];
    }

    private static FrameBudgetReport Report(
        double mean = 40_000,
        long max = 60_000,
        int overruns = 0,
        FrameBudgetSafety? safety = null,
        int inputEffectFrom = 0,
        int? fewestSteps = 60)
    {
        const int measured = 300;
        var summary = new FrameBudgetSummary(
            mean,
            max,
            10_000,
            7,
            100,
            Frame - mean,
            Math.Round((Frame - mean) / Line, 1),
            Frame - max,
            Math.Round((Frame - max) / Line, 1),
            overruns,
            fewestSteps,
            []);
        return new FrameBudgetReport(
            "gb",
            "t-cycles",
            Frame,
            Line,
            144,
            120,
            measured,
            summary,
            safety ?? FrameBudgetSafety.Of(0, []),
            inputEffectFrom == 0,
            inputEffectFrom,
            null,
            null,
            [],
            [],
            []);
    }
}
