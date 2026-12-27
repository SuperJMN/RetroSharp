namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The tool measures a real game on every target: it recognises the frame wait of the runtime a
/// full game uses (banked code, camera streaming, the frame signal of each target), and its profile
/// names the code and adds up to the work. The games are the frozen copies of runner and ship in
/// <c>benchmarks/</c>. What it does with the input is not checked here: the tool reports a script
/// that does not reach gameplay on its own.
/// </summary>
[LongRunning]
public sealed class FrameBudgetGameTests
{
    public static TheoryData<string> Targets => new(FrameBudgetBuilds.Targets);

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_tool_profiles_the_steps_of_a_full_game(string target)
    {
        var script = InputScript.Load(Path.Combine(TestRepository.Root(), "tools", "perf", "default-script.json"))
            with { WarmupSteps = 60, MeasuredSteps = 30 };

        var game = target == "md" ? "ship" : "runner";
        var report = FrameBudgetBuilds.Project($"benchmarks/{game}/{game}.retrosharp.json", target).Measure(script, profiledSteps: script.MeasuredSteps);

        Assert.Equal(script.MeasuredSteps, report.Steps.Count);
        Assert.All(report.Steps, step => Assert.True(step.Cycles > 0, $"{target}: a step of {step.Cycles} cycles."));
        // A frame wait ends as a new frame starts, so two steps never start in the same frame.
        var shortest = report.Steps.Zip(report.Steps.Skip(1), (step, next) => next.Start - step.Start).Min();
        Assert.True(
            shortest >= report.FrameCycles - (2 * report.LineCycles),
            $"{target}: two steps started {shortest} {report.Unit} apart, within one frame of {report.FrameCycles}.");
        var profile = Assert.IsType<FrameBudgetProfile>(report.Profile);
        Assert.Equal(report.Steps.Sum(step => step.Cycles), profile.Labels.Sum(label => label.Cycles));
        var unnamed = profile.Labels.Where(label => label.Label == CodeOwners.Unnamed).Sum(label => label.Cycles);
        Assert.True(
            unnamed * 100 <= profile.TotalCycles,
            $"{target}: {unnamed} of {profile.TotalCycles} cycles ran where no owner covers the code.");
    }
}
