namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    private readonly List<(int[] Table, string Label)> codes = [];
    private VdpWindow? Window => art.Window;
    private bool Covers => plans.Setup.CoversScene;
    private bool PageOnly => Covers && !kept.PrintsUncoveredScene && setup.TextCells.Count == 0;
    private int textCapacity;
    private bool LargePage => Covers && kept.PageHudFirst + kept.HudCells > textCapacity;
    private sealed class PageRam(RamBlockFields fields, bool large) : RamBlock(fields)
    {
        public RamField Split { get; } = fields.Field(2);
        public RamField State { get; } = fields.Field(1);
        public RamField Turning { get; } = fields.Field(1, used: large);
    }
    private PageRam page = null!;

    // The SDK switches the print destination before the picture in Game.Run.
    // Keep the previous split until the corresponding draws are ready.
    private void Page(M68kOperands operands)
    {
        operands.Byte(0, 0);
        operands.Byte(1, 1);
        // An uncovered state can still carry the previous HUD flag.
        if (kept.PageHudCells != 0)
        {
            rom.Instruction(0x0C00, 4);
            var active = rom.Branch(0x6600);
            rom.Word(0x7000);
            rom.Label(active);
        }
        rom.Instruction(0x0800, 1);
        var visible = rom.Branch(0x6600);
        rom.Word(0x7200 | kept.HudTop);
        rom.Label(visible);
        rom.Instruction(0x0241, 31);
        rom.Instruction(0x0041, 0x9280);
        rom.Instruction(0x31C1, page.Split);
        if (LargePage) rom.Instruction(0x50F8, page.Turning);
        // Game.Run sends the closing state twice, first for writes and
        // then for display. Keep scene text printed between those calls.
        if (kept.HudFirst != 0) rom.Instruction(0x1238, page.State);
        rom.Instruction(0x11C0, page.State);
        if (kept.HudFirst == 0) return;
        rom.Instruction(0x0801, 0);
        var idle = rom.Branch(0x6700);
        rom.Instruction(0x0800, 0);
        var writing = rom.Branch(0x6600);
        ClearText();
        rom.Label(writing);
        rom.Label(idle);
    }

    private sealed class WindowRam(RamBlockFields fields, VdpWindow window, int shownCells, int capacity) : RamBlock(fields)
    {
        public RamField Row { get; } = fields.Field(2);
        public RamField Column { get; } = fields.Field(2);
        public RamField Cursor { get; } = fields.Field(2, used: capacity != 0);
        public RamField Wanted { get; } = fields.Field(window.Cells * 2, used: capacity != 0);
        public RamField Shown { get; } = fields.Field(Math.Max(1, shownCells) * 2, used: capacity != 0 && shownCells != 0);
        public RamField Queue { get; } = fields.Field(Math.Max(1, capacity) * 4, used: capacity != 0);
        public RamField QueueEnd { get; } = fields.Field(2, used: capacity != 0);
    }

    private WindowRam windowRam = null!;

    private void ReserveWindow(VdpWindow window)
    {
        var fields = new RamBlockFields("window");
        int capacity = BoardText ? 0 : Math.Min(window.Cells, textCapacity);
        windowRam = new(fields, window, Covers ? window.Cells : kept.HudCells, capacity);
        video.Reserve(fields);
        if (!BoardText) video.ExtraClocks += Vdp.CellClocks(capacity);
    }

    private void BootWindow(VdpWindow window)
    {
        if (!BoardText)
        {
            rom.Instruction(0x4278, windowRam.Cursor);
            ClearText();
        }
        if (Covers && kept.HudFirst != 0)
        {
            rom.Instruction(0x45F8, windowRam.Shown);
            rom.Instruction(0x303C, kept.HudFirst - 1);
            var zero = rom.Here();
            rom.Word(0x425A);
            rom.Dbcc(0x51C8, zero);
            video.Ports();
        }
        if (kept.HudCells == 0) return;
        video.Register(0x9280 | window.Top);
        video.Write(Vdp.Window + 64 * window.Top);
        if (!BoardText)
        {
            rom.Instruction(0x45F8, windowRam.Wanted + kept.HudFirst * 2);
            rom.Instruction(0x47F8, windowRam.Shown + (Covers ? kept.HudFirst * 2 : 0));
        }
        rom.Instruction(0x303C, window.Blank);
        rom.Instruction(0x323C, kept.HudCells - 1);
        var clear = rom.Here();
        rom.Word(0x3080);
        if (!BoardText)
        {
            rom.Word(0x34C0);
            rom.Word(0x36C0);
        }
        rom.Dbcc(0x51C9, clear);
    }

    private void ClearText()
    {
        if (kept.HudFirst == 0) return;
        rom.Instruction(0x41F8, windowRam.Wanted);
        rom.Instruction(0x303C, kept.HudFirst - 1);
        var clear = rom.Here();
        rom.Word(0x4258); // CLR.W (A0)+
        rom.Dbcc(0x51C8, clear);
    }

    private void WriteRun(bool borrow, int? start, int? column, int offset, int[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (!BoardText && !borrow && start is int first && column is int x)
            {
                rom.Instruction(0x31FC, cells[i]);
                rom.Word(windowRam.Wanted + 2 * (first + x + offset + i));
                continue;
            }
            rom.Instruction(0x3038, windowRam.Column);
            rom.Instruction(0x323C, cells[i]);
            Place(borrow, start, offset + i);
        }
    }

    private string Codes(int[] table)
    {
        var label = codes.FirstOrDefault(pair => pair.Table.SequenceEqual(table)).Label;
        if (label == null)
        {
            label = rom.NewLabel("codes");
            codes.Add((table, label));
        }
        return label;
    }

    private void WriteIndexed(M68kOperands operands, bool borrow, int? start, int offset, int first, int[] table)
    {
        var label = Codes(table);
        operands.Word(0, 0);
        operands.Word(1, 1);
        rom.Instruction(0xD078, windowRam.Column); // ADD.W column,D0
        if (first != 0)
        {
            rom.Instruction(0x0441, first);
            rom.Instruction(0x0C41, table.Length - 1);
            var inRange = rom.Branch(0x6500); // BCS, outside the table takes its final blank
            rom.Instruction(0x323C, table.Length - 1);
            rom.Label(inRange);
        }
        rom.Word(0xD241); // ADD.W D1,D1
        rom.Reference(0x41F9, label);
        rom.Instruction(0x3230, 0x1000); // MOVE.W (A0,D1.W),D1
        Place(borrow, start, offset);
    }

    // Board writes address VRAM directly. Both planes share the high bits of the address.
    private int RowStart(int row) => BoardText
        ? Vdp.WriteCommand((row < kept.HudTop ? Vdp.PlaneA : Vdp.Window) + 64 * row) / 2
        : kept.Rows[row].Slot - kept.Rows[row].First;

    private void Place(bool borrow, int? start, int offset)
    {
        if (offset != 0) rom.Instruction(0x0640, offset);
        rom.Instruction(0x0C40, 32);
        var clipped = rom.Branch(0x6400); // BCC also clips negative columns
        rom.Word(0xD040);
        if (start == null)
        {
            rom.Instruction(0x3078, windowRam.Row); // MOVEA.W
            rom.Instruction(0xB0FC, kept.Screen.Height);
            rom.Branch(0x6400, clipped);
            rom.Word(0xD0C8); // ADDA.W A0,A0
            rom.Reference(0x45F9, Codes([.. kept.Rows.Select((_, row) => 2 * RowStart(row))]));
            rom.Instruction(0xD072, 0x8000); // ADD.W (A2,A0.W),D0
        }
        if (BoardText)
        {
            // Text and Set share the hardware queue so the last write wins.
            if (start is int first) rom.Instruction(0x0640, first * 2);
            else if (kept.HudCells != 0)
            {
                rom.Instruction(0x0C40, Vdp.WriteCommand(Vdp.Window));
                var board = rom.Branch(0x6500);
                rom.Instruction(0x0641, 0x8000 | hudOffset);
                rom.Label(board);
            }
            video.QueuePrepared();
            rom.Label(clipped);
            return;
        }
        rom.Instruction(0x41F8, windowRam.Wanted + 2 * (start ?? 0));
        if (borrow)
        {
            // Text.Print at a borrowed HUD row goes to its spare slot.
            // Hud.Print still updates the row that will return on uncover.
            rom.Instruction(0x0C38, 5); rom.Word(page.State);
            var normal = rom.Branch(0x6500);
            rom.Instruction(0x0C38, 6); rom.Word(page.State);
            rom.Branch(0x6700, normal);
            if (start == null)
            {
                rom.Instruction(0x0C40, kept.HudFirst * 2);
                rom.Branch(0x6500, normal);
            }
            rom.Instruction(0x0440, kept.PageHudCells * 2);
            rom.Label(normal);
        }
        // A dynamic Text.Print can reach the real HUD or a page borrowing its rows.
        if (hudOffset != 0 && kept.HudCells != 0 && (borrow || start == null))
        {
            rom.Instruction(0x0C40, (kept.HudFirst - (start ?? 0)) * 2);
            var text = rom.Branch(0x6D00); // BLT includes negative offsets into the page copy.
            rom.Instruction(0x0641, hudOffset);
            rom.Label(text);
        }
        rom.Instruction(0x3181, 0); // MOVE.W D1,(A0,D0.W)
        rom.Label(clipped);
    }

    // Before polling VBlank, reconcile the final contents of each cell once.
    // Resume after the last queued change so a busy first row cannot starve the rest.
    private void PrepareWindow(VdpWindow window)
    {
        bool pageOnly = PageOnly;
        if (kept.HudFirst != 0)
        {
            if (Activates)
            {
                rom.Instruction(0x4278, windowRam.Queue);
                rom.Instruction(0x4A78, scroll.Active);
                rom.JumpUnless(0x6600, "$textReady");
                rom.Instruction(0x4A78, scroll.Request);
                rom.JumpUnless(0x6700, "$textReady");
            }
            if (Covers)
                rom.Reference(0x4DF9, Codes([.. kept.Cells.Take(kept.HudFirst)
                    .Select(cell => Vdp.WriteCommand(Vdp.Window + 64 * cell.Row + 2 * cell.Column))]));
            if (!pageOnly)
            {
                int stride = room == null ? 32 : 64;
                rom.Reference(0x4BF9, Codes([.. kept.Cells.Take(kept.HudFirst)
                    .Select(cell => 2 * (cell.Row * stride + cell.Column))]));
            }
        }
        rom.Word(0x3F02); // MOVE.W D2,-(SP)
        rom.Instruction(0x45F8, windowRam.Wanted);
        if (Covers || kept.HudCells != 0) rom.Instruction(0x47F8, windowRam.Shown - (Covers ? 0 : kept.HudFirst * 2));
        rom.Instruction(0x49F8, windowRam.Queue);
        rom.Instruction(0x3238, windowRam.Cursor);
        rom.Instruction(0x343C, window.Cells - 1);
        if (pageOnly && kept.HudFirst != 0)
        {
            // The common play step has no page to reconcile. Resume a
            // partially published HUD first, even if the page just closed.
            rom.Instruction(0x0838, 0); rom.Word(page.State);
            var whole = rom.Branch(0x6600);
            if (kept.HudCells == 0) rom.Reference(0x4EF9, "$queueReady");
            else
            {
                rom.Instruction(0x0C41, kept.HudFirst * 2);
                rom.Branch(0x6200, whole);
                rom.Instruction(0x323C, kept.HudFirst * 2);
                rom.Instruction(0x343C, kept.HudCells - 1);
            }
            rom.Label(whole);
        }
        var scan = rom.Here();
        rom.Instruction(0x3032, 0x1000); // MOVE.W (A2,D1.W),D0
        if (kept.HudFirst != 0)
        {
            if (kept.HudCells != 0)
            {
                rom.Instruction(0x0C41, kept.PageHudFirst * 2);
                if (Covers && !pageOnly) rom.JumpUnless(0x6500, "$hudCell");
                else rom.Branch(0x6400, "$hudCell");
            }
            if (Covers)
            {
                rom.Instruction(0x0838, 0); rom.Word(page.State);
                rom.Branch(0x6700, pageOnly ? "$unchanged" : "$sceneCell");
                // Leave priority clear. As on the other consoles, game sprites
                // (including an inventory cursor) draw in front of the page.
                rom.Instruction(0x0240, 0x7FFF);
                CompareWindowCell(distant: !pageOnly);
                rom.Instruction(0x38F6, 0x1000); // MOVE.W (A6,D1.W),(A4)+
                rom.Reference(0x4EF9, "$enqueue");
            }
            if (!pageOnly) PrepareSceneCell();
        }
        if (kept.HudCells != 0)
        {
            rom.Label("$hudCell");
            if (kept.PageHudCells != 0)
            {
                // Both copies share one on-screen value. Scan the live HUD
                // slots only, substituting the page while it owns those rows.
                rom.Instruction(0x0C41, kept.HudFirst * 2);
                rom.Branch(0x6500, "$unchanged");
                rom.Instruction(0x0C38, 6); rom.Word(page.State);
                rom.Branch(0x6700, "$unchanged");
                var hud = rom.Branch(0x6500);
                rom.Word(0x3001); // MOVE.W D1,D0
                rom.Instruction(0x0440, kept.PageHudCells * 2);
                rom.Instruction(0x3032, 0); // MOVE.W (A2,D0.W),D0
                rom.Instruction(0x0240, 0x7FFF);
                rom.Label(hud);
            }
            CompareWindowCell();
            rom.Word(0x38C1);
            rom.Instruction(0x066C, Vdp.WriteCommand(Vdp.Window) + 64 * window.Top - 2 * kept.HudFirst); rom.Word(-2);
        }
        rom.Label("$enqueue");
        rom.Word(0x38C0);
        rom.Label("$unchanged");
        rom.Word(0x5441);
        rom.Instruction(0x0C41, 2 * window.Cells);
        var checkQueue = rom.Branch(0x6600);
        rom.Word(0x7200);
        rom.Label(checkQueue);
        rom.Instruction(0xB8FC, windowRam.QueueEnd); // CMPA.W #end,A4
        rom.Dbcc(0x57CA, scan); // DBEQ D2
        if (LargePage)
        {
            // On a page change, finish any full batches before switching
            // the split. Otherwise an old page can show through for a frame.
            // Drain uses D0/A4 only. D1 and D2 resume this same bounded scan.
            rom.Branch(0x6600, "$queueReady"); // scan finished before the queue filled
            rom.Word(0x4A42);
            rom.Branch(0x6700, "$queueReady"); // last cell filled it
            rom.Instruction(0x4A38, page.Turning);
            rom.Branch(0x6700, "$queueReady");
            rom.Word(0x4254);
            video.CounterEdge();
            rom.Reference(0x4EB9, "$blankPage");
            video.Drain(windowRam.Queue, Vdp.Window);
            rom.Instruction(0x49F8, windowRam.Queue);
            rom.Dbcc(0x51CA, scan);
        }
        rom.Label("$queueReady");
        if (LargePage) rom.Instruction(0x4238, page.Turning);
        rom.Word(0x4254); // CLR.W (A4)
        rom.Instruction(0x31C1, windowRam.Cursor);
        rom.Word(0x341F);
        rom.Label("$textReady");
    }

    // A turn can leave the old split visible (Uncover + Cover within
    // one step). While full batches replace its cells, select the spare
    // H32 window table, blank since boot except for the fixed HUD.
    private void BlankPage(VdpWindow window)
    {
        const int spare = Vdp.Window + 0x800;
        video.Register(0x8300 | spare >> 10);
        if (kept.HudCells == 0) return;

        // At most 27 rows: 12,528 copy clocks and 3,900 for the queue.
        video.Write(spare + 64 * window.Top);
        if (kept.PageHudCells != 0)
        {
            rom.Instruction(0x0C38, 6); rom.Word(page.State);
            var fixedHud = rom.Branch(0x6500);
            rom.Word(0x3F01); // save the scan cursor across the HUD fill
            rom.Word(0x7000);
            rom.Instruction(0x323C, kept.HudCells / 8 - 1);
            var blank = rom.Here();
            for (int i = 0; i < 8; i++) rom.Word(0x3080);
            rom.Dbcc(0x51C9, blank);
            rom.Word(0x321F);
            rom.Branch(0x6000, "$spareReady");
            rom.Label(fixedHud);
        }
        rom.Instruction(0x45F8, windowRam.Wanted + kept.HudFirst * 2);
        video.Copy(kept.HudCells * 2);
        rom.Instruction(0x45F8, windowRam.Wanted);
        rom.Label("$spareReady");
    }

    private void CompareWindowCell(bool distant = false)
    {
        rom.Instruction(0xB073, 0x1000);
        if (distant) rom.JumpUnless(0x6600, "$unchanged");
        else rom.Branch(0x6700, "$unchanged");
        rom.Instruction(0x3780, 0x1000);
    }

    private void PrepareSceneCell()
    {
        rom.Label("$sceneCell");
        rom.Word(0x4A40);
        rom.JumpUnless(0x6600, "$unchanged");
        // An edge or SetTile may overwrite the glyph before the next print.
        rom.Instruction(0x4272, 0x1000);
        rom.Instruction(0x0240, 0x7FFF);
        // Start at the first whole cell in the current view. Once written
        // the text travels with the plane, just like any other map cell.
        rom.Word(0x3F00);
        if (room != null || art.Strip != null)
        {
            rom.Instruction(0x3038, room == null ? scroll.Pending : scroll.Y);
            rom.Word(0x5E40); // ADDQ.W #7
            rom.Instruction(0x0240, 0xF8);
            rom.Word(room == null ? 0xE748 : 0xE948); // row offset
            rom.Instruction(0xD075, 0x1000);
            if (room != null)
            {
                rom.Instruction(0x0240, 0xF80);
                rom.Word(0x3880);
                if (HasBands) rom.Reference(0x4EB9, "$textX");
                else rom.Instruction(0x3038, scroll.X);
                rom.Word(0x5E40);
                rom.Word(0xE448); // LSR.W #2
                rom.Instruction(0xD075, 0x1000);
                rom.Instruction(0x0240, 0x7E);
                rom.Word(0xD054); // ADD.W (A4),D0
            }
            else rom.Instruction(0x0240, 0x7FE);
        }
        else rom.Instruction(0x3035, 0x1000);
        rom.Instruction(0x0040, Vdp.WriteCommand(Vdp.PlaneA));
        rom.Word(0x38C0);
        rom.Word(0x301F);
        if (kept.HudCells != 0) rom.Branch(0x6000, "$enqueue");
    }
}
