namespace RetroSharp.FrameBudget.Tests;

using Xunit;

/// <summary>
/// The tool measures samples/tile-pieces with the script beside it on every target, as its README tells
/// a reader to: the script drives gameplay from the first measured step, and no step overruns its frame,
/// resets or writes video memory unsafely. On the Game Boy the sample is a 32 KiB cartridge without a
/// mapper whose code runs above 0x4000, where the tool must not expect the bank selection of a banked
/// cartridge. It measures samples/platformer-showcase with its script too, through both of its doors,
/// whose scene loads run with the display off: no step of play overruns its frame. It measures samples/emberwick-ai
/// connected, its script's host having Lyra follow the hero.
/// </summary>
public sealed class FrameBudgetSampleTests
{
    private const string Sample = "samples/tile-pieces/tile-pieces.retrosharp.json";
    private const string Script = "samples/tile-pieces/budget-script.json";

    public static TheoryData<string> Targets => new(FrameBudgetBuilds.TilemapTargets);

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_tile_pieces_sample_is_measured_with_its_script(string target)
    {
        var build = FrameBudgetBuilds.Project(Sample, target);
        if (target == "gb")
        {
            Assert.True(build.Rom.Length == 0x8000 && build.Rom[0x147] == 0,
                "The Game Boy build is no longer a 32 KiB cartridge without a mapper, so the test no longer measures one.");
        }

        var script = InputScript.Load(Path.Combine(TestRepository.Root(), Script));
        var report = build.Measure(script, checkInput: true);

        Assert.Equal(script.MeasuredSteps, report.Steps.Count);
        Assert.True(report.InputEffect, $"{target}: the script's input took effect only from measured step {report.InputEffectFrom}.");
        Assert.Equal(0, report.Summary.Overruns);
        Assert.Equal(0, report.Safety.Resets);
        Assert.True(report.Safety.UnsafeVideoWrites == 0, $"{target}: {string.Join(", ", report.Safety.Examples)}");
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_platformer_showcase_is_measured_through_both_doors_with_its_script(string target)
    {
        var build = FrameBudgetBuilds.Project("samples/platformer-showcase/platformer-showcase.retrosharp.json", target);
        var script = InputScript.Load(Path.Combine(TestRepository.Root(), "samples/platformer-showcase/budget-script.json"));
        var report = build.Measure(script, checkInput: true);

        // Each door loads its scene with the display off: one run of consecutive display-off steps per door.
        var doors = report.Summary.DisplayOffSteps.Where((step, index) => index == 0 || report.Summary.DisplayOffSteps[index - 1] != step - 1).Count();
        Assert.True(
            doors == 2,
            $"{target}: the script went through {doors} doors, not 2 (display off on steps {string.Join(", ", report.Summary.DisplayOffSteps)}): " +
            "the test no longer crosses both doors of the sample.");
        Assert.Equal(script.MeasuredSteps, report.Steps.Count);
        Assert.True(report.InputEffect, $"{target}: the script's input took effect only from measured step {report.InputEffectFrom}.");
        Assert.True(
            report.Summary.Overruns == 0,
            $"{target}: {report.Summary.Overruns} steps of play overran their frame; the heaviest, step {report.Summary.HeaviestStep}, took {report.Summary.MaxCycles} {report.Unit}.");
        Assert.Equal(0, report.Safety.Resets);
        Assert.True(report.Safety.UnsafeVideoWrites == 0, $"{target}: {string.Join(", ", report.Safety.Examples)}");
    }

    // #4498: the script's host serves the game through its RetroSharp.AI mailbox, teleports Lyra beside the hero and has
    // her follow him: she shows on every measured step, where a host that makes no call leaves her in the village.
    [Fact]
    public void The_connected_emberwick_ai_sample_is_measured_with_its_host_script()
    {
        var build = FrameBudgetBuilds.Sample("emberwick-ai-fixture", "gb");
        var script = InputScript.Load(Path.Combine(TestRepository.Root(), "samples/emberwick-ai/budget-script.json"));

        var following = build.Measure(script);
        var connected = build.Measure(script with { Host = new HostScript([]) });

        Assert.Equal(script.MeasuredSteps, following.Steps.Count);
        var same = following.Steps.Zip(connected.Steps).Count(pair => pair.First.Picture == pair.Second.Picture);
        Assert.True(same == 0, $"{same} of the measured steps show the same picture as a host that does not have Lyra follow.");
        Assert.Equal(0, following.Safety.Resets);
        Assert.True(following.Safety.UnsafeVideoWrites == 0, string.Join(", ", following.Safety.Examples));
    }

    // #4498: a host call names a tool the game's host offers, and a host needs the game's RetroSharp.AI bundle; the tool
    // says so before it runs the game.
    [Fact]
    public void A_host_the_game_cannot_play_is_rejected_with_its_reason()
    {
        var build = FrameBudgetBuilds.Sample("emberwick-ai-fixture", "gb");
        var script = new InputScript(0, 1, [], new HostScript([new HostCall(0, "companion_dance", [])]));

        var unknown = Assert.Throws<InvalidDataException>(() => build.Measure(script));
        var unbundled = Assert.Throws<InvalidDataException>(
            () => FrameBudgetMeasurement.Measure(build.Machine, build.Rom, build.BuildReport, script with { Host = new HostScript([]) }, 0, false));

        Assert.Contains("no host tool 'companion_dance'; the host offers", unknown.Message);
        Assert.Contains("companion_follow", unknown.Message);
        Assert.Contains("no RetroSharp.AI bundle", unbundled.Message);
    }

    // #4498: a call the host cannot make, here one before the game's mailbox is live, would measure a game the script
    // does not ask for; the run stops on it.
    [Fact]
    public void A_host_call_the_host_cannot_make_stops_the_run()
    {
        var build = FrameBudgetBuilds.Sample("emberwick-ai-fixture", "gb");
        var script = new InputScript(0, 300, [], new HostScript([new HostCall(0, "companion_follow", [])]));

        var error = Assert.Throws<InvalidOperationException>(() => build.Measure(script));

        Assert.Contains("The host cannot make the call companion_follow of step 0", error.Message);
        Assert.Contains("mailbox", error.Message);
    }
}
