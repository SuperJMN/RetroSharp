namespace RetroSharp.MasterSystem;

using System.Text;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Lays out a Master System ROM: reset, the frame interrupt and Pause vectors, boot with the display
/// off, the program, and the TMR SEGA header. A program that does not fit in 32 KiB is banked through
/// the Sega mapper.
/// </summary>
internal static class MasterSystemRomBuilder
{
    internal const int RomSize = 0x8000;
    internal const int BankSize = 0x4000;
    internal const int HeaderOffset = 0x7FF0;
    private const int HeaderLength = 0x10;

    internal const ushort FrameInterruptVector = 0x0038;
    internal const ushort PauseVector = 0x0066;

    internal const byte VdpData = 0xBE;
    internal const byte VdpControl = 0xBF;
    internal const byte PsgPort = 0x7F;
    private const string BootLabel = "boot";
    private const string IdleLabel = "idle";
    private const string ProgramStartLabel = "program_start";
    internal const string CopyToVdpLabel = "copy_to_vdp";
    private const string BuiltinTilesLabel = "builtin_tiles";
    private const string SpriteBackgroundTilesLabel = "sprite_background_tiles";
    internal const string NameTableLabel = "static_name_table";
    private const string CramLabel = "static_cram";
    internal const string SpriteTilesLabel = "sprite_tiles";
    private const string BackgroundPatternsLabel = "background_patterns";
    private const string SpritePalettePatternsLabel = "background_sprite_palette_patterns";
    private const string GlyphTilesLabel = "glyph_tiles";

    // ROM size in 16 KiB banks and the header code that states it.
    private static readonly IReadOnlyDictionary<int, byte> RomSizeCodes = new Dictionary<int, byte>
    {
        [2] = 0x0C,  // 32 KiB
        [4] = 0x0E,  // 64 KiB
        [8] = 0x0F,  // 128 KiB
        [16] = 0x00, // 256 KiB
        [32] = 0x01, // 512 KiB
    };

    // Mode 4, display off, name table at $3800, sprite attribute table at $3F00, sprite patterns at
    // $2000 (tiles 256-511, apart from the background tiles), backdrop color 0, no scroll, line
    // interrupts off.
    private static readonly byte[] BootRegisters = [0x04, 0x80, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0xFF];

    // The Game Gear's PSG stereo control.
    private const byte GameGearStereoPort = 0x06;
    private const int PsgChannels = 4;

    // Without a camera, the scroll registers put name table cell (0, 0) at the corner of the screen
    // the program sees: the top left on the Master System, the LCD window's from (48, 24) on the
    // Game Gear. A register 9 value scrolls the 224-line name table up, so the window's 24 lines down
    // take 224 - 24.
    internal static byte WindowScrollY(MasterSystemProfile profile) =>
        (byte)((MasterSystemVram.NameTableRows * 8 - profile.WindowY) % (MasterSystemVram.NameTableRows * 8));

    // Register 0 bit 5 blanks the leftmost 8 pixels, where a scrolling camera rewrites the name table
    // column that wraps around.
    private const byte BlankLeftColumn = 0x20;

    // Mode control 1's line interrupt enable: the VDP counts lines down from register 10 and interrupts past zero.
    private const byte LineInterrupts = 0x10;

    // Display on with the frame interrupt enabled.
    internal const byte DisplayOnRegister1 = 0xE0;
    internal const byte DisplayOffRegister1 = DisplayOnRegister1 & 0xBF;

    // RAM the boot clears: everything below the stack.
    private static readonly int ClearedRamLength = Layout.Stack.Start - Layout.Ram.Start;

    internal static byte[] Build(
        Z80FamilyLanguageProgram program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        MasterSystemRuntimeSetup setup,
        BlockSyntax main,
        Z80FamilyProgramCapacity capacity,
        out MasterSystemProgramEmission emission,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null,
        IReadOnlyList<ImportedRomTable>? importedRomTables = null)
    {
        var (profile, background, objectPatterns, _) = setup;
        var extensions = machineExtensions ?? MachineExtensionSet<MasterSystemMachineExtension>.Empty;
        var romDataAllocator = new Z80FamilyRomDataAllocator();
        var romDataContext = new MasterSystemRomDataContext(romDataAllocator);
        foreach (var extension in extensions.Extensions)
        {
            extension.CollectRomData(romDataContext);
        }

        var cellWrites = background.CellWrites
            ?? CellWriteUsage.FromIntrinsics(main, program.Functions, program.SharedBodyPlan, resourceDeclarations, program.TargetIntrinsics);
        var bankReadWork = BankReadWork.Find(program.Functions, program.TargetIntrinsics, resourceDeclarations, program.GeneratedRomTables, importedRomTables ?? []);

        // Data split across banks (bank-aligned blobs), worlds an activation copies from their
        // banks, cartridge-RAM saves, and large blob sets (such as multi-bank paged sprite sheets whose raw
        // tiles alone exceed the 32 KiB flat region and could overflow 16-bit flat addresses past 64 KiB) go
        // straight to the banked layout.
        var blobs = DataBlobs(background, objectPatterns, romDataAllocator.Blobs, bankReadWork).ToList();
        var savesProgress = Z80FamilyBatteryRam.IsCalledBy(program);
        var needsBanks = blobs.Any(blob => blob.BankAligned)
            || background.ActivatesMaps
            || savesProgress
            || blobs.Sum(blob => (long)blob.Length) >= capacity.UnbankedBytes(HeaderOffset);
        int? flatExcess = null;
        if (!needsBanks)
        {
            var flatBuilder = new SmsBuilder();
            EmitProgram(flatBuilder, program, resourceDeclarations, setup, savesProgress, main, cellWrites, MasterSystemDataPlacement.Fixed, capacity, extensions, romDataAllocator, bankReadWork, out var flat);
            var code = flatBuilder.Build();
            flatExcess = code.Length - capacity.UnbankedBytes(HeaderOffset);
            if (flatExcess <= 0)
            {
                emission = flat with { CodeMap = new MasterSystemCodeMap(flat.Labels, flatBuilder.OwnerRuns(), flatBuilder.CodeSegments(), FirstCodeBank: null) };
                return AssembleFlat(code, profile);
            }
        }

        // The program does not fit before the header: its data moves to data banks from bank 2,
        // and its code is banked through the Sega mapper after them.
        var bankedData = MasterSystemDataPlacement.InBanks(blobs);
        var bankedBuilder = new SmsBuilder(new MasterSystemSegaMapperBanking(bankedData.FirstCodeBank, profile.DisplayName));
        EmitProgram(
            bankedBuilder,
            program,
            resourceDeclarations,
            setup,
            savesProgress,
            main,
            cellWrites,
            bankedData,
            capacity,
            extensions,
            romDataAllocator,
            bankReadWork,
            out var placed);
        var banked = bankedBuilder.Build();
        var codeLayout = new MasterSystemCodeLayout(
            bankedBuilder.SegaMapper!.FixedPayloadLimit ?? HeaderOffset,
            capacity.SwitchableBankBytes(BankSize));
        var rom = AssembleBanked(banked, codeLayout, bankedData, profile);
        // Only a failed flat attempt can justify trying to return to 32 KiB.
        // In a smaller banked ROM the data banks still precede the code.
        int available = rom.Length / (2 * BankSize) - bankedData.FirstCodeBank;
        emission = placed with
        {
            CodeMap = new MasterSystemCodeMap(placed.Labels, bankedBuilder.OwnerRuns(), bankedBuilder.CodeSegments(), bankedData.FirstCodeBank)
            {
                Layout = codeLayout,
                BytesToSmallerRom = available > 0
                    ? banked.Length - codeLayout.FixedCodeBytes - available * codeLayout.CodeBankBytes
                    : flatExcess,
                BankCuts = bankedBuilder.Banking.BankCuts(),
            },
        };
        return rom;
    }

    // The read-only data that may move to switchable banks: the drawn name table, the sprite tiles,
    // the camera's world, the extensions' data, the named ROM tables.
    private static IEnumerable<MasterSystemDataBlob> DataBlobs(
        MasterSystemBackgroundImage background,
        IMasterSystemObjectPatterns objectPatterns,
        IReadOnlyList<Z80FamilyRomDataBlob> extensionBlobs,
        BankReadWork bankReadWork)
    {
        if (SpriteBackgroundTilesBlob(background) is { } spriteBackgroundTiles)
        {
            yield return spriteBackgroundTiles;
        }

        if (background.Uploads && NameTableBlob(background) is { } nameTable)
        {
            yield return nameTable;
        }

        if (background.Uploads && BackgroundPatternsBlob(background) is { } backgroundPatterns)
        {
            yield return backgroundPatterns;
        }

        if (background.Uploads && SpritePalettePatternsBlob(background) is { } spritePalettePatterns)
        {
            yield return spritePalettePatterns;
        }

        if (GlyphTilesBlob(background) is { } glyphTiles)
        {
            yield return glyphTiles;
        }

        if (ExtraSpriteBlob(background) is { } extraSprites)
        {
            yield return extraSprites;
        }

        if (background.Uploads && SpriteTilesBlob(objectPatterns) is { } spriteTiles)
        {
            yield return spriteTiles;
        }

        foreach (var blob in extensionBlobs)
        {
            yield return MasterSystemDataBlob.From(blob);
        }

        foreach (var blob in MasterSystemBankRead.DataBlobs(bankReadWork))
        {
            yield return blob;
        }
    }

    // Vectors, boot, Main and the shared bodies, then the helpers and data. With banks, Main and the bodies
    // move after the helpers and data so they alone continue into switchable code banks; boot and the helpers
    // stay in the fixed region with the data that is not in a data bank. Main and the bodies call only
    // fixed-region code but for a shared body, which a call enters through the mapper's helper there.
    private static void EmitProgram(
        SmsBuilder builder,
        Z80FamilyLanguageProgram program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        MasterSystemRuntimeSetup setup,
        bool savesProgress,
        BlockSyntax main,
        CellWriteUsage cellWrites,
        MasterSystemDataPlacement data,
        Z80FamilyProgramCapacity capacity,
        MachineExtensionSet<MasterSystemMachineExtension> extensions,
        Z80FamilyRomDataAllocator romDataAllocator,
        BankReadWork bankReadWork,
        out MasterSystemProgramEmission emission)
    {
        var (profile, background, objectPatterns, _) = setup;
        var ramAllocator = Z80FamilyRamAllocator.ForLayout(MasterSystemRuntimeCompiler.CoreStorage(profile).WithCapacity(capacity));
        foreach (var extension in extensions.Extensions)
        {
            extension.AllocateRam(ramAllocator.ForLibrary(extension.Id));
        }

        romDataAllocator.BindPlacementResolver(label =>
            builder.TryLabelAddress(label, out var address)
                ? (data.BankOf(label) ?? 0, address)
                : null);
        var runtime = new MasterSystemRuntimeCompiler(builder, program, resourceDeclarations, setup, savesProgress, data, cellWrites, main, capacity, extensions, ramAllocator, romDataAllocator, bankReadWork);
        data.DeclareBankedLabels(builder);

        runtime.CellWriteQueuePrimitives.SpritePaletteTiles = background.SpritePaletteTiles;
        builder.SegaMapper?.EnableBankedAddressing(
            HeaderOffset,
            capacity.SwitchableBankBytes(BankSize),
            capacity.HasSmallSwitchableBanks(BankSize) ? BankSize : null);

        builder.Emit(0xF3);       // DI
        builder.Emit(0xED, 0x56); // IM 1
        builder.Emit(0x31, (byte)Layout.InitialStackPointer, (byte)(Layout.InitialStackPointer >> 8)); // LD SP,nn
        builder.JumpAbsolute(BootLabel);

        builder.PadTo(FrameInterruptVector);
        builder.Emit(0xF5);             // PUSH AF
        if (runtime.VBlankScroll.HasSplits)
        {
            builder.Emit(0xE5);         // PUSH HL
            runtime.VBlankScroll.EmitInterrupt();
            builder.Emit(0xE1);         // POP HL
        }
        else
        {
            builder.Emit(0xDB, VdpControl); // IN A,($BF): acknowledges the frame interrupt
            builder.LoadAImmediate(1);
            builder.StoreA(Layout.Interrupts.FramePending);
        }

        builder.Emit(0xF1);             // POP AF
        builder.Emit(0xFB);             // EI
        builder.Emit(0xED, 0x4D);       // RETI

        builder.PadTo(PauseVector);
        builder.Emit(0xF5); // PUSH AF
        builder.LoadA(Layout.Interrupts.PauseCount);
        builder.Emit(0x3C); // INC A
        builder.StoreA(Layout.Interrupts.PauseCount);
        builder.Emit(0xF1);       // POP AF
        builder.Emit(0xED, 0x45); // RETN

        builder.Label(BootLabel);
        builder.SegaMapper?.EmitInitialization();
        EmitBoot(builder, profile, background, objectPatterns, runtime.BlanksLeftColumn, runtime.VBlankScroll.HasSplits, UploadsVideoImage(background, runtime), runtime.WritesSpriteEntries, data);
        runtime.PaletteWrites.EmitBootInitialization(UploadsVideoImage(background, runtime) ? CramLabel : null, background.Cram.Length);
        runtime.VBlankScroll.EmitBootInitialization();
        runtime.EmitExtensionBootCellInitialization();

        if (runtime.WritesSpriteEntries)
        {
            MasterSystemSpriteEntries.EmitHideShadowSprites(builder);
        }

        runtime.EmitExtensionBootStateInitialization();
        runtime.TileUploads.EmitDiscard();

        runtime.EmitExtensionStartupDisplayOff();

        // The display comes on once boot has written every VDP register and table, at the next vertical
        // blank (#3384): a write during the picture could show a partial frame. An extension may take over
        // startup activation or hold the boot display off until a later release or frame wait (#2370, #3384).
        if (!runtime.TryEmitExtensionStartupActivation())
        {
            EmitRegister(builder, 1, DisplayOffRegister1);
            var hold = runtime.TryEmitExtensionBootDisplayHold();
            if (hold == MasterSystemBootDisplayHold.None)
            {
                // Wait for the next vertical blank before turning the display on so fast boot uploads
                // never enable the screen mid-picture (#3384).
                builder.Emit(0xDB, VdpControl); // IN A,($BF): clear any frame flag left pending by boot uploads
                builder.XorA();
                builder.StoreA(Layout.Interrupts.FramePending);
                EmitAwaitFrameInterrupt(builder);
                builder.XorA();
                builder.StoreA(Layout.Interrupts.FramePending);
                EmitRegister(builder, 1, DisplayOnRegister1);
            }
            else if (hold == MasterSystemBootDisplayHold.DeferUntilFrameWait)
            {
                builder.Emit(0xDB, VdpControl); // IN A,($BF): clear any frame flag left pending by boot uploads
            }

            builder.Emit(0xFB); // EI
        }

        runtime.EmitExtensionBootEnd();

        if (builder.SegaMapper is not { } mapper)
        {
            EmitMain(builder, runtime, main);
            EmitSharedBodies(builder, runtime);
            EmitFixedData(builder, program, background, objectPatterns, runtime, data, romDataAllocator, bankReadWork);
            emission = Emission(builder, runtime, ramAllocator, extensions);
            return;
        }

        // Boot cleared RAM, so the flow bank is recorded now, and selected again after every boot
        // step that may have switched it: the program start moves into the first switchable bank
        // when the fixed region ends right at it.
        mapper.EmitSelectInitialFlowBank();
        builder.JumpAbsoluteIntoSelectedBank(0xC3, ProgramStartLabel);
        EmitFixedData(builder, program, background, objectPatterns, runtime, data, romDataAllocator, bankReadWork);
        mapper.EmitContinuationHelper();
        mapper.EmitFarJumpHelper();
        if (program.SharedBodyPlan.Bodies.Count != 0)
        {
            mapper.EmitSubroutineCallHelper();
        }

        builder.Label(ProgramStartLabel);
        if (capacity.MainStartsInSwitchableBank)
        {
            mapper.EndFixedRegionHere();
        }
        else
        {
            mapper.EnableFixedBankContinuationStub();
        }

        mapper.EnableProgramMainJumpFixups();
        EmitMain(builder, runtime, main);
        // A jump inside a shared body that crosses banks goes through a far transfer as one of Main's does: the far
        // jump records and maps its target's bank, and the body's return maps the caller's again whatever bank the body
        // ends in.
        EmitSharedBodies(builder, runtime);
        mapper.DisableProgramMainJumpFixups();
        mapper.DisableBankContinuationStubs();
        emission = Emission(builder, runtime, ramAllocator, extensions);
    }

    private static MasterSystemProgramEmission Emission(
        SmsBuilder builder,
        MasterSystemRuntimeCompiler runtime,
        Z80FamilyRamAllocator ramAllocator,
        MachineExtensionSet<MasterSystemMachineExtension> extensions) =>
        new(runtime.UserVariables, runtime.ArithmeticSequences, builder.Labels)
        {
            UserLocalBytes = runtime.Core.UserLocalBytes,
            UserStorageBytes = runtime.Core.UserStorageBytes,
            UserStorageRange = ramAllocator.RemainingStorage,
            LibraryRam = ramAllocator.ToReservedBlocks(_ => "RAM"),
            LibraryRamSymbols = [.. ramAllocator.Symbols()],
            LibraryRamAbiAddresses = [.. ramAllocator.AbiAddresses()],
            StorageOrigins = runtime.Core.StorageOrigins,
            CompilerStorage = runtime.CompilerStorage,
            BatteryRam = runtime.BatteryRam.Use,
            LibraryCapacityLimits = [.. extensions.Extensions.SelectMany(extension => extension.CapacityLimits)],
            LibraryCapacityNotes = [.. extensions.Extensions.SelectMany(extension => extension.CapacityNotes)],
        };

    /// <summary>
    /// The frame wait: waits until the frame interrupt has set FramePending, and returns with interrupts off, at the
    /// start of the vertical blank. EI takes effect after the following instruction, so EI;HALT cannot miss an
    /// interrupt that arrives between the check and the HALT. A caller that waits for an interrupt still to come
    /// clears FramePending first.
    /// </summary>
    internal static void EmitAwaitFrameInterrupt(SmsBuilder builder)
    {
        var wait = builder.CreateLabel("wait_frame");
        var ready = builder.CreateLabel("wait_frame_ready");
        builder.Label(wait);
        builder.Emit(0xF3); // DI
        builder.LoadA(Layout.Interrupts.FramePending);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x20, ready); // JR NZ
        builder.Emit(0xFB, 0x76); // EI; HALT
        builder.JumpRelative(0x18, wait); // JR
        builder.Label(ready);
    }

    private static void EmitMain(SmsBuilder builder, MasterSystemRuntimeCompiler runtime, BlockSyntax main)
    {
        builder.Unit = "Main";
        builder.BeginOwner(BuildReportOwners.Main);
        runtime.EmitExtensionStartupBeforeMain();
        runtime.Core.EmitMain(main);
        builder.Label(IdleLabel);
        builder.Emit(0x76); // HALT
        builder.JumpRelative(0x18, IdleLabel);
    }

    // The bodies of the functions the program shares, once each, after Main.
    private static void EmitSharedBodies(SmsBuilder builder, MasterSystemRuntimeCompiler runtime)
    {
        runtime.Core.EmitSubroutines();
        builder.BeginOwner(BuildReportOwners.Runtime);
        builder.Unit = "the program";
    }

    // The VDP copy routine, the boot image, the sprite routines and frames, and the generated tables
    // the core reads in place.
    private static void EmitFixedData(
        SmsBuilder builder,
        Z80FamilyLanguageProgram program,
        MasterSystemBackgroundImage background,
        IMasterSystemObjectPatterns objectPatterns,
        MasterSystemRuntimeCompiler runtime,
        MasterSystemDataPlacement data,
        Z80FamilyRomDataAllocator romDataAllocator,
        BankReadWork bankReadWork)
    {
        // A program writing raw entries alone publishes the whole table.
        runtime.EmitExtensionLeadingFixedRoutines();
        if (runtime.WritesSpriteEntries && !runtime.HasSpritePublisher)
        {
            MasterSystemSpriteEntries.EmitFullSpriteTableUploadRoutine(builder);
        }

        if (runtime.WritesSpriteEntries)
        {
            MasterSystemSpriteEntries.EmitRoutine(builder);
        }

        runtime.EmitCellWriteRoutines();
        runtime.EmitExtensionVideoRoutines();
        runtime.PaletteWrites.EmitRoutines();
        runtime.VBlankScroll.EmitRoutines();
        runtime.BatteryRam.EmitRoutines();
        MasterSystemBankRead.EmitRoutines(builder, bankReadWork, data);
        runtime.EmitExtensionFixedRoutinesAndData();

        runtime.TileUploads.EmitRoutines();

        if (UploadsVideoImage(background, runtime))
        {
            EmitVideoImageData(builder, background, objectPatterns, data);
        }

        foreach (var table in program.GeneratedRomTables.Values.OrderBy(table => table.Label, StringComparer.Ordinal))
        {
            if (table.IsBanked)
            {
                continue;
            }

            builder.Label(table.Label);
            builder.Emit(table.Data);
        }

        MasterSystemBankRead.EmitInlineIfUnbanked(builder, bankReadWork, data);

        foreach (var blob in romDataAllocator.Blobs)
        {
            if (!runtime.HasEmittedFixedExtensionBlob(blob.Label))
            {
                data.EmitIfFixed(builder, MasterSystemDataBlob.From(blob));
            }
        }
    }

    private static byte[] AssembleFlat(byte[] code, MasterSystemProfile profile)
    {
        var rom = new byte[RomSize];
        code.CopyTo(rom, 0);
        WriteHeader(rom, profile.Region, RomSizeCodes[RomSize / BankSize]);
        return rom;
    }

    // A banked program keeps its fixed region in banks 0 and 1 around the header, then its data
    // banks from bank 2, then its code banks, in a ROM rounded up to a size the header can state.
    private static byte[] AssembleBanked(byte[] code, MasterSystemCodeLayout layout, MasterSystemDataPlacement data, MasterSystemProfile profile)
    {
        // With its data in banks, a program's code may fit the fixed region; its first code bank
        // still exists, empty, so the flow bank boot records is a real one.
        var codeBanks = Math.Max(1, (code.Length - layout.FixedCodeBytes + layout.CodeBankBytes - 1) / layout.CodeBankBytes);
        var bankCount = data.FirstCodeBank + codeBanks;
        var romBanks = RomSizeCodes.Keys.Order().Where(banks => banks >= bankCount).Cast<int?>().FirstOrDefault()
            ?? throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Master System program needs {bankCount} banks of 16 KiB, but the ROM layout supports up to {RomSizeCodes.Keys.Max()}.");
        var rom = new byte[romBanks * BankSize];
        code.AsSpan(0, Math.Min(code.Length, layout.FixedCodeBytes)).CopyTo(rom);
        var bank = MasterSystemSegaMapperBanking.FirstSwitchableBank;
        foreach (var image in data.BankImages())
        {
            image.CopyTo(rom, bank++ * BankSize);
        }

        var codeBank = data.FirstCodeBank;
        for (var offset = layout.FixedCodeBytes; offset < code.Length; offset += layout.CodeBankBytes)
        {
            code.AsSpan(offset, Math.Min(layout.CodeBankBytes, code.Length - offset)).CopyTo(rom.AsSpan(codeBank++ * BankSize));
        }

        WriteHeader(rom, profile.Region, RomSizeCodes[romBanks]);
        return rom;
    }

    // The static image boot uploads: what the setup drew, or the built-in tiles and the colors a
    // program that writes the tilemap at run time shows.
    private static bool UploadsVideoImage(MasterSystemBackgroundImage background, MasterSystemRuntimeCompiler runtime) =>
        background.Uploads || runtime.CellWriteQueue.IsUsed || runtime.WritesSpriteEntries;

    // The PSG powers up with arbitrary tones and volumes: every channel's volume to 15, off.
    private static void EmitPsgSilence(SmsBuilder builder)
    {
        for (var channel = 0; channel < PsgChannels; channel++)
        {
            builder.LoadAImmediate(0x9F | (channel << 5));
            builder.Emit(0xD3, PsgPort); // OUT ($7F),A
        }
    }

    private static void EmitBoot(SmsBuilder builder, MasterSystemProfile profile, MasterSystemBackgroundImage background, IMasterSystemObjectPatterns objectPatterns, bool blankLeftColumn, bool lineInterrupts, bool uploadsVideoImage, bool uploadsBuiltinSpriteTiles, MasterSystemDataPlacement data)
    {
        // Reading the status resets the control port's two-byte latch, which may hold half a word
        // after a reset.
        builder.Emit(0xDB, VdpControl); // IN A,($BF)
        EmitPsgSilence(builder);
        if (profile.IsGameGear)
        {
            // Every PSG channel on both speakers.
            builder.LoadAImmediate(0xFF);
            builder.Emit(0xD3, GameGearStereoPort); // OUT ($06),A
        }

        for (var index = 0; index < BootRegisters.Length; index++)
        {
            var value = index switch
            {
                0 => (byte)(BootRegisters[0] | (blankLeftColumn ? BlankLeftColumn : 0) | (lineInterrupts ? LineInterrupts : 0)),
                8 => (byte)profile.WindowX,
                9 => WindowScrollY(profile),
                _ => BootRegisters[index],
            };
            EmitRegister(builder, index, value);
        }

        // VRAM: all 16 KiB to zero.
        EmitVramClear(builder, 0x0000, 0x4000);

        // CRAM: all 32 entries to white, the empty scene's backdrop, a byte each on the Master System and
        // two on the Game Gear. A program that uploads no video image shows only this backdrop. The unused
        // high bits of an entry are ignored, so $FF is white on both machines.
        EmitControlWord(builder, 0xC000);
        builder.Emit(0x06, (byte)(MasterSystemVram.CramEntries * profile.CramBytesPerColor)); // LD B,n
        var clearCram = builder.CreateLabel("boot_clear_cram");
        builder.Label(clearCram);
        builder.LoadAImmediate(0xFF);
        builder.Emit(0xD3, VdpData);
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, clearCram);

        // An empty sprite list: Y = $D0 ends it in 192-line mode.
        EmitVramAddress(builder, MasterSystemVram.SpriteAttributeTable);
        builder.LoadAImmediate(0xD0);
        builder.Emit(0xD3, VdpData);

        // RAM below the stack to zero, including the interrupt flags. LDIR copies BC bytes, so a
        // count of zero would sweep the whole address space.
        if (ClearedRamLength < 2)
        {
            throw new InternalCompilerError("Master System boot needs RAM below the stack to clear.");
        }

        var ramStart = Layout.Ram.Start;
        builder.LoadHl(ramStart);
        builder.Emit(0x11, (byte)(ramStart + 1), (byte)((ramStart + 1) >> 8)); // LD DE,nn
        builder.Emit(0x01, (byte)(ClearedRamLength - 1), (byte)((ClearedRamLength - 1) >> 8)); // LD BC,nn
        builder.Emit(0x36, 0x00);  // LD (HL),0
        builder.Emit(0xED, 0xB0);  // LDIR

        if (uploadsVideoImage)
        {
            EmitVideoImageUpload(builder, background, objectPatterns, uploadsBuiltinSpriteTiles, data);
        }
    }

    // The static setup's tiles, name table and colors, uploaded while the display is still off. A
    // name table or sprite tiles in a data bank are read through slot 2, which then gets the first
    // code bank back.
    private static void EmitVideoImageUpload(SmsBuilder builder, MasterSystemBackgroundImage background, IMasterSystemObjectPatterns objectPatterns, bool uploadsBuiltinSpriteTiles, MasterSystemDataPlacement data)
    {
        EmitVramAddress(builder, MasterSystemVram.BackgroundPatterns);
        EmitCopyToVdp(builder, BuiltinTilesLabel, MasterSystemBuiltinTiles.Patterns.Length);
        if (background.ShowsSpriteTiles)
        {
            // The sprite assets' tiles follow the built-in ones, numbered as NES draws them.
            data.EmitSelect(builder, SpriteBackgroundTilesLabel);
            EmitCopyToVdp(builder, SpriteBackgroundTilesLabel, background.SpriteTilePatterns.Length);
        }

        if (GlyphTilesBlob(background) is { } glyphTiles)
        {
            // The glyphs of the setup's prints, after the sprite assets' copies (#3232) or the built-in tiles (#3291).
            data.EmitSelect(builder, GlyphTilesLabel);
            EmitVramAddress(builder, (ushort)(MasterSystemVram.BackgroundPatterns + (background.GlyphFirstTile * MasterSystemVram.TileBytes)));
            EmitCopyToVdp(builder, GlyphTilesLabel, glyphTiles.Length);
        }

        if (background.Patterns.Length != 0)
        {
            // A Scene.Load world's patterns follow the built-in tiles in VRAM, and the glyphs when it has any (#3291).
            data.EmitSelect(builder, BackgroundPatternsLabel);
            EmitCopyToVdp(builder, BackgroundPatternsLabel, background.Patterns.Length);
        }

        if (background.SpritePalettePatterns.Length != 0)
        {
            // Its tiles that show in the sprite palette, which end at the 256th (#4157).
            data.EmitSelect(builder, SpritePalettePatternsLabel);
            EmitVramAddress(builder, (ushort)(MasterSystemVram.BackgroundPatterns + (background.SpritePaletteFirstTile * MasterSystemVram.TileBytes)));
            EmitCopyToVdp(builder, SpritePalettePatternsLabel, background.SpritePalettePatterns.Length);
        }

        EmitNameTableUpload(builder, background, data);

        if (objectPatterns.BootPatterns.Length != 0)
        {
            data.EmitSelect(builder, SpriteTilesLabel);
            EmitVramAddress(builder, MasterSystemVram.SpritePatterns);
            EmitCopyToVdp(builder, SpriteTilesLabel, objectPatterns.BootPatterns.Length);
        }
        else if (uploadsBuiltinSpriteTiles)
        {
            EmitVramAddress(builder, MasterSystemVram.SpritePatterns);
            EmitCopyToVdp(builder, BuiltinTilesLabel, MasterSystemBuiltinTiles.Patterns.Length);
        }

        if (background.ExtraSprites is { } extra)
        {
            data.EmitSelect(builder, extra.Label);
            EmitVramAddress(builder, (ushort)(MasterSystemVram.SpritePatterns + (extra.FirstTile * MasterSystemVram.TileBytes)));
            EmitCopyToVdp(builder, extra.Label, extra.Bytes.Length);
        }

        if (data.BankOf(BackgroundPatternsLabel) is not null
            || data.BankOf(SpritePalettePatternsLabel) is not null
            || data.BankOf(NameTableLabel) is not null
            || data.BankOf(SpriteTilesLabel) is not null
            || data.BankOf(SpriteBackgroundTilesLabel) is not null
            || data.BankOf(GlyphTilesLabel) is not null
            || background.ExtraSprites is { } upload && data.BankOf(upload.Label) is not null)
        {
            data.EmitSelectFirstCodeBank(builder);
        }

        EmitControlWord(builder, 0xC000);
        EmitCopyToVdp(builder, CramLabel, background.Cram.Length);
    }

    /// <summary>
    /// The rows the boot draws into the name table above row <paramref name="endRow"/>, over a name table of zeros,
    /// from a name table in a data bank through slot 2, which the caller maps back.
    /// </summary>
    internal static void EmitNameTableUpload(SmsBuilder builder, MasterSystemBackgroundImage background, MasterSystemDataPlacement data, int endRow = MasterSystemVram.NameTableRows)
    {
        if (background.NameTableRows is { } rows && rows.FirstRow < endRow)
        {
            data.EmitSelect(builder, NameTableLabel);
            EmitVramAddress(builder, (ushort)(MasterSystemVram.NameTable + (rows.FirstRow * NameTableRowBytes)));
            EmitCopyToVdp(builder, NameTableLabel, Math.Min(rows.Words.Length, (endRow - rows.FirstRow) * NameTableRowBytes));
        }
    }

    /// <summary>The bytes of one name table row.</summary>
    internal const int NameTableRowBytes = MasterSystemVram.NameTableColumns * 2;

    /// <summary>Whether the name table the boot uploads lies in a data bank.</summary>
    internal static bool NameTableIsBanked(MasterSystemBackgroundImage background, MasterSystemDataPlacement data) =>
        background.NameTableRows is not null && data.BankOf(NameTableLabel) is not null;

    // HL = source, BC = byte count; the VDP address is already set. A count of zero would copy
    // 64 KiB, so it is rejected here.
    private static void EmitCopyToVdp(SmsBuilder builder, string source, int length)
    {
        if (length is <= 0 or > 0xFFFF)
        {
            throw new InternalCompilerError($"Master System VDP copy of {length} bytes is out of range.");
        }

        builder.Emit(0x21); // LD HL,nn
        builder.EmitLabelLowByte(source);
        builder.EmitLabelHighByte(source);
        builder.Emit(0x01, (byte)length, (byte)(length >> 8)); // LD BC,nn
        builder.JumpAbsolute(0xCD, CopyToVdpLabel); // CALL nn
    }

    private static void EmitVideoImageData(SmsBuilder builder, MasterSystemBackgroundImage background, IMasterSystemObjectPatterns objectPatterns, MasterSystemDataPlacement data)
    {
        builder.Label(CopyToVdpLabel);
        builder.Emit(0x7E);           // LD A,(HL)
        builder.Emit(0xD3, VdpData);  // OUT ($BE),A
        builder.Emit(0x23);           // INC HL
        builder.Emit(0x0B);           // DEC BC
        builder.LoadAFromB();
        builder.OrAFromC();
        builder.JumpRelative(0x20, CopyToVdpLabel);
        builder.Emit(0xC9);           // RET

        builder.Label(BuiltinTilesLabel);
        builder.Emit(MasterSystemBuiltinTiles.Patterns);
        if (SpriteBackgroundTilesBlob(background) is { } spriteBackgroundTiles)
        {
            data.EmitIfFixed(builder, spriteBackgroundTiles);
        }

        if (BackgroundPatternsBlob(background) is { } backgroundPatterns)
        {
            data.EmitIfFixed(builder, backgroundPatterns);
        }

        if (SpritePalettePatternsBlob(background) is { } spritePalettePatterns)
        {
            data.EmitIfFixed(builder, spritePalettePatterns);
        }

        if (GlyphTilesBlob(background) is { } glyphTiles)
        {
            data.EmitIfFixed(builder, glyphTiles);
        }

        if (ExtraSpriteBlob(background) is { } extraSprites)
        {
            data.EmitIfFixed(builder, extraSprites);
        }

        if (NameTableBlob(background) is { } nameTable)
        {
            data.EmitIfFixed(builder, nameTable);
        }

        if (SpriteTilesBlob(objectPatterns) is { } spriteTiles)
        {
            data.EmitIfFixed(builder, spriteTiles);
        }

        builder.Label(CramLabel);
        builder.Emit(background.Cram);
    }

    // The sprite assets' tiles the background shows from tile 6 (ADR 0012), if it shows them.
    private static MasterSystemDataBlob? SpriteBackgroundTilesBlob(MasterSystemBackgroundImage background) =>
        background.ShowsSpriteTiles ? MasterSystemDataBlob.Of(SpriteBackgroundTilesLabel, background.SpriteTilePatterns) : null;

    // A Scene.Load world's background patterns, if any.
    private static MasterSystemDataBlob? BackgroundPatternsBlob(MasterSystemBackgroundImage background) =>
        background.Patterns.Length != 0 ? MasterSystemDataBlob.Of(BackgroundPatternsLabel, background.Patterns) : null;

    // Its patterns that show in the sprite palette (#4157), if any.
    private static MasterSystemDataBlob? SpritePalettePatternsBlob(MasterSystemBackgroundImage background) =>
        background.SpritePalettePatterns.Length != 0 ? MasterSystemDataBlob.Of(SpritePalettePatternsLabel, background.SpritePalettePatterns) : null;

    // The glyphs of the setup's prints, if any.
    private static MasterSystemDataBlob? GlyphTilesBlob(MasterSystemBackgroundImage background) =>
        background.GlyphPatterns.Length != 0 ? MasterSystemDataBlob.Of(GlyphTilesLabel, background.GlyphPatterns) : null;

    // The glyphs as sprite tiles of a HUD drawn with sprites (#3241), if any.
    private static MasterSystemDataBlob? ExtraSpriteBlob(MasterSystemBackgroundImage background) =>
        background.ExtraSprites is { } upload ? MasterSystemDataBlob.Of(upload.Label, upload.Bytes) : null;

    // The drawn name table rows boot uploads, if any.
    private static MasterSystemDataBlob? NameTableBlob(MasterSystemBackgroundImage background) =>
        background.NameTableRows is { } rows ? MasterSystemDataBlob.Of(NameTableLabel, rows.Words) : null;

    // The sprite assets' tiles boot uploads, if any.
    private static MasterSystemDataBlob? SpriteTilesBlob(IMasterSystemObjectPatterns objectPatterns) =>
        objectPatterns.BootPatterns.Length != 0 ? MasterSystemDataBlob.Of(SpriteTilesLabel, objectPatterns.BootPatterns) : null;

    // A = the value: the register write's two control-port bytes.
    internal static void EmitRegisterFromA(SmsBuilder builder, int index)
    {
        builder.Emit(0xD3, VdpControl);
        builder.LoadAImmediate(0x80 | index);
        builder.Emit(0xD3, VdpControl);
    }

    internal static void EmitRegister(SmsBuilder builder, int index, byte value) =>
        EmitControlWord(builder, (ushort)(0x8000 | (index << 8) | value));

    /// <summary>
    /// The name table's <paramref name="rows"/> rows from row <paramref name="first"/> to tile 0, with the display off
    /// (<see cref="Lowering.IMasterSystemHardwarePrimitives.EmitClearNameTable"/>).
    /// </summary>
    internal static void EmitNameTableClear(SmsBuilder builder, int rows, int first) =>
        EmitVramClear(builder, checked((ushort)(MasterSystemVram.NameTable + (first * NameTableRowBytes))), rows * NameTableRowBytes);

    // The bytes of VRAM from address to zero, four bytes per DJNZ step, in blocks of 1 KiB when they divide them, else
    // of 256 bytes when they do, else of a name table row's 64, which must.
    private static void EmitVramClear(SmsBuilder builder, ushort address, int bytes)
    {
        var blockBytes = bytes % 1024 == 0 ? 1024 : bytes % 256 == 0 ? 256 : NameTableRowBytes;
        var block = builder.CreateLabel("vram_clear_block");
        var step = builder.CreateLabel("vram_clear");
        EmitVramAddress(builder, address);
        builder.XorA();
        builder.Emit(0x16, checked((byte)(bytes / blockBytes))); // LD D,n
        builder.Label(block);
        builder.Emit(0x06, (byte)(blockBytes / 4)); // LD B,n: 0 is 256 steps
        builder.Label(step);
        for (var write = 0; write < 4; write++)
        {
            builder.Emit(0xD3, VdpData); // OUT ($BE),A
        }

        builder.DecrementBJumpIfNotZero(step);
        builder.Emit(0x15); // DEC D
        builder.JumpRelative(0x20, block);
    }

    private static void EmitVramAddress(SmsBuilder builder, ushort address) =>
        EmitControlWord(builder, (ushort)(0x4000 | address));

    internal static void EmitControlWord(SmsBuilder builder, ushort word)
    {
        builder.LoadAImmediate(word & 0xFF);
        builder.Emit(0xD3, VdpControl);
        builder.LoadAImmediate(word >> 8);
        builder.Emit(0xD3, VdpControl);
    }

    // TMR SEGA, two reserved bytes, the checksum of the ROM outside the header, product code and
    // version, and the region and size: export Master System or international Game Gear, and the
    // ROM size code.
    private static void WriteHeader(byte[] rom, byte region, byte sizeCode)
    {
        Encoding.ASCII.GetBytes("TMR SEGA").CopyTo(rom, HeaderOffset);
        var checksum = 0;
        for (var index = 0; index < rom.Length; index++)
        {
            if (index is < HeaderOffset or >= HeaderOffset + HeaderLength)
            {
                checksum += rom[index];
            }
        }

        rom[HeaderOffset + 0x0A] = (byte)checksum;
        rom[HeaderOffset + 0x0B] = (byte)(checksum >> 8);
        rom[HeaderOffset + 0x0F] = (byte)(region | sizeCode);
    }
}

/// <summary>
/// What the build reports of the compiler that emitted the final program: where its variables
/// live, the runtime arithmetic loops it emitted and where its labels sit once the program is built.
/// </summary>
internal sealed record MasterSystemProgramEmission(
    IReadOnlyList<MasterSystemRuntimeUserVariable> UserVariables,
    IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences,
    IReadOnlyDictionary<string, int> Labels)
{
    internal static MasterSystemProgramEmission Empty { get; } = new([], [], new Dictionary<string, int>());

    /// <summary>Where the labels sit in the assembled ROM, once its layout is known.</summary>
    internal MasterSystemCodeMap? CodeMap { get; init; }

    /// <summary>The locals the compiler allocated for constructs it declared storage for.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>The user-local reserve's high-water mark: every byte the program allocated from it.</summary>
    internal int UserLocalBytes { get; init; }

    /// <summary>The bytes allocated from the second user RAM region (<c>user-storage</c>).</summary>
    internal int UserStorageBytes { get; init; }

    /// <summary>The user-storage reserve left once the libraries reserved their RAM blocks from its start.</summary>
    internal RuntimeRamRange UserStorageRange { get; init; } = MasterSystemRuntimeMemoryLayout.UserStorage;

    /// <summary>The RAM blocks the libraries reserved for this build, each under the library that reserved it.</summary>
    internal IReadOnlyList<ReservedRamBlock> LibraryRam { get; init; } = [];

    /// <summary>The debugger symbols of the libraries' RAM blocks: each block's start and its named offsets.</summary>
    internal IReadOnlyList<(string Name, ushort Address)> LibraryRamSymbols { get; init; } = [];

    /// <summary>The runtime ABI addresses of the libraries' RAM blocks' named offsets.</summary>
    internal IReadOnlyList<RuntimeAbiAddress> LibraryRamAbiAddresses { get; init; } = [];

    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    /// <summary>The cartridge RAM the program saves to and what it keeps there; null for a program that never saves.</summary>
    internal BatteryRamUse? BatteryRam { get; init; }

    /// <summary>The limits the libraries' state holds the program to, with what it uses, for the capacity report.</summary>
    internal IReadOnlyList<(CapacityLimit Limit, int Used)> LibraryCapacityLimits { get; init; } = [];

    /// <summary>What the capacity report says of the libraries' state.</summary>
    internal IReadOnlyList<string> LibraryCapacityNotes { get; init; } = [];
}

/// <summary>
/// How a banked program's code splits: <see cref="FixedCodeBytes"/> in the fixed region, then
/// <see cref="CodeBankBytes"/> at the start of each code bank. A game's code fills the fixed region
/// up to the header and each code bank whole; a test capacity may end both earlier
/// (<see cref="Z80FamilyProgramCapacity"/>).
/// </summary>
internal sealed record MasterSystemCodeLayout(int FixedCodeBytes, int CodeBankBytes)
{
    internal static MasterSystemCodeLayout Cartridge { get; } =
        new(MasterSystemRomBuilder.HeaderOffset, MasterSystemRomBuilder.BankSize);
}

/// <summary>
/// Where the program's labels sit in its code, for the build report: a code offset below the end of
/// the fixed region is the address in it; past it, code continues in banks from the first code bank,
/// mapped into slot 2.
/// </summary>
internal sealed record MasterSystemCodeMap(
    IReadOnlyDictionary<string, int> Labels,
    IReadOnlyList<Z80FamilyOwnerRun> OwnerRuns,
    Z80FamilyCodeSegments Segments,
    int? FirstCodeBank)
{
    internal int? BytesToSmallerRom { get; init; }

    internal MasterSystemCodeLayout Layout { get; init; } = MasterSystemCodeLayout.Cartridge;

    /// <summary>The code-bank cuts placed by the linker (#4807); empty for a flat or single-bank program.</summary>
    internal IReadOnlyList<BuildReportBankCut> BankCuts { get; init; } = [];

    /// <summary>
    /// Where each label runs: its CPU address, with the bank slot 2 must hold, or no bank in the fixed
    /// region.
    /// </summary>
    internal IEnumerable<(string Name, int? Bank, ushort Address)> Symbols()
    {
        foreach (var (name, offset) in Labels)
        {
            if (Locate(offset) is { } at)
            {
                yield return (name, at.Bank, at.Address);
            }
        }
    }

    /// <summary>Who owns each run of the code, split where it changes bank.</summary>
    internal IEnumerable<BuildReportCodeOwner> CodeOwners() => Z80FamilyOwnerRun.Place(OwnerRuns, Locate);

    /// <summary>What each function costs of the placed code.</summary>
    internal BuildReportFunctionCosts FunctionCosts() => Segments.Costs(Locate);

    /// <summary>Where <c>Main</c> and each copy of a function begin in the placed code, for the debugger symbols.</summary>
    internal IReadOnlyList<BuildReportSymbol> FunctionEntries() => Segments.Entries(Locate);

    private (int? Bank, ushort Address)? Locate(int offset)
    {
        if (FirstCodeBank is not { } first || offset < Layout.FixedCodeBytes)
        {
            return offset < 0x8000 ? (null, (ushort)offset) : null;
        }

        var banked = offset - Layout.FixedCodeBytes;
        return (first + (banked / Layout.CodeBankBytes), (ushort)(0x8000 + (banked % Layout.CodeBankBytes)));
    }
}
