namespace RetroSharp.FrameBudget;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Whose game source a side was built from: the working tree's, or the base's own, because the working tree's does
/// not compile with the base compiler (<see cref="BaseOwn"/>) or because the working tree changes the game
/// (<see cref="BaseChanged"/>), so that the difference includes the game's changes.
/// </summary>
internal enum GameSource
{
    WorkingTree,
    BaseOwn,
    BaseChanged,
}

/// <summary>One build of a ROM: whose game source it is, and the report measuring it gave or why there is none.</summary>
internal sealed record MeasuredSide(
    GameSource Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] FrameBudgetReport? Report)
{
    /// <summary>Why the side's numbers are not shown: it was not measured, or its input did not drive every measured step.</summary>
    internal string? Problem => (Error, Report) switch
    {
        ({ } error, _) => $"NOT MEASURED: {error.Split('\n')[0]}",
        (_, { InputEffect: false } report) when report.InputEffectFrom < report.MeasuredSteps =>
            $"INPUT TOOK EFFECT ONLY FROM MEASURED STEP {report.InputEffectFrom}: the measured steps before it look as with an " +
            "idle pad, so they are not gameplay the script drives; numbers withheld. Raise warmupSteps.",
        (_, { InputEffect: false }) =>
            "INPUT HAS NO EFFECT: every measured step looks as with an idle pad, so the script does not reach gameplay; " +
            "numbers withheld. Pass a script for this game with --script.",
        _ => null,
    };
}

/// <summary>Both sides' summaries over the measured <paramref name="Steps"/> whose pictures agree: the same play. A summary is null when those steps hold no play.</summary>
internal sealed record SamePlay(IReadOnlyList<int> Steps, FrameBudgetSummary? Base, FrameBudgetSummary? Head);

/// <summary>
/// One ROM on one target played with <paramref name="Script"/>: the working tree's build and, with a base, the
/// base's, and, for a frozen benchmark played with its own script, the <paramref name="Limits"/> it is held to.
/// It says where the sides' pictures first differ, the same play over the measured steps whose pictures agree, and
/// draws them as text beside each other.
/// </summary>
internal sealed record FrameBudgetComparison(string Game, string Target, string Script, MeasuredSide Head, MeasuredSide? Base, BenchmarkLimits? Limits)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly (string Name, Func<FrameBudgetSummary, double> Value, bool Percent)[] Rows =
    [
        ("mean work", summary => summary.MeanCycles, true),
        ("heaviest work", summary => summary.MaxCycles, true),
        ("heaviest entry line", summary => summary.HeaviestEntryScanline, false),
        ("margin (mean)", summary => summary.MeanMarginCycles, true),
        ("margin (heaviest)", summary => summary.MinMarginCycles, true),
        ("margin lines (heaviest)", summary => summary.MinMarginLines, false),
        ("overruns", summary => summary.Overruns, false),
    ];

    private static readonly string[] SamePlayRows = ["mean work", "heaviest work", "overruns"];

    /// <summary>Whether every side was measured and its input drove every measured step.</summary>
    internal bool Measured => new[] { Head, Base }.All(side => side is null || (side.Error is null && side.Report?.InputEffect != false));

    /// <summary>
    /// The first step of the script, the warm-up's included, whose picture differs between the sides, when a measured
    /// step's does; null when every measured step shows the same picture or the sides cannot be compared.
    /// </summary>
    internal int? FirstDifference => Head.Report is { } head && Base?.Report is { } before ? First(head, before) : null;

    /// <summary>
    /// The same play, when the measured pictures differ on some steps and agree on others and neither side's numbers
    /// are withheld.
    /// </summary>
    internal SamePlay? SamePlay
    {
        get
        {
            if (Head.Problem is not null || Base?.Problem is not null || Head.Report is not { } head || Base?.Report is not { } before
                || First(head, before) is null)
            {
                return null;
            }

            var steps = Agreeing(head, before);
            return steps.Count == 0 ? null : new SamePlay(steps, Summary(before, steps), Summary(head, steps));
        }
    }

    /// <summary>A report on its own as text, as the comparison of a side without a base draws it.</summary>
    internal static string Table(string game, FrameBudgetReport report, BenchmarkLimits? limits = null) =>
        string.Join('\n', new FrameBudgetComparison(game, report.Target, "", new MeasuredSide(GameSource.WorkingTree, null, report), null, limits).Lines(0)) + "\n";

    /// <summary>The comparison as text, listing at most <paramref name="labels"/> code owners per list.</summary>
    internal IReadOnlyList<string> Lines(int labels)
    {
        var title = $"{Game} {Target}";
        // Whatever the base's line says, a base built from its own game source differs by the game too.
        string[] ownSource = Base is { Source: not GameSource.WorkingTree }
            ? [$"  base: {(Base.Source == GameSource.BaseOwn ? "the game does not compile with the base compiler" : "the working tree changes the game's source")}, " +
               "so the base side uses the base's own game source: the difference includes the game's changes"]
            : [];
        if (Head.Problem is { } problem)
        {
            // How the base fared says whether the change brought the problem.
            return [$"{title}: {problem}", .. Base is null ? [] : new[] { $"  base: {Base.Problem ?? MeasuredLine(Base.Report!.Summary)}" }, .. ownSource];
        }

        var head = Head.Report!;
        var lines = new List<string>
        {
            string.Create(Invariant, $"{title} ({head.Unit}, {head.MeasuredSteps} steps after {head.WarmupSteps}, frame {head.FrameCycles:G6}, vblank from line {head.VblankLine})"),
        };
        var before = Base?.Report;
        if (Base?.Problem is { } baseProblem)
        {
            // The base could not be measured: the working tree's numbers stand alone.
            lines.Add($"  base: {baseProblem}");
            before = null;
        }

        lines.AddRange(ownSource);
        lines.AddRange(DivergenceLines(head, before));
        lines.AddRange(Rows.Select(row => Row(row.Name, row.Value, row.Percent, head.Summary, before?.Summary)));
        lines.AddRange(StepsLines("fewest steps, 60 frames", head.Summary, before?.Summary));
        lines.AddRange(DisplayLines(head.Summary, before?.Summary));
        if (Limits is { } limits)
        {
            lines.AddRange(LimitLines(head, limits));
        }

        lines.AddRange(SafetyLines(head.Safety, before?.Safety));
        lines.AddRange(PictureLines(head, before));
        lines.AddRange(SamePlayLines(head.MeasuredSteps));
        if (head.Profile is not null || before?.Profile is not null)
        {
            lines.AddRange(ProfileLines(head, before, labels));
        }
        else if (head.CodeOwners == false)
        {
            lines.Add("  profile: the build report has no code owners; totals only");
        }

        return lines;
    }

    // Consecutive steps as one range: "120-123, 410".
    private static string Ranges(IReadOnlyList<int> steps)
    {
        var ranges = new List<string>();
        for (var start = 0; start < steps.Count;)
        {
            var end = start;
            while (end + 1 < steps.Count && steps[end + 1] == steps[end] + 1)
            {
                end++;
            }

            ranges.Add(end == start ? $"{steps[start]}" : $"{steps[start]}-{steps[end]}");
            start = end + 1;
        }

        return string.Join(", ", ranges);
    }

    private static FrameBudgetSummary? Summary(FrameBudgetReport report, IReadOnlyList<int> steps) =>
        FrameBudgetSummary.Of(report.Steps, steps, FrameTarget.Create(report.Target, runtimeAbiPath: null));

    // What the player saw as each step of the script ended, the warm-up's first.
    private static ulong[] Pictures(FrameBudgetReport report) => [.. report.WarmupPictures, .. report.Steps.Select(step => step.Picture)];

    // The steps of the script whose picture differs between the sides; null when the sides played scripts of different lengths.
    private static List<int>? Differing(FrameBudgetReport head, FrameBudgetReport before)
    {
        var (now, then) = (Pictures(head), Pictures(before));
        return now.Length != then.Length ? null : [.. Enumerable.Range(0, now.Length).Where(step => now[step] != then[step])];
    }

    // The measured steps whose picture agrees on both sides, counted from the first measured step.
    private static List<int> Agreeing(FrameBudgetReport head, FrameBudgetReport before)
    {
        var differing = Differing(head, before) ?? [];
        return [.. Enumerable.Range(0, head.Steps.Count).Where(step => !differing.Contains(head.WarmupSteps + step))];
    }

    private static int? First(FrameBudgetReport head, FrameBudgetReport before) =>
        Differing(head, before) is [var first, ..] && Agreeing(head, before).Count != head.Steps.Count ? first : null;

    private static string Where(int step, int warmup) =>
        $"step {step} of the script, " + (step < warmup ? "during the warm-up" : $"measured step {step - warmup}");

    private static string MeasuredLine(FrameBudgetSummary summary) =>
        $"measured: mean work {Number(summary.MeanCycles)}, heaviest work {Number(summary.MaxCycles)}";

    private static string Row(string name, Func<FrameBudgetSummary, double> read, bool percent, FrameBudgetSummary head, FrameBudgetSummary? before)
    {
        var value = read(head);
        if (before is null)
        {
            return $"  {name,-24}{Number(value),12}";
        }

        var then = read(before);
        var delta = value - then;
        var change = percent && then != 0 ? $" ({(delta * 100 / then).ToString("+0.0;-0.0;+0.0", Invariant)}%)" : "";
        return $"  {name,-24}{Number(then),12} -> {Number(value),10}  {Number(delta, sign: true)}{change}";
    }

    // The fewest steps any 60 displayed frames of the measured play held: what the overruns cost the player.
    private static IEnumerable<string> StepsLines(string name, FrameBudgetSummary head, FrameBudgetSummary? before)
    {
        static string Text(FrameBudgetSummary summary) => summary.FewestStepsIn60Frames?.ToString(Invariant) ?? "none";

        if (head.FewestStepsIn60Frames is null && before?.FewestStepsIn60Frames is null)
        {
            return [];
        }

        return [$"  {name,-24}" + (before is null ? $"{Text(head),12}" : $"{Text(before),12} -> {Text(head),10}")];
    }

    // The steps that ran with the display off: scene loads, which the work, margins and overruns leave out.
    private static IEnumerable<string> DisplayLines(FrameBudgetSummary head, FrameBudgetSummary? before)
    {
        static string Text(IReadOnlyList<int> off) => off.Count == 0 ? "none" : Ranges(off);

        if (head.DisplayOffSteps.Count == 0 && (before is null || before.DisplayOffSteps.Count == 0))
        {
            return [];
        }

        var value = before is null ? Text(head.DisplayOffSteps) : $"{Text(before.DisplayOffSteps)} -> {Text(head.DisplayOffSteps)}";
        return [$"  {"display off (steps)",-24}{value}: scene loads, left out of the work, margins and overruns"];
    }

    // The benchmark's baseline, and each failure of its verdict.
    private static IEnumerable<string> LimitLines(FrameBudgetReport head, BenchmarkLimits limits)
    {
        var heldTo = limits.MinimumSteps is { } steps
            ? $"at least {steps} steps in {FrameBudgetSummary.WindowFrames} frames"
            : limits.Thresholds.MinimumMarginLines.TryGetValue(head.Target, out var minimum) ? $"minimum margin {Number(minimum)} lines" : "no minimum margin";
        var baseline = limits.Baseline is { } held
            ? $"mean {Number(held.MeanCycles)}, heaviest {Number(held.MaxCycles)}, tolerance {Number(limits.Thresholds.CostTolerancePercent)}%, {heldTo}"
            : $"none for {head.Target} in {limits.BaselinePath}";
        return [$"  {"baseline",-24}{baseline}", .. BenchmarkVerdict.Failures(head, limits).Select(failure => $"  {"over the threshold",-24}{failure.TrimEnd('.')}: FrozenBenchmarkTests fails")];
    }

    private static IEnumerable<string> SafetyLines(FrameBudgetSafety head, FrameBudgetSafety? before)
    {
        static string Text(FrameBudgetSafety safety) => $"{safety.Resets} / {safety.UnsafeVideoWrites}";

        var value = before is null ? Text(head) : $"{Text(before)} -> {Text(head)}";
        return [$"  {"resets / unsafe writes",-24}{value,12}", .. head.Examples.Select(example => $"    {example}")];
    }

    // Before the rows, when the sides' measured pictures differ: from which step the rows compare different play.
    private static IEnumerable<string> DivergenceLines(FrameBudgetReport head, FrameBudgetReport? before)
    {
        if (before is null || First(head, before) is not { } first)
        {
            return [];
        }

        return [Agreeing(head, before).Count == 0
            ? $"  pictures differ from {Where(first, head.WarmupSteps)}: every row compares different play"
            : $"  pictures differ from {Where(first, head.WarmupSteps)}: the rows compare different play, \"same play\" the measured steps that show the same picture on both sides"];
    }

    // Whether both sides showed the same picture as each measured step ended, and the first step of the script whose picture differs.
    private static IEnumerable<string> PictureLines(FrameBudgetReport head, FrameBudgetReport? before)
    {
        if (before is null)
        {
            return [];
        }

        if (Differing(head, before) is not { } differing)
        {
            return [$"  {"picture",-24}not comparable: the sides measured {before.Steps.Count} and {head.Steps.Count} steps"];
        }

        var measured = head.Steps.Count;
        var measuredDiffering = measured - Agreeing(head, before).Count;
        var picture = measuredDiffering == 0
            ? $"same as the base on all {measured} measured steps" + (differing.Count > 0 ? $"; the warm-up's differs from its step {differing[0]}" : "")
            : $"DIFFERS from the base on {measuredDiffering} of {measured} measured steps, first on {Where(differing[0], head.WarmupSteps)}";
        return [$"  {"picture",-24}{picture}", .. LateLines(head, before, differing)];
    }

    // Which of the first step whose picture differs and the step before it ran late on each side: their frame wait did
    // not wait, so the next step began late in its frame. A difference where neither did came on steps in time.
    private static IEnumerable<string> LateLines(FrameBudgetReport head, FrameBudgetReport before, List<int> differing)
    {
        if (differing.Count == 0)
        {
            return [];
        }

        int[] around = [.. new[] { differing[0] - 1, differing[0] }.Where(step => step >= 0)];
        string Late(FrameBudgetReport report) => around.Where(report.LateSteps.Contains).ToList() is { Count: > 0 } late ? Ranges(late) : "none";

        var label = $"late {(around.Length > 1 ? "steps" : "step")} {Ranges(around)}";
        return [$"  {label,-24}base {Late(before)}, working tree {Late(head)} (frame wait did not wait)"];
    }

    private IEnumerable<string> SamePlayLines(int measuredSteps)
    {
        if (SamePlay is not { } same)
        {
            return [];
        }

        var title = $"  same play, {same.Steps.Count} of {measuredSteps} measured steps ({Ranges(same.Steps)}), the same picture on both sides";
        if (same.Base is null || same.Head is null)
        {
            var side = same.Base is null && same.Head is null ? "either side" : same.Base is null ? "the base" : "the working tree";
            return [$"{title}: no step of play on {side}, only scene loads"];
        }

        return
        [
            $"{title}:",
            .. Rows.Where(row => SamePlayRows.Contains(row.Name)).Select(row => Row($"  {row.Name}", row.Value, row.Percent, same.Head, same.Base)),
            .. StepsLines("  fewest steps, 60 frames", same.Head, same.Base),
        ];
    }

    // The owners of the profiled steps, per step on the mean, and those of the heaviest step; beside a base, each
    // side's heaviest step's owners and the largest changes of the mean and of the working tree's heaviest step.
    private static IEnumerable<string> ProfileLines(FrameBudgetReport head, FrameBudgetReport? before, int labels)
    {
        var now = PerStep(head.Profile);
        if (before is null)
        {
            return [$"  profile ({head.Profile!.Steps} steps, per step):", .. OwnerLines(now, labels), .. HeaviestLines(head, "", labels)];
        }

        var then = PerStep(before.Profile);
        if (now.Count == 0 || then.Count == 0)
        {
            return [$"  profile: the {(then.Count == 0 ? "base" : "working tree")} build report has no code owners; totals only"];
        }

        var lines = new List<string> { "  profile per step, largest changes:" };
        lines.AddRange(ChangeLines(then, now, labels));
        lines.AddRange(HeaviestLines(before, "base's ", labels));
        lines.AddRange(HeaviestLines(head, "working tree's ", labels));
        var step = head.Summary.HeaviestStep;
        if (StepOwners(before, step) is { } beforeStep && StepOwners(head, step) is { } headStep)
        {
            lines.Add($"  step {step}, largest changes:");
            lines.AddRange(ChangeLines(beforeStep, headStep, labels));
        }

        return lines;
    }

    private static IEnumerable<string> HeaviestLines(FrameBudgetReport report, string side, int labels)
    {
        var step = report.Summary.HeaviestStep;
        var title = $"  {side}heaviest step {step} ({Number(report.Summary.MaxCycles)})";
        return StepOwners(report, step) is { } owners
            ? [$"{title}, owners:", .. OwnerLines(owners, labels)]
            : [$"{title}: not profiled, past --profile-steps"];
    }

    // The cycles of each owner of one measured step, null when it was not profiled.
    private static Dictionary<string, double>? StepOwners(FrameBudgetReport report, int step) =>
        step < report.Steps.Count && report.Steps[step].Owners is { } owners
            ? owners.ToDictionary(owner => owner.Label, owner => (double)owner.Cycles, StringComparer.Ordinal)
            : null;

    private static Dictionary<string, double> PerStep(FrameBudgetProfile? profile) =>
        profile?.Labels.ToDictionary(label => label.Label, label => Math.Round(label.Cycles / (double)profile.Steps, 1), StringComparer.Ordinal) ?? [];

    private static IEnumerable<string> OwnerLines(Dictionary<string, double> owners, int labels) =>
        owners.OrderByDescending(owner => owner.Value).ThenBy(owner => owner.Key, StringComparer.Ordinal).Take(labels)
            .Select(owner => $"    {Number(owner.Value),10}  {owner.Key}");

    // The owners whose cycles changed most, largest change first, the unchanged left out.
    private static IEnumerable<string> ChangeLines(Dictionary<string, double> before, Dictionary<string, double> after, int labels) =>
        before.Keys.Union(after.Keys)
            .Select(label => (Label: label, Then: before.GetValueOrDefault(label), Now: after.GetValueOrDefault(label)))
            .OrderByDescending(change => Math.Abs(change.Now - change.Then)).ThenBy(change => change.Label, StringComparer.Ordinal)
            .Take(labels)
            .Where(change => change.Then != change.Now)
            .Select(change => $"    {Number(change.Then),10} -> {Number(change.Now),10}  {Number(change.Now - change.Then, sign: true),9}  {change.Label}");

    private static string Number(double value, bool sign = false)
    {
        var text = value.ToString(sign ? "+#,##0.0;-#,##0.0;+0.0" : "#,##0.0", Invariant);
        return text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;
    }
}

/// <summary>
/// What the compare command reads: the measurements <c>tools/perf/frame_budget.py</c> built and measured, each side's
/// report as the tool wrote it, whose game source it is and why it has none, and how they were chosen; see the usage
/// text in Program.cs.
/// </summary>
internal sealed record ComparisonPlan(string Repository, string? Compare, string? Script, bool Benchmarks, IReadOnlyList<FrameBudgetComparison> Comparisons)
{
    /// <summary>0 when every side was measured and its input drove every measured step, 1 when not.</summary>
    internal int Status => Comparisons.All(comparison => comparison.Measured) ? 0 : 1;

    /// <summary>
    /// Reads a plan and each side's report. Frozen benchmarks played with their own scripts (no <c>script</c>) are
    /// held to their limits, from the repository's <c>benchmarks/manifest.json</c>.
    /// </summary>
    internal static ComparisonPlan Load(string path)
    {
        var plan = JsonSerializer.Deserialize<WrittenPlan>(File.ReadAllText(path), FrameBudgetReport.JsonOptions)
            ?? throw new InvalidDataException($"{path} is empty.");
        var manifest = plan.Benchmarks && plan.Script is null ? BenchmarkManifest.Load(plan.Repository) : null;
        return new ComparisonPlan(
            plan.Repository,
            plan.Compare,
            plan.Script,
            plan.Benchmarks,
            [
                .. plan.Measurements.Select(measurement => new FrameBudgetComparison(
                    measurement.Game,
                    measurement.Target,
                    measurement.Script,
                    Side(measurement.Head),
                    measurement.Base is null ? null : Side(measurement.Base),
                    manifest?.LimitsOf(plan.Repository, measurement.Game, measurement.Target))),
            ]);
    }

    /// <summary>
    /// Stores each comparison's working tree work as its benchmark's baseline, and returns the files written.
    /// </summary>
    internal static IReadOnlyList<string> WriteBaselines(string repository, IEnumerable<FrameBudgetComparison> comparisons) =>
    [
        .. comparisons.Select(comparison => (comparison.Limits
                ?? throw new ArgumentException("--write-baseline needs frozen benchmarks played with their own scripts."))
            .WriteBaseline(repository, comparison.Head.Report!)).Distinct(StringComparer.Ordinal),
    ];

    /// <summary>The comparisons as text, at most <paramref name="labels"/> code owners per list.</summary>
    internal string Text(int labels)
    {
        var scripts = Script is null ? "each benchmark's own script" : $"script {System.IO.Path.GetFileName(Script)}";
        var lines = new List<string>
        {
            $"Frame budget{(Benchmarks ? ", frozen benchmarks" : "")}, {scripts}" + (Compare is null ? "" : $", base: merge base with {Compare}"),
        };
        foreach (var comparison in Comparisons)
        {
            lines.Add("");
            lines.AddRange(comparison.Lines(labels));
        }

        return string.Join('\n', lines) + "\n";
    }

    /// <summary>The comparisons as JSON: each side's source, error and report, where the pictures first differ, and the same play.</summary>
    internal string Json() => FrameBudgetReport.WriteJson(Comparisons.Select(comparison => new WrittenComparison(
        comparison.Game, comparison.Target, comparison.Script, comparison.Head, comparison.Base, comparison.FirstDifference, comparison.SamePlay)));

    private static MeasuredSide Side(WrittenSide side) =>
        new(side.Source, side.Error, side.Report is null ? null : FrameBudgetReport.Read(File.ReadAllText(side.Report)));

    private sealed record WrittenPlan(string Repository, string? Compare, string? Script, bool Benchmarks, IReadOnlyList<WrittenMeasurement> Measurements);

    private sealed record WrittenMeasurement(string Game, string Target, string Script, WrittenSide Head, WrittenSide? Base);

    private sealed record WrittenSide(GameSource Source, string? Error, string? Report);

    // A comparison as --json prints it, a missing base, difference or same play as null.
    private sealed record WrittenComparison(
        string Game,
        string Target,
        string Script,
        MeasuredSide Head,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] MeasuredSide? Base,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? FirstDifferingStep,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] SamePlay? SamePlay);
}

/// <summary>The compare command: reads a plan, prints its comparisons and, when asked, writes the baselines.</summary>
internal static class CompareCommand
{
    internal static int Run(string[] args)
    {
        string? path = null;
        var labels = 15;
        var json = false;
        var writeBaseline = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--labels" when index + 1 < args.Length && int.TryParse(args[index + 1], out var number) && number >= 0:
                    labels = number;
                    index++;
                    break;
                case "--labels":
                    throw new ArgumentException("--labels needs a number of owners, 0 or more.");
                case "--json": json = true; break;
                case "--write-baseline": writeBaseline = true; break;
                case var option when option.StartsWith("--", StringComparison.Ordinal) || path is not null:
                    throw new ArgumentException($"Unknown compare argument '{option}'.");
                case var plan: path = plan; break;
            }
        }

        var read = ComparisonPlan.Load(path ?? throw new ArgumentException("compare needs the plan file."));
        Console.Out.Write(json ? read.Json() : read.Text(labels));
        if (!writeBaseline || read.Status != 0)
        {
            if (writeBaseline)
            {
                Console.Error.WriteLine("Baselines not written: a benchmark could not be measured or its script did not drive it.");
            }

            return read.Status;
        }

        foreach (var written in ComparisonPlan.WriteBaselines(read.Repository, read.Comparisons))
        {
            Console.Error.WriteLine($"Wrote {Path.GetRelativePath(read.Repository, written).Replace('\\', '/')}");
        }

        return 0;
    }
}
