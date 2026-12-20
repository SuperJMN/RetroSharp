namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The compare command: two measurements of a ROM, the working tree's and the base's, drawn as text beside each other,
/// with the steps whose pictures differ, the same play where they agree, the owners that changed, and, for a frozen
/// benchmark played with its own script, what <see cref="BenchmarkVerdict"/> would fail; and the baselines it writes.
/// </summary>
public sealed class FrameBudgetComparisonTests
{
    private const double Frame = 70_224;
    private const double Line = 456;

    [Fact]
    public void A_measurement_shows_work_margin_entry_line_and_overruns()
    {
        var text = Text(Compared(Report(36_468, 51_616, overruns: 2)));

        Assert.Matches(@"mean work\s+36,468", text);
        Assert.Matches(@"margin \(heaviest\)\s+18,608", text);
        Assert.Contains("heaviest entry line", text, StringComparison.Ordinal);
        Assert.Matches(@"overruns\s+2", text);
        Assert.DoesNotContain("display off", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_measurement_names_its_display_off_steps_alone_and_beside_a_base()
    {
        var loads = Report(36_468, 51_616, displayOff: [120, 121, 122, 410]);

        Assert.Matches(@"display off \(steps\)\s+120-122, 410: scene loads, left out of the work, margins and overruns", Text(Compared(loads)));
        Assert.Matches(@"display off \(steps\)\s+121 -> 120-122, 410", Text(Compared(loads, Report(36_468, 51_616, displayOff: [121]))));
        Assert.Matches(@"display off \(steps\)\s+none -> 120-122, 410", Text(Compared(loads, Report(1, 2))));
    }

    [Fact]
    public void A_measurement_shows_its_resets_and_unsafe_video_writes()
    {
        var text = Text(Compared(Report(1, 2, safety: FrameBudgetSafety.Of(0, ["VRAM $9800 on line 12", "VRAM $9801 on line 12", "VRAM $9802 on line 13"]))));

        Assert.Matches(@"resets / unsafe writes\s+0 / 3", text);
        Assert.Contains("    VRAM $9800 on line 12", text, StringComparison.Ordinal);
        Assert.Matches(@"resets / unsafe writes\s+1 / 0 -> 0 / 0", Text(Compared(Report(1, 2), Report(1, 2, safety: FrameBudgetSafety.Of(1, [])))));
    }

    [Fact]
    public void A_comparison_shows_both_sides_and_the_owners_that_changed_most()
    {
        var head = Report(1100, 1300, profile: Profile(("collision", 1200), ("draw", 1000)));
        var base_ = Report(1000, 1200, profile: Profile(("collision", 1000), ("draw", 1000)));

        var text = Text(Compared(head, base_));

        Assert.Matches(@"mean work\s+1,000 ->\s+1,100\s+\+100 \(\+10\.0%\)", text);
        Assert.Matches(@"500 ->\s+600\s+\+100\s+collision", text);
        Assert.DoesNotContain("draw", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_comparison_says_whether_both_sides_showed_the_same_pictures()
    {
        var same = Text(Compared(Pictures([5], 1, 2, 3), Pictures([5], 1, 2, 3)));
        Assert.Matches(@"picture\s+same as the base on all 3 measured steps", same);
        Assert.DoesNotContain("different play", same, StringComparison.Ordinal);

        Assert.Matches(
            @"picture\s+DIFFERS from the base on 2 of 4 measured steps, first on step 2 of the script, measured step 1",
            Text(Compared(Pictures([5], 1, 9, 3, 8), Pictures([5], 1, 2, 3, 4))));
        Assert.Matches(@"first on step 1 of the script, measured step 0", Text(Compared(Pictures([5], 7, 2), Pictures([5], 1, 2))));
        Assert.Matches(@"picture\s+not comparable: the sides measured 1 and 2 steps", Text(Compared(Pictures([5], 1, 2), Pictures([5], 1))));
        Assert.DoesNotContain("picture", Text(Compared(Pictures([5], 1, 2))), StringComparison.Ordinal);
    }

    // #4635: a play that diverged during the warm-up is told apart from a first measured step that shows other art,
    // and every row then compares different play.
    [Fact]
    public void A_comparison_names_a_divergence_during_the_warm_up()
    {
        var diverged = Compared(Pictures([5, 6, 7], 1, 2), Pictures([5, 9, 7], 3, 4));

        var text = Text(diverged);

        Assert.Matches(@"picture\s+DIFFERS from the base on 2 of 2 measured steps, first on step 1 of the script, during the warm-up", text);
        Assert.Contains("pictures differ from step 1 of the script, during the warm-up: every row compares different play", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("every row compares different play", StringComparison.Ordinal) < text.IndexOf("mean work", StringComparison.Ordinal));
        Assert.Equal(1, diverged.FirstDifference);

        // Measured steps that show the same pictures again show the same game; the warm-up's difference is named.
        var again = Compared(Pictures([5, 6], 1, 2), Pictures([5, 9], 1, 2));
        Assert.Matches(@"picture\s+same as the base on all 2 measured steps; the warm-up's differs from its step 1", Text(again));
        Assert.DoesNotContain("different play", Text(again), StringComparison.Ordinal);
        Assert.Null(again.FirstDifference);
    }

    // #4658: where the measured pictures differ for a stretch, the measured steps that show the same picture on both
    // sides, before and after it, compare the same play: their rows are each side's summary of those steps alone.
    [Fact]
    public void A_comparison_gives_the_rows_of_the_same_play_where_the_pictures_agree()
    {
        // The working tree's steps 2 and 3 show other pictures, and its step 4 overran its frame.
        var head = WithCycles(Pictures([5], 1, 2, 9, 9, 5, 6), 1000, 1000, 1000, 1000, 80_000, 1000);
        var comparison = Compared(head, Pictures([5], 1, 2, 3, 4, 5, 6));

        var text = Text(comparison);

        Assert.Contains(
            "pictures differ from step 3 of the script, measured step 2: the rows compare different play, \"same play\" the measured steps that show the same picture on both sides",
            text,
            StringComparison.Ordinal);
        Assert.True(text.IndexOf("rows compare different play", StringComparison.Ordinal) < text.IndexOf("mean work", StringComparison.Ordinal));
        Assert.Equal([0, 1, 4, 5], comparison.SamePlay!.Steps);
        var same = text[text.IndexOf("same play, 4 of 6 measured steps (0-1, 4-5), the same picture on both sides:", StringComparison.Ordinal)..];
        Assert.Matches(@"mean work\s+1,000 ->\s+20,750\s+\+19,750 \(\+1975\.0%\)", same);
        Assert.Matches(@"heaviest work\s+1,000 ->\s+80,000", same);
        Assert.Matches(@"overruns\s+0 ->\s+1", same);

        // A divergence during the warm-up leaves the measured steps that show the same pictures again.
        Assert.Equal([1, 2], Compared(Pictures([5, 6], 1, 2, 3), Pictures([5, 9], 7, 2, 3)).SamePlay!.Steps);

        // Steps of the same play that hold no play, only a scene load, have no rows.
        var load = WithDisplayOff(Pictures([5], 1, 2, 9), 0, 1);
        Assert.Contains("no step of play on the working tree, only scene loads", Text(Compared(load, Pictures([5], 1, 2, 3))), StringComparison.Ordinal);
        Assert.Contains(
            "no step of play on either side, only scene loads",
            Text(Compared(load, WithDisplayOff(Pictures([5], 1, 2, 3), 0, 1))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Same_play_needs_both_sides_measured_and_pictures_that_differ_on_some_measured_steps_only()
    {
        // A side whose numbers are withheld, as its input did not drive the measured steps, is compared on none.
        var deaf = Pictures([5], 1, 2, 3, 4) with { InputEffect = false, InputEffectFrom = 4 };
        Assert.Null(Compared(Pictures([5], 1, 2, 3, 8), deaf).SamePlay);
        Assert.Null(Compared(deaf, Pictures([5], 1, 2, 3, 8)).SamePlay);

        // Pictures that differ on every measured step leave no steps of the same play; pictures that agree on every
        // one leave the full rows as the same play.
        Assert.Null(Compared(Pictures([5], 1, 2), Pictures([5], 7, 8)).SamePlay);
        Assert.Null(Compared(Pictures([5, 6], 1), Pictures([5, 9], 2)).SamePlay);
        Assert.Null(Compared(Pictures([5], 1, 2), Pictures([5], 1, 2)).SamePlay);
    }

    // #4658: where the pictures first differ, the comparison says which of that step and the one before it ran late
    // on each side (its frame wait did not wait): a difference where neither did came on steps that ran in time.
    [Fact]
    public void A_comparison_says_which_steps_ran_late_where_the_pictures_first_differ()
    {
        var head = Pictures([5, 6], 1, 9, 3);
        var base_ = Pictures([5, 6], 1, 2, 3);

        var text = Text(Compared(head with { LateSteps = [0, 2, 4] }, base_ with { LateSteps = [1, 3] }));

        Assert.Matches(@"late steps 2-3\s+base 3, working tree 2 \(frame wait did not wait\)", text);
        Assert.True(text.IndexOf("DIFFERS from the base", StringComparison.Ordinal) < text.IndexOf("late steps 2-3", StringComparison.Ordinal));
        Assert.Matches(@"late steps 2-3\s+base none, working tree none", Text(Compared(head with { LateSteps = [0] }, base_)));
        // A difference on the script's first step, during the warm-up, has no step before it.
        Assert.Matches(@"late step 0\s+base none, working tree 0", Text(Compared(Pictures([7], 1) with { LateSteps = [0] }, Pictures([5], 1))));
        // Pictures that agree on every step say nothing of them.
        Assert.DoesNotContain("late step", Text(Compared(Pictures([5], 1) with { LateSteps = [0] }, Pictures([5], 1))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_base_without_code_owners_compares_totals_only()
    {
        var text = Text(Compared(Report(1100, 1300, profile: Profile(("collision", 1200))), Report(1000, 1200, codeOwners: false)));

        Assert.Contains("profile: the base build report has no code owners; totals only", text, StringComparison.Ordinal);
        Assert.Contains("1,000 ->", text, StringComparison.Ordinal);
        Assert.Contains("profile: the build report has no code owners; totals only", Text(Compared(Report(1, 2, codeOwners: false))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "the game does not compile with the base compiler")]
    [InlineData(true, "the working tree changes the game's source")]
    public void A_base_built_from_its_own_game_says_why_whatever_either_side_gave(bool gameChanged, string reason)
    {
        var source = gameChanged ? GameSource.BaseChanged : GameSource.BaseOwn;
        var own = $"  base: {reason}, so the base side uses the base's own game source: the difference includes the game's changes";
        var idle = Report(1100, 1300) with { InputEffect = false, InputEffectFrom = 150 };
        var noEffect = new MeasuredSide(GameSource.WorkingTree, null, idle).Problem;

        Assert.Contains(own, Lines(Compared(Report(1100, 1300), Report(1000, 1200), source)));
        Same(
            ["game gb: NOT MEASURED: boom", "  base: measured: mean work 1,000, heaviest work 1,200", own],
            Lines(Compared(null, Report(1000, 1200), source, headError: "boom")));
        Same(["game gb: NOT MEASURED: boom", "  base: NOT MEASURED: boom", own], Lines(Compared(null, null, source, "boom", "boom")));
        Same(["game gb: NOT MEASURED: boom", $"  base: {noEffect}", own], Lines(Compared(null, idle, source, headError: "boom")));

        // The working tree measured, the base not: its numbers follow the base's two lines.
        Same([$"  base: {noEffect}", own], Lines(Compared(Report(1100, 1300), idle, source))[1..3]);
        Same(["  base: NOT MEASURED: boom", own], Lines(Compared(Report(1100, 1300), null, source, baseError: "boom"))[1..3]);
    }

    [Fact]
    public void A_profile_lists_the_owners_of_the_heaviest_step()
    {
        var lines = Lines(Compared(Owned(Owners(("Main", 900), ("Walk", 100)), Owners(("Main", 1000), ("Draw", 2000), ("Walk", 300)), Owners(("Main", 50)))));

        var start = Array.IndexOf(lines, "  heaviest step 1 (3,300), owners:");
        Same(["         2,000  Draw", "         1,000  Main", "           300  Walk"], lines[(start + 1)..(start + 4)]);
    }

    [Fact]
    public void A_comparison_lists_the_heaviest_step_owners_on_each_side_and_that_steps_changes()
    {
        var head = Owned(Owners(("Main", 900)), Owners(("Main", 1000), ("Draw", 2000), ("FarCall", 544)), Owners(("Main", 50)));
        var base_ = Owned(Owners(("Main", 900)), Owners(("Main", 1000), ("Draw", 2100)), Owners(("Main", 3200)));

        var lines = Lines(Compared(head, base_));

        // The base's heaviest is another step: each side names its own heaviest step and its owners.
        var start = Array.IndexOf(lines, "  base's heaviest step 2 (3,200), owners:");
        Assert.Equal("         3,200  Main", lines[start + 1]);
        start = Array.IndexOf(lines, "  working tree's heaviest step 1 (3,544), owners:");
        Same(["         2,000  Draw", "         1,000  Main", "           544  FarCall"], lines[(start + 1)..(start + 4)]);
        // The working tree's heaviest step against the base's same step, largest change first, unchanged owners left out.
        start = Array.IndexOf(lines, "  step 1, largest changes:");
        Assert.Matches(@"^\s+0 ->\s+544\s+\+544  FarCall$", lines[start + 1]);
        Assert.Matches(@"^\s+2,100 ->\s+2,000\s+-100  Draw$", lines[start + 2]);
        Assert.DoesNotContain("Main", string.Join("\n", lines[(start + 3)..]), StringComparison.Ordinal);
    }

    [Fact]
    public void A_heaviest_step_the_profile_left_out_says_so()
    {
        var head = Owned(Owners(("Main", 900)), Owners(("Main", 1000)));
        head = head with { Steps = [head.Steps[0], head.Steps[1] with { Owners = null }] };

        Assert.Contains("  heaviest step 1 (1,000): not profiled, past --profile-steps", Lines(Compared(head)));
    }

    [Fact]
    public void A_base_that_was_not_measured_leaves_the_working_tree_numbers()
    {
        var text = Text(Compared(Report(1100, 1300), null, baseError: "the base compiler does not build"));

        Assert.Contains("  base: NOT MEASURED: the base compiler does not build", text, StringComparison.Ordinal);
        Assert.DoesNotContain("working tree", text, StringComparison.Ordinal);
        Assert.Matches(@"mean work\s+1,100\n", text);

        // A base whose input did not drive its measured steps has a report, but no numbers to compare.
        var idle = Text(Compared(Report(1100, 1300), Report(1000, 1200) with { InputEffect = false, InputEffectFrom = 150 }));
        Assert.Contains("  base: INPUT HAS NO EFFECT", idle, StringComparison.Ordinal);
        Assert.Matches(@"mean work\s+1,100\n", idle);
        Assert.DoesNotContain(" -> ", idle, StringComparison.Ordinal);
    }

    [Fact]
    public void A_working_tree_that_was_not_measured_says_how_the_base_fared()
    {
        const string Wait = "Two frame waits ended 100 cycles apart.";

        Same(
            [$"game gb: NOT MEASURED: {Wait}", $"  base: NOT MEASURED: {Wait}"],
            Lines(Compared(null, null, headError: $"{Wait}\nat StepRecorder", baseError: $"{Wait}\nat StepRecorder")));
        Same(
            [$"game gb: NOT MEASURED: {Wait}", "  base: measured: mean work 1,000, heaviest work 1,200"],
            Lines(Compared(null, Report(1000, 1200), headError: Wait)));
    }

    [Theory]
    [InlineData(150, "INPUT HAS NO EFFECT")]
    [InlineData(140, "INPUT TOOK EFFECT ONLY FROM MEASURED STEP 140")]
    public void Numbers_are_withheld_and_the_run_fails_when_the_input_does_not_drive_every_measured_step(int from, string problem)
    {
        var idle = Compared(Report(1100, 1300) with { InputEffect = false, InputEffectFrom = from }, Report(1000, 1200));

        var text = Text(idle);

        Assert.StartsWith($"game gb: {problem}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  mean work", text, StringComparison.Ordinal);
        Assert.False(idle.Measured);
        Assert.True(Compared(Report(1100, 1300), Report(1000, 1200)).Measured);
        Assert.False(Compared(Report(1100, 1300), null, baseError: "FAILED").Measured);
    }

    [Fact]
    public void A_benchmark_shows_its_baseline_and_marks_what_its_tests_would_fail()
    {
        var limits = Limits(new BenchmarkBaseline(40_000, 60_000));

        var within = Text(Compared(Report(41_900, 62_900)) with { Limits = limits });

        Assert.Matches(@"baseline\s+mean 40,000, heaviest 60,000, tolerance 5%, minimum margin 2 lines", within);
        Assert.DoesNotContain("FrozenBenchmarkTests fails", within, StringComparison.Ordinal);

        // 1.5 scanlines left by the heaviest step, under the minimum of 2, and two overruns: every failure of the
        // verdict, in its words.
        var report = Report(50_000, 69_540, overruns: 2);
        var slower = Lines(Compared(report) with { Limits = limits });

        var failures = BenchmarkVerdict.Failures(report, limits);
        Assert.Equal(4, failures.Count);
        Assert.Equal(
            failures.Select(failure => $"  {"over the threshold",-24}{failure.TrimEnd('.')}: FrozenBenchmarkTests fails"),
            slower.Where(line => line.StartsWith("  over the threshold", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_benchmark_with_a_minimum_of_steps_is_marked_by_its_steps_in_60_frames()
    {
        var limits = Limits(new BenchmarkBaseline(40_000, 80_000), minimumSteps: 57);

        var within = Text(Compared(Report(41_900, 80_000, overruns: 3, fewest: 57)) with { Limits = limits });

        Assert.Matches(@"fewest steps, 60 frames\s+57", within);
        Assert.Matches(@"baseline\s+mean 40,000, heaviest 80,000, tolerance 5%, at least 57 steps in 60 frames", within);
        Assert.DoesNotContain("over the threshold", within, StringComparison.Ordinal);
        Assert.Matches(
            @"over the threshold\s+60 displayed frames of the measured play hold 56 steps, under the minimum of 57 for gb",
            Text(Compared(Report(41_900, 80_000, overruns: 3, fewest: 56)) with { Limits = limits }));
    }

    [Fact]
    public void A_benchmark_target_without_a_baseline_says_so_and_fails()
    {
        var text = Text(Compared(Report(50_000, 60_000)) with { Limits = Limits(null) });

        Assert.Matches(@"baseline\s+none for gb in benchmarks/game/baseline.json", text);
        Assert.Matches(@"over the threshold\s+benchmarks/game/baseline.json has no baseline for gb: measured mean 50000, heaviest 60000: FrozenBenchmarkTests fails", text);
        Assert.DoesNotContain("baseline", Text(Compared(Report(50_000, 60_000))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_plan_reads_back_the_reports_the_tool_wrote_and_holds_each_benchmark_to_its_limits()
    {
        var directory = Directory.CreateTempSubdirectory("frame-budget-plan");
        try
        {
            var root = TestRepository.Root();
            var head = Pictures([5], 1, 2, 9, 9, 5, 6);
            var base_ = Pictures([5], 1, 2, 3, 4, 5, 6) with { Profile = Profile(("Main", 10)), CodeOwners = true };
            File.WriteAllText(Path.Combine(directory.FullName, "head.json"), head.ToJson());
            File.WriteAllText(Path.Combine(directory.FullName, "base.json"), base_.ToJson());
            var plan = Path.Combine(directory.FullName, "plan.json");
            string Plan(string? script) => new JsonObject
            {
                ["repository"] = root,
                ["compare"] = "origin/master",
                ["script"] = script,
                ["benchmarks"] = true,
                ["measurements"] = new JsonArray(new JsonObject
                {
                    ["game"] = "runner",
                    ["target"] = "gb",
                    ["script"] = Path.Combine(root, "benchmarks/runner/script.json"),
                    ["head"] = new JsonObject { ["source"] = "workingTree", ["error"] = null, ["report"] = Path.Combine(directory.FullName, "head.json") },
                    ["base"] = new JsonObject { ["source"] = "baseChanged", ["error"] = null, ["report"] = Path.Combine(directory.FullName, "base.json") },
                }),
            }.ToJsonString();
            File.WriteAllText(plan, Plan(script: null));

            var read = ComparisonPlan.Load(plan);

            var comparison = Assert.Single(read.Comparisons);
            Assert.Equal(head.ToJson(), comparison.Head.Report!.ToJson());
            Assert.Equal(base_.ToJson(), comparison.Base!.Report!.ToJson());
            Assert.Equal(GameSource.BaseChanged, comparison.Base.Source);
            var runner = BenchmarkManifest.Load(root).Benchmarks.Single(benchmark => benchmark.Id == "runner");
            Assert.Equal(runner.Baseline, comparison.Limits!.BaselinePath);
            Assert.Equal(runner.BaselineOf(root, "gb"), comparison.Limits.Baseline);
            Assert.StartsWith("Frame budget, frozen benchmarks, each benchmark's own script, base: merge base with origin/master\n\nrunner gb (", read.Text(labels: 5), StringComparison.Ordinal);
            var json = JsonNode.Parse(read.Json())!.AsArray().Single()!;
            Assert.Equal(3, (int)json["firstDifferingStep"]!);
            Assert.Equal([0, 1, 4, 5], json["samePlay"]!["steps"]!.AsArray().Select(step => (int)step!));
            Assert.Equal("baseChanged", (string)json["base"]!["source"]!);
            Assert.Equal(6, json["head"]!["report"]!["steps"]!.AsArray().Count);
            Assert.Equal(0, read.Status);
            var alone = JsonNode.Parse(new ComparisonPlan(root, null, null, false, [Compared(Report(1, 2))]).Json())!.AsArray().Single()!.AsObject();
            Assert.Null(alone["base"]);
            Assert.True(alone.ContainsKey("base") && alone.ContainsKey("firstDifferingStep") && alone.ContainsKey("samePlay"));
            Assert.True(alone["head"]!.AsObject().ContainsKey("error"));

            // A script of the user's: the benchmarks are measured, not held to the limits of their own scripts.
            File.WriteAllText(plan, Plan(script: Path.Combine(root, "tools/perf/default-script.json")));
            Assert.Null(Assert.Single(ComparisonPlan.Load(plan).Comparisons).Limits);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_benchmark_is_held_to_its_baseline_the_manifest_thresholds_and_its_minimum_of_steps()
    {
        var root = TestRepository.Root();
        var manifest = BenchmarkManifest.Load(root);
        var emberwick = manifest.Benchmarks.Single(benchmark => benchmark.Id == "emberwick");

        var limits = manifest.LimitsOf(root, "emberwick", "nes");

        Assert.Equal(emberwick.BaselineOf(root, "nes"), limits.Baseline);
        Assert.Equal(emberwick.Baseline, limits.BaselinePath);
        Assert.Equal(emberwick.MinimumStepsOn("nes"), limits.MinimumSteps);
        Assert.NotNull(limits.MinimumSteps);
        Assert.Null(manifest.LimitsOf(root, "runner", "nes").MinimumSteps);
        Assert.Same(manifest.Thresholds, limits.Thresholds);
    }

    [Fact]
    public void A_run_with_a_side_not_measured_fails()
    {
        Assert.Equal(0, new ComparisonPlan("", null, null, false, [Compared(Report(1, 2), Report(1, 2))]).Status);
        Assert.Equal(1, new ComparisonPlan("", null, null, false, [Compared(Report(1, 2)), Compared(null, headError: "boom")]).Status);
    }

    [Fact]
    public void Writing_a_baseline_stores_the_measured_work_and_keeps_the_rest_of_the_file()
    {
        var directory = Directory.CreateTempSubdirectory("frame-budget-baseline");
        try
        {
            var baseline = Path.Combine(directory.FullName, "benchmarks", "game", "baseline.json");
            Directory.CreateDirectory(Path.GetDirectoryName(baseline)!);
            File.WriteAllText(baseline, """
                { "description": "kept, with the copy's own words", "targets": { "nes": { "unit": "cpu-cycles", "meanCycles": 1.0, "maxCycles": 2 } } }
                """);
            var limits = Limits(null) with { BaselinePath = "benchmarks/game/baseline.json" };

            var written = ComparisonPlan.WriteBaselines(directory.FullName, [Compared(Report(36_468.5, 51_616)) with { Limits = limits }]);

            Assert.Equal([baseline], written);
            var json = JsonNode.Parse(File.ReadAllText(baseline))!;
            Assert.Equal("kept, with the copy's own words", (string)json["description"]!);
            Assert.Equal(["gb", "nes"], json["targets"]!.AsObject().Select(target => target.Key));
            Assert.Equal(36_468.5, (double)json["targets"]!["gb"]!["meanCycles"]!);
            Assert.Equal(51_616, (long)json["targets"]!["gb"]!["maxCycles"]!);
            Assert.Equal("t-cycles", (string)json["targets"]!["gb"]!["unit"]!);
            Assert.Equal(2, (long)json["targets"]!["nes"]!["maxCycles"]!);
            Assert.Contains("copy's own words", File.ReadAllText(baseline), StringComparison.Ordinal);
            Assert.Equal(new BenchmarkBaseline(36_468.5, 51_616), new Benchmark("game", "", "", "", limits.BaselinePath, ["gb"], null).BaselineOf(directory.FullName, "gb"));

            // A new copy has no baseline file, or one without targets, until its first baseline is written.
            var copy = new Benchmark("new", "", "", "", "benchmarks/new/baseline.json", ["gb"], null);
            Directory.CreateDirectory(Path.Combine(directory.FullName, "benchmarks", "new"));
            Assert.Null(copy.BaselineOf(directory.FullName, "gb"));
            File.WriteAllText(Path.Combine(directory.FullName, copy.Baseline), """{ "description": "x" }""");
            Assert.Null(copy.BaselineOf(directory.FullName, "gb"));
            File.Delete(Path.Combine(directory.FullName, copy.Baseline));
            ComparisonPlan.WriteBaselines(directory.FullName, [Compared(Report(1000, 2000)) with { Limits = limits with { BaselinePath = copy.Baseline } }]);
            Assert.Equal(new BenchmarkBaseline(1000, 2000), copy.BaselineOf(directory.FullName, "gb"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Same(string[] expected, IEnumerable<string> actual) => Assert.Equal(expected, actual);

    private static string Text(FrameBudgetComparison comparison) => string.Join("\n", Lines(comparison)) + "\n";

    private static string[] Lines(FrameBudgetComparison comparison) => [.. comparison.Lines(labels: 5)];

    private static FrameBudgetComparison Compared(
        FrameBudgetReport? head,
        FrameBudgetReport? base_ = null,
        GameSource baseSource = GameSource.WorkingTree,
        string? headError = null,
        string? baseError = null) => new(
            "game",
            "gb",
            "script.json",
            new MeasuredSide(GameSource.WorkingTree, headError, head),
            base_ is null && baseError is null ? null : new MeasuredSide(baseSource, baseError, base_),
            null);

    private static BenchmarkLimits Limits(BenchmarkBaseline? baseline, int? minimumSteps = null) =>
        new(baseline, new BenchmarkThresholds(5, new Dictionary<string, double> { ["gb"] = 2 }), "benchmarks/game/baseline.json", minimumSteps);

    private static FrameBudgetProfile Profile(params (string Label, long Cycles)[] owners) =>
        new(2, owners.Sum(owner => owner.Cycles), LabelCycles.Of(owners.ToDictionary(owner => owner.Label, owner => owner.Cycles)));

    private static LabelCycles[] Owners(params (string Label, long Cycles)[] owners) =>
        LabelCycles.Of(owners.ToDictionary(owner => owner.Label, owner => owner.Cycles));

    // A profiled report of one measured step per list of owners: the heaviest is the one whose owners add up to the
    // most, and the profile is their sum.
    private static FrameBudgetReport Owned(params LabelCycles[][] steps)
    {
        var work = steps.Select(owners => owners.Sum(owner => owner.Cycles)).ToArray();
        var report = Report(work.Average(), work.Max(), heaviestStep: Array.IndexOf(work, work.Max()));
        return report with
        {
            CodeOwners = true,
            Profile = new FrameBudgetProfile(steps.Length, work.Sum(), LabelCycles.Of(steps.SelectMany(owners => owners)
                .GroupBy(owner => owner.Label).ToDictionary(owner => owner.Key, owner => owner.Sum(each => each.Cycles)))),
            Steps = [.. steps.Select((owners, index) => new StepWork(work[index], 100, (long)(index * Frame), 0, false, owners))],
        };
    }

    // A report whose warm-up steps ended on the warm-up pictures and its measured steps, of 1,000 cycles each, on the
    // others, its summary that of those steps.
    private static FrameBudgetReport Pictures(ulong[] warmup, params ulong[] measured) =>
        Summarized(Report(1000, 1000) with
        {
            WarmupSteps = warmup.Length,
            MeasuredSteps = measured.Length,
            WarmupPictures = warmup,
            Steps = [.. measured.Select((picture, index) => new StepWork(1000, 100, (long)(index * Frame), picture, false))],
        });

    private static FrameBudgetReport WithCycles(FrameBudgetReport report, params long[] cycles)
    {
        // A step that overruns pushes the start of each later one a frame on.
        var start = 0L;
        var steps = report.Steps.Select((step, index) =>
        {
            var moved = step with { Cycles = cycles[index], Start = start };
            start += (long)(Math.Ceiling(cycles[index] / Frame) * Frame);
            return moved;
        });
        return Summarized(report with { Steps = [.. steps] });
    }

    private static FrameBudgetReport WithDisplayOff(FrameBudgetReport report, params int[] steps) =>
        Summarized(report with { Steps = [.. report.Steps.Select((step, index) => step with { DisplayOff = steps.Contains(index) })] });

    private static FrameBudgetReport Summarized(FrameBudgetReport report) => report with
    {
        Summary = FrameBudgetSummary.Of(report.Steps, [.. Enumerable.Range(0, report.Steps.Count)], new GameBoyFrameTarget())
            ?? report.Summary with { DisplayOffSteps = [.. Enumerable.Range(0, report.Steps.Count)] },
    };

    private static FrameBudgetReport Report(
        double mean,
        long max,
        int overruns = 0,
        IReadOnlyList<int>? displayOff = null,
        FrameBudgetSafety? safety = null,
        int? fewest = 60,
        FrameBudgetProfile? profile = null,
        bool? codeOwners = null,
        int heaviestStep = 3)
    {
        var summary = new FrameBudgetSummary(
            mean,
            max,
            1,
            heaviestStep,
            100,
            Frame - mean,
            Math.Round((Frame - mean) / Line, 1),
            Frame - max,
            Math.Round((Frame - max) / Line, 1),
            overruns,
            fewest,
            displayOff ?? []);
        var steps = Enumerable.Range(0, 150).Select(index => new StepWork(index == heaviestStep ? max : 1, 100, (long)(index * Frame), 0, false)).ToArray();
        return new FrameBudgetReport(
            "gb",
            "t-cycles",
            Frame,
            Line,
            144,
            150,
            150,
            summary,
            safety ?? FrameBudgetSafety.Of(0, []),
            true,
            0,
            profile is null ? codeOwners : true,
            profile,
            [.. Enumerable.Repeat(0UL, 150)],
            [],
            steps);
    }
}
