namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk.CompilerModel;

public sealed partial class Vdp
{
    private static int Capacity => MegaDriveRomCompiler.Capabilities.TilemapQueueCapacity;

    private void Builtins()
    {
        var cram = DefaultColors();
        cram[3] = 0xEE;
        cram[5] = 0x0E;
        cram[6] = 0x0E;
        Patterns(BuiltinPatterns([0, 1, 2, 3]), cram, 0);
    }

    public static byte[] BuiltinPatterns(int[] entries)
    {
        var patterns = new List<byte>();
        for (int tile = 1; tile < BuiltinTilePatterns.Count; tile++)
        for (int row = 0; row < 8; row++)
        for (int x = 0; x < 8; x += 2)
            patterns.Add((byte)(entries[BuiltinTilePatterns.PixelColor(tile, x, row)] << 4 | entries[BuiltinTilePatterns.PixelColor(tile, x + 1, row)]));
        return patterns.ToArray();
    }

    internal void WriteColor(M68kOperands input)
    {
        input.Word(0, 0);
        rom.Instruction(0x0240, colors.Length - 1);
        input.Byte(1, 1);
        rom.Instruction(0x41F8, palette);
        rom.Instruction(0x1181, 0); // MOVE.B D1,(A0,D0.W)
        if (!HasWait) Publish();
    }

    internal void SetEntry(M68kOperands input)
    {
        input.Word(0, 0);
        rom.Instruction(0x0C40, entries);
        var done = rom.NewLabel("entry");
        rom.JumpUnless(0x6500, done);
        rom.Word(0xE748); // LSL.W #3,D0
        rom.Instruction(0x41F8, Shadow);
        rom.Word(0xD0C0); // ADDA.W D0,A0
        Coordinate(1, 6);
        Coordinate(2, 0);
        rom.Instruction(0x4228, 2); // 8x8, preserve link
        input.Byte(3, 0);
        rom.Instruction(0x1140, 5);
        input.Byte(4, 0);
        rom.Instruction(0x1140, 4);
        rom.Label(done);

        void Coordinate(int slot, int offset)
        {
            input.Word(slot, 0);
            rom.Instruction(0x0640, 128);
            rom.Instruction(0x3140, offset);
        }
    }

    // A byte count, then pairs of a VRAM command's low-address word and a cell, terminated by zero.
    internal void QueueCell(M68kOperands input) =>
        QueueCell(() => input.Word(0, 1), () => input.Word(1, 0), () => input.Word(2, 0));

    public void QueueCell(Action column, Action row, Action cell)
    {
        row();
        rom.Instruction(0x0C40, 32);
        var done = rom.NewLabel("cell");
        rom.JumpUnless(0x6500, done);
        MakeRoom(row);
        rom.Word(WidePlane ? 0xEF48 : 0xED48); // row stride 128 or 64 bytes
        rom.Instruction(0x0040, WriteCommand(PlaneA));
        column();
        rom.Instruction(0x0241, WidePlane ? 63 : 31);
        rom.Word(0xD241);
        rom.Word(0xD041);
        Enqueue(cell);
        rom.Label(done);
    }

    private void MakeRoom(Action? reload)
    {
        if (!HasWait) return;
        rom.Instruction(0x0C78, 4 * Capacity); rom.Word(cells);
        var room = rom.Branch(0x6500);
        if (reload == null) rom.Word(0x3F00);
        rom.Reference(0x4EB9, "$fullCells");
        if (reload == null) rom.Word(0x301F);
        else reload();
        rom.Label(room);
    }

    // D0 holds the VRAM write command, D1 the cell. Draining preserves D1.
    public void QueuePrepared()
    {
        MakeRoom(null);
        Enqueue(() => rom.Word(0x3001));
    }

    private void Enqueue(Action cell)
    {
        rom.Instruction(0x41F8, cells + 2);
        rom.Instruction(0xD0F8, cells); // ADDA.W count,A0
        rom.Word(0x30C0);
        cell();
        rom.Word(0x3080);
        rom.Instruction(0x5878, cells); // ADDQ.W #4
        if (!HasWait) Publish();
    }

    public void Flush()
    {
        Ports();
        if (cells != 0) DrainCells();
        extension?.FlushCells();
    }

    private void DrainCells()
    {
        rom.Instruction(0x49F8, cells + 2);
        rom.Instruction(0xD8F8, cells);
        rom.Word(0x4254);
        Drain(cells + 2, PlaneA);
        rom.Instruction(0x4278, cells);
    }

    // A list of runs of cells ends at a zero word. Each run holds minus twice its cells, a write to register 15 with the
    // step between them, its VRAM write command and the cells. The copy needs no loop: 12 clocks a cell and 62 a run. The
    // call and the end of the list take the rest.
    public const int LongestRun = 64, RunHeaderBytes = 8;
    public static int RunClocks(int runs, int cells) => 74 + 62 * runs + 12 * cells;

    public void Runs(int address)
    {
        rom.Instruction(0x49F8, address);
        rom.Reference(0x4EB9, "$runs");
    }

    public void RunRoutine()
    {
        for (int i = 0; i < LongestRun; i++) rom.Word(0x309C); // MOVE.W (A4)+,(A0)
        rom.Label("$runs");
        rom.Word(0x301C); // MOVE.W (A4)+,D0
        var done = rom.Branch(0x6700);
        rom.Word(0x329C); // MOVE.W (A4)+,(A1)
        rom.Word(0x229C); // MOVE.L (A4)+,(A1)
        rom.Instruction(0x4EFB, 0xF6); // JMP $runs(PC,D0.W)
        rom.Label(done);
        Register(AutoIncrement(2));
        rom.Word(0x4E75);
    }

    public static int AutoIncrement(int bytes) => 0x8F00 | bytes;

    // Publish scroll words staged in RAM: one for each plane of each row of the scroll table, and one down for each plane.
    public void Scroll(int rows, int across, int planes, int down)
    {
        if (rows != 0)
        {
            Write(ScrollTable);
            rom.Instruction(0x45F8, across);
            Copy(2 * rows * planes);
        }
        Register(0x4000); Register(0x10);
        rom.Instruction(0x45F8, down);
        Copy(2 * planes);
    }

    // Entries of the scroll table that hold equal values follow each other, so a span of them goes out from a register. A
    // list of spans ends at a zero word; each holds minus twice its entries and the word of each plane. An entry takes 8
    // clocks for plane A alone and 12 for both, and a span 38 or 42.
    public static int SpanClocks(int spans, int entries, int planes) => 150 + (34 + 4 * planes) * spans + (4 + 4 * planes) * entries;

    public void Spans(int address, int planes, int lines)
    {
        int step = planes == 2 ? 2 : 4 * lines;
        Write(ScrollTable);
        Register(AutoIncrement(step));
        rom.Instruction(0x49F8, address);
        rom.Reference(0x4EB9, "$spans");
        Register(AutoIncrement(2));
    }

    public void SpanRoutine(int entries, int planes)
    {
        for (int i = 0; i < entries; i++) rom.Word(planes == 2 ? 0x2081 : 0x3081); // MOVE D1,(A0)
        rom.Label("$spans");
        rom.Word(0x301C); // MOVE.W (A4)+,D0
        var done = rom.Branch(0x6700);
        rom.Word(planes == 2 ? 0x221C : 0x321C); // MOVE (A4)+,D1
        rom.Instruction(0x4EFB, 0xF8); // JMP $spans(PC,D0.W)
        rom.Label(done);
        rom.Word(0x4E75);
    }

    public void Drain(int address, int plane)
    {
        rom.Instruction(0x49F8, address);
        var drain = rom.Here();
        rom.Word(0x301C);
        var empty = rom.Branch(0x6700);
        rom.Word(0x3280);
        Register(plane >> 14);
        rom.Word(0x309C);
        rom.Branch(0x6000, drain);
        rom.Label(empty);
    }
}
