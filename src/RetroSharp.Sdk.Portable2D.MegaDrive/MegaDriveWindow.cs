namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    private readonly List<(int[] Table, string Label)> codes = [];
    private VdpWindow? Window => art.Window;
    private sealed class WindowRam(RamBlockFields fields, VdpWindow window, int capacity) : RamBlock(fields)
    {
        public RamField Column { get; } = fields.Field(2);
        public RamField Cursor { get; } = fields.Field(2);
        public RamField Wanted { get; } = fields.Field(window.Cells * 2);
        public RamField Shown { get; } = fields.Field(window.Cells * 2);
        public RamField Queue { get; } = fields.Field(capacity * 4);
        public RamField QueueEnd { get; } = fields.Field(2);
    }

    private WindowRam windowRam = null!;

    private void ReserveWindow(VdpWindow window)
    {
        var fields = new RamBlockFields("window");
        int capacity = Math.Min(window.Cells, Capabilities.TilemapQueueCapacity - (room?.ChangeSlots ?? 0));
        windowRam = new(fields, window, capacity);
        video.Reserve(fields);
        video.ExtraClocks += Vdp.CellClocks(capacity);
    }

    private void BootWindow(VdpWindow window)
    {
        video.Register(0x9280 | window.Top);
        video.Write(Vdp.Window + 64 * window.Top);
        rom.Instruction(0x4278, windowRam.Cursor);
        rom.Instruction(0x45F8, windowRam.Wanted);
        rom.Instruction(0x47F8, windowRam.Shown);
        rom.Instruction(0x303C, window.Blank);
        rom.Instruction(0x323C, window.Cells - 1);
        var clear = rom.Here();
        rom.Word(0x3080);
        rom.Word(0x34C0);
        rom.Word(0x36C0);
        rom.Dbcc(0x51C9, clear);
    }

    private void WriteRun(int start, int? column, int offset, int[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (column is int x)
            {
                rom.Instruction(0x31FC, cells[i]);
                rom.Word(windowRam.Wanted + 2 * (start + x + offset + i));
                continue;
            }
            rom.Instruction(0x3038, windowRam.Column);
            rom.Instruction(0x323C, cells[i]);
            Place(start, offset + i);
        }
    }

    private void WriteIndexed(M68kOperands operands, int start, int offset, int first, int[] table)
    {
        var label = codes.FirstOrDefault(pair => pair.Table.SequenceEqual(table)).Label;
        if (label == null)
        {
            label = rom.NewLabel("codes");
            codes.Add((table, label));
        }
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

    private void Place(int start, int offset)
    {
        if (offset != 0) rom.Instruction(0x0640, offset);
        rom.Instruction(0x0C40, 32);
        var clipped = rom.Branch(0x6400); // BCC also clips negative columns
        rom.Word(0xD040);
        rom.Instruction(0x41F8, windowRam.Wanted + 2 * start);
        rom.Instruction(0x3181, 0); // MOVE.W D1,(A0,D0.W)
        rom.Label(clipped);
    }

    // Before polling VBlank, reconcile the final contents of each cell once.
    // Resume after the last queued change so a busy first row cannot starve the rest.
    private void PrepareWindow(VdpWindow window)
    {
        rom.Word(0x3F02); // MOVE.W D2,-(SP)
        rom.Instruction(0x45F8, windowRam.Wanted);
        rom.Instruction(0x47F8, windowRam.Shown);
        rom.Instruction(0x49F8, windowRam.Queue);
        rom.Instruction(0x3238, windowRam.Cursor);
        rom.Instruction(0x343C, window.Cells - 1);
        var scan = rom.Here();
        rom.Instruction(0x3032, 0x1000); // MOVE.W (A2,D1.W),D0
        rom.Instruction(0xB073, 0x1000); // CMP.W (A3,D1.W),D0
        var unchanged = rom.Branch(0x6700);
        rom.Instruction(0x3780, 0x1000); // MOVE.W D0,(A3,D1.W)
        rom.Word(0x38C1); // MOVE.W D1,(A4)+
        rom.Instruction(0x066C, Vdp.WriteCommand(Vdp.Window) + 64 * window.Top); rom.Word(-2);
        rom.Word(0x38C0);
        rom.Label(unchanged);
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
    }
}
