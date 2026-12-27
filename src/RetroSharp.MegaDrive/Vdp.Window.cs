namespace RetroSharp.MegaDrive;

internal sealed partial class Vdp
{
    private readonly List<(int[] Table, string Label)> tables = [];
    private VdpWindow? Window => art?.Window;
    private int Column => (AfterScroll + 1) & ~1;
    private int Cursor => Column + 2;
    private int Wanted => Cursor + 2;
    private int Shown => Wanted + Window!.Cells * 2;
    private int Queue => Shown + Window!.Cells * 2;
    private int QueueEnd => Queue + Math.Min(Window!.Cells, MegaDriveRomCompiler.Capabilities.TilemapQueueCapacity) * 4;

    private void BootWindow(VdpWindow window)
    {
        Register(0x9280 | window.Top);
        Write(0xD000 + 64 * window.Top);
        rom.Instruction(0x4278, Cursor);
        rom.Instruction(0x45F8, Wanted);
        rom.Instruction(0x47F8, Shown);
        rom.Instruction(0x303C, window.Blank);
        rom.Instruction(0x323C, window.Cells - 1);
        var clear = rom.Here();
        rom.Word(0x3080);
        rom.Word(0x34C0);
        rom.Word(0x36C0);
        rom.Dbcc(0x51C9, clear);
    }

    internal void WindowWrite(VdpWrite write, M68kOperands operands)
    {
        switch (write)
        {
            case VdpWrite.Column:
                operands.Word(1, 0);
                rom.Instruction(0x31C0, Column);
                break;
            case VdpWrite.Run run:
                for (int i = 0; i < run.Cells.Length; i++)
                {
                    if (run.X is int x)
                    {
                        rom.Instruction(0x31FC, run.Cells[i]);
                        rom.Word(Wanted + 2 * (run.RowStart + x + run.Offset + i));
                        continue;
                    }
                    rom.Instruction(0x3038, Column);
                    rom.Instruction(0x323C, run.Cells[i]);
                    Place(run.RowStart, run.Offset + i);
                }
                break;
            case VdpWrite.Indexed item:
                var label = tables.FirstOrDefault(pair => pair.Table.SequenceEqual(item.Table)).Label;
                if (label == null)
                {
                    label = rom.NewLabel("codes");
                    tables.Add((item.Table, label));
                }
                operands.Word(0, 0);
                operands.Byte(1, 1);
                rom.Instruction(0xD078, Column); // ADD.W column,D0
                rom.Instruction(0x0241, 255);
                if (item.First != 0)
                {
                    rom.Instruction(0x0441, item.First);
                    rom.Instruction(0x0C41, item.Table.Length - 1);
                    var inRange = rom.Branch(0x6500); // BCS, outside the table takes its final blank
                    rom.Instruction(0x323C, item.Table.Length - 1);
                    rom.Label(inRange);
                }
                rom.Word(0xD241); // ADD.W D1,D1
                rom.Reference(0x41F9, label);
                rom.Instruction(0x3230, 0x1000); // MOVE.W (A0,D1.W),D1
                Place(item.RowStart, item.Offset);
                break;
            case VdpWrite.Publish:
                rom.Reference(0x4EB9, "$publish");
                break;
        }

        void Place(int start, int offset)
        {
            if (offset != 0) rom.Instruction(0x0640, offset);
            rom.Instruction(0x0C40, 32);
            var clipped = rom.Branch(0x6400); // BCC also clips negative columns
            rom.Word(0xD040);
            rom.Instruction(0x41F8, Wanted + 2 * start);
            rom.Instruction(0x3181, 0); // MOVE.W D1,(A0,D0.W)
            rom.Label(clipped);
        }
    }

    // Before polling VBlank, reconcile the final contents of each cell once.
    // Resume after the last queued change so a busy first row cannot starve the rest.
    private void PrepareWindow(VdpWindow window)
    {
        rom.Word(0x3F02); // MOVE.W D2,-(SP)
        rom.Instruction(0x45F8, Wanted);
        rom.Instruction(0x47F8, Shown);
        rom.Instruction(0x49F8, Queue);
        rom.Instruction(0x3238, Cursor);
        rom.Instruction(0x343C, window.Cells - 1);
        var scan = rom.Here();
        rom.Instruction(0x3032, 0x1000); // MOVE.W (A2,D1.W),D0
        rom.Instruction(0xB073, 0x1000); // CMP.W (A3,D1.W),D0
        var unchanged = rom.Branch(0x6700);
        rom.Instruction(0x3780, 0x1000); // MOVE.W D0,(A3,D1.W)
        rom.Word(0x38C1); // MOVE.W D1,(A4)+
        rom.Instruction(0x066C, 0x5000 + 64 * window.Top); rom.Word(-2);
        rom.Word(0x38C0);
        rom.Label(unchanged);
        rom.Word(0x5441);
        rom.Instruction(0x0C41, 2 * window.Cells);
        var checkQueue = rom.Branch(0x6600);
        rom.Word(0x7200);
        rom.Label(checkQueue);
        rom.Instruction(0xB8FC, QueueEnd); // CMPA.W #end,A4
        rom.Dbcc(0x57CA, scan); // DBEQ D2
        rom.Word(0x4254); // CLR.W (A4)
        rom.Instruction(0x31C1, Cursor);
        rom.Word(0x341F);
    }

    private void DrainWindow()
    {
        rom.Instruction(0x49F8, Queue);
        var drain = rom.Here();
        rom.Word(0x301C);
        var empty = rom.Branch(0x6700);
        rom.Word(0x3280);
        Register(3);
        rom.Word(0x309C);
        rom.Branch(0x6000, drain);
        rom.Label(empty);
    }
}
