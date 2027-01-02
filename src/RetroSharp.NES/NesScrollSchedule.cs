namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using State = NesRuntimeMemoryLayout.ScrollSplit;

/// <summary>
/// A change of scroll down the picture: from <paramref name="Line"/> the PPU draws the name-table rows from
/// <paramref name="NameTableRow"/>, of the 60 the name tables of <paramref name="NameTableColumn"/> (0 or 32) stack, from
/// their top line and from the column of the position the event takes.
/// </summary>
public readonly record struct NesScrollEvent(int Line, int NameTableRow, int NameTableColumn)
{
    private int Row => NameTableRow % NesScrollSplit.NameTableRows;

    /// <summary>The first PPU address write: the name table, whose low bit is 0, that an X's bit 8 picks the right one of.</summary>
    public byte High => (byte)(((NameTableRow / NesScrollSplit.NameTableRows * 2) + (NameTableColumn / NesScrollSplit.NameTableColumns)) << 2);

    /// <summary>The vertical scroll write: the row, from its top line.</summary>
    public byte Y => (byte)(Row << 3);

    /// <summary>The second PPU address write, which the X's column adds its bits to.</summary>
    public byte Low => (byte)((Row & 7) << 5);

    /// <summary>The counter's latch for the event from the frame's NMI on.</summary>
    public byte Latch => LatchAfter(0);

    /// <summary>The counter's latch for the event from the interrupt of one at <paramref name="line"/> on.</summary>
    public byte LatchAfter(int line) => checked((byte)(Line - line - 1));
}

/// <summary>
/// The RAM of a schedule with bands: lists of events, each a row of the same place in five arrays, closed by one whose
/// <see cref="Latch"/> is 0. The first list is the HUD's event alone, or none, for a picture without bands; the camera
/// writes the next picture's events in the one of the other two that the PPU is not showing.
/// </summary>
public sealed class NesScrollTable(RamBlockFields ram, NesScrollSchedule schedule) : RamBlock(ram), IRamBlock
{
    public static string Name => "scroll_schedule";

    /// <summary>The first event of the list that the next scroll write shows, and of the one the picture shows.</summary>
    public RamField Staged { get; } = ram.Field(1);

    public RamField Shown { get; } = ram.Field(1);

    /// <summary>The latch of the shown list's first event, 0 for none.</summary>
    public RamField ShownLatch { get; } = ram.Field(1);

    /// <summary>The event the next interrupt shows.</summary>
    public RamField Next { get; } = ram.Field(1);

    /// <summary>The latch that leads to each event from the one before, or 0 past the last.</summary>
    public RamField Latch { get; } = ram.Field(Entries(schedule));

    public RamField High { get; } = ram.Field(Entries(schedule));

    public RamField Y { get; } = ram.Field(Entries(schedule));

    public RamField X { get; } = ram.Field(Entries(schedule));

    public RamField Low { get; } = ram.Field(Entries(schedule));

    /// <summary>Where the camera's two lists start.</summary>
    public byte First { get; } = (byte)Flat(schedule);

    public byte Second { get; } = checked((byte)((2 * Flat(schedule)) + schedule.Bands));

    // The events of the list without bands, its end counted, which the camera's lists end with too.
    private static int Flat(NesScrollSchedule schedule) => schedule.Split is null ? 1 : 2;

    private static int Entries(NesScrollSchedule schedule) => (3 * Flat(schedule)) + (2 * schedule.Bands);
}

/// <summary>
/// The changes of scroll down a picture, in the order of their lines, each shown by the MMC3's scanline interrupt: the
/// picture's hidden top (<see cref="HidesTop"/>), up to <paramref name="Bands"/> strips of the scene that move at a speed
/// of their own, and the <paramref name="Split"/>. The NMI arms the counter every frame (<see cref="EmitArm"/>), and so does
/// the frame's scroll write, which also keeps the scroll it writes (<see cref="State"/>); each interrupt then
/// comes two lines before its event (<see cref="EmitInterruptHandler"/>), counts to the next one's and points the PPU
/// at its rows, its last two writes in the horizontal blank of the line before it. The NMI writes the kept scroll back
/// before it arms (<see cref="EmitRestore"/>), so the next frame starts from it whether or not the program's step ends in
/// time, and whatever line the counter clocks last (#3990). Without bands the one event is constant and its values are in
/// the code; with them the events are in <see cref="Table"/>.
/// </summary>
public sealed record NesScrollSchedule(NesScrollSplit? Split, int Bands)
{
    // The handler's first instruction to the end of a write in the horizontal blank: the X scroll write then ends 109
    // cycles after it, which the counter's interrupt at dot 260 of the line two before the event, where the sprites'
    // fetches raise A12 (FCEUmm clocks its counter at dot 266 of every line, #4087), puts at dots 267 to 285 of the line
    // before it when the instruction it waits for takes 0 to 6 more cycles, and the PPU address write 4 or 6 cycles later,
    // at most at dots 285 to 303: both in that line's horizontal blank, dots 257 to 320, with about 5 cycles to spare at
    // dot 260 and 3 at FCEUmm's 266 for a longer wait (a taken branch, which delays the interrupt by an instruction, the
    // DMC's fetch of up to 4, or the one array or branch that crosses a page).
    private const int BlankWrite = 109;

    // The handler's first look at whether its interrupt hides the picture's top: its load 4 and its branch not taken 2,
    // which the wait gives back.
    private const int DispatchCycles = 6;

    // What an event's handler takes before its wait, its first instructions 7 included, and after it to the end of its X
    // scroll write: with constants the phase 6, the early writes 12 and the last load and write 6; with the table the
    // registers' saving 10, the next event's count 23, the places 12, the early writes 16, the last values 8 and the write 4.
    private int EventWait => BlankWrite - (HasTable ? 7 + 10 + 23 + 12 + 16 + 8 + 4 : 7 + 6 + 12 + 6) - (HidesTop ? DispatchCycles : 0);

    // The hiding interrupt's: its first instructions 7, its head 7 with the taken branch (8 where the branch crosses a
    // page), the clears and the phase 12, the latch and its stores 22, the mask's write 6; with the table, whose next latch
    // may be none, 31.
    private int HideWait => BlankWrite - (7 + 7 + 12 + 6) - (HasTable ? 31 : 22);

    // Background and sprites shown, including their leftmost 8 pixels; and with the background off, which the picture's
    // top lines show with.
    internal const byte RenderingOnMask = 0x1E;

    private const byte SpritesOnlyMask = RenderingOnMask & ~0x0A;

    private bool HasTable => Bands > 0;

    /// <summary>
    /// The CPU cycles the schedule takes a frame: the interrupts' entries and handlers, and the NMI's restore and arming.
    /// </summary>
    internal int FrameCycles =>
        (Events * EventCycles) + (HidesTop ? 7 + BlankWrite + 10 : 0) + RestoreCycles + ArmCycles;

    private int Events => Bands + (Split is null ? 0 : 1);

    /// <summary>The CPU cycles one event of a schedule with bands takes of a frame.</summary>
    public const int BandEventCycles = 7 + BlankWrite + 4 + 22;

    // Entry 7, the handler to the end of its X write, the PPU address write and the exit.
    private int EventCycles => HasTable ? BandEventCycles : 7 + BlankWrite + 6 + 10;

    /// <summary>
    /// The CPU cycles the schedule adds to a vertical blank: the NMI's restore and arming, and the frame's scroll write's
    /// own, after its reset of the PPU address, its stores of the scroll it keeps and the mask for it.
    /// </summary>
    internal int VideoSafeCycles => RestoreCycles + ArmCycles + FrameArmCycles + KeepScrollCycles;

    // The phase and the branch past the writes 6, the three writes 24; where the top may hide, the phase's store 4, the
    // hidden line's load and branch 6 and the mask's write 6.
    private int RestoreCycles => 6 + 24 + (HidesTop ? 16 : 0);

    // The phase's clear 6 and the counter's three writes 14; where the top may hide, the last hidden line's load 4, the
    // interrupt's kind 4, the branch 2 and the jump 3 or the branch 3 and the latch's load 2; where a page may cover the
    // HUD's rows (CoveredRowsFlag, #4293), checking it (4 + 2) and FirstNameTableShown bit 0 (3 + 2 + 2 not taken, + 3
    // past $E000 without HidesTop = 16; or 3 + 2 + 3 taken BCC with HidesTop = 14). With the table, the shown list's start
    // 8, its first latch and whether there is one 6, and the branch past $E000 3.
    private int ArmCycles => 20 + (HidesTop ? 13 : 0) + (HasTable ? 15 : PageMayCoverRows ? (HidesTop ? 14 : 16) : 0);

    // The arming after the frame's scroll write, which the NMI's has already cleared the phase and turned the interrupt on
    // for, so without those 6 and 4 (and without the branch past $E000); where the top may hide, the last hidden line from
    // the kept scroll, 31 in place of its load's 4, its store 4, and the mask: whether the last picture rendered 6 and its
    // write 6. With the table, the staged list 21, and whether the page covers the HUD's event, its last, 17, in place of
    // the phase and the shown list's start; the interrupt is turned on, as the NMI's list may have had none.
    private int FrameArmCycles => (HasTable
            ? ArmCycles - 6 - 8 + 21 + (PageMayCoverRows ? 17 : 0)
            : ArmCycles - 10 - (PageMayCoverRows && !HidesTop ? 3 : 0))
        + (HidesTop ? 27 + 4 + 12 : 0);

    private const int KeepScrollCycles = 12;

    /// <summary>
    /// Whether a camera of the program may stand above <see cref="NesScrollSplit.TopScrollRow"/>, at the start above a scene
    /// shorter than the playfield, and so show the four-screen ring's last rows, the HUD's among them, above the scene
    /// (#4096): those lines start with the background off, and an earlier interrupt turns it on at row 0's first line.
    /// </summary>
    public bool HidesTop { get; init; }

    /// <summary>
    /// Whether the program's page may cover the name-table rows below the HUD's split (#4293), which then checks
    /// <see cref="CoveredRowsFlag"/> before it arms its interrupt.
    /// </summary>
    internal bool PageMayCoverRows { get; init; }

    /// <summary>
    /// The byte, nonzero while a page covers the rows below the split, so that the split's interrupt is not armed and the
    /// picture runs down to the screen's last row (<see cref="NesMachineExtension.SplitRowsCoveredFlag"/>). A
    /// build attempt sets it once its RAM is reserved; read only where <see cref="PageMayCoverRows"/>.
    /// </summary>
    internal ushort? CoveredRowsFlag { get; init; }

    private ushort? CoveredRows => PageMayCoverRows
        ? CoveredRowsFlag ?? throw new InternalCompilerError("The NES scroll schedule was emitted before its build attempt resolved the covered rows' flag.")
        : null;

    /// <summary>
    /// The zero-page byte, nonzero while the screen shows the first name table from its corner and with bit 0 set once it
    /// shows it whole, which lets a page's or a box's opening and closing keep the split armed
    /// (<see cref="NesMachineExtension.FirstNameTableShownFlag"/>). A build attempt sets it once its RAM is
    /// reserved; read only where <see cref="PageMayCoverRows"/>.
    /// </summary>
    internal byte? FirstNameTableShownFlag { get; init; }

    private byte FirstNameTableShown =>
        FirstNameTableShownFlag ?? throw new InternalCompilerError("The NES scroll schedule was emitted before its build attempt resolved the first name table's shown flag.");

    /// <summary>The events' RAM, which a build attempt sets once it is reserved (<see cref="NesMachineExtension.ScrollTable"/>).</summary>
    internal NesScrollTable? RamTable { get; init; }

    private NesScrollTable Table =>
        RamTable ?? throw new InternalCompilerError("The NES scroll schedule was emitted before its build attempt reserved its events.");

    private byte SplitLatch => Split!.Event.Latch;

    /// <summary>The HUD's split as the build report's sections tell it (<see cref="NesMachineExtension.ReportSections"/>).</summary>
    internal NesScreenSplit? Reported =>
        Split is { } split ? new(split.Line, split.NameTableRow, split.NameTableColumn, split.Rows, FrameCycles) : null;

    /// <summary>At boot, which zeroed the RAM: the HUD's event in the table's first list. Clobbers A.</summary>
    internal void EmitInitialization(PrgBuilder builder)
    {
        if (!HasTable || Split is null)
        {
            return;
        }

        var shown = Split.Event;
        foreach (var (field, value) in new[] { (Table.Latch, shown.Latch), (Table.High, shown.High), (Table.Y, shown.Y), (Table.Low, shown.Low) })
        {
            builder.LoadAImmediate(value);
            builder.StoreAAbsolute(field);
        }
    }

    /// <summary>
    /// Arms the counter for the frame: phase 0 and an interrupt two lines before the first event, counted once a line from
    /// the pre-render line's, which reloads it. Where the top may hide (<see cref="HidesTop"/>) and the kept scroll shows
    /// lines above row 0 (<see cref="State.LastHiddenLine"/>), the interrupt comes two lines before row 0's first instead,
    /// and arms the next. A write that keeps a scroll arms after it (<paramref name="keepsScroll"/>), which takes that
    /// scroll's last hidden line; the NMI arms from the one kept. The frame's scroll write (<paramref name="frameWrite"/>)
    /// comes after the NMI's arming in the same vertical blank, which cleared the phase and turned the interrupt on, and
    /// it also sets PPUMASK for its scroll after a picture that rendered (<see cref="State.Rendered"/>): the NMI's restore
    /// set the one of the scroll kept before, and a camera that crosses row 0 changes it. With bands every arming but the
    /// NMI's shows the list the camera staged, and the NMI's the one the last picture showed
    /// (<paramref name="showsStaged"/>). Clobbers A, and X with <paramref name="showsStaged"/>.
    /// </summary>
    internal void EmitArm(PrgBuilder builder, bool keepsScroll, bool frameWrite = false, bool showsStaged = true)
    {
        if (!frameWrite)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(State.Phase);
        }

        if (HasTable)
        {
            EmitStartList(builder, showsStaged);
        }

        if (!HidesTop)
        {
            if (!HasTable && CoveredRows is { } coveredFlag)
            {
                // Suppress the split only while the covered rows' flag is set and the page or opened box is shown (FirstNameTableShown
                // bit 0 set), so a box's opening and closing bands keep the HUD visible instead of flashing terrain (#4293).
                var arm = builder.CreateLabel("nes_split_arm_footer");
                var off = builder.CreateLabel("nes_split_arm_off");
                var done = builder.CreateLabel("nes_split_arm_done");
                builder.LoadAAbsolute(coveredFlag);
                builder.BranchRelative(0xF0, arm); // BEQ: the HUD shows
                builder.LoadAZeroPage(FirstNameTableShown);
                builder.ShiftRightA();
                builder.BranchRelative(0xB0, off); // BCS: a page or opened box holds the HUD's rows
                builder.Label(arm);
                builder.LoadAImmediate(SplitLatch);
                EmitLatch(builder, on: !frameWrite);
                if (!frameWrite)
                {
                    builder.BranchRelative(0xD0, done); // BNE: always, as no event is on line 1
                    builder.Label(off);
                    builder.StoreAAbsolute(0xE000); // off, in case rendering turned off after a previous arm
                    builder.Label(done);
                }
                else
                {
                    builder.Label(off);
                }

                return;
            }

            EmitFirstLatch(builder, frameWrite);
            return;
        }

        var split = builder.CreateLabel("nes_split_arm_split");
        var armed = builder.CreateLabel("nes_split_armed");
        if (keepsScroll)
        {
            EmitLastLineAboveRowZeroToA(builder);
            builder.StoreAAbsolute(State.LastHiddenLine);
        }
        else
        {
            builder.LoadAAbsolute(State.LastHiddenLine);
        }

        builder.StoreAAbsolute(State.Hides); // nonzero: the next interrupt is the hiding one
        builder.BranchRelative(0xF0, split); // BEQ: nothing hides
        EmitLatch(builder, on: HasTable || !frameWrite);
        EmitMask(SpritesOnlyMask);
        builder.JumpAbsolute(armed);
        builder.Label(split);
        if (!HasTable && CoveredRows is { } topCoveredFlag)
        {
            var arm = builder.CreateLabel("nes_split_arm_footer");
            var mask = builder.CreateLabel("nes_split_arm_mask");
            builder.LoadAAbsolute(topCoveredFlag);
            builder.BranchRelative(0xF0, arm); // BEQ: the HUD shows
            builder.LoadAZeroPage(FirstNameTableShown);
            builder.ShiftRightA();
            builder.BranchRelative(0x90, arm); // BCC: opening or closing box keeps the HUD visible
            // Always disable the IRQ here, even on frameWrite: the NMI may have armed the hiding IRQ from the
            // previous frame's nonzero LastHiddenLine before a whole page reset the scroll to (0, 0) (#4293).
            builder.StoreAAbsolute(0xE000);
            builder.BranchRelative(0xB0, mask); // BCS: always (carry set from ShiftRightA)
            builder.Label(arm);
            builder.LoadAImmediate(SplitLatch);
            EmitLatch(builder, on: !frameWrite);
            builder.Label(mask);
        }
        else
        {
            EmitFirstLatch(builder, frameWrite);
        }

        EmitMask(RenderingOnMask);
        builder.Label(armed);

        void EmitMask(byte mask)
        {
            if (!frameWrite)
            {
                return;
            }

            builder.LoadAAbsolute(State.Rendered);
            builder.BranchRelative(0xF0, armed); // BEQ: rendering is off
            builder.LoadAImmediate(mask);
            builder.StoreAAbsolute(0x2001);
        }
    }

    // The list the picture shows: the staged one, or its empty end where that is the HUD's event alone and a page holds the
    // HUD's rows; or the last picture's.
    private void EmitStartList(PrgBuilder builder, bool showsStaged)
    {
        if (!showsStaged)
        {
            builder.LoadAAbsolute(Table.Shown);
            builder.StoreAAbsolute(Table.Next);
            return;
        }

        builder.LoadXAbsolute(Table.Staged);
        if (CoveredRows is { } coveredFlag)
        {
            var shows = builder.CreateLabel("nes_schedule_shows_split");
            builder.BranchRelative(0xD0, shows); // BNE: the scene's list
            builder.LoadAAbsolute(coveredFlag);
            builder.BranchRelative(0xF0, shows); // BEQ
            builder.LoadAZeroPage(FirstNameTableShown);
            builder.ShiftRightA();
            builder.BranchRelative(0x90, shows); // BCC: opening or closing keeps the HUD visible
            builder.IncrementX();
            builder.Label(shows);
        }

        builder.StoreXAbsolute(Table.Shown);
        builder.StoreXAbsolute(Table.Next);
        builder.LoadAAbsoluteX(Table.Latch);
        builder.StoreAAbsolute(Table.ShownLatch);
    }

    // The latch of the first event, and the interrupt off where the shown list has none.
    private void EmitFirstLatch(PrgBuilder builder, bool frameWrite)
    {
        if (!HasTable)
        {
            builder.LoadAImmediate(SplitLatch);
            EmitLatch(builder, on: !frameWrite);
            return;
        }

        var off = builder.CreateLabel("nes_schedule_off");
        var done = builder.CreateLabel("nes_schedule_armed");
        builder.LoadAAbsolute(Table.ShownLatch);
        builder.BranchRelative(0xF0, off); // BEQ
        EmitLatch(builder);
        builder.BranchRelative(0xD0, done); // BNE: always
        builder.Label(off);
        builder.StoreAAbsolute(0xE000);
        builder.Label(done);
    }

    // The latch A, a reload at the next count, and the interrupt on unless it already is.
    private static void EmitLatch(PrgBuilder builder, bool on = true)
    {
        builder.StoreAAbsolute(0xC000); // the latch
        builder.StoreAAbsolute(0xC001); // reload at the next count
        if (on)
        {
            builder.StoreAAbsolute(0xE001);
        }
    }

    // A = the last of the lines the kept scroll shows above row 0: its top in the lower name tables, past the lowest a
    // camera at or below row 0 shows the playfield from (the split's row less the playfield's lines), is a camera above
    // row 0 at Y (top - 480), whose -Y lines show the ring's last rows, so line -Y - 1, at least 1, which the interrupt
    // comes for; else 0.
    private void EmitLastLineAboveRowZeroToA(PrgBuilder builder)
    {
        var none = builder.CreateLabel("nes_split_lines_none");
        var lines = builder.CreateLabel("nes_split_lines");
        var done = builder.CreateLabel("nes_split_lines_done");
        var lowest = (Split!.NameTableRow * 8) - Split.Line + 1 - NesScrollSplit.PictureLines;
        builder.LoadAAbsolute(State.Control);
        builder.AndImmediate(2); // the lower name tables
        builder.BranchRelative(0xF0, none); // BEQ
        builder.LoadAAbsolute(State.ScrollY);
        if (lowest > 0)
        {
            builder.CompareImmediate(lowest);
            builder.BranchRelative(0x90, none); // BCC
        }

        builder.CompareImmediate(NesScrollSplit.PictureLines - 1);
        builder.BranchRelative(0x90, lines); // BCC: 2 lines or more
        builder.LoadAImmediate(NesScrollSplit.PictureLines - 2);
        builder.Label(lines);
        builder.Emit(0x49, 0xFF); // EOR #$FF
        builder.ClearCarry();
        builder.AddImmediate(NesScrollSplit.PictureLines); // 239 - ScrollY
        builder.BranchRelative(0xD0, done); // BNE: always
        builder.Label(none);
        builder.LoadAImmediate(0);
        builder.Label(done);
    }

    /// <summary>
    /// A = PPUMASK with rendering on, for a write that turns it on after the scroll it shows was kept and armed: the
    /// sprites only while the picture's top hides, which its interrupt turns the background on under, else both; both in
    /// a program without a schedule.
    /// </summary>
    internal static void EmitRenderingOnMaskToA(PrgBuilder builder, NesScrollSchedule? schedule)
    {
        if (schedule is not { HidesTop: true })
        {
            builder.LoadAImmediate(RenderingOnMask);
            return;
        }

        var on = builder.CreateLabel("nes_split_mask_on");
        var done = builder.CreateLabel("nes_split_mask_done");
        builder.LoadAAbsolute(State.LastHiddenLine);
        builder.BranchRelative(0xF0, on); // BEQ: nothing hides
        builder.LoadAImmediate(SpritesOnlyMask);
        builder.BranchRelative(0xD0, done); // BNE: always
        builder.Label(on);
        builder.LoadAImmediate(RenderingOnMask);
        builder.Label(done);
    }

    /// <summary>
    /// The NMI's write of the scroll the frame's scroll write kept, before it arms the counter: where an event's interrupt
    /// pointed this picture at its rows (phase not 0), the next picture starts from the scene's scroll, whether or not the
    /// program's step ends in time. That phase also says rendering was on, so the program is not in writes of its own: with
    /// rendering on it writes the PPU only after the NMI's frame signal or its vertical blank, and with rendering off the
    /// counter does not count, the interrupt does not come and phase stays 0. So where the picture's top may hide, the
    /// next picture starts with the background off only after a picture that rendered, which
    /// <see cref="State.Rendered"/> keeps for the frame's scroll write (<see cref="EmitArm"/>). Clobbers A.
    /// </summary>
    internal void EmitRestore(PrgBuilder builder)
    {
        var done = builder.CreateLabel("nes_split_restore_done");
        builder.LoadAAbsolute(State.Phase);
        if (HidesTop)
        {
            builder.StoreAAbsolute(State.Rendered);
        }

        builder.BranchRelative(0xF0, done); // BEQ: the picture did not split
        builder.LoadAAbsolute(State.Control);
        builder.StoreAAbsolute(0x2000);
        builder.LoadAAbsolute(State.ScrollX);
        builder.StoreAAbsolute(0x2005);
        builder.LoadAAbsolute(State.ScrollY);
        builder.StoreAAbsolute(0x2005);
        if (HidesTop)
        {
            builder.LoadAAbsolute(State.LastHiddenLine); // the kept scroll's, which the last arming kept
            builder.BranchRelative(0xF0, done); // BEQ: nothing hides, and the mask the frame's scroll write set stays
            builder.LoadAImmediate(SpritesOnlyMask);
            builder.StoreAAbsolute(0x2001);
        }

        builder.Label(done);
    }

    /// <summary>The activation's blanking: the frame's scroll write leaves the mask off. Expects A = 0.</summary>
    internal void EmitBlanked(PrgBuilder builder)
    {
        if (HidesTop)
        {
            builder.StoreAAbsolute(State.Rendered);
        }
    }

    /// <summary>
    /// The MMC3's interrupt handler of a program with a schedule, once for each event: it counts to the next one, or turns
    /// the counter off until the NMI arms it, moves the phase on and points the PPU at the event's rows. Keeps every
    /// register but the flags, which RTI restores.
    /// </summary>
    internal void EmitInterruptHandler(PrgBuilder builder)
    {
        var hide = builder.CreateLabel("nes_split_interrupt_hide");
        builder.PushA();
        builder.StoreAAbsolute(0xE000); // acknowledge, and off
        if (HidesTop)
        {
            builder.LoadAAbsolute(State.Hides);
            builder.BranchRelative(0xD0, hide); // BNE: the interrupt above row 0's first line
        }

        if (HasTable)
        {
            EmitTableEvent(builder);
        }
        else
        {
            EmitSplitEvent(builder, Split!.Event);
        }

        builder.PullA();
        builder.Emit(0x40); // RTI
        if (!HidesTop)
        {
            return;
        }

        // Two lines before row 0's first: the next event's interrupt next, counted from the next line's count, and the
        // background on in the horizontal blank of the line before row 0's first.
        builder.Label(hide);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(State.Hides);
        builder.IncrementAbsolute(State.Phase);
        builder.LoadAAbsolute(State.LastHiddenLine);
        builder.Emit(0x49, 0xFF); // EOR #$FF: -lines
        builder.ClearCarry();
        if (HasTable)
        {
            // Where the shown list is empty no interrupt follows; both ways take as long.
            var on = builder.CreateLabel("nes_schedule_first_on");
            var counted = builder.CreateLabel("nes_schedule_first_counted");
            builder.AddAbsolute(Table.ShownLatch);
            EmitLatch(builder, on: false);
            builder.LoadAAbsolute(Table.ShownLatch);
            builder.BranchRelative(0xD0, on); // BNE
            builder.Emit(0xEA); // NOP
            builder.BranchRelative(0xF0, counted); // BEQ: always
            builder.Label(on);
            builder.StoreAAbsolute(0xE001);
            builder.Label(counted);
            EmitWait(builder, HideWait);
        }
        else if (CoveredRows is { } hideCoveredFlag)
        {
            // Keep the split's interrupt off only while the covered rows' flag is nonzero and the page or opened box is shown
            // (FirstNameTableShown bit 0 set, #4293). Each of the three paths takes 20 cycles (plus 1 if a taken
            // branch crosses a page, within the margin BlankWrite grants the head branch), replacing
            // STA $E001's 4 plus 8 NOPs of the wait so STA $2001 still lands at cycle 109.
            var armClean = builder.CreateLabel("nes_split_interrupt_arm_clean");
            var noSplit = builder.CreateLabel("nes_split_interrupt_no_split");
            var wait = builder.CreateLabel("nes_split_interrupt_wait");
            builder.AddImmediate(SplitLatch);
            EmitLatch(builder, on: false);
            builder.LoadAAbsolute(hideCoveredFlag);
            builder.BranchRelative(0xF0, armClean); // BEQ: HUD shows
            builder.LoadAZeroPage(FirstNameTableShown);
            builder.AndImmediate(1);
            builder.BranchRelative(0xD0, noSplit); // BNE: opened box or page holds the HUD's rows
            builder.StoreAAbsolute(0xE001); // opening/closing box: keep split armed (A == 0, Z == 1)
            builder.BranchRelative(0xF0, wait); // BEQ: always
            builder.Label(armClean);
            builder.Emit(0xEA); // NOP
            builder.Emit(0xEA); // NOP
            builder.Emit(0xEA); // NOP (keeps Z == 1 from LDA hideCoveredFlag)
            builder.StoreAAbsolute(0xE001);
            builder.BranchRelative(0xF0, wait); // BEQ: always
            builder.Label(noSplit);
            builder.Emit(0xEA); // NOP
            builder.Emit(0xEA); // NOP
            builder.Emit(0xEA); // NOP
            builder.Label(wait);
            EmitWait(builder, HideWait - 16);
        }
        else
        {
            builder.AddImmediate(SplitLatch);
            EmitLatch(builder);
            EmitWait(builder, HideWait);
        }

        builder.LoadAImmediate(RenderingOnMask);
        builder.StoreAAbsolute(0x2001);
        builder.PullA();
        builder.Emit(0x40); // RTI
    }

    // The one event of a schedule without bands.
    private void EmitSplitEvent(PrgBuilder builder, NesScrollEvent shown)
    {
        builder.IncrementAbsolute(State.Phase);
        builder.LoadAImmediate(shown.High);
        builder.StoreAAbsolute(0x2006); // t's name table; the Y write below sets its row
        builder.LoadAImmediate(shown.Y);
        builder.StoreAAbsolute(0x2005); // t's row, fine Y 0
        EmitWait(builder, EventWait);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2005); // X 0, fine X 0
        builder.LoadAImmediate(shown.Low);
        builder.StoreAAbsolute(0x2006); // v = t: the next line is the event's first row
    }

    // The table's next event. Both ways past the counter's last write take as long.
    private void EmitTableEvent(PrgBuilder builder)
    {
        var on = builder.CreateLabel("nes_schedule_next_on");
        var counted = builder.CreateLabel("nes_schedule_next_counted");
        builder.TransferXToA();
        builder.PushA();
        builder.TransferYToA();
        builder.PushA();
        builder.LoadXAbsolute(Table.Next);
        builder.LoadAAbsoluteX((ushort)(Table.Latch + 1));
        EmitLatch(builder, on: false);
        builder.BranchRelative(0xD0, on); // BNE: another event follows
        builder.Emit(0xEA); // NOP
        builder.BranchRelative(0xF0, counted); // BEQ: always
        builder.Label(on);
        builder.StoreAAbsolute(0xE001);
        builder.Label(counted);
        builder.IncrementAbsolute(Table.Next);
        builder.IncrementAbsolute(State.Phase);
        builder.LoadAAbsoluteX(Table.High);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsoluteX(Table.Y);
        builder.StoreAAbsolute(0x2005);
        EmitWait(builder, EventWait);
        builder.LoadYAbsoluteX(Table.Low);
        builder.LoadAAbsoluteX(Table.X);
        builder.StoreAAbsolute(0x2005);
        builder.StoreYAbsolute(0x2006);
        builder.PullA();
        builder.TransferAToY();
        builder.PullA();
        builder.TransferAToX();
    }

    // A straight wait, of more than 5 cycles: no branch, so no page crossing, moves the write after it. Clobbers A.
    private static void EmitWait(PrgBuilder builder, int cycles)
    {
        var loads = 2 - (cycles % 2);
        for (var load = 0; load < loads; load++)
        {
            builder.Emit(0xA5, 0x00); // LDA $00: 3 cycles
        }

        cycles -= loads * 3;
        for (; cycles > 0; cycles -= 2)
        {
            builder.Emit(0xEA); // NOP
        }
    }
}
