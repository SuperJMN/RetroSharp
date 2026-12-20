using RetroSharp.Core;

namespace RetroSharp.NES;

/// <summary>
/// Emits the fixed-resident machine runtime every NES program boots through: the reset entry, the
/// boot palette and nametable uploads, the render start, and on MMC3 the mapper bootstrap, the
/// bank-select helpers, the IRQ handler and the reset trampoline in the fixed trailer.
/// </summary>
internal static class NesFixedRuntimeEmitter
{
    internal const string FixedRuntimeEntryLabel = "fixed_runtime_entry";
    internal const string Mmc3ResetLabel = "mmc3_reset";
    internal const string Mmc3IrqHandlerLabel = "mmc3_irq_handler";
    internal const string Mmc3SelectR6Label = "mmc3_select_r6";
    internal const string Mmc3SelectR7Label = "mmc3_select_r7";
    internal const string PaletteLabel = "palette";
    internal const string NameTableLabel = "nametable";

    /// <summary>Where the MMC3 boot-only R7 bank holds the palette the boot code uploads.</summary>
    internal const ushort Mmc3BootPaletteAddress = 0xA000;

    /// <summary>Where the MMC3 boot-only R7 bank holds the nametables the boot code uploads.</summary>
    internal const ushort Mmc3BootNameTableAddress = 0xA020;

    /// <summary>
    /// The reset entry up to the program's initialization: CPU and PPU reset, two vblank waits with
    /// the RAM clear between them, the palette and nametable uploads, and on MMC3 the pinned R7 data bank and then interrupts
    /// enabled: by then the mapper's IRQ is off (<see cref="EmitMmc3ResetTrampoline"/>) and so are
    /// the APU's, which no write raises again: the audio library compiles its streams with the APU interrupts off.
    /// </summary>
    /// <param name="paletteCopies">Where the boot also copies the palette it uploads: a screen effect's base (#2395), the palette shadow of vblank_palette_write (#4825) and vblank_palette_read (#4952).</param>
    /// <param name="prgRamClearStartPage">High byte of the first volatile PRG-RAM page to zero at boot ($60 or $68), or 0 when unused.</param>
    /// <param name="prgRamClearPages">Number of 256-byte volatile PRG-RAM pages to zero at boot (32 without Save, 24 with Save, 0 when unused).</param>
    internal static void EmitBoot(
        PrgBuilder builder,
        bool isMmc3,
        int nameTableUploadByteCount,
        IReadOnlyList<ushort>? paletteCopies = null,
        byte prgRamClearStartPage = 0,
        int prgRamClearPages = 0)
    {
        builder.Label(FixedRuntimeEntryLabel);
        builder.Emit(0x78);                         // SEI
        builder.Emit(0xD8);                         // CLD
        builder.Emit(0xA2, 0x40);                   // LDX #$40
        builder.Emit(0x8E, 0x17, 0x40);             // STX $4017
        builder.Emit(0xA2, 0xFF);                   // LDX #$FF
        builder.Emit(0x9A);                         // TXS
        builder.Emit(0xE8);                         // INX
        builder.Emit(0x8E, 0x00, 0x20);             // STX $2000
        builder.Emit(0x8E, 0x01, 0x20);             // STX $2001
        builder.Emit(0x8E, 0x10, 0x40);             // STX $4010

        EmitWaitVBlank(builder, "vblank1");
        if (prgRamClearPages > 0)
        {
            EmitClearPrgRam(builder, prgRamClearStartPage, prgRamClearPages);
        }

        EmitClearRam(builder);
        EmitWaitVBlank(builder, "vblank2");
        EmitPaletteUpload(builder, isMmc3 ? Mmc3BootPaletteAddress : null, paletteCopies ?? []);
        EmitNameTableUpload(builder, nameTableUploadByteCount, isMmc3 ? Mmc3BootNameTableAddress : null);
        if (isMmc3)
        {
            EmitMmc3RegisterWrite(builder, register: 7, value: NesCartridgeLayout.PinnedR7Bank);
            builder.StoreAAbsolute(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow);
            builder.Emit(0x58);                     // CLI
        }
    }

    /// <summary>
    /// Zeroes the volatile cartridge PRG-RAM partition (<c>$6000-$7FFF</c> without Save, <c>$6800-$7FFF</c> beside
    /// battery-backed Save) before <see cref="EmitClearRam"/> zeroes internal RAM (including the zero-page pointer at
    /// <c>$E8/$E9</c>). Leaves <c>X = 0</c> for <see cref="EmitClearRam"/>.
    /// </summary>
    private static void EmitClearPrgRam(PrgBuilder builder, byte startPage, int pageCount)
    {
        var loop = builder.CreateLabel("boot_clear_prg_ram");
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
        builder.LoadAImmediate(startPage);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        builder.LoadXImmediate(pageCount);
        builder.LoadYImmediate(0);
        builder.LoadAImmediate(0);
        builder.Label(loop);
        builder.StoreAIndirectY(NesRuntimeMemoryLayout.Runtime.IndexScratch);
        builder.IncrementY();
        builder.BranchRelative(0xD0, loop); // BNE
        builder.IncrementZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        builder.DecrementX();
        builder.BranchRelative(0xD0, loop); // BNE
    }

    /// <summary>
    /// Zeroes the console's 2 KB of RAM, <c>$0000-$07FF</c>, before anything else reads or writes it: a NES's RAM holds
    /// whatever it powers on with, and every runtime state and every variable of the program starts at zero, as a C
    /// runtime's startup zeroes its static storage (#3270). X is 0 here, from the reset's <c>INX</c>, and nothing has
    /// been pushed yet. About 11,300 CPU cycles, which the boot's second wait for a vertical blank absorbs.
    /// </summary>
    private static void EmitClearRam(PrgBuilder builder)
    {
        var loop = builder.CreateLabel("boot_clear_ram");
        builder.LoadAImmediate(0);
        builder.Label(loop);
        builder.StoreAZeroPageX(0x00);
        for (var page = 1; page < 8; page++)
        {
            builder.StoreAAbsoluteX(checked((ushort)(page << 8)));
        }

        builder.IncrementX();
        builder.BranchRelative(0xD0, loop); // BNE
    }

    /// <summary>
    /// Starts rendering at a fresh vblank edge. Boot uploads and initialization take a
    /// data-dependent share of a frame, so the first frame's PPU work stays in vblank. The first
    /// frame shows what the first frame boundary will: the camera's scroll as initialization
    /// captured it when the boundaries write that scroll, otherwise the world from its origin.
    /// </summary>
    internal static void EmitRenderStart(PrgBuilder builder, bool writesShownScroll, NesScrollSplit? split, byte ppuControlBase, string label = "vblank_render_start", bool showsPicture = true)
    {
        builder.Emit(0x2C, 0x02, 0x20);             // BIT $2002 (clear a stale vblank flag)
        EmitWaitVBlank(builder, label);
        if (writesShownScroll)
        {
            EmitWriteShownScroll(builder, split);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(0x2005);
            builder.StoreAAbsolute(0x2005);
            builder.LoadAImmediate(ppuControlBase);
            builder.StoreAAbsolute(0x2000);
            if (split is not null)
            {
                // The control the split's interrupt writes back, with the cleared RAM's scroll 0, until the program
                // first writes its camera's (#1226).
                builder.StoreAAbsolute(NesRuntimeMemoryLayout.ScrollSplit.Control);
            }
        }

        if (!showsPicture)
        {
            return; // a follow camera turns rendering on once it is on its target (#2370)
        }

        NesScrollSplit.EmitRenderingOnMaskToA(builder, split);
        builder.StoreAAbsolute(0x2001);
    }

    /// <summary>
    /// The scroll at the first name table's corner, (0, 0), with <paramref name="ppuControlBase"/>: in a program no frame
    /// wait writes the scroll of, after PPU address writes moved it. Clobbers A.
    /// </summary>
    internal static void EmitCornerScroll(PrgBuilder builder, byte ppuControlBase)
    {
        builder.LoadAAbsolute(0x2002);
        builder.LoadAImmediate(ppuControlBase);
        builder.StoreAAbsolute(0x2000);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2005);
        builder.StoreAAbsolute(0x2005);
    }

    /// <summary>PPUCTRL and the two PPUSCROLL writes from the scroll the last camera capture kept.</summary>
    internal static void EmitWriteShownScroll(PrgBuilder builder, NesScrollSplit? split, bool frameWrite = false)
    {
        builder.LoadAAbsolute(0x2002);              // reset PPU scroll latch
        Write(NesRuntimeMemoryLayout.VBlankScroll.Control, 0x2000, NesRuntimeMemoryLayout.ScrollSplit.Control);
        Write(NesRuntimeMemoryLayout.VBlankScroll.X, 0x2005, NesRuntimeMemoryLayout.ScrollSplit.ScrollX);
        Write(NesRuntimeMemoryLayout.VBlankScroll.Y, 0x2005, NesRuntimeMemoryLayout.ScrollSplit.ScrollY);
        split?.EmitArm(builder, keepsScroll: true, frameWrite);

        void Write(ushort shown, ushort register, ushort kept)
        {
            builder.LoadAAbsolute(shown);
            builder.StoreAAbsolute(register);
            if (split is not null)
            {
                builder.StoreAAbsolute(kept);
            }
        }
    }

    /// <param name="prgRamProtectInit">
    /// Value written to MMC3 <c>$A001</c> at bootstrap: <c>null</c> when the cartridge has no PRG-RAM, <c>$00</c>
    /// (disabled) for Save-only cartridges, or <c>$80</c> (enabled and writable) when volatile work storage lives in
    /// PRG-RAM (#4234).
    /// </param>
    internal static void EmitMmc3ResetTrampoline(PrgBuilder builder, ushort address, byte? prgRamProtectInit)
    {
        builder.PadToAddress(address);
        builder.Label(Mmc3ResetLabel);
        builder.Enter(Mmc3ResetLabel); // named by a hardware vector
        builder.Emit(0x78);                         // SEI
        builder.Emit(0xD8);                         // CLD
        EmitMmc3Bootstrap(builder, prgRamProtectInit);
        builder.JumpAbsolute(FixedRuntimeEntryLabel);
    }

    internal static void EmitMmc3BankHelpers(PrgBuilder builder)
    {
        EmitMmc3BankHelper(builder, Mmc3SelectR6Label, register: 6, NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
        EmitMmc3BankHelper(builder, Mmc3SelectR7Label, register: 7, NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow);
    }

    /// <summary>
    /// The mapper's IRQ, the one source left on: a program that splits the picture (<paramref name="split"/>, #1226)
    /// takes its one interrupt a frame there; any other acknowledges it and returns. Its stores leave the bank-select
    /// latch alone, so the handler stays bank-neutral.
    /// </summary>
    internal static void EmitMmc3IrqHandler(PrgBuilder builder, NesScrollSplit? split)
    {
        builder.Label(Mmc3IrqHandlerLabel);
        builder.Enter(Mmc3IrqHandlerLabel); // named by a hardware vector
        if (split is not null)
        {
            split.EmitInterruptHandler(builder);
            return;
        }

        builder.StoreAAbsolute(0xE000);              // Acknowledge and disable the mapper IRQ.
        builder.Emit(0x40);                          // RTI
    }

    private static void EmitMmc3Bootstrap(PrgBuilder builder, byte? prgRamProtectInit)
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0xE000);             // Disable and acknowledge mapper IRQs.
        if (prgRamProtectInit is { } protect)
        {
            if (protect != 0)
            {
                builder.LoadAImmediate(protect);
            }

            builder.StoreAAbsolute(NesBatteryRam.ProtectRegister);
        }

        EmitMmc3RegisterWrite(builder, register: 0, value: 0); // CHR pages 0-1.
        EmitMmc3RegisterWrite(builder, register: 1, value: 2); // CHR pages 2-3.
        EmitMmc3RegisterWrite(builder, register: 2, value: 4);
        EmitMmc3RegisterWrite(builder, register: 3, value: 5);
        EmitMmc3RegisterWrite(builder, register: 4, value: 6);
        EmitMmc3RegisterWrite(builder, register: 5, value: 7);

        EmitMmc3RegisterWrite(builder, register: 6, value: 0);
        EmitMmc3RegisterWrite(builder, register: 7, value: 2);
    }

    /// <summary>
    /// Bit 7 of every MMC3 bank-select write: the background's four 1 KiB windows (R2-R5) at $0000 and the sprites' two
    /// 2 KiB windows (R0-R1) at $1000, as a mapper-0 image's CHR halves are laid out too. With the background at $0000
    /// PPU address line A12 rises once a line, at the sprites' fetches near dot 260, which an MMC3 counter that follows
    /// A12 and one that counts each line at its horizontal blank, such as FCEUmm's, clock alike (#4087). Bit 6 stays
    /// clear, pinning MMC3 PRG mode 0.
    /// </summary>
    internal const byte Mmc3ChrInversion = 0x80;

    private static void EmitMmc3RegisterWrite(PrgBuilder builder, byte register, byte value)
    {
        builder.LoadAImmediate((byte)(register | Mmc3ChrInversion));
        builder.StoreAAbsolute(0x8000);
        builder.LoadAImmediate(value);
        builder.StoreAAbsolute(0x8001);
    }

    private static void EmitMmc3BankHelper(PrgBuilder builder, string label, byte register, ushort shadowAddress)
    {
        builder.Label(label);
        builder.PushA();
        builder.LoadAImmediate((byte)(register | Mmc3ChrInversion));
        builder.StoreAAbsolute(0x8000);
        builder.PullA();
        builder.StoreAAbsolute(shadowAddress);
        builder.StoreAAbsolute(0x8001);
        builder.Return();
    }

    private static void EmitWaitVBlank(PrgBuilder builder, string label)
    {
        builder.Label(label);
        builder.Emit(0x2C, 0x02, 0x20);             // BIT $2002
        builder.BranchRelative(0x10, label);        // BPL label
    }

    private static void EmitPaletteUpload(PrgBuilder builder, ushort? externalAddress, IReadOnlyList<ushort> copies)
    {
        builder.Emit(0xAD, 0x02, 0x20);             // LDA $2002
        builder.Emit(0xA9, 0x3F);                   // LDA #$3F
        builder.Emit(0x8D, 0x06, 0x20);             // STA $2006
        builder.Emit(0xA9, 0x00);                   // LDA #$00
        builder.Emit(0x8D, 0x06, 0x20);             // STA $2006
        builder.Emit(0xA2, 0x00);                   // LDX #$00
        builder.Label("palette_loop");
        if (externalAddress is { } paletteAddress)
        {
            builder.LoadAAbsoluteX(paletteAddress);
        }
        else
        {
            builder.LdaAbsoluteX(PaletteLabel);
        }
        builder.Emit(0x8D, 0x07, 0x20);             // STA $2007
        foreach (var copy in copies)
        {
            builder.StoreAAbsoluteX(copy);
        }

        builder.Emit(0xE8);                         // INX
        builder.Emit(0xE0, 0x20);                   // CPX #$20
        builder.BranchRelative(0xD0, "palette_loop"); // BNE palette_loop
    }

    private static void EmitNameTableUpload(PrgBuilder builder, int byteCount, ushort? externalAddress, string loopLabel = "nametable_loop")
    {
        builder.Emit(0xAD, 0x02, 0x20);             // LDA $2002
        builder.Emit(0xA9, 0x20);                   // LDA #$20
        builder.Emit(0x8D, 0x06, 0x20);             // STA $2006
        builder.Emit(0xA9, 0x00);                   // LDA #$00
        builder.Emit(0x8D, 0x06, 0x20);             // STA $2006

        if (byteCount % 256 != 0)
        {
            throw new InternalCompilerError("NES nametable upload size must be page-aligned.");
        }

        // Two bytes per iteration keep the 2 KiB upload well inside one frame whatever the
        // data alignment, so the render-start wait costs cycles rather than a whole frame.
        for (var page = 0; page < byteCount / 256; page++)
        {
            builder.Emit(0xA2, 0x00);               // LDX #$00
            var label = $"{loopLabel}_{page}";
            builder.Label(label);
            for (var offset = 0; offset < 2; offset++)
            {
                if (externalAddress is { } nameTableAddress)
                {
                    builder.LoadAAbsoluteX(checked((ushort)(nameTableAddress + page * 256 + offset)));
                }
                else
                {
                    builder.LdaAbsoluteX(NameTableLabel, page * 256 + offset);
                }
                builder.Emit(0x8D, 0x07, 0x20);     // STA $2007
            }
            builder.Emit(0xE8);                     // INX
            builder.Emit(0xE8);                     // INX
            builder.BranchRelative(0xD0, label);    // BNE label
        }
    }
}
