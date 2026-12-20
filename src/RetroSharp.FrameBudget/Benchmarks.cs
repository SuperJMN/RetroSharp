namespace RetroSharp.FrameBudget;

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// The frozen benchmarks of <c>benchmarks/manifest.json</c>: each one a copy of a reference game with
/// its own input script and, per target, a baseline of the mean and heaviest step work; and the
/// thresholds every benchmark is held to.
/// </summary>
internal sealed record BenchmarkManifest(BenchmarkThresholds Thresholds, IReadOnlyList<Benchmark> Benchmarks)
{
    internal const string Path = "benchmarks/manifest.json";

    internal static BenchmarkManifest Load(string repositoryRoot)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(repositoryRoot, Path)));
        var root = document.RootElement;
        var minimum = root.GetProperty("minimumMarginLines").EnumerateObject()
            .ToDictionary(target => target.Name, target => target.Value.GetDouble(), StringComparer.Ordinal);
        var thresholds = new BenchmarkThresholds(root.GetProperty("costTolerancePercent").GetDouble(), minimum);
        var benchmarks = root.GetProperty("benchmarks").EnumerateArray()
            .Select(entry => new Benchmark(
                entry.GetProperty("id").GetString()!,
                entry.GetProperty("path").GetString()!,
                entry.GetProperty("readme").GetString()!,
                entry.GetProperty("script").GetString()!,
                entry.GetProperty("baseline").GetString()!,
                entry.GetProperty("targets").EnumerateArray().Select(target => target.GetString()!).ToArray(),
                entry.TryGetProperty("minimumStepsIn60Frames", out var steps)
                    ? steps.EnumerateObject().ToDictionary(target => target.Name, target => target.Value.GetInt32(), StringComparer.Ordinal)
                    : null))
            .ToArray();
        return new BenchmarkManifest(thresholds, benchmarks);
    }

    /// <summary>What the benchmark <paramref name="id"/> is held to on <paramref name="target"/>.</summary>
    internal BenchmarkLimits LimitsOf(string repositoryRoot, string id, string target)
    {
        var benchmark = Benchmarks.SingleOrDefault(entry => entry.Id == id)
            ?? throw new ArgumentException($"{Path} names no benchmark '{id}'.");
        return new BenchmarkLimits(benchmark.BaselineOf(repositoryRoot, target), Thresholds, benchmark.Baseline, benchmark.MinimumStepsOn(target));
    }
}

/// <summary>
/// A frozen copy: its project, README, input script and baseline, relative to the repository root, and, for a copy
/// whose play may overrun a frame now and then, the steps each target must still take in 60 displayed frames.
/// </summary>
internal sealed record Benchmark(
    string Id,
    string Project,
    string Readme,
    string Script,
    string Baseline,
    IReadOnlyList<string> Targets,
    IReadOnlyDictionary<string, int>? MinimumStepsIn60Frames)
{
    /// <summary>
    /// The steps <paramref name="target"/> must take in any 60 displayed frames of the measured play, or null when
    /// the copy is held to the rule of every other one: no step overruns its frame.
    /// </summary>
    internal int? MinimumStepsOn(string target) =>
        MinimumStepsIn60Frames is { } minimum && minimum.TryGetValue(target, out var steps) ? steps : null;

    /// <summary>The baseline of <paramref name="target"/>, or null when baseline.json, written or not yet, has none.</summary>
    internal BenchmarkBaseline? BaselineOf(string repositoryRoot, string target)
    {
        var path = System.IO.Path.Combine(repositoryRoot, Baseline);
        if (!File.Exists(path))
        {
            return null;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.TryGetProperty("targets", out var targets) && targets.TryGetProperty(target, out var entry)
            ? new BenchmarkBaseline(entry.GetProperty("meanCycles").GetDouble(), entry.GetProperty("maxCycles").GetInt64())
            : null;
    }
}

/// <summary>
/// What one benchmark is held to on one target: its <paramref name="Baseline"/> there (null when
/// <paramref name="BaselinePath"/> has none), the manifest's <paramref name="Thresholds"/> and, for a copy whose play
/// may overrun a frame now and then, the <paramref name="MinimumSteps"/> it must take in any 60 displayed frames.
/// </summary>
internal sealed record BenchmarkLimits(BenchmarkBaseline? Baseline, BenchmarkThresholds Thresholds, string BaselinePath, int? MinimumSteps)
{
    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true,
        // The baselines' descriptions are prose: keep their apostrophes and backquotes as written.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Stores the mean and heaviest work of <paramref name="report"/> as its target's baseline in the file at
    /// <see cref="BaselinePath"/> under <paramref name="repositoryRoot"/>, keeping the rest of the file, and returns
    /// the file's path.
    /// </summary>
    internal string WriteBaseline(string repositoryRoot, FrameBudgetReport report)
    {
        var path = System.IO.Path.Combine(repositoryRoot, BaselinePath);
        var file = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        var targets = file["targets"]?.AsObject() ?? [];
        targets[report.Target] = new JsonObject
        {
            ["unit"] = report.Unit,
            ["meanCycles"] = report.Summary.MeanCycles,
            ["maxCycles"] = report.Summary.MaxCycles,
        };
        var sorted = new JsonObject();
        foreach (var target in targets.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToList())
        {
            var value = targets[target];
            targets.Remove(target);
            sorted[target] = value;
        }

        file["targets"] = sorted;
        File.WriteAllText(path, file.ToJsonString(Written) + "\n");
        return path;
    }
}

/// <summary>
/// What every benchmark is held to: its mean and heaviest work at most <see cref="CostTolerancePercent"/>
/// over the baseline, and the heaviest step at least <see cref="MinimumMarginLines"/> scanlines short
/// of its frame on each target.
/// </summary>
internal sealed record BenchmarkThresholds(double CostTolerancePercent, IReadOnlyDictionary<string, double> MinimumMarginLines);

/// <summary>The mean and heaviest step work a benchmark measured on one target when its baseline was set.</summary>
internal sealed record BenchmarkBaseline(double MeanCycles, long MaxCycles);

/// <summary>
/// Judges one measurement of a benchmark by what a player would notice: a step that overruns its
/// frame and a heaviest step closer to missing its frame than the minimum margin or, for a copy with
/// a minimum of steps in 60 displayed frames, fewer steps than that in any of them; work that grew past
/// the tolerance over the baseline, a reset, an unsafe video write, or a script that no longer
/// drives gameplay. Cost under the baseline never fails; <see cref="Improvements"/> says when it is
/// low enough to lower the baseline.
/// </summary>
internal static class BenchmarkVerdict
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static IReadOnlyList<string> Failures(FrameBudgetReport report, BenchmarkLimits limits)
    {
        var (baseline, thresholds, baselinePath, minimumStepsIn60Frames) = limits;
        var failures = new List<string>();
        var summary = report.Summary;
        if (report.InputEffect == false)
        {
            failures.Add(report.InputEffectFrom < report.MeasuredSteps
                ? $"the script's input changes the picture only from measured step {report.InputEffectFrom}: the steps before it are not gameplay the script drives."
                : "the script's input changes nothing the player sees: it no longer drives gameplay.");
        }

        if (minimumStepsIn60Frames is { } minimumSteps)
        {
            if (summary.FewestStepsIn60Frames is not { } fewest)
            {
                failures.Add($"the script measures no {FrameBudgetSummary.WindowFrames} displayed frames of play in a row to count {report.Target}'s steps over.");
            }
            else if (fewest < minimumSteps)
            {
                failures.Add(string.Format(
                    Invariant,
                    "{0} displayed frames of the measured play hold {1} steps, under the minimum of {2} for {3}: {4} of {5} steps overran their frame of {6:0.#} {7}, the heaviest, step {8}, with {9} (the player sees the game slow down).",
                    FrameBudgetSummary.WindowFrames, fewest, minimumSteps, report.Target, summary.Overruns, report.MeasuredSteps, report.FrameCycles, report.Unit, summary.HeaviestStep, summary.MaxCycles));
            }
        }
        else
        {
            if (summary.Overruns > 0)
            {
                failures.Add(string.Format(
                    Invariant,
                    "{0} of {1} steps overran their frame of {2:0.#} {3}: the heaviest, step {4}, did {5} (the player sees a dropped frame).",
                    summary.Overruns, report.MeasuredSteps, report.FrameCycles, report.Unit, summary.HeaviestStep, summary.MaxCycles));
            }

            if (thresholds.MinimumMarginLines.TryGetValue(report.Target, out var minimum) && summary.MinMarginLines < minimum)
            {
                failures.Add(string.Format(
                    Invariant,
                    "the heaviest step leaves {0:0.#} scanlines before its frame ends, under the minimum of {1:0.#} for {2} (it entered its frame wait on line {3}).",
                    summary.MinMarginLines, minimum, report.Target, summary.HeaviestEntryScanline));
            }
        }

        if (baseline is null)
        {
            failures.Add($"{baselinePath} has no baseline for {report.Target}: measured mean {summary.MeanCycles.ToString("0.#", Invariant)}, heaviest {summary.MaxCycles}.");
        }
        else
        {
            var factor = 1 + (thresholds.CostTolerancePercent / 100);
            AddCost(failures, "mean", summary.MeanCycles, baseline.MeanCycles, factor, thresholds, report.Unit, baselinePath);
            AddCost(failures, "heaviest", summary.MaxCycles, baseline.MaxCycles, factor, thresholds, report.Unit, baselinePath);
        }

        if (report.Safety.Resets > 0)
        {
            failures.Add($"the program reset {report.Safety.Resets} times after power-on.");
        }

        if (report.Safety.UnsafeVideoWrites > 0)
        {
            failures.Add($"{report.Safety.UnsafeVideoWrites} video writes landed while the picture was drawn: {string.Join(", ", report.Safety.Examples)}.");
        }

        return failures;
    }

    /// <summary>The costs measured more than the tolerance under the baseline: the baseline can be lowered.</summary>
    internal static IReadOnlyList<string> Improvements(FrameBudgetReport report, BenchmarkLimits limits)
    {
        var (baseline, thresholds, _, _) = limits;
        if (baseline is null)
        {
            return [];
        }

        var factor = 1 - (thresholds.CostTolerancePercent / 100);
        var improvements = new List<string>();
        if (report.Summary.MeanCycles < baseline.MeanCycles * factor)
        {
            improvements.Add(string.Format(Invariant, "mean {0:0.#} is {1:0.0}% under its baseline {2:0.#}", report.Summary.MeanCycles, Percent(report.Summary.MeanCycles, baseline.MeanCycles), baseline.MeanCycles));
        }

        if (report.Summary.MaxCycles < baseline.MaxCycles * factor)
        {
            improvements.Add(string.Format(Invariant, "heaviest {0} is {1:0.0}% under its baseline {2}", report.Summary.MaxCycles, Percent(report.Summary.MaxCycles, baseline.MaxCycles), baseline.MaxCycles));
        }

        return improvements;
    }

    private static void AddCost(
        List<string> failures,
        string name,
        double measured,
        double baseline,
        double factor,
        BenchmarkThresholds thresholds,
        string unit,
        string baselinePath)
    {
        if (measured > baseline * factor)
        {
            failures.Add(string.Format(
                Invariant,
                "the {0} step work is {1:0.#} {2}, {3:+0.0}% over its baseline of {4:0.#} (tolerance {5:0.#}%). " +
                "A change that costs this on purpose raises the baseline in {6} as an explicit, reviewed decision.",
                name, measured, unit, -Percent(measured, baseline), baseline, thresholds.CostTolerancePercent, baselinePath));
        }
    }

    // How far under the baseline a measurement is, in percent of the baseline (negative: over it).
    private static double Percent(double measured, double baseline) => (baseline - measured) * 100 / baseline;
}
