namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>
/// Where the Game Boy target ends a step: at the frame waits the build report marks, whatever else
/// in a step reads LY and whatever interrupt handler runs between a wait's reads (#4659). Each test
/// plays a hand-assembled loop: a frame wait as the runtime's (wait for the picture, then for the
/// vertical blank), whose idle polls and completion the report marks, then a step that counts. The test machine counts the same
/// frame waits from the same marks, which every test that counts frames reads (#4665).
/// </summary>
public sealed class GameBoyFrameWaitTests
{
    private static readonly InputScript Script = InputScript.Parse(
        """{ "warmupSteps": 5, "measuredSteps": 30, "hold": [{ "buttons": ["a"], "every": 2 }] }""", "frame wait script");

    [Fact]
    public void A_step_that_waits_through_a_vertical_blank_with_reads_no_mark_names_is_one_step_that_overruns()
    {
        // Each step waits for the picture, the vertical blank and the picture again before it counts,
        // as a step whose work waits out the vertical blank does: it ends a frame later than it began.
        var report = Measure(GameBoyStepLoopRom.Build(stall: true, vblankHandler: false));

        Assert.Equal(Script.MeasuredSteps, report.Summary.Overruns);
    }

    [Fact]
    public void A_vertical_blank_handler_served_between_a_frame_wait_reads_leaves_one_step_a_frame()
    {
        // The handler, longer than the gap between two reads of a wait, runs as line 144 begins: between the
        // wait's last read of a picture line and its first of the vertical blank.
        var report = Measure(GameBoyStepLoopRom.Build(stall: false, vblankHandler: true));

        Assert.Equal(0, report.Summary.Overruns);
    }

    [Fact]
    public void A_vertical_blank_handler_that_writes_the_scroll_before_or_after_the_frame_waits_last_read_leaves_the_picture_as_drawn()
    {
        // Each step sets the scroll after its wait and the handler writes another one, as a game that splits its
        // scroll restores the top band's: served as line 144 begins, before the wait's read of it, or, with interrupts
        // held off across the wait, after it. Every line of every frame drew the step's scroll either way, which a loop
        // that leaves the scroll at 0 does not.
        var (before, beforeScroll) = MeasureWithScroll(GameBoyStepLoopRom.ScrollSplit.HandlerBeforeWaitEnds);
        var (after, afterScroll) = MeasureWithScroll(GameBoyStepLoopRom.ScrollSplit.HandlerAfterWaitEnds);
        var unscrolled = Measure(GameBoyStepLoopRom.Build(stall: false, vblankHandler: true));

        Assert.True(beforeScroll.Contains(0x20), "No step ended with the handler's scroll: the handler no longer runs before the wait's last read.");
        Assert.True(!afterScroll.Contains(0x20), "A step ended with the handler's scroll: the handler no longer runs after the wait's last read.");
        Assert.True(unscrolled.Steps[^1].Picture != after.Steps[^1].Picture, "The picture does not show the scroll the lines were drawn with.");

        Assert.Equal(before.Steps.Select(step => step.Picture), after.Steps.Select(step => step.Picture));
    }

    [Fact]
    public void A_step_that_waits_out_a_vertical_blank_with_reads_no_mark_names_advances_the_machine_one_frame_wait_a_pass()
    {
        // Each pass reads LY below 144 and then at 144 or more twice: in its frame wait and in the step's own wait.
        Assert.Equal(10, FrameWaitsOverTenPasses(GameBoyStepLoopRom.Build(stall: true, vblankHandler: false)));
    }

    [Fact]
    public void Work_between_wait_phases_leaves_one_completed_wait_per_pass()
    {
        // Work that runs through an entire picture before waiting again contributes no completion.
        Assert.Equal(10, FrameWaitsOverTenPasses(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, workInWait: true)));
    }

    [Fact]
    public void A_step_pays_for_transfer_preparation_and_the_check_that_rejects_a_late_commit()
    {
        // The transfer reaches line 148 and is refused. The wait begins after the admission check,
        // at the first poll for the picture. The same check with no mark is ordinary work.
        var loop = GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, workInWait: true);
        var report = Measure(loop);
        var unmarked = Measure(loop with { Marks = [.. loop.Marks.Where(mark => mark.Kind != GameBoyTestCpu.CommitProbeMark)] });

        Assert.All(report.Steps, step => Assert.True(step.Cycles > GameBoyTestCpu.DmgCyclesPerFrame, $"A step's work is {step.Cycles} cycles."));
        Assert.Equal(unmarked.Steps, report.Steps);
    }

    [Fact]
    public void A_direct_admission_and_an_admission_after_polling_each_complete_one_wait()
    {
        // The publication has one exit, even if a commit follows a successful poll.
        var instead = FrameWaitsOverTenPasses(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, admission: GameBoyStepLoopRom.Admission.InsteadOfWaitForVBlank));
        var after = FrameWaitsOverTenPasses(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, admission: GameBoyStepLoopRom.Admission.AfterWait));

        Assert.Equal((10, 10), (instead, after));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Admission_advances_the_script_once_and_only_direct_admission_is_late(bool late)
    {
        var admission = late ? GameBoyStepLoopRom.Admission.InsteadOfWaitForVBlank : GameBoyStepLoopRom.Admission.AfterWait;
        var report = Measure(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, admission: admission));

        Assert.Equal(late ? Script.TotalSteps : 0, report.LateSteps.Count);
        Assert.All(report.Steps.Zip(report.Steps.Skip(1)), pair =>
        {
            // With no idle interval, even the admission check is work.
            var elapsed = pair.Second.Start - pair.First.Start;
            Assert.Equal(late, pair.First.Cycles == elapsed);
        });
    }

    [Fact]
    public void Transfer_preparation_crossing_from_line_143_to_144_keeps_its_cost_and_advances_input_once()
    {
        var loop = GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, crossDuringTransfer: true);
        var cpu = new GameBoyTestCpu(loop.Rom) { CycleAccurateLy = true, Marks = loop.Marks, TraceIoReads = true };
        cpu.RunUntilWramEquals(GameBoyStepLoopRom.Passes, 2);
        var (first, last) = (cpu.IoReads[^2].Cycle, cpu.IoReads[^1].Cycle);
        Assert.True(first / 456 % 154 == 143 && last / 456 % 154 == 144 && last - first == 96,
            "The transfer no longer crosses into VBlank between its two LY reads.");
        Assert.Equal(2, cpu.VBlankWaitCompletions);

        var target = new GameBoyFrameTarget
        {
            StepObserver = (machine, step) =>
            {
                Assert.Equal(step.Step + 1, machine.Wram(GameBoyStepLoopRom.Passes));
                Assert.Equal(step.Step + 1, machine.VBlankWaitCompletions);
                Assert.Equal(step.Step % 2 == 0, machine.Held.Contains("a"));
            },
        };
        var report = Measure(loop, target, profile: true);

        Assert.Equal(Script.TotalSteps, report.LateSteps.Count);
        Assert.All(report.Steps.Zip(report.Steps.Skip(1)), pair =>
        {
            // The final LDH (12 T) finds VBlank immediately. All earlier instructions are work.
            Assert.Equal(pair.Second.Start - pair.First.Start - 12, pair.First.Cycles);
            Assert.Equal(pair.First.Cycles, Assert.Single(pair.First.Owners!).Cycles);
        });
    }

    [Fact]
    public void A_machine_given_no_marks_does_not_count_frame_waits()
    {
        var cpu = new GameBoyTestCpu(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false).Rom) { CycleAccurateLy = true };
        cpu.RunFrames(3);

        var refused = Assert.Throws<InvalidOperationException>(() => cpu.VBlankWaitCompletions);

        Assert.Contains("marks", refused.Message, StringComparison.Ordinal);
    }

    // The frame waits the test machine counts, given the loop's marks, over the ten passes after its second.
    private static long FrameWaitsOverTenPasses(GameBoyStepLoopRom.Loop loop)
    {
        var cpu = new GameBoyTestCpu(loop.Rom) { CycleAccurateLy = true, Marks = loop.Marks };
        cpu.RunUntilWramEquals(GameBoyStepLoopRom.Passes, 2);
        var before = cpu.VBlankWaitCompletions;
        cpu.RunUntilWramEquals(GameBoyStepLoopRom.Passes, 12);
        return cpu.VBlankWaitCompletions - before;
    }

    // The report, and the live SCX as each step ended.
    private static (FrameBudgetReport Report, List<byte> Scroll) MeasureWithScroll(GameBoyStepLoopRom.ScrollSplit split)
    {
        var scroll = new List<byte>();
        var target = new GameBoyFrameTarget { StepObserver = (cpu, _) => scroll.Add(cpu.IoRegister(0xFF43)) };
        return (Measure(GameBoyStepLoopRom.Build(stall: false, vblankHandler: true, split: split), target), scroll);
    }

    [Fact]
    public void A_frame_wait_in_the_second_window_of_a_cartridge_without_banks_ends_its_steps()
    {
        // The report names code there as fixed, while the machine names bank 1 in that window.
        var report = Measure(GameBoyStepLoopRom.Build(stall: false, vblankHandler: false, start: 0x4150));

        Assert.Equal(0, report.Summary.Overruns);
    }

    [Fact]
    public void The_first_step_starts_at_the_boots_wait_so_the_boots_setup_with_the_display_off_is_a_step_of_its_own()
    {
        var script = InputScript.Parse("""{ "warmupSteps": 0, "measuredSteps": 3 }""", "boot script");

        var report = FrameBudgetBuilds.Program("boot_step", IdleSource, "gb").Measure(script);

        Assert.Equal([true, false, false], report.Steps.Select(step => step.DisplayOff));
    }

    private const string IdleSource = """
        import RetroSharp.Portable2D;

        class Idle : IGame
        {
            u8 steps;
            void Start() { }
            void Draw() { }
            void Update() { steps = steps + 1; }
        }

        void Main() { Idle game; Game.Run(ref game); }
        """;

    [Fact]
    public void A_program_that_never_waits_for_frames_takes_a_step_at_each_camera_application()
    {
        // Its loop applies the camera, which waits for the next vertical blank as a frame wait would.
        var report = FrameBudgetBuilds.Program("camera_loop", CameraLoopSource, "gb", "samples/world-strip/assets/backgrounds/corridor.png").Measure(Script);

        Assert.Equal(0, report.Summary.Overruns);
    }

    private const string CameraLoopSource = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Strip("assets/backgrounds/corridor.png", border: 16, fill: 8);
            i16 cameraY = 0;
            while (true)
            {
                Camera.SetY(cameraY);
                Camera.Apply();
                cameraY -= 1;
            }
        }
        """;

    [Fact]
    public void A_step_that_waits_to_write_more_tilemap_cells_than_the_queue_holds_is_one_step()
    {
        // Past line 0, the step sets 60 cells, more than three times the queue's 18, so it waits for vertical blanks to
        // write them, and its frame wait for the next one: every step takes several frames.
        var report = FrameBudgetBuilds.Program("tilemap_overflow", TilemapOverflowSource, "gb").Measure(Script);

        Assert.True(
            report.Summary.Overruns == Script.MeasuredSteps,
            $"{report.Summary.Overruns} of {Script.MeasuredSteps} steps overran: a step was split at the queue's wait for room, " +
            "or the queue now holds 60 cells and the step no longer waits (set more).");
    }

    private const string TilemapOverflowSource = """
        import RetroSharp.Portable2D;

        class Filler : IGame
        {
            u8 total;
            i16 tile;
            void Start() { }
            void Draw() { }
            void Update()
            {
                for (u8 i = 0; i < 250; i++) { total = total + i; }
                tile = (tile + 1) & 7;
                for (i16 y = 3; y < 6; y++)
                {
                    for (i16 x = 0; x < 20; x++) { Tilemap.Set(x, y, tile); }
                }
            }
        }

        void Main() { Filler game; Game.Run(ref game); }
        """;

    [Fact]
    public void A_rom_without_its_build_report_or_frame_wait_marks_is_not_measured_and_says_why()
    {
        var rom = GameBoyStepLoopRom.Build(stall: false, vblankHandler: false);

        var withoutReport = Assert.Throws<InvalidDataException>(() => FrameBudgetMeasurement.Measure(
            FrameTarget.Create("gb", runtimeAbiPath: null), rom.Rom, null, Script, 0, checkInput: false));
        var withoutMarks = Assert.Throws<InvalidDataException>(() => Measure(rom with { Marks = [] }));

        Assert.Contains("--build-report", withoutReport.Message, StringComparison.Ordinal);
        Assert.Contains("frame wait marks", withoutMarks.Message, StringComparison.Ordinal);
    }

    private static FrameBudgetReport Measure(GameBoyStepLoopRom.Loop rom, FrameTarget? target = null, bool profile = false)
    {
        var buildReport = GameBoyBuildReports.WithMarks(rom.Marks);
        try
        {
            return FrameBudgetMeasurement.Measure(target ?? FrameTarget.Create("gb", runtimeAbiPath: null), rom.Rom, buildReport, Script, profile ? Script.MeasuredSteps : 0, checkInput: false);
        }
        finally
        {
            File.Delete(buildReport);
        }
    }
}

/// <summary>
/// A build report of a hand-assembled Game Boy ROM: one owner over its code, fixed in both windows as in a cartridge
/// without banks, and its marks.
/// </summary>
internal static class GameBoyBuildReports
{
    internal static string WithMarks(IEnumerable<BuildReportMark> points)
    {
        var marks = string.Join(", ", points.Select(mark => $$"""{ "kind": "{{mark.Kind}}", "address": {{mark.Address}} }"""));
        var path = Path.GetTempFileName();
        File.WriteAllText(path, $$"""{ "version": 3, "codeOwners": [ { "owner": "Loop", "address": 0, "length": 32768 } ], "marks": [ {{marks}} ] }""");
        return path;
    }
}

/// <summary>
/// A hand-assembled Game Boy ROM without banks, whose code starts at <c>start</c> and whose loop waits for each frame
/// as the runtime does and counts its steps at $C000.
/// With <c>stall</c>, each step first waits for the picture, the vertical blank and the picture again with LY reads
/// that are no frame wait's; with <c>vblankHandler</c>, the vertical blank interrupt is on and its handler runs nine
/// instructions. With a <c>split</c>, the handler writes SCX $20 and each step writes SCX $10 after its wait, so every
/// line draws $10; the handler runs as line 144 begins, or, with interrupts held off across the wait, after it.
/// With an <c>admission</c>, a packed commit's entry into a vertical blank (a marked instruction) follows the frame
/// wait, or follows the frame wait's wait for the picture and work that runs into the vertical blank (reads of LY no
/// mark names) in place of its wait for the vertical blank. With <c>workInWait</c>, the frame wait's wait for the picture is followed by a wait for the
/// vertical blank with reads no mark names, as a packed commit's work can run into one, and then waits for the picture
/// again before its wait for the vertical blank.
/// </summary>
internal static class GameBoyStepLoopRom
{
    /// <summary>The byte the loop counts its passes in.</summary>
    internal const ushort Passes = 0xC000;

    internal sealed record Loop(byte[] Rom, IReadOnlyList<BuildReportMark> Marks);

    internal enum ScrollSplit { None, HandlerBeforeWaitEnds, HandlerAfterWaitEnds }

    internal enum Admission { None, AfterWait, InsteadOfWaitForVBlank }

    internal static Loop Build(
        bool stall,
        bool vblankHandler,
        ushort start = 0x0150,
        ScrollSplit split = ScrollSplit.None,
        Admission admission = Admission.None,
        bool workInWait = false,
        bool crossDuringTransfer = false)
    {
        var rom = new byte[0x8000];
        byte[] entry = [0x00, 0xC3, (byte)start, (byte)(start >> 8)];    // nop; jp start
        entry.CopyTo(rom, 0x0100);
        byte[] body = split == ScrollSplit.None ? [0x00, 0x00, 0x00] : [0x3E, 0x20, 0xE0, 0x43]; // nop x3, or ld a,$20; ldh (SCX),a
        byte[] handler = [0xF5, 0xFA, 0x01, 0xC0, 0x3C, 0xEA, 0x01, 0xC0, .. body, 0xF1, 0xD9]; // push af; ld a,($C001); inc a; ld ($C001),a; body; pop af; reti
        handler.CopyTo(rom, 0x0040);
        byte[] waitPicture = [0xF0, 0x44, 0xFE, 0x90, 0x30, 0xFA];       // ldh a,(LY); cp 144; jr nc,-6
        byte[] waitVblank = [0xF0, 0x44, 0xFE, 0x90, 0x38, 0xFA];        // ldh a,(LY); cp 144; jr c,-6
        List<byte> code = [0x31, 0x00, 0xE0, 0x3E, 0x91, 0xE0, 0x40];   // ld sp,$E000, the end of the reserved stack; LCD on
        if (vblankHandler)
        {
            code.AddRange([0x3E, 0x01, 0xE0, 0xFF, 0xAF, 0xE0, 0x0F, 0xFB]); // ld a,1; ldh (IE),a; xor a; ldh (IF),a; ei
        }

        var loop = code.Count;
        if (split == ScrollSplit.HandlerAfterWaitEnds)
        {
            code.Add(0xF3);                                             // di
        }

        var marks = new List<BuildReportMark>();
        void Mark(string kind) => marks.Add(new BuildReportMark(kind, null, (ushort)(start + code.Count)));
        if (crossDuringTransfer)
        {
            // Start the step's wait near the end of line 143 on every pass.
            code.AddRange([.. waitPicture, 0xF0, 0x44, 0xFE, 143, 0x38, 0xFA, .. new byte[84]]);
        }

        Mark(GameBoyTestCpu.FrameWaitEntryMark);
        if (!workInWait && !crossDuringTransfer && admission == Admission.None)
        {
            Mark(GameBoyTestCpu.FrameWaitPollMark);
        }

        code.AddRange(waitPicture);
        if (crossDuringTransfer)
        {
            code.AddRange(new byte[17]); // 68 T of transfer preparation after the 28 T picture check.
        }

        if (workInWait)
        {
            code.AddRange([0xF0, 0x44, 0xFE, 148, 0x38, 0xFA]); // work up to line 148
            Mark(GameBoyTestCpu.CommitProbeMark);
            code.AddRange([0xF0, 0x44, 0xFE, 144, 0x38, 0x0A, 0xFE, 148, 0x30, 0x00]); // too late
            Mark(GameBoyTestCpu.FrameWaitPollMark);
            code.AddRange(waitPicture);
        }

        if (admission == Admission.AfterWait)
        {
            Mark(GameBoyTestCpu.CommitProbeMark);
            code.AddRange([0xF0, 0x44, 0xFE, 144, 0x38, 0x00]); // a visible line starts polling
        }

        if (admission != Admission.InsteadOfWaitForVBlank)
        {
            Mark(GameBoyTestCpu.FrameVBlankPollMark);
        }

        code.AddRange(waitVblank);
        if (admission == Admission.InsteadOfWaitForVBlank)
        {
            Mark(GameBoyTestCpu.CommitProbeMark);
            code.AddRange([0xF0, 0x44, 0xFE, 144, 0x38, 0x00]); // already in VBlank
        }

        if (admission != Admission.None)
        {
            Mark(GameBoyTestCpu.CommitAdmittedMark);
            code.Add(0x00);                                             // nop
        }

        Mark(GameBoyTestCpu.FrameWaitEndMark);
        if (split == ScrollSplit.HandlerAfterWaitEnds)
        {
            code.Add(0xFB);                                             // ei
        }

        if (split != ScrollSplit.None)
        {
            code.AddRange([0x3E, 0x10, 0xE0, 0x43]);                   // ld a,$10; ldh (SCX),a
        }

        if (stall)
        {
            code.AddRange([.. waitPicture, .. waitVblank, .. waitPicture]);
        }

        code.AddRange([0x21, 0x00, 0xC0, 0x34]);                       // ld hl,$C000; inc (hl)
        code.AddRange([0xC3, (byte)(start + loop), (byte)((start + loop) >> 8)]); // jp loop
        code.ToArray().CopyTo(rom, start);
        return new Loop(rom, marks);
    }
}
