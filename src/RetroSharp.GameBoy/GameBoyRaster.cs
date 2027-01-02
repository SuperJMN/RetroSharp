namespace RetroSharp.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// What the background shows down the screen: a list of entries, each a scroll and an LCDC, the first from the top of the
/// screen and each other from a scanline on. A library composes the list of a frame before its vertical blank
/// (<see cref="IGameBoyHardwarePrimitives.EmitStartRaster"/>), one list for everything that changes the background in the
/// middle of the screen, and the frame wait publishes it there in place of the scroll shadow. Two interrupts show a list
/// of more than one entry, and a list of one enables none:
/// <list type="bullet">
/// <item>the vertical blank's writes the first entry again, so a frame whose wait comes late shows whole the last list
/// published;</item>
/// <item>STAT's, where LY reaches LYC, the line above an entry's first: it waits for that line's horizontal blank, writes
/// the entry and leaves LYC at the next one's.</item>
/// </list>
/// The list being composed is never the one on the screen. The handlers sit in the cartridge's first 256 bytes, which hold
/// nothing else, and push AF and HL.
/// </summary>
internal sealed class GameBoyRaster(GbBuilder builder, int entries, byte lcdc)
{
    private const byte Lcdc = 0x40;
    private const byte Stat = 0x41;
    private const byte ScrollY = 0x42;
    private const byte ScrollX = 0x43;
    private const byte Lyc = 0x45;
    private const byte InterruptFlags = 0x0F;
    private const byte InterruptEnable = 0xFF;

    // STAT bit 6: the interrupt's LYC source.
    private const byte StatLycSource = 0x40;

    // IE while a list of more than one entry shows: the vertical blank's interrupt and STAT's.
    private const byte Interrupts = 0x03;

    // An entry: the line above the next one's first, or NoEntry after the last; SCX; SCY; LCDC.
    private const int EntryBytes = 4;
    private const byte NoEntry = 0xFF;

    private const string StartLabel = "raster_start";
    private const string SplitLabel = "raster_split";
    private const string WriteLabel = "raster_write";
    private const string PublishLabel = "raster_publish";

    private const int VBlankVector = 0x0040;
    private const int StatVector = 0x0048;

    // Past the five interrupt vectors, the last of which, the joypad's, is at $0060.
    private const int Handlers = 0x0068;

    // The vertical blank's handler from its interrupt to its return, and the publication with its call.
    private const long HandlerTCycles = 20 + 16 + 32 + 16 + 4 + 8 + EntryTCycles + 20 + 24 + 16;
    private const long EntryTCycles = EntryBytes * 20;

    /// <summary>The T-cycles of the vertical blank that publishing a list of up to <paramref name="entries"/> takes.</summary>
    internal static long PublicationTCycles(int entries) =>
        entries == 1
            ? 3 * (16 + 12)
            : 24 + 12 + 8 + 16 + 4 + 16 + EntryTCycles + 4 + 12 + 8 + 12 + 20 + 16 + HandlerTCycles;

    /// <summary>The RAM of a list of up to <paramref name="entries"/>.</summary>
    internal static int Bytes(int entries)
    {
        var fields = new RamBlockFields(Block.Name);
        _ = new Block(fields, entries);
        return fields.Bytes;
    }

    /// <summary>LCDC while a program's picture shows its first tile map.</summary>
    internal static byte ShownLcdc(GameBoyVideoProgram program) =>
        (byte)((program.UsesSplitVideoTileRegions ? 0x87 : 0x97) // signed background tiles at $8800, or the sprites' at $8000
            | (program.BackgroundImage.WindowRows != 0 ? GameBoySdkOperationLowerer.WindowLcdc : 0));

    private Block? ram;

    internal bool IsUsed => entries != 0;

    internal byte FirstMapLcdc => lcdc;

    // Whether a list may have an entry that a scanline starts.
    private bool Splits => entries > 1;

    private Block Ram => ram.Required();

    internal void Reserve(IZ80FamilyRamAllocator allocator)
    {
        if (!IsUsed)
        {
            return;
        }

        var fields = new RamBlockFields(Block.Name);
        ram = new Block(fields, entries);
        // One page holds both lists, so the low byte of an address is enough.
        var alignment = 1;
        while (alignment < fields.Bytes)
        {
            alignment *= 2;
        }

        fields.Place(allocator.Allocate(Block.Name, fields.Bytes, alignment, symbols: fields.Symbols).Start);
    }

    /// <summary>The boot: STAT's interrupt comes where LY reaches LYC, and the CPU takes the interrupts a list enables.</summary>
    internal void EmitBoot()
    {
        if (Splits)
        {
            builder.LoadAImmediate(StatLycSource);
            builder.StoreHighRamA(Stat);
            builder.Emit(0xFB); // EI
        }
    }

    /// <summary>No interrupt while the LCD is off. Clobbers A.</summary>
    internal void EmitStop()
    {
        if (Splits)
        {
            builder.XorA();
            builder.StoreHighRamA(InterruptEnable);
        }
    }

    internal void EmitStartCall() => builder.JumpAbsolute(0xCD, StartLabel);

    internal void EmitSplitCall() => builder.JumpAbsolute(0xCD, SplitLabel);

    internal void EmitWriteCall() => builder.JumpAbsolute(0xCD, WriteLabel);

    /// <summary>The list composed last, from the vertical blank or with the LCD off, which its LCDC turns on.</summary>
    internal void EmitPublish()
    {
        if (Splits)
        {
            builder.JumpAbsolute(0xCD, PublishLabel);
            return;
        }

        foreach (var (offset, register) in new[] { (1, ScrollX), (2, ScrollY), (3, Lcdc) })
        {
            builder.LoadA((ushort)(Ram.Lists + offset));
            builder.StoreHighRamA(register);
        }
    }

    internal void EmitRoutines()
    {
        if (!IsUsed)
        {
            return;
        }

        // raster_start: the next entry is the first of the list that is not on the screen. Changes A and HL.
        builder.Label(StartLabel);
        builder.LoadHl(Ram.Lists);
        if (Splits)
        {
            var hidden = builder.CreateLabel("raster_start_hidden");
            builder.LoadA(Ram.Shown);
            builder.Emit(0xBD); // CP L
            builder.JumpRelative(0x20, hidden); // JR NZ
            builder.Emit(0x2E, (byte)(Ram.Lists + (entries * EntryBytes))); // LD L,n
            builder.Label(hidden);
            builder.LoadAFromL();
            builder.StoreA(Ram.Staged);
        }

        builder.LoadAFromL();
        builder.StoreA(Ram.Tail);
        builder.Emit(0xC9); // RET

        // raster_write: an entry with SCX = B, SCY = C and LCDC = E. Changes A and HL.
        builder.Label(WriteLabel);
        builder.LoadHl(Ram.Tail);
        builder.Emit(0x6E); // LD L,(HL)
        builder.Emit(0x36, NoEntry); // LD (HL),n
        builder.Emit(0x2C, 0x70); // INC L; LD (HL),B
        builder.Emit(0x2C, 0x71); // INC L; LD (HL),C
        builder.Emit(0x2C, 0x73); // INC L; LD (HL),E
        builder.Emit(0x2C); // INC L
        builder.LoadAFromL();
        builder.StoreA(Ram.Tail);
        builder.Emit(0xC9); // RET
        if (!Splits)
        {
            return;
        }

        // raster_split: the entry written next starts under line A. LYC 0 matches on line 153, in the vertical blank, where
        // the handler would hold the last writes to video memory until the picture is being drawn: an entry that would
        // start on line 1 starts on line 2. Changes A and HL.
        var late = builder.CreateLabel("raster_split_line");
        builder.Label(SplitLabel);
        builder.OrAFromA();
        builder.JumpRelative(0x20, late); // JR NZ
        builder.Emit(0x3C); // INC A
        builder.Label(late);
        builder.LoadHl(Ram.Tail);
        builder.Emit(0x6E); // LD L,(HL)
        builder.Emit(0x2D, 0x2D, 0x2D, 0x2D); // DEC L four times: the entry before it
        builder.StoreHlA();
        builder.Emit(0xC9); // RET

        // raster_publish: the composed list is the one on the screen from its first entry on, and its interrupts come only
        // if it has another. A request left from before would write an entry at once. Changes A and HL.
        var single = builder.CreateLabel("raster_publish_single");
        builder.Label(PublishLabel);
        builder.LoadHl(Ram.Staged);
        builder.LoadAFromHl();
        builder.StoreA(Ram.Shown);
        builder.LoadLFromA();
        builder.XorA();
        builder.StoreHighRamA(InterruptFlags);
        builder.LoadAFromHlIncrement();
        builder.StoreHighRamA(Lyc);
        builder.Emit(0x3C); // INC A
        builder.JumpRelative(0x28, single); // JR Z, with A 0
        builder.LoadAImmediate(Interrupts);
        builder.Label(single);
        builder.StoreHighRamA(InterruptEnable);
        foreach (var register in new[] { ScrollX, ScrollY, Lcdc })
        {
            builder.LoadAFromHlIncrement();
            builder.StoreHighRamA(register);
        }

        builder.LoadAFromL();
        builder.StoreA(Ram.Next);
        builder.Emit(0xC9); // RET
    }

    /// <summary>The two vectors and their handlers, in the cartridge's first bank.</summary>
    internal void WriteHandlers(byte[] rom)
    {
        if (!Splits)
        {
            return;
        }

        byte[] write =
        [
            0x2A, 0xE0, ScrollX, // LD A,(HL+); LDH (SCX),A
            0x2A, 0xE0, ScrollY, // LD A,(HL+); LDH (SCY),A
            0x2A, 0xE0, Lcdc,    // LD A,(HL+); LDH (LCDC),A
            0x7D,                // LD A,L
            0xEA, (byte)Ram.Next, (byte)(Ram.Next >> 8), // LD (the next entry),A
            0xE1, 0xF1, 0xD9,    // POP HL; POP AF; RETI
        ];

        var handler = Handlers;
        Write(VBlankVector, [.. Entry(Ram.Shown), .. write]);
        Write(StatVector,
        [
            .. Entry(Ram.Next),
            0xF0, Stat, 0xE6, 0x03, 0x20, 0xFA, // LDH A,(STAT); AND 3; JR NZ: until the line's horizontal blank
            .. write,
        ]);

        // HL = the entry at the address, past its line, which LYC takes.
        static byte[] Entry(ushort address) =>
        [
            0xF5, 0xE5,                                 // PUSH AF; PUSH HL
            0xFA, (byte)address, (byte)(address >> 8),  // LD A,(address)
            0x6F, 0x26, (byte)(address >> 8),           // LD L,A; LD H,n
            0x2A, 0xE0, Lyc,                            // LD A,(HL+); LDH (LYC),A
        ];

        void Write(int vector, byte[] code)
        {
            rom[vector] = 0xC3; // JP
            rom[vector + 1] = (byte)handler;
            rom[vector + 2] = (byte)(handler >> 8);
            code.CopyTo(rom, handler);
            handler += code.Length;
        }
    }

    private sealed class Block(RamBlockFields ram, int entries) : RamBlock(ram), IRamBlock
    {
        public static string Name => "raster";

        /// <summary>The list on the screen and the one being composed, or the only one where no scanline starts an entry.</summary>
        internal RamField Lists { get; } = ram.Field(entries * EntryBytes * (entries > 1 ? 2 : 1), "raster");

        /// <summary>The low bytes of the list on the screen, of the one composed last, and of the entry the next interrupt writes.</summary>
        internal RamField Shown { get; } = ram.Field(1, "raster", used: entries > 1);

        internal RamField Staged { get; } = ram.Field(1, used: entries > 1);

        internal RamField Next { get; } = ram.Field(1, used: entries > 1);

        /// <summary>Where the next entry of the list being composed goes.</summary>
        internal RamField Tail { get; } = ram.Field(1);
    }
}
