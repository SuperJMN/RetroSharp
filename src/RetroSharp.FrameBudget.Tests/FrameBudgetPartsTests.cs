namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>The input script, the label lookup and the frame wait detector, each on its own.</summary>
public sealed class FrameBudgetPartsTests
{
    [Fact]
    public void A_script_holds_its_buttons_on_the_steps_of_each_period()
    {
        var script = InputScript.Parse(
            """
            { "warmupSteps": 2, "measuredSteps": 3, "hold": [
                { "buttons": ["left"], "start": 61, "every": 200, "from": 0, "to": 100 },
                { "buttons": ["right"], "every": 200, "from": 101, "to": 199 },
                { "buttons": ["a"], "every": 37 },
                { "buttons": ["b", "up"], "from": 5, "to": 6 } ] }
            """,
            "script");

        Assert.Equal(5, script.TotalSteps);
        Assert.Equal(["a"], script.Held(0));
        Assert.Empty(script.Held(60));
        Assert.Equal(["left"], script.Held(61));
        Assert.Equal(["right"], script.Held(101));
        Assert.Equal(["a", "left"], script.Held(222).Order());
        Assert.Equal(["b", "up"], script.Held(5).Order());
        Assert.Empty(script.Held(7));
    }

    // #4658: the summary of chosen measured steps, which the comparison gives as the same play over the steps whose
    // pictures agree on both sides, is the summary those steps alone make, naming its steps by their place among the
    // measured ones.
    [Fact]
    public void A_report_is_summarized_over_the_chosen_measured_steps()
    {
        // Game Boy frames of 70,224 cycles: steps of 1,000, 80,000 (an overrun), a scene load and 90,000.
        StepWork[] steps =
        [
            new(1000, 10, 0, 1, false),
            new(80_000, 20, 70_224, 2, false),
            new(5000, 30, 210_448, 3, true),
            new(90_000, 40, 280_672, 4, false),
        ];
        var gameBoy = new GameBoyFrameTarget();

        var two = FrameBudgetSummary.Of(steps, [0, 1], gameBoy)!;
        Assert.Equal(40_500, two.MeanCycles);
        Assert.Equal(80_000, two.MaxCycles);
        Assert.Equal(1, two.HeaviestStep);
        Assert.Equal(20, two.HeaviestEntryScanline);
        Assert.Equal(1, two.Overruns);
        Assert.Equal(Math.Round((70_224 - 80_000) / 456.0, 1), two.MinMarginLines);
        Assert.Empty(two.DisplayOffSteps);

        // The scene load stays out of the work and the overruns, as in the report's own summary.
        var all = FrameBudgetSummary.Of(steps, [0, 1, 2, 3], gameBoy)!;
        Assert.Equal(90_000, all.MaxCycles);
        Assert.Equal(2, all.Overruns);
        Assert.Equal([2], all.DisplayOffSteps);

        // Steps that hold no play have no summary.
        Assert.Null(FrameBudgetSummary.Of([.. steps.Select(step => step with { DisplayOff = true })], [0, 1], gameBoy));

        // Steps apart: the heaviest is named by its place among the measured steps.
        var apart = FrameBudgetSummary.Of(steps, [0, 3], gameBoy)!;
        Assert.Equal(45_500, apart.MeanCycles);
        Assert.Equal(3, apart.HeaviestStep);
        Assert.Equal(1, apart.Overruns);

        // 130 steps of one frame each, the 76th heavier; leaving out steps 60-69 leaves two runs of 60 frames. The
        // fewest steps in 60 frames count the windows inside each run, not one across the steps left out, which would
        // hold 10 steps fewer.
        StepWork[] frames = [.. Enumerable.Range(0, 130).Select(step => new StepWork(step == 75 ? 2000 : 1000, 10, step * 70_224L, 1, false))];
        var runs = FrameBudgetSummary.Of(frames, [.. Enumerable.Range(0, 130).Where(step => step is < 60 or >= 70)], gameBoy)!;
        Assert.Equal(60, runs.FewestStepsIn60Frames);
        Assert.Equal(75, runs.HeaviestStep);
        Assert.Equal(Math.Round(121_000 / 120.0, 1), runs.MeanCycles);
    }

    // #4635: the Game Boy picture holds a sprite palette only while a visible sprite selects it, so an SDK palette
    // cycle that no sprite on screen uses does not make every picture differ.
    [Fact]
    public void The_game_boy_picture_holds_a_sprite_palette_only_while_a_visible_sprite_selects_it()
    {
        var oam = new byte[160];
        var io = new byte[0x100];
        io[0x40] = 0x93; // LCD on, sprites on.
        var lines = Enumerable.Repeat(new GameBoyTestCpu.LineRegisters(0x93, 0, 0), 144).ToArray();
        ulong Picture() => GameBoyFrameTarget.Picture(_ => 0, address => oam[address - 0xFE00], address => io[address - 0xFF00], lines);
        ulong With(int register, byte value)
        {
            var saved = io[register - 0xFF00];
            io[register - 0xFF00] = value;
            var picture = Picture();
            io[register - 0xFF00] = saved;
            return picture;
        }

        // No sprite on screen: neither sprite palette shows; the background palette does.
        var none = Picture();
        Assert.Equal(none, With(0xFF48, 0x1B));
        Assert.Equal(none, With(0xFF49, 0x1B));
        Assert.NotEqual(none, With(0xFF47, 0x1B));

        // A visible sprite on OBP0: OBP0 shows, OBP1 does not.
        oam[0] = 50; oam[1] = 50;
        var onFirst = Picture();
        Assert.NotEqual(onFirst, With(0xFF48, 0x1B));
        Assert.Equal(onFirst, With(0xFF49, 0x1B));

        // The same sprite on OBP1: OBP1 shows, OBP0 does not.
        oam[3] = 0x10;
        var onSecond = Picture();
        Assert.Equal(onSecond, With(0xFF48, 0x1B));
        Assert.NotEqual(onSecond, With(0xFF49, 0x1B));

        // With sprites off on every line the frame drew no sprite shows, nor its palette.
        Array.Fill(lines, new GameBoyTestCpu.LineRegisters(0x91, 0, 0));
        var off = Picture();
        Assert.Equal(off, With(0xFF49, 0x1B));

        // A sprite off the screen selects nothing.
        Array.Fill(lines, new GameBoyTestCpu.LineRegisters(0x93, 0, 0));
        oam[0] = 0;
        var hidden = Picture();
        Assert.Equal(hidden, With(0xFF49, 0x1B));
    }

    // #4664: the Game Boy picture holds the LCDC and scroll each line of the last frame drawn started with, and whether
    // the display is on.
    [Fact]
    public void The_game_boy_picture_holds_each_lines_lcdc_and_scroll_as_the_frame_drew_it()
    {
        var io = new byte[0x100];
        io[0x40] = 0x91;
        var lines = Enumerable.Repeat(new GameBoyTestCpu.LineRegisters(0x91, 0, 0), 144).ToArray();
        ulong Picture() => GameBoyFrameTarget.Picture(_ => 0, _ => 0, address => io[address - 0xFF00], lines);
        var drawn = Picture();

        // A line drawn with another scroll or map shows another picture.
        lines[100] = lines[100] with { ScrollX = 0x08 };
        Assert.NotEqual(drawn, Picture());
        lines[100] = lines[100] with { ScrollX = 0, ScrollY = 0x15 };
        Assert.NotEqual(drawn, Picture());
        lines[100] = lines[100] with { ScrollY = 0, Lcdc = 0x99 };
        Assert.NotEqual(drawn, Picture());
        lines[100] = lines[100] with { Lcdc = 0x91 };

        // The display off shows another picture than the frame last drawn.
        io[0x40] = 0x11;
        Assert.NotEqual(drawn, Picture());
    }

    // #4498: a host makes its calls in step order, each by its tool's name and with its arguments.
    [Fact]
    public void A_script_plays_its_host_calls_in_step_order()
    {
        var script = InputScript.Parse(
            """
            { "warmupSteps": 10, "measuredSteps": 5, "host": [
                { "step": 9, "call": "companion_follow" },
                { "step": 4, "call": "companion_teleport", "arguments": { "room": "World", "targetX": 384 } } ] }
            """,
            "script");

        var host = Assert.IsType<HostScript>(script.Host);
        Assert.Equal([(4, "companion_teleport"), (9, "companion_follow")], host.Calls.Select(call => (call.Step, call.Tool)));
        Assert.Equal("""{"room":"World","targetX":384}""", host.Calls[0].Arguments.ToJsonString());
        Assert.Empty(host.Calls[1].Arguments);
        Assert.Null(InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 1 }""", "script").Host);
    }

    [Theory]
    [InlineData("""{ "measuredSteps": 3 }""", "warmupSteps")]
    [InlineData("""{ "warmupSteps": 4, "measuredSteps": 1, "host": [ { "step": 1 } ] }""", "names no tool")]
    [InlineData("""{ "warmupSteps": 4, "measuredSteps": 1, "host": [ { "call": "companion_follow" } ] }""", "needs a step of the script")]
    [InlineData("""{ "warmupSteps": 4, "measuredSteps": 1, "host": [ { "step": -1, "call": "companion_follow" } ] }""", "needs a step of the script")]
    [InlineData("""{ "warmupSteps": 4, "measuredSteps": 1, "host": [ { "step": 5, "call": "companion_follow" } ] }""", "from 0 to 4")]
    [InlineData("""{ "warmupSteps": 1, "measuredSteps": 0 }""", "measuredSteps")]
    [InlineData("""{ "warmupSteps": 1, "measuredSteps": 1, "hold": [ { "buttons": ["fire"] } ] }""", "unknown buttons fire")]
    [InlineData("""{ "warmupSteps": 1, "measuredSteps": 1, "hold": [ { "buttons": ["a"], "every": 10, "from": 4, "to": 12 } ] }""", "to < every")]
    public void A_script_that_cannot_be_played_is_rejected_with_its_reason(string json, string reason)
    {
        var error = Assert.Throws<InvalidDataException>(() => InputScript.Parse(json, "bad.json"));
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tools_default_script_is_a_valid_script()
    {
        var script = InputScript.Load(Path.Combine(TestRepository.Root(), "tools", "perf", "default-script.json"));

        Assert.True(script.MeasuredSteps > 0);
        Assert.Contains(Enumerable.Range(0, script.TotalSteps), step => script.Held(step).Count > 0);
    }

    [Fact]
    public void A_range_names_the_code_it_covers_within_its_window_and_bank()
    {
        // A Game Boy-like map: fixed code below 0x4000, a switchable bank above it.
        var labels = CodeOwners.Create(
            [
                (-1, 0x0150, 0x0100, "Boot"),
                (-1, 0x0250, 0x0010, "Walk"),
                (2, 0x4000, 0x0100, "Walk"),
                (3, 0x4000, 0x0100, "Walk_3"),
                (3, 0x4100, 0x0100, "Main"),
            ],
            [],
            address => address switch { < 0x4000 => (ushort)0, < 0x8000 => (ushort)0x4000, _ => null });

        Assert.Equal(CodeOwners.Unnamed, labels.At(0x0100, null));
        Assert.Equal("Boot", labels.At(0x01FF, null));
        Assert.Equal(CodeOwners.Unnamed, labels.At(0x0260, null));
        Assert.Equal("Walk", labels.At(0x4010, 2));
        Assert.Equal("Walk_3", labels.At(0x4010, 3));
        Assert.Equal("Main", labels.At(0x4100, 3));
        // The start of a bank belongs to no function of the bank before it, and a bank without a
        // range there names nothing.
        Assert.Equal("Walk_3", labels.At(0x4000, 3));
        Assert.Equal(CodeOwners.Unnamed, labels.At(0x4100, 2));
        Assert.Equal(CodeOwners.Unnamed, labels.At(0x4000, 9));
        Assert.Equal(CodeOwners.Ram, labels.At(0xC000, null));
    }

    // Two functions whose names differ only by a numeric segment are two owners in the build report the
    // compiler wrote, and each one's entry, where its calls go, is named after its own function.
    private const string TwoNumberedWalkers = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

        class G : IGame
        {
            u8 total;
            void Start() { }
            void Draw() { Sprite.Draw(Hero, 40, 80, 0); }
            void Update() { total = total + 1; }
        }

        void Walk_2_x(u8 a) { u8 s = a; for (u8 i = 0; i < 20; i++) { s = s + i; } }
        void Walk_3_x(u8 a) { u8 s = a; for (u8 i = 0; i < 20; i++) { s = s ^ i; } }
        void Main() { Walk_2_x(1); Walk_3_x(2); Walk_2_x(3); Walk_3_x(4); G game; Game.Run(ref game); }
        """;

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    public void Functions_named_alike_but_for_a_number_keep_their_own_code(string target)
    {
        var build = FrameBudgetBuilds.Program("walkers", TwoNumberedWalkers, target, "samples/sprite-draw/assets/sprites/hero.png");
        var labels = CodeOwners.FromBuildReport(build.BuildReport, build.Machine.WindowStart)!;
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(build.BuildReport));
        var symbols = report.RootElement.GetProperty("symbols").EnumerateArray().ToList();

        // The entry of a function is where its calls go: the label the compiler gave its body.
        foreach (var function in new[] { "Walk_2_x", "Walk_3_x" })
        {
            var entry = symbols.Single(symbol => symbol.GetProperty("name").GetString() == $"user_fn_{function}");
            var bank = entry.TryGetProperty("bank", out var value) ? value.GetInt32() : (int?)null;
            Assert.Equal(function, labels.At(entry.GetProperty("address").GetUInt16(), bank));
        }
    }

    [Fact]
    public void A_build_report_without_code_owners_gives_totals_only()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "version": 3, "symbols": [ { "name": "boot", "address": 336 } ] }""");
            Assert.Null(CodeOwners.FromBuildReport(path, _ => 0));
            File.WriteAllText(path, """{ "version": 3, "codeOwners": [ { "owner": "Boot", "address": 336, "length": 100 } ], "marks": [ { "kind": "k", "address": 340 } ] }""");
            var labels = CodeOwners.FromBuildReport(path, _ => 0)!;
            Assert.Equal("Boot", labels.At(400, null));
            Assert.Equal(CodeOwners.Unnamed, labels.At(436, null));
            Assert.Equal([new BuildReportMark("k", null, 340)], labels.Marks);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_wait_runs_from_the_first_poll_of_a_run_to_the_ready_one()
    {
        // A FramePending-style signal: a wait polls it until it reads non-zero.
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 3 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var detector = new FramePollDetector(recorder, (_, read) => read.Value != 0, cycle => (int)(cycle / 100), owners: null);
        var cycle = 0L;
        recorder.SetVBlanks(() => cycle / 100);
        void Run(int? polled, int cycles = 4)
        {
            detector.Instruction(cycle, cycle + cycles, 0x8000, null, polled is { } value ? new FramePoll(0, value) : null, mainLine: true);
            cycle += cycles;
        }

        // Boot work, then a wait whose third poll is ready.
        Run(null, 1_000);
        Run(0); Run(null); Run(0); Run(null); Run(1);
        Assert.Equal(1, recorder.WaitsSeen);

        // A step of 2,000 cycles that finds the signal already set: a wait that does not wait.
        Run(null, 2_000);
        var entry = cycle;
        Run(1);
        Assert.Equal(2, recorder.WaitsSeen);

        // A step that checks the signal once in its work, far from the wait that follows.
        Run(null, 300); Run(0); Run(null); Run(null); Run(null); Run(null, 200);
        Run(0); Run(null); Run(1);

        // A step whose interrupt handler runs between two polls of its wait.
        Run(null, 500);
        Run(0);
        detector.Instruction(cycle, cycle + 40, 0xC000, null, null, mainLine: false);
        cycle += 40;
        detector.Instruction(cycle, cycle + 40, 0xC010, null, null, mainLine: false);
        cycle += 40;
        detector.Instruction(cycle, cycle + 40, 0xC020, null, null, mainLine: false);
        cycle += 40;
        detector.Instruction(cycle, cycle + 40, 0xC030, null, null, mainLine: false);
        cycle += 40;
        Run(null); Run(1);

        Assert.True(recorder.Done);
        Assert.Equal([2_000L, 300L + 4 + 4 + 4 + 4 + 200, 500L], recorder.Measured.Select(step => step.Cycles));
        Assert.Equal((int)(entry / 100), recorder.Measured[0].EntryScanline);
    }

    [Fact]
    public void A_target_that_groups_its_polls_into_runs_keeps_a_run_across_more_main_line_instructions_than_the_gap()
    {
        // The target's machine says which poll starts a run (the Game Boy's): six instructions between two polls of one
        // run leave the wait starting at its first poll, so they are idle time, not the step's work; and a poll it starts
        // a run with, one instruction after another poll, makes that poll and instruction work.
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 2 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var detector = new FramePollDetector(recorder, (_, read) => read.Value != 0, cycle => (int)(cycle / 100), owners: null);
        var cycle = 0L;
        recorder.SetVBlanks(() => cycle / 1_000);
        void Run(int? polled, bool startsRun = false, int cycles = 4)
        {
            detector.Instruction(cycle, cycle + cycles, 0x8000, null, polled is { } value ? new FramePoll(0, value, startsRun) : null, mainLine: true);
            cycle += cycles;
        }

        void Wait()
        {
            Run(0, startsRun: true);
            for (var instruction = 0; instruction < FramePollDetector.MaximumGap * 2; instruction++)
            {
                Run(null);
            }

            Run(1);
        }

        Run(null, cycles: 1_000);
        Wait();
        Run(null, cycles: 2_000);
        Wait();
        Run(null, cycles: 1_000);
        Run(0, startsRun: true);
        Run(null);
        Wait();

        Assert.True(recorder.Done);
        Assert.Equal([2_000L, 1_000L + 4 + 4], recorder.Measured.Select(step => step.Cycles));
    }

    [Fact]
    public void A_frame_entered_without_polling_ends_a_step()
    {
        // Frames of 1,000 cycles. A commit that enters the frame it finds reads no polled signal, so its entry
        // without polling ends the step.
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 5 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var detector = new FramePollDetector(recorder, (_, read) => read.Value != 0, cycle => (int)(cycle / 100), owners: null);
        var cycle = 0L;
        recorder.SetVBlanks(() => cycle / 1_000);
        void Run(int? polled, int cycles = 4)
        {
            detector.Instruction(cycle, cycle + cycles, 0x8000, null, polled is { } value ? new FramePoll(0, value) : null, mainLine: true);
            cycle += cycles;
        }

        Run(null, 1_000);
        Run(0); Run(null); Run(1);
        Assert.Equal(1, recorder.WaitsSeen);

        // The next iteration's work runs into the following frame, where the commit enters it.
        Run(null, 1_500);
        detector.FrameEntered(cycle);
        Assert.Equal(2, recorder.WaitsSeen);

        // The iteration after it waits as usual.
        Run(null, 300);
        Run(0); Run(null); Run(1);
        Assert.Equal(3, recorder.WaitsSeen);
        Assert.Equal([1_500L, 300L], recorder.Measured.Select(step => step.Cycles));
    }

    [Fact]
    public void The_game_boy_and_the_master_system_count_a_vertical_blank_from_its_first_line()
    {
        // Game Boy: 456 T-cycles a line, the vertical blank from line 144 of 154. Master System: 228 T-states a line,
        // the vertical blank from the 192nd active line, line 219 of 262 counted from the top border's first.
        long[] GameBoy(params int[] lines) => [.. lines.Select(line => GameBoyFrameTarget.VBlanksBegun(line * 456L))];
        long[] MasterSystem(params int[] lines) => [.. lines.Select(line => MasterSystemFrameTarget.VBlanksBegun(line * 228L))];

        Assert.Equal<long[]>([0L, 1L, 1L, 2L], GameBoy(143, 144, 154 + 143, 154 + 144));
        Assert.Equal<long[]>([0L, 1L, 1L, 2L], MasterSystem(218, 219, 262 + 218, 262 + 219));
    }

    [Fact]
    public void Two_frame_waits_in_one_vertical_blank_period_stop_the_run_as_a_misread_wait()
    {
        // Frames of 1,000 cycles, a vertical blank beginning at each multiple. The second wait ends late, after a long
        // interrupt handler, and the third ends 700 cycles after it: two steps, since a vertical blank began between.
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 5 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var now = 0L;
        recorder.SetVBlanks(() => now / 1_000);
        void Wait(long entry, long end, bool waited = true)
        {
            now = end;
            recorder.FrameWait(entry, 0, end, waited);
        }

        Wait(0, 10);
        Wait(800, 1_310);
        Wait(1_900, 2_010);

        var error = Assert.Throws<InvalidOperationException>(() => Wait(2_100, 2_110));
        Assert.Equal(
            "Two frame waits ended 100 cycles apart, in one vertical blank period, after 3 waits: the tool misread the program's frame wait.",
            error.Message);
        Assert.Equal([790L, 590L], recorder.Measured.Select(step => step.Cycles));
    }

    [Fact]
    public void A_late_steps_wait_that_did_not_wait_lets_the_next_wait_end_in_its_vertical_blank_period()
    {
        // A step of 1,200 cycles runs past its frame of 1,000 and finds its frame begun; the next step
        // fits in what is left of that frame and waits for the one after it.
        // A warm-up step comes first. The late step is the script's step 1: its frame wait did not wait (#4658).
        var script = InputScript.Parse("""{ "warmupSteps": 1, "measuredSteps": 3 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var now = 0L;
        recorder.SetVBlanks(() => now / 1_000);
        void Wait(long entry, long end, bool waited)
        {
            now = end;
            recorder.FrameWait(entry, 0, end, waited);
        }

        Wait(0, 10, waited: true);
        Wait(800, 1_010, waited: true);
        Wait(2_210, 2_212, waited: false);
        Wait(2_600, 3_010, waited: true);

        // A wait in the vertical blank period of one that waited still stops the run.
        var error = Assert.Throws<InvalidOperationException>(() => Wait(3_100, 3_110, waited: false));
        Assert.Contains("misread the program's frame wait", error.Message, StringComparison.Ordinal);
        Assert.Equal([1_200L, 388L], recorder.Measured.Select(step => step.Cycles));
        Assert.Equal([1], recorder.LateSteps);
    }

    [Fact]
    public void A_step_with_the_display_off_is_named_apart_and_a_late_step_of_play_still_overruns()
    {
        // Game Boy frames. Step 1 turns the display off and on inside its four frames of work, as a scene load does;
        // step 2 turns it off and step 3 starts with it off and turns it on; step 4 is play that runs past its frame.
        var target = new GameBoyFrameTarget();
        var frame = (long)target.FrameCycles;
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 5 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var now = 0L;
        recorder.SetVBlanks(() => now / frame);
        void Wait(long entry, long end, bool waited = true)
        {
            now = end;
            recorder.FrameWait(entry, 0, end, waited);
        }

        recorder.Display(on: true);
        Wait(0, 10);
        Wait(1_010, frame + 10);
        recorder.Display(on: false);
        recorder.Display(on: true);
        Wait((5 * frame) + 10, (6 * frame) + 10);
        recorder.Display(on: false);
        Wait((6 * frame) + 1_010, (7 * frame) + 10);
        recorder.Display(on: true);
        Wait((7 * frame) + 2_010, (8 * frame) + 10);
        Wait((9 * frame) + 510, (9 * frame) + 520, waited: false);
        var report = FrameBudgetReport.Create(target, script, recorder, FrameBudgetSafety.Of(0, []), null, false, false);

        Assert.Equal([false, true, true, true, false], report.Steps.Select(step => step.DisplayOff));
        Assert.Equal([1, 2, 3], report.Summary.DisplayOffSteps);
        Assert.Equal(1, report.Summary.Overruns);
        Assert.Equal(frame + 500, report.Summary.MaxCycles);
        Assert.Equal(4, report.Summary.HeaviestStep);
        Assert.Equal(1_000, report.Summary.MinCycles);
        Assert.Equal((1_000 + frame + 500) / 2.0, report.Summary.MeanCycles);
    }

    [Fact]
    public void A_run_whose_every_measured_step_had_the_display_off_measures_no_play()
    {
        var target = new GameBoyFrameTarget();
        var frame = (long)target.FrameCycles;
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 2 }""", "script");
        var recorder = new StepRecorder(script, applyInput: false, profiledSteps: 0);
        var now = 0L;
        recorder.SetVBlanks(() => now / frame);
        recorder.Display(on: false);
        for (var wait = 0; wait < 3; wait++)
        {
            now = (wait * frame) + 10;
            recorder.FrameWait(now - 5, 0, now, waited: true);
        }

        var error = Assert.Throws<InvalidOperationException>(
            () => FrameBudgetReport.Create(target, script, recorder, FrameBudgetSafety.Of(0, []), null, false, false));
        Assert.Contains("Every measured step ran with the display off", error.Message, StringComparison.Ordinal);
    }
}
