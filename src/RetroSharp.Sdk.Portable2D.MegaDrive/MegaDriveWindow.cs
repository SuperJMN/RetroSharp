namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    private readonly List<(int[] Table, string Label)> codes = [];
    private VdpWindow? Window => art.Window;
    private sealed class WindowRam(RamBlockFields fields, VdpWindow window, int hudCells, int capacity) : RamBlock(fields)
    {
        public RamField Row { get; } = fields.Field(2);
        public RamField Column { get; } = fields.Field(2);
        public RamField Cursor { get; } = fields.Field(2);
        public RamField Wanted { get; } = fields.Field(window.Cells * 2);
        public RamField Shown { get; } = fields.Field(Math.Max(1, hudCells) * 2, used: hudCells != 0);
        public RamField Queue { get; } = fields.Field(capacity * 4);
        public RamField QueueEnd { get; } = fields.Field(2);
    }

    private WindowRam windowRam = null!;

    private void ReserveWindow(VdpWindow window)
    {
        var fields = new RamBlockFields("window");
        int capacity = Math.Min(window.Cells, Capabilities.TilemapQueueCapacity - ChangeSlots);
        windowRam = new(fields, window, kept.HudCells, capacity);
        video.Reserve(fields);
        video.ExtraClocks += Vdp.CellClocks(capacity);
    }

    private void BootWindow(VdpWindow window)
    {
        rom.Instruction(0x4278, windowRam.Cursor);
        ClearText();
        if (kept.HudCells == 0) return;
        video.Register(0x9280 | window.Top);
        video.Write(Vdp.Window + 64 * window.Top);
        rom.Instruction(0x45F8, windowRam.Wanted + kept.HudFirst * 2);
        rom.Instruction(0x47F8, windowRam.Shown);
        rom.Instruction(0x303C, window.Blank);
        rom.Instruction(0x323C, kept.HudCells - 1);
        var clear = rom.Here();
        rom.Word(0x3080);
        rom.Word(0x34C0);
        rom.Word(0x36C0);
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

    private void WriteRun(int? start, int? column, int offset, int[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (start is int first && column is int x)
            {
                rom.Instruction(0x31FC, cells[i]);
                rom.Word(windowRam.Wanted + 2 * (first + x + offset + i));
                continue;
            }
            rom.Instruction(0x3038, windowRam.Column);
            rom.Instruction(0x323C, cells[i]);
            Place(start, offset + i);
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

    private void WriteIndexed(M68kOperands operands, int? start, int offset, int first, int[] table)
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
        Place(start, offset);
    }

    private void Place(int? start, int offset)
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
            rom.Reference(0x45F9, Codes([.. kept.Rows.Select(span => 2 * (span.Slot - span.First))]));
            rom.Instruction(0xD072, 0x8000); // ADD.W (A2,A0.W),D0
        }
        rom.Instruction(0x41F8, windowRam.Wanted + 2 * (start ?? 0));
        rom.Instruction(0x3181, 0); // MOVE.W D1,(A0,D0.W)
        rom.Label(clipped);
    }

    // Before polling VBlank, reconcile the final contents of each cell once.
    // Resume after the last queued change so a busy first row cannot starve the rest.
    private void PrepareWindow(VdpWindow window)
    {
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
            int stride = room == null ? 32 : 64;
            rom.Reference(0x4BF9, Codes([.. kept.Cells.Take(kept.HudFirst)
                .Select(cell => 2 * (cell.Row * stride + cell.Column))]));
        }
        rom.Word(0x3F02); // MOVE.W D2,-(SP)
        rom.Instruction(0x45F8, windowRam.Wanted);
        if (kept.HudCells != 0) rom.Instruction(0x47F8, windowRam.Shown - kept.HudFirst * 2);
        rom.Instruction(0x49F8, windowRam.Queue);
        rom.Instruction(0x3238, windowRam.Cursor);
        rom.Instruction(0x343C, window.Cells - 1);
        var scan = rom.Here();
        rom.Instruction(0x3032, 0x1000); // MOVE.W (A2,D1.W),D0
        if (kept.HudFirst != 0)
        {
            if (kept.HudCells != 0)
            {
                rom.Instruction(0x0C41, kept.HudFirst * 2);
                rom.Branch(0x6400, "$hudCell");
            }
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
                    rom.Instruction(0x3038, scroll.X);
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
        if (kept.HudCells != 0)
        {
            rom.Label("$hudCell");
            rom.Instruction(0xB073, 0x1000);
            rom.Branch(0x6700, "$unchanged");
            rom.Instruction(0x3780, 0x1000);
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
        rom.Word(0x4254); // CLR.W (A4)
        rom.Instruction(0x31C1, windowRam.Cursor);
        rom.Word(0x341F);
        rom.Label("$textReady");
    }
}
