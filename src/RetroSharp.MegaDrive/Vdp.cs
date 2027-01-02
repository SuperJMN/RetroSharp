namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Language.Frontend;

// H32, 224 lines. Tile zero is blank. The same addresses drive register setup and transfers.
public sealed partial class Vdp
{
    public const int AnimatedPatterns = 4;
    public const int PlaneA = 0xC000, Window = 0xD000, PlaneB = 0xE000, Sat = 0xF000, ScrollTable = 0xFC00;
    public const int PatternCount = PlaneA / 32;
    public const int Loaded = Cartridge.Fault + 1;
    public const int Shadow = Loaded + 1;
    private readonly MegaDriveMachineExtension? extension;
    private readonly Cartridge rom;
    public bool HasWait { get; }
    private bool publish;
    private readonly int palette, cells;
    private int entries;
    private byte[] tiles = [], colors = [];
    private bool Display => tiles.Length != 0;
    internal int FirstFree { get; private set; } = Loaded;
    public Cartridge Rom => rom;
    public Action<RuntimeRoutine> EmitRuntime { get; internal set; } = null!;
    public int TransientSprites { get; set; }
    public bool QueuesCells { get; set; }
    public bool WidePlane { get; set; }
    public bool HoldDisplay { get; set; }
    public bool PollCounter { get; set; }
    // NTSC H32, 37 full lines. The cell loop takes 58 clocks per command.
    private const int BlankClocks = 18000, Margin = 850, PaletteClocks = 1500;
    public static int CellClocks(int count) => 60 + 60 * count;
    private static int SpriteClocks(int count) => count == 0 ? 0 : 100 + count * 4 * 22;
    public int ExtraClocks { get; set; }

    /// <summary>The clocks a blank leaves beside a sprite table of some entries and the palette.</summary>
    private static int ClocksBeside(int sprites) => BlankClocks - Margin - PaletteClocks - SpriteClocks(sprites);

    /// <summary>The clocks that every program's blank leaves, however many sprites it has.</summary>
    public static int SpareClocks => ClocksBeside(MegaDriveRomCompiler.Capabilities.SpriteCount);

    /// <summary>The cells the blank has room for beside what the program reserved so far.</summary>
    public int SpareCells => (ClocksBeside(entries) - ExtraClocks - CellClocks(0)) / 60;

    internal Vdp(Cartridge rom, IFrontendProgram program, SharedBodyPlan bodies, MegaDriveMachineExtension? extension)
    {
        this.rom = rom;
        this.extension = extension;
        var index = program.ProgramIndex;
        bool Emits(TargetIntrinsicOperation operation) => TargetIntrinsicResolver.EmitsStatement(index.Main!.Block,
            index.Functions, bodies, program.ResourceDeclarations, program.TargetIntrinsics, operation);
        HasWait = Emits(TargetIntrinsicOperation.WaitVBlank);
        bool writes = Emits(TargetIntrinsicOperation.QueueCellWrite);
        bool paints = Emits(TargetIntrinsicOperation.WritePalette);
        if (Emits(TargetIntrinsicOperation.SetSpriteEntry)) entries = MegaDriveRomCompiler.Capabilities.SpriteCount;
        extension?.Configure(program, bodies, this);
        writes |= QueuesCells;
        if (!Display && (entries != 0 || paints || writes)) Builtins();
        if (paints) palette = Reserve(colors.Length);
        if (writes) cells = Reserve(4 * Capacity + 4);
    }

    public void Patterns(byte[] patterns, byte[] cram, int sprites)
    {
        tiles = patterns;
        colors = cram;
        entries = Math.Max(entries, sprites);
        FirstFree = Shadow + entries * 8;
    }

    private int Reserve(int bytes)
    {
        int address = (FirstFree + 1) & ~1;
        FirstFree = address + bytes;
        return address;
    }

    public void Reserve(RamBlockFields block) => block.Place(checked((ushort)Reserve(block.Bytes)));

    public void Ports()
    {
        rom.Instruction(0x41F9, 0xC0); rom.Word(0); // LEA $C00000,A0
        rom.Instruction(0x43E8, 4); // LEA 4(A0),A1
    }

    public void Register(int command) => rom.Instruction(0x32BC, command); // MOVE.W #cmd,(A1)

    public static int WriteCommand(int address) => 0x4000 | (address & 0x3FFF);

    public void Write(int address)
    {
        Register(WriteCommand(address));
        Register(address >> 14);
    }

    private const int White = 0x0EEE;

    public static byte[] DefaultColors()
    {
        var colors = new byte[128];
        colors[0] = White >> 8;
        colors[1] = White & 255;
        return colors;
    }

    internal void Boot()
    {
        Ports();
        rom.Word(0x3011); // clear control latch
        if (!Display)
        {
            Register(0x8104);
            Register(0x8700);
            Register(0xC000); Register(0);
            rom.Instruction(0x30BC, White);
            return;
        }
        int[] registers = [0x04, 0x04, PlaneA >> 10, Window >> 10, PlaneB >> 13, Sat >> 9, 0, 0, 0, 0, 255, 0, 0, ScrollTable >> 10, 0, 2, WidePlane ? 1 : 0, 0, 0];
        for (int i = 0; i < registers.Length; i++) Register(0x8000 | i << 8 | registers[i]);
        Write(0);
        rom.Word(0x7000); // MOVEQ #0,D0
        Clear(32768);
        Register(0xC000); Register(0);
        Clear(64);
        Register(0x4000); Register(0x10);
        Clear(40); // VSRAM has no guaranteed power-on values.
        void Clear(int words)
        {
            rom.Instruction(0x323C, words - 1);
            var clear = rom.Here();
            rom.Word(0x3080);
            rom.Dbcc(0x51C9, clear);
        }
        rom.Instruction(0x11C0, Loaded);
        for (int i = 0; i < entries; i++)
        {
            rom.Instruction(0x21C0, Shadow + i * 8); // Y, size and link
            rom.Instruction(0x21C0, Shadow + i * 8 + 4);
            rom.Instruction(0x11FC, i + 1 == entries ? 0 : i + 1);
            rom.Word(Shadow + i * 8 + 3);
        }
        ResetWrites(() => rom.Reference(0x45F9, "$colors"));
        extension?.Initialize();
        if (!HoldDisplay) Register(0x8144);
    }

    public bool HasPaletteWrites => palette != 0;

    public void ResetWrites(Action loadColors)
    {
        if (cells != 0) rom.Instruction(0x4278, cells);
        if (HasPaletteWrites) StagePalette(loadColors);
    }

    // Load A2 with the desired ROM row, then replace the writable image for the next blank.
    public void StagePalette(Action loadColors)
    {
        loadColors();
        rom.Instruction(0x47F8, palette);
        rom.Instruction(0x303C, colors.Length / 2 - 1);
        var copy = rom.Here();
        rom.Word(0x36DA); // MOVE.W (A2)+,(A3)+
        rom.Dbcc(0x51C8, copy);
    }

    public void Publish()
    {
        publish = true;
        rom.Reference(0x4EB9, "$publish");
    }

    // Poll a fresh rising edge, even if the caller arrives late in VBlank.
    private void Edge()
    {
        foreach (int branch in new[] { 0x6600, 0x6700 })
        {
            var poll = rom.Here();
            rom.Word(0x3011); // MOVE.W (A1),D0
            rom.Instruction(0x0800, 3); // BTST #3,D0
            rom.Branch(branch, poll);
        }
    }

    public void Copy(int bytes)
    {
        // Count complete eight-byte records when possible. A full sprite
        // table then saves 192 loop branches in a crowded blank.
        int words = bytes % 8 == 0 ? 4 : 1;
        rom.Instruction(0x303C, bytes / (2 * words) - 1);
        CopyWords(words);
    }

    public void Copy(RamField lastWord)
    {
        rom.Instruction(0x3038, lastWord);
        CopyWords(1);
    }

    private void CopyWords(int words)
    {
        var copy = rom.Here();
        for (int i = 0; i < words; i++) rom.Word(0x309A); // MOVE.W (A2)+,(A0)
        rom.Dbcc(0x51C8, copy);
    }

    public void CounterEdge()
    {
        // With display disabled the blank flag can stay set. The V
        // counter still reaches line 224 once per NTSC frame.
        foreach (int branch in new[] { 0x6700, 0x6600 })
        {
            var poll = rom.Here();
            rom.Instruction(0x1028, 8); // MOVE.B 8(A0),D0
            rom.Instruction(0x0C00, 224);
            rom.Branch(branch, poll);
        }
    }

    internal void Routines(Func<string, int> address)
    {
        if (!publish && !Display) return;
        rom.Begin(BuildReportOwners.Runtime);
        if (cells != 0 && HasWait)
        {
            // Make room without consuming the caller's pending frame.
            rom.Label("$fullCells");
            Ports();
            FrameEdge();
            rom.Reference(0x4EF9, "$drainCells");
        }
        bool fallThrough = extension?.EmitRoutines(HasWait) == true;
        if (!publish && !fallThrough)
        {
            Data();
            return;
        }
        EmitPublication(address);
        Data();
    }

    private void EmitPublication(Func<string, int> address)
    {
        rom.Label("$publish");
        Ports();
        extension?.PrepareBlank(address);
        rom.Mark(BuildReportMark.FrameWaitEntry);
        FrameEdge();
        rom.Mark(BuildReportMark.FrameWaitEnd);
        if (!Display)
        {
            rom.Word(0x4E75);
            return;
        }

        extension?.EnterBlank();
        rom.Instruction(0x4A38, Loaded);
        rom.JumpUnless(0x6700, "$resident");
        rom.Reference(0x45F9, "$patterns");
        // 37 full NTSC blank lines, about 18,000 clocks. At 22 clocks per
        // word budgeted, even a full 1 KiB slice leaves over 6,000 clocks free.
        const int slice = 1024;
        int lastSlice = 0;
        for (int i = 0; i < tiles.Length; i += slice)
        {
            if (i != 0) FrameEdge();
            Write(32 + i);
            int bytes = Math.Min(slice, tiles.Length - i);
            Copy(bytes);
            lastSlice = bytes;
        }

        // A full raw queue can take a separate blank. The sprite table,
        // both edges, scroll, animation and window always publish together.
        int raw = cells == 0 ? 0 : CellClocks(Capacity);
        int publication = Margin + SpriteClocks(entries) + ExtraClocks;
        if (100 + 11 * lastSlice + PaletteClocks + publication + raw > BlankClocks) FrameEdge();
        if (palette == 0) Palette();
        rom.Instruction(0x11FC, 1); rom.Word(Loaded);
        rom.Label("$resident");
        if (palette != 0)
        {
            Register(0xC000); Register(0);
            rom.Instruction(0x45F8, palette);
            Copy(colors.Length);
        }
        if (entries != 0)
        {
            Write(Sat);
            rom.Instruction(0x45F8, Shadow);
            Copy(entries * 8);
        }
        if (!QueuesCells) extension?.FinishBlank();
        if (cells != 0)
        {
            if (publication + raw + PaletteClocks > BlankClocks)
            {
                // Charge only the raw cells actually queued. At boot the
                // palette was also uploaded even when it stays fixed later.
                int fits = Math.Max(0, (BlankClocks - publication - PaletteClocks - CellClocks(0)) / 60);
                rom.Instruction(0x0C78, fits * 4); rom.Word(cells);
                var share = rom.Branch(0x6300);
                FrameEdge();
                rom.Label(share);
            }
            rom.Reference(0x4EB9, "$drainCells");
        }
        // A board may still have pending text over its queued tiles.
        if (QueuesCells) extension?.FinishBlank();
        // Clear only after the last VDP transfer, never when merely
        // making room for the next raw cell during a pending frame.
        ClearSprites();
        rom.Word(0x4E75);
        if (cells != 0)
        {
            rom.Label("$drainCells");
            DrainCells();
            rom.Word(0x4E75);
        }
    }

    public void ClearSprites(bool all = false)
    {
        for (int i = 0; i < (all ? entries : TransientSprites); i++) rom.Instruction(0x4278, Shadow + 8 * i);
    }

    private void Data()
    {
        rom.Label("$patterns");
        rom.Data(tiles);
        rom.Label("$colors");
        rom.Data(colors);
        extension?.EmitData();
    }

    private void FrameEdge()
    {
        if (!Display || HoldDisplay || PollCounter) CounterEdge();
        else Edge();
    }

    public void Show()
    {
        Ports();
        CounterEdge();
        Register(0x8144);
    }

    public void Palette()
    {
        Register(0xC000); Register(0);
        rom.Reference(0x45F9, "$colors");
        Copy(colors.Length);
    }

    internal void ReadPad()
    {
        rom.Instruction(0x41F9, 0xA1); rom.Word(3); // port 1
        rom.Instruction(0x117C, 0x40); rom.Word(6); // TH output
        rom.Instruction(0x10BC, 0); // TH low
        rom.Word(0x4E71); rom.Word(0x4E71);
        rom.Word(0x1210); // MOVE.B (A0),D1
        rom.Instruction(0x10BC, 0x40); // TH high
        rom.Word(0x7000);
        Button(4, 0); Button(5, 3); // A, Start
        rom.Word(0x1210);
        Button(4, 1); // B
        Button(3, 4); Button(2, 5); Button(0, 6); Button(1, 7);

        void Button(int pin, int bit)
        {
            rom.Instruction(0x0801, pin);
            var released = rom.Branch(0x6600); // high = released
            rom.Instruction(0x0000, 1 << bit);
            rom.Label(released);
        }
    }
}
