namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The run-time Text.Print of the NES (#3263), built on the NES cell-write queue (<see cref="NesCellWriteQueue"/>): a print
/// copies its glyphs' tiles into the cells the build keeps for it (<see cref="SdkKeptCells"/>) and marks them changed,
/// without writing video memory or waiting, so a later print to the same cells replaces what is pending there and
/// nothing can overflow. The frame boundary, before it waits for the vertical blank, walks the kept cells once around
/// from where its last walk stopped and moves each changed one into the queue while the queue has room, so the drain
/// writes them in that vertical blank, 8 a frame, and every changed cell shows within its share of frames even when a
/// print longer than a frame's writes is made on every frame. A program that never waits for a frame moves them as each
/// print makes them, and the queue writes each in the next vertical blank. A run-time tilemap write to a kept cell after
/// a print to it is the last, so it drops what the print left pending there. A print at a constant position copies to
/// the first kept cell the build computes; one whose column or row is not a constant finds it at run time, by its row's
/// entry in the tables the drop reads, and drops its cells past the screen's edge (#3264). A print copies its constant
/// text a run between its numbers at a time, and a number's cells are kept where the sink writes them, each through the
/// placement a print at a column that is not a constant takes, with the tile of its code in the font's table of number
/// glyphs (#3235). A scene activation replaces the screen (#3293): the cells a print left changed when it begins go
/// with the queue (<see cref="EmitClearTextCells"/>), but the HUD's, whose rows the activation leaves (#4097), and while
/// it is pending the feed moves nothing, so a print made then shows once the new scene does. The cells lie in a block of their own (<see cref="Portable2DNesRam.TextCellsBlock"/>).
/// </summary>
internal sealed class Portable2DNesTextCells
{
    private const string TextAtLabel = "nes_text_at";
    private const string TextAtPageLabel = "nes_text_at_page";
    private const string TextFeedLabel = "nes_text_feed";
    private const string TextPlaceLabel = "nes_text_place";
    private const string TextDropLabel = "nes_text_drop";
    private const string TextCellLabel = "nes_text_cell";
    private const string TextWriteSlotLabel = "nes_text_write_slot";
    private const string TextClearSlotLabel = "nes_text_clear_slot";
    private const string TextSlotPlaceLabel = "nes_text_slot_place";
    internal const string TextRowFirstLabel = "nes_text_row_first";
    internal const string TextRowCountLabel = "nes_text_row_count";
    internal const string TextRowSlotLabel = "nes_text_row_slot";
    internal const string TextRowSlotLowLabel = "nes_text_row_slot_low";
    internal const string TextRowSlotHighLabel = "nes_text_row_slot_high";
    private const string TextNumbersLabel = "nes_text_numbers";
    private const string TextCharsLabel = "nes_text_chars";

    // The pointer to a cell past the 256th (#4298): main-thread scratch the vertical blank never touches.
    private static byte TextPtrLow => NesLoweringMemory.Runtime.TransferLow;
    private static byte TextPtrHigh => NesLoweringMemory.Runtime.TransferHigh;

    // The tiles of each print emitted, which the fixed region holds beside the routines.
    private readonly List<(string Label, byte[] Tiles)> textPrintTiles = [];

    private bool textCellsRecorded;

    private readonly NesCellWriteSetup setup;
    private readonly Portable2DNesCamera camera;
    private readonly INesCodeBuilder builder;

    internal Portable2DNesTextCells(NesCellWriteSetup setup, SdkGlyphTiles glyphs, Portable2DNesCamera camera, INesCodeBuilder builder)
    {
        this.setup = setup;
        Glyphs = glyphs;
        this.camera = camera;
        this.builder = builder;
    }

    private Portable2DNesRam.TextCellsBlock Cells => camera.TextCells.Required();

    // The fonts' tiles, which the static setup loaded.
    private SdkGlyphTiles Glyphs { get; }

    private bool SavesScenePrints => Page.SavesScenePrints;

    private bool ShowsBand => Page.ShowsBand;

    // The page behind Scene.Cover, whose state says where the prints land.
    private Portable2DNesScenePage Page => camera.ScenePage;

    // The kept cells outside the HUD, the first ones: the page's prints.
    private int PageTextCells => camera.Background.KeptCells.HudFirst;

    internal bool PrintsAtRunTime => camera.Background.KeptCells.Cells.Count != 0;

    /// <summary>Whether the kept cells exceed 256 and use 16-bit slot pointers instead of direct abs,X indexing (#4298).</summary>
    internal bool WideTextCells => camera.TextCells?.IsWide ?? false;

    // A kept cell's flags: it changed since the feed last moved it, and, in a program that keeps the scene's prints
    // apart from the page's (SavesScenePrints), the scene holds a print there.
    private const byte CellChanged = Portable2DNesRam.TextCellsBlock.ChangedFlag;
    internal const byte CellPrinted = 2;

    // What a print leaves in its cells' flags.
    private byte PrintedFlags => SavesScenePrints ? (byte)(CellChanged | CellPrinted) : CellChanged;

    // The bits of the page's state (ScenePage) while it takes the prints and covers the HUD's rows (#4283).
    private const byte HudPageState = Portable2DNesScenePage.WholeScreenState;

    /// <summary>
    /// Whether the page may cover the HUD's rows too (#4283): the kept cells copy the HUD's for it
    /// (<see cref="SdkKeptCells.PageHudFirst"/>), and a Text.Print, not a Hud.Print, at a HUD row writes the copy while
    /// the page takes the prints and covers them.
    /// </summary>
    internal bool PagesHud => Page.PagesHud;

    /// <summary>
    /// A run-time <paramref name="print"/>: the tiles of its constant text the screen shows go to their kept cells, a run
    /// between its numbers at a time, and the first print emitted records the kept cells in the build report's compiler
    /// storage, at the print. For a print whose column or row is not a constant, <paramref name="position"/> sets, for
    /// the run that many cells into the print, X = the column's low byte, Y its high and the row in the word scratch.
    /// A Text.Print, not a Hud.Print (<paramref name="hud"/>), at a HUD row writes the page's copy of its cells while the
    /// page takes the prints and covers the HUD (<see cref="PagesHud"/>). Clobbers A, X and Y.
    /// </summary>
    internal void EmitTextPrint(SdkStaticSetupStep.PrintText print, bool hud, CompilerStorageRecorder storage, Action<int> position)
    {
        // The kept cells cover every cell of every run-time print that may show: with none, no print shows.
        if (!PrintsAtRunTime)
        {
            return;
        }

        if (!textCellsRecorded)
        {
            var kept = camera.Background.KeptCells;
            textCellsRecorded = true;
            storage.Record(
                Cells.Length,
                Cells.Changed,
                print.InvocationName,
                kept.Description,
                print.Span);
        }

        foreach (var (offset, tiles) in Glyphs.Copied(print, camera.Background.KeptCells.Screen))
        {
            EmitTextRun(print, offset, tiles, hud, position);
        }

        if (!setup.WaitsForFrames)
        {
            builder.CallSubroutine(TextFeedLabel);
        }
    }

    /// <summary>
    /// A cell of a dynamic run of a print of <paramref name="font"/>, with its code pulled by <paramref name="pull"/>
    /// into A after X, Y and the word scratch hold its cell's position, as for a print whose column is not a constant:
    /// the tile of its code, in the font's table of number glyphs (or clamped into the font's trimmed ASCII table when
    /// <paramref name="isAscii"/> is true), goes to its cell's kept cell, through the placement, which drops a cell
    /// past the screen's edge. The print that closes the run records the kept cells and, in a program that never waits
    /// for a frame, feeds them. Clobbers A, X and Y.
    /// </summary>
    internal void EmitTextDigit(string font, bool isAscii, bool hud, Action pull)
    {
        var done = builder.CreateLabel("nes_text_digit_done");
        builder.LoadAImmediate(1);
        builder.CallSubroutine(At(hud));
        if (WideTextCells)
        {
            builder.StoreAZeroPage(TextPtrLow); // save slotLow without disturbing Carry
        }

        pull(); // keeps the carry
        builder.BranchRelative(0xB0, done); // BCS: not shown
        if (isAscii)
        {
            var tables = Glyphs.AsciiTables.ToList();
            var tableIndex = tables.FindIndex(entry => entry.Font == font);
            if (tableIndex < 0 || tables[tableIndex].Count == 0)
            {
                builder.LoadAImmediate(0);
            }
            else
            {
                var table = tables[tableIndex];
                var clamp = builder.CreateLabel("nes_text_char_clamp");
                var ready = builder.CreateLabel("nes_text_char_ready");
                builder.SetCarry();
                builder.SubtractImmediate((byte)table.FirstCode);
                builder.BranchRelative(0x90, clamp); // BCC: byte < FirstCode (including 0)
                builder.CompareImmediate((byte)table.Count);
                builder.BranchRelative(0x90, ready); // BCC: (byte - FirstCode) < Count
                builder.Label(clamp);
                builder.LoadAImmediate(table.Count); // trailing blank tile entry
                builder.Label(ready);
                builder.TransferAToY();
                builder.LdaAbsoluteY($"{TextCharsLabel}_{tableIndex}");
            }
        }
        else
        {
            var table = Glyphs.NumberTiles.Select(tiles => tiles.Font).ToList().IndexOf(font);
            builder.TransferAToY();
            builder.LdaAbsoluteY($"{TextNumbersLabel}_{table}");
        }

        if (WideTextCells)
        {
            builder.LoadYZeroPage(TextPtrLow);
            builder.CallSubroutine(TextWriteSlotLabel);
        }
        else
        {
            builder.StoreAAbsoluteX(Cells.Tiles);
            builder.LoadAImmediate(PrintedFlags);
            builder.StoreAAbsoluteX(Cells.Flags);
            builder.StoreAAbsolute(Cells.Changed);
        }

        builder.Label(done);
    }

    // A run of a print's constant text, offset cells into it, of tiles; a Text.Print's, not a Hud.Print's (hud), at a HUD
    // row goes to the page's copy of the HUD's cells while the page takes the prints and covers the HUD (PagesHud).
    private void EmitTextRun(SdkStaticSetupStep.PrintText print, int offset, int[] tiles, bool hud, Action<int> position)
    {
        var kept = camera.Background.KeptCells;
        var label = builder.CreateLabel("nes_text_tiles");
        textPrintTiles.Add((label, [.. tiles.Select(tile => (byte)tile)]));
        var done = builder.CreateLabel("nes_text_kept");
        if (print is { X: { } column, Y: { } row })
        {
            var changed = builder.CreateLabel("nes_text_changed");
            var slot = kept.Slot(column + offset, row);
            if (PagesHud && !hud && slot >= kept.HudFirst)
            {
                var screen = builder.CreateLabel("nes_text_keep_hud");
                EmitJumpUnlessHudPage(screen);
                EmitKeepConstantRun(label, slot - kept.PageHudCells, tiles.Length);
                builder.JumpAbsolute(changed);
                builder.Label(screen);
            }

            EmitKeepConstantRun(label, slot, tiles.Length);
            builder.Label(changed);
            builder.StoreAAbsolute(Cells.Changed); // A is not 0
        }
        else
        {
            // Dynamic placement: A/X (or X when narrow) = first slot, Y = first char, ExpressionScratch = end char.
            position(offset);
            builder.LoadAImmediate(tiles.Length);
            builder.CallSubroutine(At(hud));
            builder.BranchRelative(0xB0, done); // BCS: none shows
            var loop = builder.CreateLabel("nes_text_keep");
            if (WideTextCells)
            {
                var SlotLow = NesLoweringMemory.Runtime.IndexScratch;
                var SlotHigh = NesLoweringMemory.Runtime.ByteScratch;
                var noCarry = builder.CreateLabel("nes_text_keep_no_carry");
                builder.StoreAZeroPage(SlotLow);
                builder.StoreXZeroPage(SlotHigh);
                builder.Label(loop);
                builder.TransferYToA();
                builder.PushA();
                builder.LdaAbsoluteY(label);
                builder.LoadXZeroPage(SlotHigh);
                builder.LoadYZeroPage(SlotLow);
                builder.CallSubroutine(TextWriteSlotLabel);
                builder.IncrementZeroPage(SlotLow);
                builder.BranchRelative(0xD0, noCarry); // BNE
                builder.IncrementZeroPage(SlotHigh);
                builder.Label(noCarry);
                builder.PullA();
                builder.TransferAToY();
                builder.IncrementY();
                builder.CompareYAbsolute(NesLoweringMemory.Runtime.ExpressionScratch);
                builder.BranchRelative(0xD0, loop); // BNE
            }
            else
            {
                builder.Label(loop);
                builder.LdaAbsoluteY(label);
                builder.StoreAAbsoluteX(Cells.Tiles);
                builder.LoadAImmediate(PrintedFlags);
                builder.StoreAAbsoluteX(Cells.Flags);
                builder.IncrementX();
                builder.IncrementY();
                builder.CompareYAbsolute(NesLoweringMemory.Runtime.ExpressionScratch);
                builder.BranchRelative(0xD0, loop); // BNE
                builder.StoreAAbsolute(Cells.Changed); // A is PrintedFlags != 0
            }
        }

        builder.Label(done);
    }

    // The tiles at label, count of them, to the kept cells from slot on, changed. Leaves A not 0. Clobbers X.
    private void EmitKeepConstantRun(string label, int slot, int count)
    {
        var loop = builder.CreateLabel("nes_text_keep");
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.LdaAbsoluteX(label);
        builder.StoreAAbsoluteX((ushort)(Cells.Tiles + slot));
        builder.LoadAImmediate(PrintedFlags);
        builder.StoreAAbsoluteX((ushort)(Cells.Flags + slot));
        builder.IncrementX();
        builder.CompareXImmediate(count);
        builder.BranchRelative(0xD0, loop); // BNE
    }

    // The routine that places a print at run time: a Hud.Print's (hud) writes the HUD's cells, any other's the page's
    // copy of them at a HUD row while the page takes the prints and covers the HUD (PagesHud).
    private string At(bool hud) => PagesHud && !hud ? TextAtPageLabel : TextAtLabel;

    // Jumps to other unless the page takes the prints and covers the HUD's rows. Clobbers A.
    private void EmitJumpUnlessHudPage(string other)
    {
        builder.LoadAZeroPage(Page.State);
        builder.AndImmediate(HudPageState);
        builder.CompareImmediate(HudPageState);
        builder.JumpIf(0xD0, other); // BNE
    }

    // nes_text_at for a Text.Print where the page may cover the HUD's rows (#4283, #4298), with what nes_text_at takes
    // and gives: a first kept cell of the HUD's becomes its copy's, the same cell PageHudCells slots before, while the
    // page takes the prints and covers them. Keeps Y.
    private void EmitTextAtPage()
    {
        var done = builder.CreateLabel("nes_text_at_page_done");
        var checkState = builder.CreateLabel("nes_text_at_page_check");
        var keepHud = builder.CreateLabel("nes_text_at_page_keep_hud");
        var hudFirst = camera.Background.KeptCells.HudFirst;
        var pageHudCells = camera.Background.KeptCells.PageHudCells;
        builder.Label(TextAtPageLabel);
        builder.CallSubroutine(TextAtLabel);
        builder.BranchRelative(0xB0, done); // BCS: none shows
        if (WideTextCells)
        {
            builder.CompareXImmediate(hudFirst >> 8);
            builder.BranchRelative(0x90, done); // BCC: not a HUD row, carry clear
            builder.BranchRelative(0xD0, checkState); // BNE: HUD row
            builder.CompareImmediate(hudFirst & 0xFF);
            builder.BranchRelative(0x90, done); // BCC: not a HUD row, carry clear
            builder.Label(checkState);
            builder.PushA(); // save slotLow across Page.State test
        }
        else
        {
            builder.CompareXImmediate(hudFirst);
            builder.BranchRelative(0x90, done); // BCC: not a HUD row, carry clear
        }

        builder.LoadAZeroPage(Page.State);
        builder.AndImmediate(HudPageState);
        builder.CompareImmediate(HudPageState);
        builder.BranchRelative(0xD0, keepHud); // BNE: the HUD's cells
        if (WideTextCells)
        {
            builder.PullA();
            builder.SetCarry();
            builder.SubtractImmediate(pageHudCells & 0xFF);
            builder.PushA();
            builder.TransferXToA();
            builder.SubtractImmediate(pageHudCells >> 8);
            builder.TransferAToX();
            builder.PullA();
            builder.ClearCarry();
            builder.Return();
            builder.Label(keepHud);
            builder.PullA();
        }
        else
        {
            builder.TransferXToA();
            builder.SetCarry();
            builder.SubtractImmediate(pageHudCells);
            builder.TransferAToX();
            builder.Label(keepHud);
        }

        builder.ClearCarry();
        builder.Label(done);
        builder.Return();
    }

    /// <summary>
    /// At a world activation: no kept cell outside the HUD has changed, since the new scene replaces the screen they were
    /// printed on. The HUD's keep their flags: the activation leaves the HUD's rows as they are
    /// (#4097), so a HUD cell shows what it showed, and one printed but not
    /// yet written shows once the new scene does. The cursor stays, and so does the flag that says whether any cell
    /// changed, since a walk that finds no changed cell clears it and any cursor starts a walk.
    /// </summary>
    internal void EmitClearTextCells()
    {
        if (PrintsAtRunTime)
        {
            NesRamFill.EmitFill(builder, Cells.Flags, camera.Background.KeptCells.HudFirst, 0, "nes_text_clear");
        }
    }

    /// <summary>
    /// At boot, after the RAM clear, in a program with a HUD (#3236): every HUD cell has changed, so the first frames draw
    /// the HUD's rows whole, the blank background where nothing is printed.
    /// </summary>
    internal void EmitHudTextCellsStart()
    {
        if (camera.Background.KeptCells.HudCells != 0)
        {
            NesRamFill.EmitFill(builder, (ushort)(Cells.Flags + camera.Background.KeptCells.HudFirst), camera.Background.KeptCells.HudCells, CellChanged, "nes_text_mark_hud");
            builder.StoreAAbsolute(Cells.Changed);
        }
    }

    // The frame boundary's move of the changed cells into the queue, before it waits for the vertical blank.
    internal void EmitTextFeedCall()
    {
        if (PrintsAtRunTime)
        {
            builder.CallSubroutine(TextFeedLabel);
        }
    }

    // A = a tile, X = the low byte of its name-table address and Y the high, before the write joins the queue.
    internal void EmitTextDropCall()
    {
        if (PrintsAtRunTime)
        {
            builder.CallSubroutine(TextDropLabel);
        }
    }

    // The feed, the drop, each kept cell's name-table address and each screen row's kept cells, and the prints' tiles,
    // in the fixed region.
    internal void EmitTextCellRoutines()
    {
        if (!PrintsAtRunTime)
        {
            return;
        }

        if (camera.Background.KeptCells.PlacesAtRunTime)
        {
            EmitTextAt();
            if (PagesHud)
            {
                EmitTextAtPage();
            }

            if (WideTextCells)
            {
                EmitTextWriteSlot();
            }
        }

        EmitTextFeed();
        Page.EmitPrintRoutines(TextCellLabel, EmitClearTextSlot);
        EmitTextDrop();
        if (WideTextCells)
        {
            EmitTextClearSlot();
        }

        EmitTextCell();
        EmitTextSlotPlace();
        var kept = camera.Background.KeptCells;
        builder.Label(TextRowFirstLabel);
        builder.Emit([.. kept.Rows.Select(row => (byte)row.First)]);
        builder.Label(TextRowCountLabel);
        builder.Emit([.. kept.Rows.Select(row => (byte)row.Count)]);
        if (WideTextCells)
        {
            builder.Label(TextRowSlotLowLabel);
            builder.Emit([.. kept.Rows.Select(row => (byte)(row.Slot & 0xFF))]);
            builder.Label(TextRowSlotHighLabel);
            builder.Emit([.. kept.Rows.Select(row => (byte)(row.Slot >> 8))]);
        }
        else
        {
            builder.Label(TextRowSlotLabel);
            builder.Emit([.. kept.Rows.Select(row => (byte)row.Slot)]);
        }
        foreach (var (label, tiles) in textPrintTiles)
        {
            builder.Label(label);
            builder.Emit(tiles);
        }

        foreach (var ((_, tiles), index) in Glyphs.NumberTiles.Select((font, index) => (font, index)))
        {
            builder.Label($"{TextNumbersLabel}_{index}");
            builder.Emit([.. tiles.Select(tile => (byte)tile)]);
        }

        foreach (var (table, index) in Glyphs.AsciiTables.Select((table, index) => (table, index)))
        {
            builder.Label($"{TextCharsLabel}_{index}");
            builder.Emit([.. table.Tiles.Select(tile => (byte)tile)]);
        }
    }

    // A = the characters of a print, X = its column's low byte and Y its high, the word scratch its row, both signed
    // words: a row outside the screen, or a column at or past its right edge or with every character before its left
    // edge, returns with carry set; otherwise with carry clear, A = slotLow and X = slotHigh of the first kept cell
    // shown, Y = the first character shown, max(0, -column), and ExpressionScratch the end, min(length, width - column).
    // The first cell is the first shown column's (nes_text_cell); they are kept cells, since the build keeps every cell
    // such a print may write (SdkKeptCells).
    private void EmitTextAt()
    {
        var Row = NesLoweringMemory.Runtime.IndexScratch;
        var End = NesLoweringMemory.Runtime.ExpressionScratch;
        var columns = camera.Background.KeptCells.Screen.Width;
        var before = builder.CreateLabel("nes_text_at_before");
        var from = builder.CreateLabel("nes_text_at_from");
        var zero = builder.CreateLabel("nes_text_at_zero");
        var slot = builder.CreateLabel("nes_text_at_slot");
        var refuse = builder.CreateLabel("nes_text_at_refuse");
        var drop = builder.CreateLabel("nes_text_at_drop");
        builder.Label(TextAtLabel);
        builder.PushA();
        builder.LoadAZeroPage(End); // the row's high byte
        builder.BranchRelative(0xD0, refuse); // BNE: a row below 0 or past 255
        builder.PullA();
        builder.StoreAZeroPage(End); // the end, at most the characters
        builder.TransferYToA();
        builder.BranchRelative(0xD0, before); // BNE: a column below 0 or past 255
        builder.TransferXToA();
        builder.XorImmediate(0xFF);
        builder.SetCarry();
        builder.AddImmediate(columns); // the columns from it to the edge; nes_text_cell refuses a column past it
        builder.CompareZeroPage(End);
        builder.BranchRelative(0xB0, from); // BCS: room for every character
        builder.StoreAZeroPage(End);
        builder.Label(from);
        builder.LoadYImmediate(0);
        builder.BranchRelative(0xF0, slot); // BEQ: always
        builder.Label(before);
        builder.CompareImmediate(0xFF);
        builder.BranchRelative(0xD0, drop); // BNE: a column below -256 or past 255
        builder.TransferXToA();
        builder.XorImmediate(0xFF);
        builder.ClearCarry();
        builder.AddImmediate(1); // -column, the characters before the screen's left edge
        builder.BranchRelative(0xF0, drop); // BEQ: a column of -256
        builder.CompareZeroPage(End);
        builder.BranchRelative(0xB0, drop); // BCS: no character left
        builder.TransferAToY();
        builder.AddImmediate(columns); // carry clear, from the compare
        builder.BranchRelative(0xB0, zero); // BCS: past 255, more than the characters
        builder.CompareZeroPage(End);
        builder.BranchRelative(0xB0, zero); // BCS: at most a row of them
        builder.StoreAZeroPage(End);
        builder.Label(zero);
        builder.LoadXImmediate(0); // from the first column
        builder.Label(slot);
        builder.TransferXToA();
        builder.LoadXZeroPage(Row);
        builder.JumpAbsolute(TextCellLabel); // and its carry set for a row past the screen's
        builder.Label(refuse);
        builder.PullA();
        builder.Label(drop);
        builder.SetCarry();
        builder.Return();
    }

    // Sets TextPtr = baseAddress + (X << 8), so (TextPtr),Y accesses baseAddress[(X << 8) | Y]. Preserves X and Y.
    private void EmitSetTextPointer(ushort baseAddress)
    {
        builder.LoadAImmediate(baseAddress & 0xFF);
        builder.StoreAZeroPage(TextPtrLow);
        builder.TransferXToA();
        builder.ClearCarry();
        builder.AddImmediate(baseAddress >> 8);
        builder.StoreAZeroPage(TextPtrHigh);
    }

    // Jumps to target when current slot < bound (wide: (X, Y); narrow: X). Preserves A, X and Y.
    private void EmitJumpIfSlotLessThan(int bound, string target)
    {
        if (!WideTextCells)
        {
            builder.CompareXImmediate(bound);
            builder.JumpIf(0x90, target); // BCC
            return;
        }

        var notLess = builder.CreateLabel("nes_text_slot_not_less");
        builder.CompareXImmediate(bound >> 8);
        builder.JumpIf(0x90, target); // BCC: high < boundHigh
        builder.BranchRelative(0xD0, notLess); // BNE: high > boundHigh
        builder.CompareYImmediate(bound & 0xFF);
        builder.JumpIf(0x90, target); // BCC: low < boundLow
        builder.Label(notLess);
    }

    // Jumps to target when current slot >= bound (wide: (X, Y); narrow: X). Preserves A, X and Y.
    private void EmitJumpIfSlotAtLeast(int bound, string target)
    {
        if (!WideTextCells)
        {
            builder.CompareXImmediate(bound);
            builder.JumpIf(0xB0, target); // BCS
            return;
        }

        var less = builder.CreateLabel("nes_text_slot_less");
        builder.CompareXImmediate(bound >> 8);
        builder.BranchRelative(0x90, less); // BCC: high < boundHigh
        builder.JumpIf(0xD0, target); // BNE: high > boundHigh
        builder.CompareYImmediate(bound & 0xFF);
        builder.JumpIf(0xB0, target); // BCS: low >= boundLow
        builder.Label(less);
    }

    // Loads baseAddress[slot] into A (wide: (X, Y) via TextPtr; narrow: X via abs,X). Preserves X and Y.
    internal void EmitLoadTextSlot(ushort baseAddress)
    {
        if (WideTextCells)
        {
            EmitSetTextPointer(baseAddress);
            builder.LoadAIndirectY(TextPtrLow);
        }
        else
        {
            builder.LoadAAbsoluteX(baseAddress);
        }
    }

    // Loads Tiles[slot] -> A, placeLow -> X, placeHigh -> Y for the current slot.
    private void EmitLoadTextCellToQueueArgs()
    {
        EmitLoadTextSlot(Cells.Tiles);
        builder.PushA();
        builder.CallSubroutine(TextSlotPlaceLabel);
        builder.PullA();
    }

    // Computes (X = placeLow, Y = placeHigh) for the current kept-cell slot (X when narrow; X = slotHigh, Y = slotLow
    // when wide) from the row tables, PageHudFirst, HudFirst and any ScrollSplit runs, avoiding per-cell address tables
    // in fixed PRG (#4531). Clobbers A, PayloadIndexScratch and TextPtr.
    private void EmitTextSlotPlace()
    {
        var kept = camera.Background.KeptCells;
        var scratch = NesLoweringMemory.Runtime.ByteScratch;
        builder.Label(TextSlotPlaceLabel);
        if (WideTextCells)
        {
            builder.StoreYZeroPage(TextPtrLow);
            builder.StoreXZeroPage(TextPtrHigh);
        }
        else
        {
            builder.StoreXZeroPage(TextPtrLow);
        }

        void EmitAddBaseAndReturn(int baseAddress)
        {
            builder.ClearCarry();
            builder.AddImmediate(baseAddress & 0xFF);
            builder.TransferAToX();
            if (WideTextCells)
            {
                builder.LoadAZeroPage(TextPtrHigh);
                builder.AddImmediate((baseAddress >> 8) & 0xFF);
            }
            else
            {
                builder.LoadAImmediate((baseAddress >> 8) & 0xFF);
                builder.AddImmediate(0);
            }

            builder.TransferAToY();
            builder.Return();
        }

        void EmitSubtractSlotBase(int start)
        {
            builder.LoadAZeroPage(TextPtrLow);
            builder.SetCarry();
            builder.SubtractImmediate(start & 0xFF);
            if (WideTextCells)
            {
                builder.PushA();
                builder.LoadAZeroPage(TextPtrHigh);
                builder.SubtractImmediate((start >> 8) & 0xFF);
                builder.StoreAZeroPage(TextPtrHigh);
                builder.PullA();
            }
        }

        if (kept.HudCells != 0)
        {
            var hasBeforeHud = PagesHud || kept.PageHudFirst > 0;
            var notHud = hasBeforeHud ? builder.CreateLabel("nes_text_slot_place_not_hud") : null;
            if (notHud is not null)
            {
                EmitJumpIfSlotLessThan(kept.HudFirst, notHud);
            }

            EmitSubtractSlotBase(kept.HudFirst);
            var runs = setup.SplitRuns;
            if (runs.Count == 1)
            {
                EmitAddBaseAndReturn(runs[0].Address);
            }
            else
            {
                var secondRun = builder.CreateLabel("nes_text_slot_place_hud_run2");
                if (WideTextCells)
                {
                    builder.TransferAToY();
                    builder.LoadXZeroPage(TextPtrHigh);
                    EmitJumpIfSlotAtLeast(runs[0].Count, secondRun);
                    builder.TransferYToA();
                }
                else
                {
                    builder.CompareImmediate(runs[0].Count);
                    builder.BranchRelative(0xB0, secondRun);
                }

                EmitAddBaseAndReturn(runs[0].Address);
                builder.Label(secondRun);
                if (WideTextCells)
                {
                    builder.TransferYToA();
                }

                EmitAddBaseAndReturn(runs[1].Address - runs[0].Count);
            }

            if (notHud is not null)
            {
                builder.Label(notHud);
            }
        }

        if (PagesHud)
        {
            var notPageHud = kept.PageHudFirst > 0 ? builder.CreateLabel("nes_text_slot_place_not_page_hud") : null;
            if (notPageHud is not null)
            {
                EmitJumpIfSlotLessThan(kept.PageHudFirst, notPageHud);
            }

            EmitSubtractSlotBase(kept.PageHudFirst);
            EmitAddBaseAndReturn(0x2000 + (kept.HudTop * 32));
            if (notPageHud is not null)
            {
                builder.Label(notPageHud);
            }
        }

        if (kept.PageHudFirst > 0)
        {
            var scan = builder.CreateLabel("nes_text_slot_place_scan");
            var found = builder.CreateLabel("nes_text_slot_place_found");
            var next = builder.CreateLabel("nes_text_slot_place_next");
            builder.LoadXImmediate(kept.HudTop - 1);
            builder.Label(scan);
            builder.LdaAbsoluteX(TextRowCountLabel);
            builder.BranchRelative(0xF0, next); // BEQ: empty row
            if (WideTextCells)
            {
                builder.LoadAZeroPage(TextPtrHigh);
                builder.CompareAbsoluteX(TextRowSlotHighLabel);
                builder.BranchRelative(0x90, next); // BCC: slotHigh < rowSlotHigh
                builder.BranchRelative(0xD0, found); // BNE: slotHigh > rowSlotHigh
                builder.LoadAZeroPage(TextPtrLow);
                builder.CompareAbsoluteX(TextRowSlotLowLabel);
                builder.BranchRelative(0x90, next); // BCC: slotLow < rowSlotLow
            }
            else
            {
                builder.LoadAZeroPage(TextPtrLow);
                builder.CompareAbsoluteX(TextRowSlotLabel);
                builder.BranchRelative(0x90, next); // BCC: slot < rowSlot
            }

            builder.Label(found);
            builder.LoadAZeroPage(TextPtrLow);
            builder.SetCarry();
            builder.SubtractAbsoluteX(WideTextCells ? TextRowSlotLowLabel : TextRowSlotLabel);
            builder.ClearCarry();
            builder.AddAbsoluteX(TextRowFirstLabel);
            builder.StoreAZeroPage(scratch);
            builder.TransferXToA();
            builder.AndImmediate(0x07);
            for (var shift = 0; shift < 5; shift++)
            {
                builder.ShiftLeftA();
            }

            builder.OrZeroPage(scratch);
            builder.PushA();
            builder.TransferXToA();
            for (var shift = 0; shift < 3; shift++)
            {
                builder.ShiftRightA();
            }

            builder.OrImmediate(0x20);
            builder.TransferAToY();
            builder.PullA();
            builder.TransferAToX();
            builder.Return();

            builder.Label(next);
            builder.DecrementX();
            builder.BranchRelative(0x10, scan); // BPL
            builder.Return();
        }
    }

    // A = tile, X = slotHigh, Y = slotLow: writes Tiles[slot] = A, Flags[slot] = PrintedFlags, Changed = PrintedFlags.
    private void EmitTextWriteSlot()
    {
        builder.Label(TextWriteSlotLabel);
        builder.PushA();
        EmitSetTextPointer(Cells.Tiles);
        builder.PullA();
        builder.StoreAIndirectY(TextPtrLow);
        EmitSetTextPointer(Cells.Flags);
        builder.LoadAImmediate(PrintedFlags);
        builder.StoreAIndirectY(TextPtrLow);
        builder.StoreAAbsolute(Cells.Changed);
        builder.Return();
    }

    // A = slotLow, X = slotHigh: clears Flags[slot] = 0. Preserves Y. Clobbers A, X and TextPtr.
    private void EmitTextClearSlot()
    {
        builder.Label(TextClearSlotLabel);
        builder.PushA();
        EmitSetTextPointer(Cells.Flags);
        builder.TransferYToA();
        builder.TransferAToX(); // save Y in X
        builder.PullA();
        builder.TransferAToY(); // Y = slotLow
        builder.LoadAImmediate(0);
        builder.StoreAIndirectY(TextPtrLow);
        builder.TransferXToA();
        builder.TransferAToY(); // restore Y
        builder.Return();
    }

    // Clears Flags[slot] = 0 for the slot returned by nes_text_cell (X when <= 256; A=slotLow, X=slotHigh when > 256).
    // Preserves Y.
    private void EmitClearTextSlot()
    {
        if (WideTextCells)
        {
            builder.CallSubroutine(TextClearSlotLabel);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsoluteX(Cells.Flags);
        }
    }

    // Walks the kept cells once around from the cursor while any changed, and each changed one joins the queue and is
    // no longer changed; a walk that finds the queue full leaves the cursor at the cell it could not move, and one that
    // goes all around leaves none changed. Without frame waits the queue writes each cell as it joins, so it always has
    // room. Decisions are emitted once; only slot indexing varies between <= 256 (abs,X, required for the ship and
    // emberwick frame budgets) and > 256 (16-bit (TextPtr),Y, #4298).
    private void EmitTextFeed()
    {
        var flags = Cells.Flags;
        var count = camera.Background.KeptCells.Cells.Count;
        var loop = builder.CreateLabel("nes_text_feed_loop");
        var next = builder.CreateLabel("nes_text_feed_next");
        var found = builder.CreateLabel("nes_text_feed_found");
        var full = builder.CreateLabel("nes_text_feed_full");
        var done = builder.CreateLabel("nes_text_feed_done");
        builder.Label(TextFeedLabel);
        if (setup.ActivatesMaps)
        {
            // While a scene activation is pending, as Scene.IsActivating reads it, the cells wait for its screen.
            builder.LoadAAbsolute(camera.Activation.NextNameTableChunk);
            builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
            builder.JumpIf(0xD0, done); // BNE
        }

        builder.LoadAAbsolute(Cells.Changed);
        builder.JumpIf(0xF0, done); // BEQ
        if (WideTextCells)
        {
            builder.LoadXAbsolute(Cells.CursorHigh);
            builder.LoadYAbsolute(Cells.Cursor);
            EmitSetTextPointer(flags);
        }
        else
        {
            builder.LoadXAbsolute(Cells.Cursor);
        }

        // Hot unchanged-cell scan loop at the top (relative branches: 20 cycles/cell narrow, 22 cycles/cell wide).
        builder.Label(loop);
        if (WideTextCells)
        {
            builder.LoadAIndirectY(TextPtrLow);
        }
        else
        {
            builder.LoadAAbsoluteX(flags);
        }

        if (SavesScenePrints)
        {
            builder.ShiftRightA();
            builder.BranchRelative(0xB0, found); // BCS: changed
        }
        else
        {
            builder.BranchRelative(0xD0, found); // BNE: changed
        }

        var pageCarry = WideTextCells ? builder.CreateLabel("nes_text_feed_page_carry") : null;
        var checkCount = WideTextCells ? builder.CreateLabel("nes_text_feed_check_count") : null;
        var maybeWrap = WideTextCells ? builder.CreateLabel("nes_text_feed_maybe_wrap") : null;
        var checkCursor = builder.CreateLabel("nes_text_feed_check_cursor");
        builder.Label(next);
        if (WideTextCells)
        {
            builder.IncrementY();
            builder.BranchRelative(0xF0, pageCarry!); // BEQ: Y wrapped 255 -> 0
            builder.Label(checkCount!);
            builder.CompareYImmediate(count & 0xFF);
            builder.BranchRelative(0xF0, maybeWrap!); // BEQ: possible wrap at Count
            builder.Label(checkCursor);
            builder.CompareYAbsolute(Cells.Cursor);
            builder.BranchRelative(0xD0, loop); // BNE: not all around yet
            builder.CompareXAbsolute(Cells.CursorHigh);
            builder.BranchRelative(0xD0, loop); // BNE: not all around yet
        }
        else
        {
            builder.IncrementX();
            NesRamFill.EmitCompareChunkLength(builder, count);
            builder.BranchRelative(0xD0, checkCursor); // BNE
            builder.LoadXImmediate(0);
            builder.Label(checkCursor);
            builder.CompareXAbsolute(Cells.Cursor);
            builder.BranchRelative(0xD0, loop); // BNE: not all around yet
        }

        if (Page.ShowsPage && PageTextCells != 0)
        {
            // The cells the walk held back are still changed: the page's or the scene's, and the HUD's under the page.
            builder.LoadAZeroPage(Page.State);
            builder.XorZeroPage(Page.Shown);
            builder.AndImmediate(1);
            if (PagesHud)
            {
                builder.OrAbsolute(Cells.HudPage);
            }
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreAAbsolute(Cells.Changed);
        builder.Return();

        if (WideTextCells)
        {
            // Cold page advance and wrap at Count.
            builder.Label(pageCarry!);
            builder.IncrementX();
            builder.IncrementZeroPage(TextPtrHigh);
            builder.BranchRelative(0xD0, checkCount!); // BNE: TextPtrHigh is always >= 4 (RAM/PRG-RAM)
            builder.Label(maybeWrap!);
            builder.CompareXImmediate(count >> 8);
            builder.BranchRelative(0xD0, checkCursor); // BNE: not at Count yet
            builder.LoadYImmediate(0);
            builder.LoadXImmediate(0);
            builder.LoadAImmediate(flags >> 8);
            builder.StoreAZeroPage(TextPtrHigh);
            builder.BranchRelative(0xD0, checkCursor); // BNE: flags >> 8 is always >= 4
        }

        // Cold changed-cell path (runs at most 8 times per frame when waiting for frames).
        builder.Label(found);
        if (Page.ShowsPage && PageTextCells != 0)
        {
            // A cell outside the HUD waits for the screen it was printed for (#3747): the page takes the prints
            // (bit 0 of its state) a frame before it shows under Game.Run.
            var moves = builder.CreateLabel("nes_text_feed_moves");
            if (PagesHud)
            {
                // A HUD cell waits while the page holds the HUD's rows (#4283), and Hud.Print writes the HUD unseen.
                var page = builder.CreateLabel("nes_text_feed_page");
                EmitJumpIfSlotLessThan(PageTextCells, page);
                builder.LoadAAbsolute(Cells.HudPage);
                builder.JumpIf(0xD0, next); // BNE: the page holds the HUD's rows
                builder.JumpAbsolute(moves);
                builder.Label(page);
            }
            else if (camera.Background.KeptCells.HudCells != 0)
            {
                EmitJumpIfSlotAtLeast(PageTextCells, moves);
            }

            builder.LoadAZeroPage(Page.State);
            builder.XorZeroPage(Page.Shown);
            builder.ShiftRightA();
            builder.JumpIf(0xB0, next); // BCS: the name table holds the other screen
            builder.Label(moves);
        }

        if (setup.WaitsForFrames)
        {
            builder.LoadAAbsolute(NesCellWriteQueue.Count);
            builder.CompareImmediate(NesCellWriteQueue.Capacity * NesCellWriteQueue.EntryBytes);
            builder.JumpIf(0xB0, full); // BCS
        }

        if (SavesScenePrints)
        {
            if (WideTextCells)
            {
                builder.LoadAIndirectY(TextPtrLow);
            }
            else
            {
                builder.LoadAAbsoluteX(flags);
            }

            builder.AndImmediate(CellPrinted); // no longer changed, and still printed
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        if (WideTextCells)
        {
            builder.StoreAIndirectY(TextPtrLow);
            builder.TransferXToA();
            builder.PushA();
            builder.TransferYToA();
            builder.PushA();
        }
        else
        {
            builder.StoreAAbsoluteX(flags);
            builder.TransferXToA();
            builder.PushA();
        }

        if (ShowsBand)
        {
            var unplaced = builder.CreateLabel("nes_text_feed_unplaced");
            builder.CallSubroutine(TextPlaceLabel);
            builder.BranchRelative(0xB0, unplaced); // BCS: above the box, where the page does not show
            builder.CallSubroutine(NesCellWriteQueue.WriteLabel);
            builder.Label(unplaced);
        }
        else
        {
            EmitLoadTextCellToQueueArgs();
            builder.CallSubroutine(NesCellWriteQueue.WriteLabel);
        }

        if (WideTextCells)
        {
            builder.PullA();
            builder.TransferAToY();
            builder.PullA();
            builder.TransferAToX();
            EmitSetTextPointer(flags);
        }
        else
        {
            builder.PullA();
            builder.TransferAToX();
        }

        builder.JumpAbsolute(next);

        builder.Label(full);
        if (WideTextCells)
        {
            builder.StoreXAbsolute(Cells.CursorHigh);
            builder.StoreYAbsolute(Cells.Cursor);
        }
        else
        {
            builder.StoreXAbsolute(Cells.Cursor);
        }

        builder.Label(done);
        builder.Return();
        EmitTextPlace();
    }

    // In a program with a dialogue box (#4013), current slot (X when narrow; X = slotHigh, Y = slotLow when wide) of a
    // kept cell the feed moves: A = its tile, X = the low byte of the name-table address it goes to and Y the high, and
    // carry clear; carry set where it takes no write. A cell of the page's, while a box shows its prints, goes to the
    // ring cell the screen shows at its screen cell under the camera, which stands while the box shows: its column plus
    // the camera's tile column round the ring's 64 columns, its row plus the ring row the screen's first row shows
    // round the ring's rows; one above the box's first row is the scene's, and takes none. Any other cell goes to its
    // place. Clobbers PayloadIndexScratch (and TextPtr when wide).
    private void EmitTextPlace()
    {
        if (!ShowsBand)
        {
            return;
        }

        var cells = Cells;
        var scratch = NesLoweringMemory.Runtime.ByteScratch;
        var plain = builder.CreateLabel("nes_text_place_plain");
        var inBox = builder.CreateLabel("nes_text_place_in_box");
        builder.Label(TextPlaceLabel);
        if (camera.Background.KeptCells.HudCells != 0)
        {
            EmitJumpIfSlotAtLeast(PageTextCells, plain);
        }

        builder.LoadAAbsolute(Page.Band);
        builder.JumpIf(0xF0, plain); // BEQ: no box
        builder.LoadAZeroPage(Page.State);
        builder.ShiftRightA();
        builder.JumpIf(0x90, plain); // BCC: the scene's print
        EmitLoadTextSlot(cells.Tiles);
        builder.PushA(); // stack: [tile]
        builder.CallSubroutine(TextSlotPlaceLabel); // X = placeLow, Y = placeHigh
        // A page cell's place is always an address of the first name table, $2000 plus 32 a row plus its column, so its
        // screen row and column come back from it exactly.
        builder.TransferYToA();
        builder.AndImmediate(0x03);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAZeroPage(scratch);
        builder.TransferXToA();
        builder.PushA(); // stack: [tile, placeLow]
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftRightA();
        }

        builder.OrZeroPage(scratch); // the cell's screen row
        builder.CompareAbsolute(Page.Band);
        builder.BranchRelative(0xB0, inBox); // BCS
        builder.PullA();
        builder.PullA();
        builder.SetCarry();
        builder.Return();
        builder.Label(inBox);
        if (camera.ControlsScroll)
        {
            builder.StoreAZeroPage(scratch);
            camera.EmitRingRowOfScreenRow(scratch);
            builder.TransferAToY(); // Y = ringRow (slotLow no longer needed)
            if (camera.RingColumnDiffersFromTileColumn)
            {
                camera.EmitCameraRingColumnToA();
                builder.StoreAZeroPage(scratch);
                builder.PullA(); // placeLow (stack: [tile])
                builder.AndImmediate(31);
                builder.ClearCarry();
                builder.AddZeroPage(scratch);
            }
            else
            {
                builder.PullA(); // placeLow (stack: [tile])
                builder.AndImmediate(31);
                builder.ClearCarry();
                builder.AddZeroPage(camera.CameraRam.TileColumn);
            }

            builder.AndImmediate(NesHardwareGeometry.RingColumns - 1);
            builder.TransferAToX();
            builder.TransferYToA();
            builder.CallSubroutine(Portable2DNesCamera.RingAddressLabel);
            builder.PullA(); // tile (stack: [])
            builder.ClearCarry();
            builder.Return();
        }
        else
        {
            builder.PullA(); // discard placeLow (X and Y already hold placeLow and placeHigh)
            builder.PullA(); // tile
            builder.ClearCarry();
            builder.Return();
        }

        builder.Label(plain);
        EmitLoadTextCellToQueueArgs();
        builder.ClearCarry();
        builder.Return();
    }

    // A = a tile, X = the low byte of a name-table address and Y the high, within the name table: the kept cell there,
    // if any (nes_text_cell), is no longer changed, in the same time whatever the cells kept. Keeps A, X and Y.
    private void EmitTextDrop()
    {
        var Column = NesLoweringMemory.Runtime.IndexScratch;
        var RowLow = NesLoweringMemory.Runtime.ExpressionScratch;
        var done = builder.CreateLabel("nes_text_drop_done");
        builder.Label(TextDropLabel);
        builder.PushA();
        builder.TransferXToA();
        builder.PushA();
        builder.AndImmediate(31);
        builder.StoreAZeroPage(Column);
        builder.TransferXToA();
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftRightA();
        }

        builder.StoreAZeroPage(RowLow);
        builder.TransferYToA();
        builder.AndImmediate(3);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.OrZeroPage(RowLow);
        builder.TransferAToX(); // X = the row
        if (setup.HasScrollSplit)
        {
            builder.CompareXImmediate(camera.Background.KeptCells.HudTop);
            builder.BranchRelative(0xB0, done); // BCS: a HUD row, whose cells the split shows from its own rows
        }

        builder.LoadAZeroPage(Column);
        builder.CallSubroutine(TextCellLabel);
        builder.BranchRelative(0xB0, done); // BCS: not kept
        EmitClearTextSlot();
        builder.Label(done);
        builder.PullA();
        builder.TransferAToX();
        builder.PullA();
        builder.Return();
    }

    // A = a column, X = a row of the screen: carry set when the cell there is not kept, as for a row past the screen's or
    // a column outside its row's kept ones; otherwise carry clear and the kept cell's slot (X when <= 256; A = slotLow,
    // X = slotHigh when > 256). Keeps Y.
    private void EmitTextCell()
    {
        var done = builder.CreateLabel("nes_text_cell_done");
        builder.Label(TextCellLabel);
        builder.CompareXImmediate(camera.Background.KeptCells.Rows.Count);
        builder.BranchRelative(0xB0, done); // BCS: a row past the screen's
        builder.SetCarry();
        builder.SubtractAbsoluteX(TextRowFirstLabel); // past 223 for a column before the row's first
        builder.CompareAbsoluteX(TextRowCountLabel); // at most 32
        builder.BranchRelative(0xB0, done); // BCS: not kept
        if (WideTextCells)
        {
            builder.AddAbsoluteX(TextRowSlotLowLabel); // carry clear from CMP
            builder.PushA();
            builder.LdaAbsoluteX(TextRowSlotHighLabel);
            builder.AddImmediate(0); // carry clear after: a kept cell's slot is < 65536
            builder.TransferAToX();
            builder.PullA();
        }
        else
        {
            builder.AddAbsoluteX(TextRowSlotLabel); // carry clear, and clear after: slot is at most 255
            builder.TransferAToX();
        }

        builder.Label(done);
        builder.Return();
    }
}
