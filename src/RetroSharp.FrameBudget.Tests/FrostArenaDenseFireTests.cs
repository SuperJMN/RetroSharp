namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.GameBoy.Testing;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The frozen frost-arena copy on the Game Boy, firing every six steps while it runs right, turns
/// left and turns right again. Turning queues a second camera column behind the one still pending,
/// and dense fire loads the steps. Each step also spends a quarter of a frame before the game's own
/// work, as a heavier game would, so that the heavier steps overrun their frame whatever the copy's
/// code costs: the picture may lose cadence, but no tile may reach VRAM while the LCD draws (#1329).
/// The benchmark's own script fires less, to keep margin for its cost baseline.
/// </summary>
public sealed class FrostArenaDenseFireTests(ITestOutputHelper output)
{
    private const string Project = "benchmarks/frost-arena/frost-arena.retrosharp.json";

    // Under the extra step load the script's input first changed the picture on measured step 15 of
    // a 40-step warm-up (step 55), so the warm-up is 60 steps: every measured step is then play the
    // script drives, as the input check requires.
    private static readonly InputScript DenseFire = InputScript.Parse(
        """
        {
          "warmupSteps": 60,
          "measuredSteps": 300,
          "hold": [
            { "buttons": ["right"], "from": 20, "to": 139 },
            { "buttons": ["left"], "from": 140, "to": 259 },
            { "buttons": ["right"], "from": 260, "to": 339 },
            { "buttons": ["b"], "start": 20, "every": 6, "from": 0, "to": 0 },
            { "buttons": ["a"], "start": 30, "every": 45, "from": 0, "to": 9 }
          ]
        }
        """,
        "dense fire script");

    [Fact]
    public void Dense_fire_while_turning_never_writes_vram_while_the_lcd_draws()
    {
        var build = FrameBudgetBuilds.Project(Project, "gb");
        var machine = new GameBoyFrameTarget { ExtraStepCycles = (long)(GameBoyTestCpu.DmgCyclesPerFrame / 4) };
        var report = FrameBudgetMeasurement.Measure(machine, build.Rom, build.BuildReport, DenseFire, profiledSteps: 0, checkInput: true);
        output.WriteLine(FrameBudgetComparison.Table("frost-arena", report));

        Assert.Equal(DenseFire.MeasuredSteps, report.Steps.Count);
        Assert.True(report.InputEffect == true, "The dense fire script no longer drives frost-arena; the test no longer exercises play.");
        Assert.True(
            report.Summary.Overruns > 0 && report.Summary.Overruns < report.Steps.Count,
            $"{report.Summary.Overruns} of {report.Steps.Count} steps of the dense fire script overran their frame; " +
            "the test exercises the late steps of #1329 only when some steps are late and others are not.");
        Assert.Equal(0, report.Safety.Resets);
        Assert.True(
            report.Safety.UnsafeVideoWrites == 0,
            $"frost-arena on gb wrote video memory {report.Safety.UnsafeVideoWrites} times while the LCD drew: " +
            string.Join(", ", report.Safety.Examples));
    }
}
