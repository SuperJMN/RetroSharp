namespace RetroSharp.MegaDrive;

// H32, 224 lines. Tile zero is blank. Plane A/B share an empty map at
// C000, the sprite attribute table starts at F000 and scroll at FC00.
internal sealed class Vdp(Cartridge rom, VdpArt? art)
{
    private bool waits;
    private const int Loaded = Cartridge.Fault + 1;
    private const int Shadow = Loaded + 1;
    private int Entries => art?.Entries ?? 0;
    // Eight 32-pixel pieces always fit. Larger tables track the hardware's
    // two independent scanline limits in the high and low bytes of a word.
    private bool BudgetLines => Entries > 8;
    private const int Lines = 224 + 2 * 32;
    private int Counters => Shadow + Entries * 8;
    internal int FirstFree => Entries == 0 ? Loaded : Counters + (BudgetLines ? Lines * 2 : 0);

    private void ClearCounters()
    {
        if (!BudgetLines) return;
        rom.Instruction(0x45F8, Counters);
        rom.Instruction(0x303C, Lines / 2 - 1);
        rom.Word(0x429A); // CLR.L (A2)+
        rom.Instruction(0x51C8, -4);
    }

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
        if (Entries == 0) return;
        Ports();
        rom.Word(0x3011); // clear control latch
        int[] registers = [0x04, 0x04, 0x30, 0x38, 6, 0x78, 0, 0, 0, 0, 255, 0, 0, 0x3F, 0, 2, 0, 0, 0];
        for (int i = 0; i < registers.Length; i++) Register(0x8000 | i << 8 | registers[i]);
        Write(0);
        rom.Word(0x7000); // MOVEQ #0,D0
        rom.Instruction(0x323C, 32767);
        rom.Word(0x3080); // clear VRAM with the display disabled
        rom.Instruction(0x51C9, -4); // DBRA D1
        Register(0xC000); Register(0); // black backdrop
        rom.Word(0x3080);
        rom.Instruction(0x11C0, Loaded);
        for (int i = 0; i < Entries; i++)
        {
            rom.Instruction(0x21C0, Shadow + i * 8); // Y, size and link
            rom.Instruction(0x21C0, Shadow + i * 8 + 4);
            rom.Instruction(0x11FC, i + 1 == Entries ? 0 : i + 1);
            rom.Word(Shadow + i * 8 + 3);
        }
        ClearCounters();
        Register(0x8144); // display on, mode 5
    }

    internal void Wait()
    {
        waits = true;
        rom.Reference(0x4EB9, "$publish");
    }

    // Poll a fresh rising edge, even if the caller arrives late in VBlank.
    private void Edge()
    {
        foreach (int branch in new[] { 0x66F8, 0x67F8 })
        {
            rom.Word(0x3011); // MOVE.W (A1),D0
            rom.Instruction(0x0800, 3); // BTST #3,D0
            rom.Word(branch);
        }
    }

    private void Copy(int bytes)
    {
        rom.Instruction(0x303C, bytes / 2 - 1);
        rom.Word(0x309A); // MOVE.W (A2)+,(A0)
        rom.Instruction(0x51C8, -4);
    }

    internal void Routines()
    {
        if (!waits) return;
        rom.Begin(Sdk.CompilerModel.BuildReportOwners.Runtime);
        rom.Label("$publish");
        Ports();
        if (Entries == 0)
        {
            // With display disabled the blank flag can stay set. The V
            // counter still reaches line 224 once per NTSC frame.
            foreach (int branch in new[] { 0x67F6, 0x66F6 })
            {
                rom.Instruction(0x1028, 8); // MOVE.B 8(A0),D0
                rom.Instruction(0x0C00, 224);
                rom.Word(branch);
            }
            rom.Word(0x4E75);
            return;
        }

        Edge();
        rom.Instruction(0x4A38, Loaded);
        rom.Word(0x6706);
        rom.Reference(0x4EF9, "$resident");
        rom.Reference(0x45F9, "$patterns");
        // 38 NTSC blank lines, about 18,500 clocks. At 22 clocks per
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

        // Publish the palette and complete SAT in the same blank.
        if (remaining < art.Colors.Length + Entries * 8) Edge();
        Register(0xC000); Register(0);
        rom.Reference(0x45F9, "$colors");
        Copy(art.Colors.Length);
        rom.Instruction(0x11FC, 1); rom.Word(Loaded);
        rom.Label("$resident");
        Write(0xF000);
        rom.Instruction(0x45F8, Shadow);
        Copy(Entries * 8);
        for (int i = 0; i < Entries; i++) rom.Instruction(0x4278, Shadow + 8 * i);
        ClearCounters();
        rom.Word(0x4E75);
        rom.Label("$patterns");
        rom.Data(art!.Tiles);
        rom.Label("$colors");
        rom.Data(art.Colors);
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
            rom.Word(0x6604); // high = released
            rom.Instruction(0x0000, 1 << bit);
        }
    }

    internal void Draw(VdpDraw draw, Action<int, int> load, Func<string, int> address)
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

        // The last execution of a site before publication replaces the
        // earlier pose, including its reservation on the old scanlines.
        if (BudgetLines) ChargeLines(draw, undo: true);
        else for (int i = 0; i < draw.Stride; i++) rom.Instruction(0x4268, i * 8);
        var done = rom.NewLabel("drawn");
        load(3, 0);
        rom.Instruction(0x0C40, draw.Frames);
        rom.Word(0x6506);
        rom.Reference(0x4EF9, done);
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
                load(slot, 0);
                if (flip != 0 && offset != mirror)
                {
                    load(flip, 1);
                    rom.Word(0x4A01);
                    rom.Word(0x6704);
                    rom.Instruction(0x0640, mirror - offset);
                }
                // Compare in the full word before narrowing to VDP coordinates.
                rom.Instruction(0x0640, offset + extent - 1);
                rom.Instruction(0x0C40, limit + extent - 1);
                rom.Word(0x6506);
                rom.Reference(0x4EF9, next);
                rom.Instruction(0x0640, 129 - extent);
                rom.Instruction(0x3140, dest);
            }
        }
        if (BudgetLines)
        {
            rom.Word(0x7000);
            rom.Word(0x3440); // A2 is nonzero if any line overflowed
            ChargeLines(draw, undo: false);
            rom.Word(0x300A);
            rom.Word(0x6606);
            rom.Reference(0x4EF9, done);
            ChargeLines(draw, undo: true);
        }
        rom.Label(done);

        void Flip(int slot, int mask)
        {
            load(slot, 1);
            rom.Word(0x4A01);
            rom.Word(0x6704);
            rom.Instruction(0x0040, mask);
        }
    }

    // Reserve all visible pieces together. On overflow undo the entire
    // reservation so a smaller draw later on the same line can still fit.
    private void ChargeLines(VdpDraw draw, bool undo)
    {
        int slots = undo ? draw.Stride : draw.Pieces.Count;
        for (int i = 0; i < slots; i++)
        {
            var next = rom.NewLabel("hidden");
            rom.Instruction(0x3028, 8 * i); // MOVE.W Y(A0),D0
            rom.Word(0x6606);
            rom.Reference(0x4EF9, next);
            if (undo) rom.Instruction(0x4268, 8 * i);
            rom.Instruction(0x0440, 128 - 32); // one guard band above the raster
            rom.Word(0xD040); // index words
            rom.Instruction(0x43F8, Counters);
            rom.Word(0xD2C0); // ADDA.W D0,A1
            if (undo)
            {
                // A different arm can own these entries. Read its width
                // and height from the SAT size byte (wwhh).
                rom.Instruction(0x1228, 8 * i + 2);
                rom.Word(0x3001);
                rom.Word(0xE448); // LSR.W #2,D0
                rom.Instruction(0x0240, 3);
                rom.Instruction(0x0640, 257); // one sprite + width in cells
                rom.Instruction(0x0241, 3);
                rom.Word(0xE749); // LSL.W #3,D1
                rom.Word(0x5E41); // ADDQ.W #7,D1
                rom.Word(0x9159); // SUB.W D0,(A1)+
                rom.Instruction(0x51C9, -4);
            }
            else
            {
                var piece = draw.Pieces[i];
                rom.Word(0x7200 | (piece.Rows * 8 - 1));
                rom.Instruction(0x0651, 256 + piece.Columns); // ADDI.W #cost,(A1)
                rom.Word(0x3019);
                rom.Instruction(0x0C40, 17 << 8);
                rom.Word(0x6406);
                rom.Instruction(0x0C00, 33);
                rom.Word(0x6502);
                rom.Word(0x3440); // MOVEA.W D0,A2
                rom.Instruction(0x51C9, -22);
            }
            rom.Label(next);
        }
    }
}
