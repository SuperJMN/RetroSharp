namespace RetroSharp.NES;

using RetroSharp.Core;
using State = NesRuntimeMemoryLayout.ScrollSplit;

/// <summary>
/// A split of the picture (#1226): from <paramref name="Line"/> to its last line the PPU draws the name-table rows from
/// <paramref name="NameTableRow"/>, of the 60 the left or the right name tables stack (<paramref name="NameTableColumn"/>
/// 0 or 32, #3361), from their first column, through the MMC3's scanline
/// counter. The NMI arms the counter every frame (<see cref="EmitArm"/>), and so does the frame's scroll write, which
/// also keeps the scroll it writes (<see cref="State"/>); the interrupt then
/// comes once (<see cref="EmitInterruptHandler"/>), two lines before <paramref name="Line"/>, and points the PPU
/// at the rows, its last two writes in that line's horizontal blank. The NMI writes the kept scroll back before it arms
/// (<see cref="EmitRestore"/>), so the next frame starts from it whether or not the program's step ends in time, and
/// whatever line the counter clocks last (#3990). A camera above row 0, which starts above a scene shorter than the
/// playfield to show it centred, shows the four-screen ring's last rows, the split's among them, above the scene (#4096):
/// in a program whose starts reach past <see cref="TopScrollRow"/> (<see cref="HidesTop"/>), those lines start with the
/// background off, and an earlier interrupt turns it on at row 0's first line.
/// </summary>
public sealed record NesScrollSplit(int Line, int NameTableRow, int NameTableColumn)
{
    // The picture's lines, the rows and columns of one name table, and the rows of the four stacked.
    private const int PictureLines = 240;
    private const int NameTableRows = 30;
    private const int NameTableColumns = 32;
    private const int FourScreenRows = 60;

    // A name table's attribute byte colors a block of 4 rows, from its row 0.
    private const int AttributeBlockRows = 4;

    // The straight wait before the handler's last two writes: with it the X scroll write ends 109 cycles after the
    // handler's first instruction, which the counter's interrupt at dot 260 of the line two before the split, where the
    // sprites' fetches raise A12 (FCEUmm clocks its counter at dot 266 of every line, #4087), puts at dots 267 to 285 of
    // the line before it when the instruction it waits for takes 0 to 6 more cycles, and the PPU address write 6 cycles
    // later, at dots 285 to 303: both in that line's horizontal blank, dots 257 to 320, with about 5 cycles to spare at
    // dot 260 and 3 at FCEUmm's 266 for a longer wait (a taken branch, which delays the interrupt by an instruction, or the
    // DMC's fetch of up to 4). No branch, so no page crossing, moves them.
    private const int WaitNops = 36;

    // The handler's first look at whether its interrupt hides the picture's top: its load 4 and its branch not taken 2,
    // which the split's wait gives back as three NOPs.
    private const int DispatchCycles = 6;

    // The straight wait before the hiding interrupt's PPUMASK write, which then ends 109 cycles after the handler's first
    // instruction as the split's X scroll write does, in the horizontal blank of the line before row 0's first: its head
    // 14 with the taken branch (15 where the branch crosses a page, within the split's margin), the clears and the phase
    // 12, the latch 10 and its stores 12 take 48, the wait LDA $00 and 26 NOPs 55, the write 6.
    private const int HideWaitNops = 26;

    // PPUMASK with the sprites on and the background off, which the picture's top lines show with, and with both on.
    // Background and sprites shown, including their leftmost 8 pixels.
    internal const byte RenderingOnMask = 0x1E;

    private const byte SpritesOnlyMask = RenderingOnMask & ~0x0A;

    /// <summary>
    /// The CPU cycles the split takes a frame: the interrupts' entries and handlers, and the NMI's restore and arming.
    /// </summary>
    internal int FrameCycles => InterruptCycles + (HidesTop ? HideInterruptCycles : 0) + RestoreCycles + ArmCycles;

    /// <summary>
    /// The CPU cycles the split adds to a vertical blank: the NMI's restore and arming, and the frame's scroll write's
    /// own, after its reset of the PPU address, its stores of the scroll it keeps and the mask for it.
    /// </summary>
    internal int VideoSafeCycles => RestoreCycles + ArmCycles + FrameArmCycles + KeepScrollCycles;

    // Entry 7, the head 13, the early writes 12, the wait 3 + 3 + 2 a NOP, the last two writes 12 and the exit 10; where
    // the picture's top may hide, the dispatch, whose cycles the wait gives back.
    private const int InterruptCycles = 7 + 13 + 12 + 3 + 3 + (2 * WaitNops) + 12 + 10;

    // Entry 7, the handler to the end of its write 109 and the exit 10.
    private const int HideInterruptCycles = 7 + 109 + 10;

    // The phase and the branch past the writes 6, the three writes 24; where the top may hide, the phase's store 4, the
    // hidden line's load and branch 6 and the mask's write 6.
    private int RestoreCycles => 6 + 24 + (HidesTop ? 16 : 0);

    // The phase's clear 6 and the counter's three writes 14; where the top may hide, the last hidden line's load 4, the
    // interrupt's kind 4, the branch 2 and the jump 3 or the branch 3 and the latch's load 2; where a page may cover the
    // HUD's rows (CoveredRowsFlag, #4293), checking it (4 + 2) and FirstNameTableShown bit 0 (3 + 2 + 2 not taken, + 3
    // past $E000 without HidesTop = 16; or 3 + 2 + 3 taken BCC with HidesTop = 14).
    private int ArmCycles => 20 + (HidesTop ? 13 : 0) + (PageMayCoverRows ? (HidesTop ? 14 : 16) : 0);

    // The arming after the frame's scroll write, which the NMI's has already cleared the phase and turned the interrupt on
    // for, so without those 6 and 4 (and without the branch past $E000); where the top may hide, the last hidden line from
    // the kept scroll, 31 in place of its load's 4, its store 4, and the mask: whether the last picture rendered 6 and its
    // write 6.
    private int FrameArmCycles => ArmCycles - 10 + (HidesTop ? 27 + 4 + 12 : PageMayCoverRows ? -3 : 0);

    private const int KeepScrollCycles = 12;


    /// <summary>
    /// Whether a camera of the program may stand above <see cref="TopScrollRow"/>, at the start above a scene shorter
    /// than the playfield, so the picture hides its lines above row 0 (#4096).
    /// </summary>
    public bool HidesTop { get; init; }

    /// <summary>
    /// Whether the program's page may cover the name-table rows below the split (#4293), which then checks
    /// <see cref="CoveredRowsFlag"/> before it arms its interrupt.
    /// </summary>
    internal bool PageMayCoverRows { get; init; }

    /// <summary>
    /// The byte, nonzero while a page covers the rows below the split, so that the split's interrupt is not armed and the
    /// picture runs down to the screen's last row (<see cref="Lowering.NesMachineExtension.SplitRowsCoveredFlag"/>). A
    /// build attempt sets it once its RAM is reserved; read only where <see cref="PageMayCoverRows"/>.
    /// </summary>
    internal ushort? CoveredRowsFlag { get; init; }

    private ushort? CoveredRows => PageMayCoverRows
        ? CoveredRowsFlag ?? throw new InternalCompilerError("The NES scroll split was emitted before its build attempt resolved the covered rows' flag.")
        : null;

    /// <summary>
    /// The zero-page byte, nonzero while the screen shows the first name table from its corner and with bit 0 set once it
    /// shows it whole, which lets a page's or a box's opening and closing keep the split armed
    /// (<see cref="Lowering.NesMachineExtension.FirstNameTableShownFlag"/>). A build attempt sets it once its RAM is
    /// reserved; read only where <see cref="PageMayCoverRows"/>.
    /// </summary>
    internal byte? FirstNameTableShownFlag { get; init; }

    private byte FirstNameTableShown =>
        FirstNameTableShownFlag ?? throw new InternalCompilerError("The NES scroll split was emitted before its build attempt resolved the first name table's shown flag.");

    /// <summary>
    /// The split from <paramref name="line"/> over name tables whose rows 0 to <paramref name="rowsTaken"/> - 1 and columns
    /// 0 to <paramref name="columnsTaken"/> - 1 something else writes: the right name tables from their first row when
    /// those columns are all in the left ones, which the camera then never shows; otherwise rows from the first attribute
    /// block at or past the rows taken, whose bytes none of those writes reaches, and past the rows above the line, which
    /// the screen shows from a camera at Y 0 below a scene shorter than them (#3671); null when those would pass the 60.
    /// </summary>
    public static NesScrollSplit? Beside(int line, int rowsTaken, int columnsTaken)
    {
        if (columnsTaken <= NameTableColumns)
        {
            return new NesScrollSplit(line, 0, NameTableColumns);
        }

        var row = FirstBlockRow(Math.Max(rowsTaken, line / 8));
        return row + RowsFrom(line) <= FourScreenRows ? new NesScrollSplit(line, row, 0) : null;
    }

    /// <summary>The most rows something else may write beside a split from <paramref name="line"/>.</summary>
    public static int MostRowsTakenBeside(int line) =>
        Enumerable.Range(0, FourScreenRows - RowsFrom(line) + 1).Last(row => FirstBlockRow(row) == row);

    /// <summary>The name-table rows the split shows, the last one's 8 lines to the picture's end.</summary>
    internal int Rows => RowsFrom(Line);

    /// <summary>The split as the build report's sections tell it (<see cref="Lowering.NesMachineExtension.ReportSections"/>).</summary>
    internal Lowering.NesScreenSplit Reported => new(Line, NameTableRow, NameTableColumn, Rows, FrameCycles);

    /// <summary>
    /// The highest scroll row the four-screen ring lets a camera start or stand at without showing this split's rows
    /// above row 0: negative by the blank rows past the split's last row when the split shares the scenes' columns
    /// (<see cref="NameTableColumn"/> 0), or null when the split sits in the right name tables (#3701).
    /// </summary>
    public int? TopScrollRow => NameTableColumn == 0 ? NameTableRow + Rows - FourScreenRows : null;

    /// <summary>The name-table address of <paramref name="column"/> of the split's row <paramref name="row"/>, from 0.</summary>
    internal ushort Address(int row, int column)
    {
        var stacked = NameTableRow + row;
        return (ushort)(0x2000 + (NameTableOf(stacked) * 0x400) + (stacked % NameTableRows * NameTableColumns) + column);
    }

    /// <summary>
    /// Contiguous VRAM runs covering the split's rows in reading order: one run within a single name table, or two
    /// when the split crosses from row 29 of an upper name table into row 0 of the lower one (#4293).
    /// </summary>
    internal (ushort Address, int Offset, int Count)[] SplitRuns()
    {
        var upper = NameTableRow < NameTableRows ? Math.Min(Rows, NameTableRows - NameTableRow) : 0;
        if (upper == 0 || upper == Rows)
        {
            return [(Address(0, 0), 0, Rows * NameTableColumns)];
        }

        return
        [
            (Address(0, 0), 0, upper * NameTableColumns),
            (Address(upper, 0), upper * NameTableColumns, (Rows - upper) * NameTableColumns),
        ];
    }

    // The name table, 0 to 3, that holds the split's stacked row: of the upper or the lower pair, the left or the right one.
    private int NameTableOf(int stackedRow) => (stackedRow / NameTableRows * 2) + (NameTableColumn / NameTableColumns);

    /// <summary>
    /// Arms the counter for the frame: phase 0 and an interrupt two lines before the split's, counted once a line from
    /// the pre-render line's, which reloads it. Where the top may hide (<see cref="HidesTop"/>) and the kept scroll shows
    /// lines above row 0 (<see cref="State.LastHiddenLine"/>), the interrupt comes two lines before row 0's first instead,
    /// and arms the split's. A write that keeps a scroll arms after it (<paramref name="keepsScroll"/>), which takes that
    /// scroll's last hidden line; the NMI arms from the one kept. The frame's scroll write (<paramref name="frameWrite"/>)
    /// comes after the NMI's arming in the same vertical blank, which cleared the phase and turned the interrupt on, and
    /// it also sets PPUMASK for its scroll after a picture that rendered (<see cref="State.Rendered"/>): the NMI's restore
    /// set the one of the scroll kept before, and a camera that crosses row 0 changes it. Clobbers A.
    /// </summary>
    internal void EmitArm(PrgBuilder builder, bool keepsScroll, bool frameWrite = false)
    {
        if (!frameWrite)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(State.Phase);
        }

        if (!HidesTop)
        {
            if (CoveredRows is { } coveredFlag)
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
                builder.LoadAImmediate(Line - 1);
                EmitLatch(builder, on: !frameWrite);
                if (!frameWrite)
                {
                    builder.BranchRelative(0xD0, done); // BNE: always (Line - 1 != 0)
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

            builder.LoadAImmediate(Line - 1);
            EmitLatch(builder, on: !frameWrite);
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
        EmitLatch(builder, on: !frameWrite);
        EmitMask(SpritesOnlyMask);
        builder.JumpAbsolute(armed);
        builder.Label(split);
        if (CoveredRows is { } topCoveredFlag)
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
            builder.LoadAImmediate(Line - 1);
            EmitLatch(builder, on: !frameWrite);
            builder.Label(mask);
        }
        else
        {
            builder.LoadAImmediate(Line - 1);
            EmitLatch(builder, on: !frameWrite);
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
        var lowest = (NameTableRow * 8) - Line + 1 - PictureLines;
        builder.LoadAAbsolute(State.Control);
        builder.AndImmediate(2); // the lower name tables
        builder.BranchRelative(0xF0, none); // BEQ
        builder.LoadAAbsolute(State.ScrollY);
        if (lowest > 0)
        {
            builder.CompareImmediate(lowest);
            builder.BranchRelative(0x90, none); // BCC
        }

        builder.CompareImmediate(PictureLines - 1);
        builder.BranchRelative(0x90, lines); // BCC: 2 lines or more
        builder.LoadAImmediate(PictureLines - 2);
        builder.Label(lines);
        builder.Emit(0x49, 0xFF); // EOR #$FF
        builder.ClearCarry();
        builder.AddImmediate(PictureLines); // 239 - ScrollY
        builder.BranchRelative(0xD0, done); // BNE: always
        builder.Label(none);
        builder.LoadAImmediate(0);
        builder.Label(done);
    }

    /// <summary>
    /// A = PPUMASK with rendering on, for a write that turns it on after the scroll it shows was kept and armed: the
    /// sprites only while the picture's top hides, which its interrupt turns the background on under, else both; both in
    /// a program without a split.
    /// </summary>
    internal static void EmitRenderingOnMaskToA(PrgBuilder builder, NesScrollSplit? split)
    {
        if (split is not { HidesTop: true })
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
    /// The NMI's write of the scroll the frame's scroll write kept, before it arms the counter: where the split's interrupt
    /// pointed this picture at its rows (phase 1), the next picture starts from the scene's scroll, whether or not the
    /// program's step ends in time. Phase 1 also says rendering was on, so the program is not in writes of its own: with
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
    /// The MMC3's interrupt handler of a program with a split, once a frame: it turns the counter off until the NMI arms
    /// it, sets phase 1 and points the PPU at the split's rows. Keeps every register but the flags, which RTI restores.
    /// </summary>
    internal void EmitInterruptHandler(PrgBuilder builder)
    {
        var nameTable = NameTableOf(NameTableRow);
        var row = NameTableRow % NameTableRows;
        var hide = builder.CreateLabel("nes_split_interrupt_hide");
        builder.PushA();
        builder.StoreAAbsolute(0xE000); // acknowledge, and off
        if (HidesTop)
        {
            builder.LoadAAbsolute(State.Hides);
            builder.BranchRelative(0xD0, hide); // BNE: the interrupt above row 0's first line
        }

        builder.IncrementAbsolute(State.Phase);
        builder.LoadAImmediate(nameTable << 2);
        builder.StoreAAbsolute(0x2006); // t's name table; the Y write below sets its row
        builder.LoadAImmediate(row << 3);
        builder.StoreAAbsolute(0x2005); // t's row, fine Y 0
        builder.Emit(0xA5, 0x00); // LDA $00 twice: 6 cycles of the wait
        builder.Emit(0xA5, 0x00);
        for (var nop = 0; nop < WaitNops - (HidesTop ? DispatchCycles / 2 : 0); nop++)
        {
            builder.Emit(0xEA); // NOP
        }

        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2005); // X 0, fine X 0
        builder.LoadAImmediate((row & 7) << 5);
        builder.StoreAAbsolute(0x2006); // v = t: the next line is the split's first row
        builder.PullA();
        builder.Emit(0x40); // RTI
        if (!HidesTop)
        {
            return;
        }

        // Two lines before row 0's first: the split's interrupt next, counted from the next line's count, and the
        // background on in the horizontal blank of the line before row 0's first.
        builder.Label(hide);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(State.Hides);
        builder.IncrementAbsolute(State.Phase);
        builder.LoadAAbsolute(State.LastHiddenLine);
        builder.Emit(0x49, 0xFF); // EOR #$FF: -lines
        builder.ClearCarry();
        builder.AddImmediate(Line - 1);
        if (CoveredRows is { } hideCoveredFlag)
        {
            // Keep the split's interrupt off only while the covered rows' flag is nonzero and the page or opened box is shown
            // (FirstNameTableShown bit 0 set, #4293). Each of the three paths takes 20 cycles (plus 1 if a taken
            // branch crosses a page, within the HBlank margin HideWaitNops already grants the head branch), replacing
            // STA $E001's 4 plus 8 NOPs of the wait so STA $2001 still lands at cycle 109.
            var armClean = builder.CreateLabel("nes_split_interrupt_arm_clean");
            var noSplit = builder.CreateLabel("nes_split_interrupt_no_split");
            var wait = builder.CreateLabel("nes_split_interrupt_wait");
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
            builder.Emit(0xA5, 0x00); // LDA $00: 3 cycles of the wait
            for (var nop = 0; nop < HideWaitNops - 8; nop++)
            {
                builder.Emit(0xEA); // NOP
            }
        }
        else
        {
            EmitLatch(builder);
            builder.Emit(0xA5, 0x00); // LDA $00: 3 cycles of the wait
            for (var nop = 0; nop < HideWaitNops; nop++)
            {
                builder.Emit(0xEA); // NOP
            }
        }

        builder.LoadAImmediate(RenderingOnMask);
        builder.StoreAAbsolute(0x2001);
        builder.PullA();
        builder.Emit(0x40); // RTI
    }

    private static int RowsFrom(int line) => (PictureLines - line) / 8;

    // The first row at or past row where a name table's attribute block starts, or the 60th past the last.
    private static int FirstBlockRow(int row) =>
        Enumerable.Range(row, FourScreenRows + 1 - row).First(candidate => candidate % NameTableRows % AttributeBlockRows == 0);
}
