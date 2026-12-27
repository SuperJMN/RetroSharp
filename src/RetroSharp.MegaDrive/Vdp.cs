namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk.CompilerModel;

// H32, 224 lines. Tile zero is blank. Plane A starts at
// C000, the window at D000, B stays blank at E000, the sprite attribute table starts at F000 and scroll at FC00.
internal sealed partial class Vdp(Cartridge rom, VdpArt? art)
{
    private bool waits;
    private const int Loaded = Cartridge.Fault + 1;
    private const int Shadow = Loaded + 1;
    private int Entries => art?.Entries ?? 0;
    private bool Display => Entries != 0 || art?.Strip != null || Window != null;
    private bool applies;
    private int Target => Shadow + Entries * 8;
    private int Pending => Target + 2;
    private int Y => Pending + 2;
    private int Phase => Y + 2;
    private int Restart => Phase + 2;
    private int AfterScroll => art?.Strip == null ? Target : Restart + 1;
    internal int FirstFree => !Display ? Loaded : Window == null ? AfterScroll : QueueEnd + 2;

    private void Ports()
    {
        rom.Instruction(0x41F9, 0xC0); rom.Word(0); // LEA $C00000,A0
        rom.Instruction(0x43E8, 4); // LEA 4(A0),A1
    }

    private void Register(int command) => rom.Instruction(0x32BC, command); // MOVE.W #cmd,(A1)

    private void Write(int address)
    {
        Register(0x4000 | (address & 0x3FFF));
        Register(address >> 14);
    }

    internal void Boot()
    {
        if (!Display) return;
        Ports();
        rom.Word(0x3011); // clear control latch
        int[] registers = [0x04, 0x04, 0x30, 0x34, 7, 0x78, 0, 0, 0, 0, 255, 0, 0, 0x3F, 0, 2, 0, 0, 0];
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
        for (int i = 0; i < Entries; i++)
        {
            rom.Instruction(0x21C0, Shadow + i * 8); // Y, size and link
            rom.Instruction(0x21C0, Shadow + i * 8 + 4);
            rom.Instruction(0x11FC, i + 1 == Entries ? 0 : i + 1);
            rom.Word(Shadow + i * 8 + 3);
        }
        if (art?.Strip != null)
        {
            ResetScroll();
            rom.Reference(0x4EB9, "$seed");
        }
        if (Window != null) BootWindow(Window);
        Register(0x8144); // display on, mode 5
    }

    internal void ResetScroll()
    {
        rom.Instruction(0x11F8, Loaded); rom.Word(Restart);
        rom.Instruction(0x42B8, Target); // target and pending
        rom.Instruction(0x42B8, Y); // Y and source phase
    }

    internal void Position() => rom.Instruction(0x31C0, Target);

    internal void Apply()
    {
        applies = true;
        rom.Reference(0x4EB9, "$apply");
    }

    internal void Wait()
    {
        waits = true;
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

    private void Copy(int bytes)
    {
        rom.Instruction(0x303C, bytes / 2 - 1);
        var copy = rom.Here();
        rom.Word(0x309A); // MOVE.W (A2)+,(A0)
        rom.Dbcc(0x51C8, copy);
    }

    internal void Routines()
    {
        if (!waits && art?.Strip == null && Window == null) return;
        rom.Begin(Sdk.CompilerModel.BuildReportOwners.Runtime);
        if (art?.Strip is { } strip)
        {
            rom.Label("$rows");
            rom.Data(strip.Map);
            rom.Label("$seed");
            Write(0xC000);
            for (int row = 0; row <= strip.Bottom; row += strip.Rows)
            {
                rom.Reference(0x45F9, "$rows");
                Copy(64 * Math.Min(strip.Rows, strip.Bottom + 1 - row));
            }
            if (!waits && !applies && Window == null)
            {
                // With no frame boundary the boot is the only publication.
                Write(32);
                rom.Reference(0x45F9, "$patterns");
                Copy(art.Tiles.Length);
                Palette();
                rom.Word(0x4E75);
                Patterns();
                return;
            }
            rom.Word(0x4E75);
        }
        if (applies)
        {
            rom.Label("$apply");
            rom.Instruction(0x31F8, Target); rom.Word(Pending);
            if (waits) rom.Word(0x4E75);
        }
        rom.Label("$publish");
        Ports();
        if (Window != null) PrepareWindow(Window);
        // Only the program's wait delimits a step. Upload slices and reseeding can span extra blanks.
        rom.Mark(BuildReportMark.FrameWaitEntry);
        if (Display) Edge();
        else CounterEdge();
        rom.Mark(BuildReportMark.FrameWaitEnd);
        if (!Display)
        {
            rom.Word(0x4E75);
            return;
        }

        void CounterEdge()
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

        if (art?.Strip != null)
        {
            rom.Instruction(0x4A38, Restart);
            rom.JumpUnless(0x6600, "$ready");
            // A restart replaces the whole visible plane. Keep the display
            // off until a fresh blank so the new origin never shows old rows.
            Register(0x8104);
            rom.Reference(0x4EB9, "$seed");
            rom.Instruction(0x4238, Restart);
            CounterEdge();
            Register(0x8144);
            rom.Label("$ready");
        }
        rom.Instruction(0x4A38, Loaded);
        rom.JumpUnless(0x6700, "$resident");
        rom.Reference(0x45F9, "$patterns");
        // 37 full NTSC blank lines, about 18,000 clocks. At 22 clocks per
        // word even a full 1 KiB slice leaves over 6,000 clocks free.
        const int slice = 1024;
        int remaining = slice;
        for (int i = 0; i < art!.Tiles.Length; i += slice)
        {
            if (i != 0) Edge();
            Write(32 + i);
            int bytes = Math.Min(slice, art.Tiles.Length - i);
            Copy(bytes);
            remaining = slice - bytes;
        }

        // Publish the palette and complete SAT in the same blank. A full
        // window queue reserves a fresh blank after the pattern upload.
        if (Window != null || remaining < art.Colors.Length + Entries * 8 + (art.Strip == null ? 0 : 64)) Edge();
        Palette();
        rom.Instruction(0x11FC, 1); rom.Word(Loaded);
        rom.Label("$resident");
        if (Entries != 0)
        {
            Write(0xF000);
            rom.Instruction(0x45F8, Shadow);
            Copy(Entries * 8);
        }
        if (art.Strip != null) Scroll(art.Strip);
        if (Window != null) DrainWindow();
        for (int i = 0; i < Entries; i++) rom.Instruction(0x4278, Shadow + 8 * i);
        rom.Word(0x4E75);
        Patterns();

        void Palette()
        {
            Register(0xC000); Register(0);
            rom.Reference(0x45F9, "$colors");
            Copy(art!.Colors.Length);
        }

        void Patterns()
        {
            rom.Label("$patterns");
            rom.Data(art!.Tiles);
            rom.Label("$colors");
            rom.Data(art.Colors);
            foreach (var (table, label) in tables)
            {
                rom.Label(label);
                foreach (int cell in table) rom.Word(cell);
            }
        }
    }

    // A word delta takes the short way across wrap. Walk at most one
    // tile per application, retaining the source phase across word wrap.
    private void Scroll(VdpStrip strip)
    {
        int period = strip.Rows * 8;
        rom.Instruction(0x3038, Pending);
        rom.Instruction(0x9078, Y); // SUB.W Y,D0
        rom.Instruction(0x0C40, strip.Step);
        var checkLower = rom.Branch(0x6F00); // BLE
        rom.Word(0x7000 | strip.Step);
        rom.Label(checkLower);
        rom.Instruction(0x0C40, -strip.Step);
        var bounded = rom.Branch(0x6C00); // BGE
        rom.Word(0x7000 | (byte)-strip.Step);
        rom.Label(bounded);
        rom.Instruction(0x3238, Phase);
        rom.Word(0xD240); // ADD.W D0,D1
        var nonnegative = rom.Branch(0x6A00); // BPL
        rom.Instruction(0x0641, period);
        rom.Label(nonnegative);
        Wrap();
        rom.Instruction(0x31C1, Phase);
        rom.Instruction(0x3238, Y);
        rom.Word(0xD240);
        rom.Instruction(0x31C1, Pending); // consume this step
        rom.Instruction(0xB378, Y); // EOR.W D1,Y: bit 3 changes exactly on a crossing
        rom.Instruction(0x0838, 3); rom.Word(Y + 1);
        rom.JumpUnless(0x6600, "$scroll");

        rom.Word(0x4A40);
        rom.JumpUnless(0x6A00, "$top"); // down brings in the bottom row, up the new top
        rom.Word(0x3001);
        rom.Instruction(0x3238, Phase);
        rom.Instruction(0x0640, strip.Bottom * 8);
        rom.Instruction(0x0641, strip.Bottom * 8 % period);
        Wrap();

        rom.Reference(0x4EF9, "$row");
        rom.Label("$top");
        rom.Word(0x3001);
        rom.Instruction(0x3238, Phase);
        rom.Label("$row");
        rom.Instruction(0x0240, 0xF8);
        rom.Word(0xE748); // LSL.W #3,D0: plane byte offset
        rom.Instruction(0x0040, 0x4000);
        rom.Word(0x3280);
        Register(3); // VRAM C000 + offset
        rom.Instruction(0x0241, -8);
        rom.Word(0xE749);
        rom.Reference(0x45F9, "$rows");
        rom.Word(0xD4C1); // ADDA.W D1,A2
        Copy(64);
        rom.Label("$scroll");
        rom.Instruction(0x31F8, Pending); rom.Word(Y);
        Register(0x4000); Register(0x10);
        rom.Instruction(0x30B8, Y); // plane A scroll

        void Wrap()
        {
            rom.Instruction(0x0C41, period);
            var wrapped = rom.Branch(0x6500); // BCS
            rom.Instruction(0x0441, period);
            rom.Label(wrapped);
        }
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

    internal void Draw(VdpDraw draw, M68kOperands operands, Func<string, int> address)
    {
        rom.Instruction(0x41F8, Shadow + draw.First * 8);
        if (draw.Counter is { } counter)
        {
            rom.Word(0x7000);
            rom.Instruction(0x1038, address(counter));
            rom.Instruction(0x0440, draw.Start);
            rom.Instruction(0xC0FC, draw.Stride * 8);
            rom.Word(0xD0C0); // ADDA.W D0,A0
        }

        // Replace any earlier pose at this site before publication.
        for (int i = 0; i < draw.Stride; i++) rom.Instruction(0x4268, i * 8);
        var done = rom.NewLabel("drawn");
        operands.Word(3, 0);
        rom.Instruction(0x0C40, draw.Frames);
        rom.JumpUnless(0x6500, done);
        rom.Instruction(0xC0FC, draw.TilesPerFrame);
        Flip(4, 0x0800);
        if (draw.VerticalFlip) Flip(5, 0x1000);
        rom.Word(0x3240); // keep frame tile + flips in A1
        for (int i = 0; i < draw.Pieces.Count; i++)
        {
            var p = draw.Pieces[i];
            var next = rom.NewLabel("clipped");
            int at = 8 * i;
            Axis(1, 4, p.X, p.MirroredX, p.Columns * 8, 256, at + 6);
            Axis(2, draw.VerticalFlip ? 5 : 0, p.Y, p.MirroredY, p.Rows * 8, 224, at);
            rom.Instruction(0x117C, (p.Columns - 1) << 2 | (p.Rows - 1)); rom.Word(at + 2);
            rom.Word(0x3009);
            rom.Instruction(0x0640, p.Tile);
            rom.Instruction(0x3140, at + 4);
            rom.Label(next);

            void Axis(int slot, int flip, int offset, int mirror, int extent, int limit, int dest)
            {
                operands.Word(slot, 0);
                if (flip != 0 && offset != mirror)
                {
                    operands.Byte(flip, 1);
                    rom.Word(0x4A01);
                    var unmirrored = rom.Branch(0x6700);
                    rom.Instruction(0x0640, mirror - offset);
                    rom.Label(unmirrored);
                }
                // Compare in the full word before narrowing to VDP coordinates.
                rom.Instruction(0x0640, offset + extent - 1);
                rom.Instruction(0x0C40, limit + extent - 1);
                rom.JumpUnless(0x6500, next);
                rom.Instruction(0x0640, 129 - extent);
                rom.Instruction(0x3140, dest);
            }
        }
        rom.Label(done);

        void Flip(int slot, int mask)
        {
            operands.Byte(slot, 1);
            rom.Word(0x4A01);
            var unchanged = rom.Branch(0x6700);
            rom.Instruction(0x0040, mask);
            rom.Label(unchanged);
        }
    }
}
