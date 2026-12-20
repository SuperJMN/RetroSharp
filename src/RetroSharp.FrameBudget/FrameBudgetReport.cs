namespace RetroSharp.FrameBudget;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// What a run measured, in the target's own cycles: each measured step's work, the scanline its
/// frame wait began on and whether it ran with the display off; over the steps of play (the others
/// load a scene), the mean and heaviest work, the margin left to the frame budget (one frame's
/// cycles, and the scanlines they make) and how many steps overran it; whether the script's input
/// changed what the player sees from the first measured step on (<see cref="InputEffectFrom"/> is
/// the first measured step it changed, the step count when none); the resets and unsafe video
/// writes of the whole run (<see cref="FrameBudgetSafety"/>); and, when profiled, the cycles
/// of each code owner over the profiled steps and in each of them (<see cref="CodeOwners"/> says whether the build
/// report had the owners a profile needs); and what the player saw as each warm-up step ended
/// (<see cref="WarmupPictures"/>), beside each measured step's picture, so that two plays of the script can be told
/// apart from its first step on; and the steps of the script, counted from its start with the warm-up's, whose frame
/// wait did not wait (<see cref="LateSteps"/>): they ran past the frame they were given, so the next step began late
/// in its frame.
/// </summary>
internal sealed record FrameBudgetReport(
    string Target,
    string Unit,
    double FrameCycles,
    double LineCycles,
    int VblankLine,
    int WarmupSteps,
    int MeasuredSteps,
    FrameBudgetSummary Summary,
    FrameBudgetSafety Safety,
    bool? InputEffect,
    int? InputEffectFrom,
    bool? CodeOwners,
    FrameBudgetProfile? Profile,
    IReadOnlyList<ulong> WarmupPictures,
    IReadOnlyList<int> LateSteps,
    IReadOnlyList<StepWork> Steps)
{
    /// <summary>How the tool writes and reads its JSON: reports, comparisons and the compare command's plan.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal static FrameBudgetReport Create(
        FrameTarget target,
        InputScript script,
        StepRecorder recorder,
        FrameBudgetSafety safety,
        int? inputEffectFrom,
        bool codeOwners,
        bool profiled)
    {
        var steps = recorder.Measured;
        var summary = FrameBudgetSummary.Of(steps, [.. Enumerable.Range(0, steps.Count)], target) ?? throw new InvalidOperationException(
            $"Every measured step ran with the display off, as a scene load does: the script measures no play. " +
            "Raise warmupSteps past the load.");
        FrameBudgetProfile? profile = null;
        if (profiled && codeOwners)
        {
            var profiledSteps = steps.Take(recorder.ProfiledSteps).ToList();
            var labels = LabelCycles.Of(profiledSteps
                .SelectMany(step => step.Owners ?? [])
                .GroupBy(owner => owner.Label, StringComparer.Ordinal)
                .ToDictionary(owner => owner.Key, owner => owner.Sum(each => each.Cycles), StringComparer.Ordinal));
            profile = new FrameBudgetProfile(recorder.ProfiledSteps, profiledSteps.Sum(step => step.Cycles), labels);
        }

        return new FrameBudgetReport(
            target.Id,
            target.Unit,
            Math.Round(target.FrameCycles, 2),
            Math.Round(target.LineCycles, 2),
            target.VBlankLine,
            script.WarmupSteps,
            script.MeasuredSteps,
            summary,
            safety,
            inputEffectFrom is null ? null : inputEffectFrom == 0,
            inputEffectFrom,
            profiled ? codeOwners : null,
            profile,
            recorder.WarmupPictures,
            recorder.LateSteps,
            steps);
    }

    /// <summary>A report as <see cref="ToJson"/> wrote it, read back.</summary>
    internal static FrameBudgetReport Read(string json) =>
        JsonSerializer.Deserialize<FrameBudgetReport>(json, JsonOptions) ?? throw new InvalidDataException("The report is empty.");

    internal string ToJson() => WriteJson(this);

    /// <summary>A report, or a part of one, as the tool prints it.</summary>
    internal static string WriteJson<T>(T value) => JsonSerializer.Serialize(value, JsonOptions) + "\n";
}

/// <summary>
/// The measured steps at a glance. The work, margins and overruns are those of the steps of play: a
/// step that ran with the display off loads a scene, its index is in <see cref="DisplayOffSteps"/>,
/// and nothing else counts it. Margins are the frame budget less the work, in cycles and in
/// scanlines; a negative margin is an overrun. <see cref="FewestStepsIn60Frames"/> is what the overruns cost the
/// player: the fewest steps the game took in any 60 displayed frames of the measured play, 60 when no step
/// overran; null when the steps measure no 60 frames of play in a row.
/// </summary>
internal sealed record FrameBudgetSummary(
    double MeanCycles,
    long MaxCycles,
    long MinCycles,
    int HeaviestStep,
    int HeaviestEntryScanline,
    double MeanMarginCycles,
    double MeanMarginLines,
    double MinMarginCycles,
    double MinMarginLines,
    int Overruns,
    int? FewestStepsIn60Frames,
    IReadOnlyList<int> DisplayOffSteps)
{
    /// <summary>The displayed frames of the window a game's steps are counted over: one second of play.</summary>
    internal const int WindowFrames = 60;

    /// <summary>
    /// The summary of the <paramref name="chosen"/> ones of <paramref name="steps"/>, their indices in ascending order,
    /// on <paramref name="target"/>'s frames; null when every one of them ran with the display off, so they hold no
    /// play. Its steps are named by their index in <paramref name="steps"/>, and the fewest steps in 60 frames are
    /// those of the windows inside a run of consecutive chosen steps: a window across a step left out would not count it.
    /// </summary>
    internal static FrameBudgetSummary? Of(IReadOnlyList<StepWork> steps, IReadOnlyList<int> chosen, FrameTarget target)
    {
        var play = chosen.Select(index => (Step: steps[index], Index: index)).Where(step => !step.Step.DisplayOff).ToList();
        if (play.Count == 0)
        {
            return null;
        }

        var runs = chosen.Select((index, place) => (index, run: index - place)).GroupBy(step => step.run)
            .Select(run => FewestStepsIn60FramesOf([.. run.Select(step => steps[step.index])], target.FrameCycles))
            .Where(fewest => fewest is not null)
            .ToList();

        var heaviest = play.MaxBy(step => step.Step.Cycles);
        var mean = play.Average(step => step.Step.Cycles);
        var max = heaviest.Step.Cycles;
        return new FrameBudgetSummary(
            Math.Round(mean, 1),
            max,
            play.Min(step => step.Step.Cycles),
            heaviest.Index,
            heaviest.Step.EntryScanline,
            Math.Round(target.FrameCycles - mean, 1),
            Math.Round((target.FrameCycles - mean) / target.LineCycles, 1),
            Math.Round(target.FrameCycles - max, 1),
            Math.Round((target.FrameCycles - max) / target.LineCycles, 1),
            play.Count(step => step.Step.Cycles > target.FrameCycles),
            runs.Count == 0 ? null : runs.Min(),
            [.. chosen.Where(index => steps[index].DisplayOff)]);
    }

    /// <summary>
    /// The fewest of <paramref name="steps"/> that began in any <see cref="WindowFrames"/> displayed frames in a
    /// row, over the windows that begin on each frame a step took (its first, and each later one of a step that
    /// overran, which is where the worst window begins), lie whole inside the measured steps and hold no frame of
    /// a step that ran with the display off (a scene load is not play); null when there is no such window. A step
    /// that overruns its frame delays the next one, so fewer begin in the window. A step is counted in the frame
    /// its start is nearest to: frame waits end a few cycles apart from one frame to the next.
    /// </summary>
    internal static int? FewestStepsIn60FramesOf(IReadOnlyList<StepWork> steps, double frameCycles)
    {
        if (steps.Count == 0)
        {
            return null;
        }

        // A step ends where the next begins; the last one, at the end of the last frame it worked in.
        var playedUntil = steps[^1].Start + (Math.Ceiling(steps[^1].Cycles / frameCycles) * frameCycles);
        var half = frameCycles / 2;
        int? fewest = null;
        for (var first = 0; first < steps.Count; first++)
        {
            var stepEnd = first + 1 < steps.Count ? steps[first + 1].Start : playedUntil;
            for (var frame = (double)steps[first].Start; frame + half < stepEnd; frame += frameCycles)
            {
                var end = frame + (WindowFrames * frameCycles) - half;
                if (end > playedUntil)
                {
                    return fewest;
                }

                var count = 0;
                var loads = false;
                for (var step = first; step < steps.Count && steps[step].Start < end; step++)
                {
                    count += steps[step].Start >= frame - half ? 1 : 0;
                    loads |= steps[step].DisplayOff;
                }

                if (!loads)
                {
                    fewest = Math.Min(fewest ?? count, count);
                }
            }
        }

        return fewest;
    }
}

/// <summary>The cycles of each code owner over the first <paramref name="Steps"/> measured steps, the sum of each step's owners, which add up to <paramref name="TotalCycles"/>.</summary>
internal sealed record FrameBudgetProfile(int Steps, long TotalCycles, IReadOnlyList<LabelCycles> Labels);

internal sealed record LabelCycles(string Label, long Cycles)
{
    /// <summary>The cycles of each owner, largest first, owners of equal cycles by name.</summary>
    internal static LabelCycles[] Of(IReadOnlyDictionary<string, long> cycles) =>
    [
        .. cycles
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new LabelCycles(pair.Key, pair.Value)),
    ];
}
