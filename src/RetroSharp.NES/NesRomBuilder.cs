using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>
/// The choices a NES build takes from its caller. Games take the defaults; tests and analysis force
/// a cartridge, a program link mode, an MMC3 board, a packed world or a test-only capacity.
/// </summary>
internal sealed record NesRomBuildOptions
{
    public bool UseFourScreenNametables { get; init; }

    /// <summary>The cartridge to build for, or null for the automatic selection.</summary>
    public NesCartridgeProfile? ForcedCartridgeProfile { get; init; }

    /// <summary>Where a forced cartridge links the program, or null for fixed PRG.</summary>
    public NesProgramLinkMode? ForcedProgramLinkMode { get; init; }

    /// <summary>The MMC3 board a forced MMC3 cartridge uses.</summary>
    public int Mmc3PrgBankCount { get; init; } = NesCartridgeLayout.Mmc3SmallestPrgBankCount;

    /// <summary>A packed world that replaces the one the program discovered.</summary>
    public byte[]? PayloadOverride { get; init; }

    public bool ShareRepeatedSdkOperations { get; init; } = true;

    /// <summary>The test-only capacity; games always use the cartridge's.</summary>
    public NesProgramCapacity ProgramCapacity { get; init; } = NesProgramCapacity.Cartridge;

    public MachineExtensionSet<NesMachineExtension> MachineExtensions { get; init; } = MachineExtensionSet<NesMachineExtension>.Empty;
}

/// <summary>
/// Links and orchestrates a NES image: selects the cartridge, has the layout planned, emits the
/// fixed runtime, the program and its data in their fixed order, links the PRG, and assembles the
/// iNES image and its report. Runtime, data and report emission belong to their own emitters.
/// </summary>
internal static class NesRomBuilder
{
    internal const string MainPlacementUnitName = "program:main";
    internal const string MainInitPlacementUnitName = MainPlacementUnitName + ":init";
    internal const string MainFramePlacementUnitName = MainPlacementUnitName + ":frame";
    internal const string MainTailPlacementUnitName = MainPlacementUnitName + ":tail";
    internal const string PayloadLabel = "payload_default";
    private const string ProgramEntryLabel = "banked_program_entry";

    // The owner the build report names for the RAM the NES target reserves for its own hardware work.
    private const string PaletteWriteLibrary = "RetroSharp.NES";

    internal static NesRomBuildResult BuildWithReport(NesVideoProgram program, NesRomBuildOptions options)
    {
        var discoveredPayload = program.BackgroundImage.Payload;
        var selectedPayload = options.PayloadOverride ?? discoveredPayload;
        var requiresPackedRuntime = program.BackgroundImage.NeedsPayload(program.StreamsColumnsAtRuntime);
        var effectiveExtensions = options.MachineExtensions ?? program.MachineExtensions;
        program.ValidatePreparedProgram(effectiveExtensions);

        var request = new NesRomBuildRequest(
            program,
            options.UseFourScreenNametables,
            selectedPayload,
            options.ShareRepeatedSdkOperations,
            options.ProgramCapacity)
        {
            MachineExtensions = effectiveExtensions,
        };
        if (options.ForcedCartridgeProfile is { } forced)
        {
            return BuildForProfile(
                request,
                new NesLinkAttempt(
                    forced,
                    options.ForcedProgramLinkMode ?? NesProgramLinkMode.Fixed,
                    NesR7DataMode.Pinned,
                    options.Mmc3PrgBankCount),
                canPromoteUserStorage: false,
                emissionCache: null);
        }

        // Preserve the exact historical mapper-0 image when it genuinely fits. A discovered
        // canonical pack becomes physical only after the real final link proves that mapper 0
        // cannot hold the executable or packed payload. A scene that repeats vertically keeps all its
        // rows in the name tables and no camera streams it from a pack (RequireVerticalRepeat), so it
        // links unpacked on MMC3 too, which a HUD's split takes (#3361).
        var mapper0Payload = options.PayloadOverride is null && discoveredPayload is not null && !requiresPackedRuntime
            ? null
            : selectedPayload;
        var mapper0Request = request with { PayloadBytes = mapper0Payload };
        var emissionCache = new NesPrgEmissionCache();
        return NesCartridgeSelector.Select(
            attempt => BuildForProfile(
                attempt.Profile is NesCartridgeProfile.Mapper0 || program.BackgroundImage.PreferInline ? mapper0Request : request,
                attempt,
                canPromoteUserStorage: request.Capacity.UserStorageBytes is null,
                emissionCache),
            hasPagedData: selectedPayload is not null);
    }

    private static NesRomBuildResult BuildForProfile(
        NesRomBuildRequest request,
        NesLinkAttempt attempt,
        bool canPromoteUserStorage,
        NesPrgEmissionCache? emissionCache)
    {
        var program = request.Program;
        var plan = NesRomLayoutPlanner.Plan(request, attempt);
        var layout = plan.Layout;

        var prgBuild = BuildPrgRom(request, plan, canPromoteUserStorage, emissionCache);
        var prg = prgBuild.Bytes;
        if (layout.EmitMmc3Foundation)
        {
            var bootSection = layout.PrgSections.Single(section => section.Kind is NesPrgSectionKind.BootR7);
            var background = program.BackgroundImage;
            background.PaletteRam.CopyTo(prg, bootSection.PhysicalOffset);
            PadToLength(background.NameTables, 4 * 1_024).CopyTo(prg, bootSection.PhysicalOffset + background.PaletteRam.Length);
            var pinnedSection = layout.PrgSections.Single(section => section.Kind is NesPrgSectionKind.PinnedR7);
            prgBuild.PinnedDataBytes.CopyTo(prg, pinnedSection.PhysicalOffset);
            prgBuild.PinnedR7Code?.Bytes.CopyTo(prg, prgBuild.PinnedR7Code.PhysicalOffset);
        }

        var payloadPlacements = plan.AdditionalPayloads.Select(data => data.Placement).Prepend(plan.PayloadPlacement);
        foreach (var payloadPlacement in payloadPlacements.OfType<NesR6PagedPlacement>())
        {
            foreach (var segment in payloadPlacement.Segments)
            {
                payloadPlacement.SerializedBytes.AsSpan(segment.RelativeOffset, segment.Length).CopyTo(
                    prg.AsSpan(segment.PhysicalOffset, segment.Length));
            }
        }

        foreach (var segment in plan.ExtensionR6Segments)
        {
            segment.Data.CopyTo(prg, segment.PhysicalOffset);
        }

        foreach (var placement in plan.MultiBankReadPlacements.Values)
        {
            foreach (var segment in placement.Segments)
            {
                placement.SerializedBytes.AsSpan(segment.RelativeOffset, segment.Length).CopyTo(
                    prg.AsSpan(segment.PhysicalOffset, segment.Length));
            }
        }

        var chr = BuildChrRom(program, layout.ChrRomSize, mapper0: layout.Profile is NesCartridgeProfile.Mapper0);

        var rom = new byte[16 + layout.PrgRomSize + layout.ChrRomSize];
        rom[0] = (byte)'N';
        rom[1] = (byte)'E';
        rom[2] = (byte)'S';
        rom[3] = 0x1A;
        rom[4] = (byte)(layout.PrgRomSize / (16 * 1024));
        rom[5] = (byte)(layout.ChrRomSize / (8 * 1024));
        rom[6] = layout.HeaderFlags6;
        rom[7] = layout.HeaderFlags7;
        rom[10] = layout.HeaderPrgRamSize;

        prg.CopyTo(rom, 16);
        chr.CopyTo(rom, 16 + layout.PrgRomSize);
        return new NesRomBuildResult(rom, NesRomBuildReporter.BuildReport(program, plan, prgBuild))
        {
            LibraryStorage = prgBuild.Libraries.Storage,
            AbiConstantGroups = [.. request.MachineExtensions.Extensions.SelectMany(extension => extension.AbiConstantGroups)],
        };
    }

    private static NesLibraryState DescribeLibraries(NesPrgEmission emission)
    {
        var program = emission.Request.Program;
        var extensions = emission.Request.MachineExtensions;
        var context = new NesStoragePublicationContext(
            NesSymbolFileProjection.RamRegion,
            program.BackgroundImage.MapCount != 0);
        return new NesLibraryState
        {
            Ram = emission.RamAllocator.ToReservedBlocks(),
            RamSymbols = [.. emission.RamAllocator.Symbols()],
            RamAddresses = [.. emission.RamAllocator.AbiAddresses()],
            CapacityLimits = [.. extensions.Extensions.SelectMany(extension => extension.CapacityLimits)],
            CapacityNotes = [.. extensions.Extensions.SelectMany(extension => extension.CapacityNotes)],
            StackTrackedFlag = extensions.SelectSingleOrDefault(extension => extension.StackTrackedFlag, "NES stack tracked flag"),
            Storage = extensions.PublishStorage(extension => extension.PublishStorage(context)),
        };
    }

    /// <summary>
    /// Emits and links the PRG image in its fixed order: the MMC3 DPCM window, the boot runtime
    /// and the program, the fixed routines, the fixed data, the extensions' resident data and reset trailer; then
    /// the link, the pinned R7 data and the vectors.
    /// </summary>
    private static NesPrgBuild BuildPrgRom(
        NesRomBuildRequest request,
        NesRomLayoutPlan plan,
        bool canPromoteUserStorage,
        NesPrgEmissionCache? emissionCache)
    {
        var program = request.Program;
        var batteryRamBytes = plan.Layout.HasVolatilePrgRam ? NesBatteryRam.PartitionedSaveBytes : NesBatteryRam.Bytes;
        var desiredSharedBodyCallCycles = plan.LinksBankedProgram
            ? NesPrgLinker.FarCallCycles
            : LanguageFrontend.PlainCallCycles;
        var cacheKey = plan.IsMmc3 && emissionCache is not null
            ? NesPrgEmissionCache.KeyOf(request, plan, canPromoteUserStorage, batteryRamBytes, desiredSharedBodyCallCycles)
            : null;

        NesPrgEmission emission;
        int fixedPayloadBeforeTrailer;
        if (cacheKey is not null && emissionCache!.TryGet(cacheKey, out var cached))
        {
            if (cached.Failure is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }

            // Rebind Plan and Request to the larger board while reusing the already-emitted PrgBuilder.
            program.ReplanSharedBodies(program.SharedBodyRoom, desiredSharedBodyCallCycles, batteryRamBytes);
            emission = cached.Emission!;
            emission.Plan = plan;
            emission.Request = request;
            fixedPayloadBeforeTrailer = cached.FixedPayloadBeforeTrailer;
        }
        else
        {
            // Fixed-program builds price shared bodies at PlainCallCycles (12); when linking promotes to
            // code-banked R6 (#4573) or changes the Save partition, replan in place so hot-loop helpers stay inline
            // and shared-body metrics match the emitted partition without unwinding out of cartridge selection.
            program.ReplanSharedBodies(program.SharedBodyRoom, desiredSharedBodyCallCycles, batteryRamBytes);
            try
            {
                emission = StartEmission(request, plan, canPromoteUserStorage);
                EmitBootAndProgram(
                    emission,
                    failFastOnFixedOverflow: cacheKey is not null
                        && !plan.LinksBankedProgram
                        && request.Capacity.FixedPrgProgramBytes is null
                        && !DpcmSamples(emission.RomDataAllocator).Any());
                EmitFixedRoutines(emission);
                DefinePinnedColumnTables(emission);
                EmitFixedData(emission);
                fixedPayloadBeforeTrailer = EmitTrailer(emission);
                emission.Libraries = DescribeLibraries(emission);
            }
            catch (NesLinkCapacityException failure) when (cacheKey is not null)
            {
                emissionCache!.RecordFailure(cacheKey, failure);
                throw;
            }

            if (cacheKey is not null)
            {
                emissionCache!.RecordEmission(cacheKey, emission, fixedPayloadBeforeTrailer);
            }
        }

        var prg = new byte[plan.Layout.PrgRomSize];
        if (plan.IsMmc3)
        {
            SeedMmc3SwitchableBanks(prg, plan.Layout.PrgSections);
        }

        var linkedPrg = Link(emission, fixedPayloadBeforeTrailer);
        BuildFixedBlobs(emission, linkedPrg);
        var spell = LanguageFrontend.FunctionSpelling(
            request.Program.Functions.Values,
            request.Program.Structs.Values,
            request.Program.Declarations);
        var sharedUserBodyNames = request.Program.SharedBodyPlan.Bodies.ToDictionary(
            body => SdkSubroutineBody.Label(body.Name),
            body => spell(body.Function.Name),
            StringComparer.Ordinal);
        var stackUsage = NesStackDepthAnalyzer.Analyze(
            linkedPrg,
            plan.Layout,
            emission.UsesNmiHandler,
            usesIrqHandler: plan.IsMmc3 && request.Program.ScrollSplit is not null,
            sharedUserBodyNames,
            emission.Libraries.StackTrackedFlag);
        var pinnedDataBytes = BuildPinnedR7Data(emission, linkedPrg.Symbols, plan.PayloadRuntime);
        if (plan.IsMmc3 && NesR7Window.CpuAddress + pinnedDataBytes.Length > PinnedR7RoomStart(emission))
        {
            throw new InternalCompilerError("NES pinned R7 data runs into the room its routines were linked in.");
        }

        var code = WriteLinkedImage(emission, prg, linkedPrg);
        return DescribePrg(emission, prg, code, linkedPrg, pinnedDataBytes, stackUsage) with
        {
            PinnedColumnTableBytes = emission.PinnedColumnTables?.Length ?? 0,
        };
    }

    /// <summary>
    /// Emits the MMC3 DPCM samples the planner placed before the fixed runtime, and creates the frame
    /// scheduler and the runtime compiler. Reset/NMI/IRQ vectors target labels, so the runtime does not
    /// need to begin at <c>$C000</c>; placing samples first avoids losing a second 64-byte alignment gap
    /// when the runtime grows near the trailer.
    /// </summary>
    private static NesPrgEmission StartEmission(NesRomBuildRequest request, NesRomLayoutPlan plan, bool canPromoteUserStorage)
    {
        var program = request.Program;
        var layout = plan.Layout;
        var builder = PrgBuilder.CreateSectioned(layout.FixedRuntimeCpuBaseAddress, pinnedR7: plan.IsMmc3);
        if (plan.IsMmc3)
        {
            builder.MeasureFixedBankRoutines("DPCM samples", () =>
            {
                foreach (var sample in DpcmSamples(plan.RomDataAllocator))
                {
                    EmitDpcmSample(builder, sample, PlacedAddress(plan.RomDataAllocator, sample));
                }
            });
        }

        var usePackedColumns = plan.PayloadRuntime is not null && program.StreamsColumnsAtRuntime;

        // The libraries reserve their RAM before anything reads it: the frame scheduler, the pinned tables and the runtime.
        // The libraries' zero-page blocks come from the top of the locals, or from the layout's zero page when a
        // test moves the locals out of it.
        var extensions = request.MachineExtensions;
        var userLocals = request.Capacity.UserLocalsOverride ?? NesRuntimeMemoryLayout.UserLocals;
        var localsInZeroPage = userLocals.EndExclusive <= 0x100;
        var ramAllocator = new NesRamAllocator(
            localsInZeroPage ? userLocals : NesRuntimeMemoryLayout.UserLocals,
            plan.UserStorageRange,
            NesRuntimeMemoryLayout.FreeWorkRam(
                extensions.Extensions.Select(extension => extension.TransferScratchBytes(usePackedColumns)).DefaultIfEmpty().Max(),
                program.CellWrites.IsUsed),
            userStorageIsPrgRam: plan.UserStorageRange.Start >= NesRuntimeMemoryLayout.PrgRam.Start,
            canPromoteToPrgRam: canPromoteUserStorage && !layout.HasVolatilePrgRam);
        var ramSetup = new NesRamSetup(
            plan.PayloadRuntime is not null && !usePackedColumns && !plan.IncludeResidentData && !program.BackgroundImage.UsesResidentGrid
                ? program.BackgroundImage.GridLimit : null,
            program.WaitsForFrames,
            program.BackgroundImage.StagesPlainColumns,
            plan.PayloadRuntime,
            plan.UsesSeparateTables);
        foreach (var extension in extensions.Extensions)
        {
            extension.AllocateRam(ramAllocator.ForLibrary(extension.Id), ramSetup);
        }

        // The palette shadow of vblank_palette_write (#4825) and vblank_palette_read (#4952), for a program that calls either.
        ushort? paletteWriteState = program.WritesPalette
            ? ramAllocator.ForLibrary(PaletteWriteLibrary).Allocate("palette writes", NesSdkOperationLowerer.PaletteWriteStateBytes).Start
            : null;

        var (zeroPageLocals, userStorageOverride) = ramAllocator.TakeUserStorage();
        var userLocalsOverride = localsInZeroPage ? zeroPageLocals : userLocals;
        var frameScheduler = plan.LinksBankedProgram
            ? NesPhysicalFrameScheduler.Create(
                builder,
                program,
                NesPhysicalFrameScheduler.CodeBankedProfileName,
                layout.UseFourScreenNametables,
                usePackedColumns,
                useSequentialOamPublication: false,
                request.MachineExtensions)
            : NesPhysicalFrameScheduler.Create(builder, program, layout, usePackedColumns, request.MachineExtensions);
        var romDataAllocator = plan.RomDataAllocator;

        var pinnedR7End = plan.IsMmc3 ? DefinePinnedR7Labels(builder, program, plan, usePackedColumns, romDataAllocator, extensions) : 0;

        IReadOnlyList<IReadOnlyList<int>> payloadSegmentBanks = plan.UsesSeparateTables
            ? [plan.PayloadPlacement!.Segments.Select(segment => segment.PhysicalBank).ToArray(),
                .. plan.AdditionalPayloads.Select(data => (IReadOnlyList<int>)data.Placement.Segments.Select(segment => segment.PhysicalBank).ToArray())]
            : [];
        var runtimeCompiler = new NesRuntimeCompiler(
            builder,
            program,
            frameScheduler,
            request.ShareRepeatedSdkOperations,
            userLocalsOverride,
            userStorageOverride,
            usesVolatilePrgRam: layout.HasVolatilePrgRam,
            canPromoteUserStorageToPrgRam: canPromoteUserStorage && !layout.HasVolatilePrgRam,
            usesSeparateTables: plan.UsesSeparateTables,
            hasStraddlingVisualPlanes: plan.HasStraddlingVisualPlanes,
            emitsColumnAnimationTables: plan.EmitsColumnAnimationTables,
            packedPlan: usePackedColumns ? plan.PayloadRuntime : null,
            packedPlaced: usePackedColumns && plan.PayloadPlacement is not null,
            payloadSegmentBanks: payloadSegmentBanks,
            machineExtensions: extensions,
            romDataAllocator: romDataAllocator,
            isMmc3: plan.IsMmc3,
            multiBankReadPlacements: plan.MultiBankReadPlacements,
            paletteWriteState: paletteWriteState);
        return new NesPrgEmission
        {
            Builder = builder,
            Request = request,
            Plan = plan,
            UsePackedColumns = usePackedColumns,
            PinnedR7End = pinnedR7End,
            FrameScheduler = frameScheduler,
            RuntimeCompiler = runtimeCompiler,
            RomDataAllocator = romDataAllocator,
            RamAllocator = ramAllocator,
        };
    }

    private static NesResidentMapDataInput CreateMapDataInput(NesVideoProgram program, bool includeResidentData) =>
        new(
            program.BackgroundImage.ColumnAttributes,
            includeResidentData,
            program.BackgroundImage.UsesResidentGrid);

    // Returns the address after the pinned R7 data the program's source decides.
    private static int DefinePinnedR7Labels(
        PrgBuilder builder,
        NesVideoProgram program,
        NesRomLayoutPlan plan,
        bool usePackedColumns,
        NesRomDataAllocator romDataAllocator,
        MachineExtensionSet<NesMachineExtension> extensions)
    {
        foreach (var segment in plan.ExtensionR6Segments)
        {
            foreach (var label in segment.Labels)
            {
                builder.DefineExternalLabel(label.Key, label.Value);
            }
        }
        var adapter = new NesCodeBuilderAdapter(builder);
        var pinnedDataStart = 0xA000;
        if (plan.PayloadRuntime is { } payloadRuntime)
        {
            pinnedDataStart = payloadRuntime.DefinePinnedLookupLabels(
                adapter,
                pinnedDataStart,
                usePackedColumns,
                includeAttributes: !plan.UsesSeparateTables);
        }

        var mapInput = CreateMapDataInput(program, plan.IncludeResidentData);
        var address = pinnedDataStart;
        foreach (var extension in extensions.Extensions)
        {
            address = extension.DefinePinnedMapLabels(adapter, mapInput, address);
        }

        var pinnedBlobs = PinnedR7Blobs(romDataAllocator).ToArray();
        RequirePinnedR7Fits(romDataAllocator, checked(address + pinnedBlobs.Sum(blob => blob.Length)), string.Empty);
        foreach (var blob in pinnedBlobs)
        {
            DefineBlobLabels(builder, blob, checked((ushort)address));
            address += blob.Length;
        }

        return address;
    }

    // The blobs pinned R7 holds after the map data, in submission order.
    private static IEnumerable<NesRomDataBlob> PinnedR7Blobs(NesRomDataAllocator romData) =>
        romData.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.PinnedR7 or NesRomDataPlacementKind.BankableR7);

    private static IEnumerable<NesRomDataBlob> DpcmSamples(NesRomDataAllocator romData) =>
        romData.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.DpcmSample);

    private static ushort PlacedAddress(NesRomDataAllocator romData, NesRomDataBlob blob) =>
        romData.TryGetPlacement(blob.Label, out _, out var address)
            ? address
            : throw new InternalCompilerError($"NES ROM data '{blob.Owner}' was emitted before it was placed.");

    private static void DefineBlobLabels(PrgBuilder builder, NesRomDataBlob blob, ushort baseAddress)
    {
        foreach (var label in blob.Labels)
        {
            builder.DefineExternalLabel(label.Key, checked((ushort)(baseAddress + label.Value)));
        }

        if (!blob.Labels.ContainsKey(blob.Label))
        {
            builder.DefineExternalLabel(blob.Label, baseAddress);
        }
    }

    private static void EmitDpcmSample(PrgBuilder builder, NesRomDataBlob sample, ushort address)
    {
        if (builder.CurrentAddress > address)
        {
            throw new InternalCompilerError(
                $"NES DPCM sample '{sample.Owner}' at ${address:X4} overlaps earlier PRG ROM data ending at ${builder.CurrentAddress:X4}.");
        }

        builder.PadToAddress(address);
        builder.Emit(sample.Build(address));
    }

    /// <summary>
    /// Checks that the pinned R7 data ends at or below <c>$C000</c> when it ends at <paramref name="projectedEnd"/>.
    /// When the bankable R7 data is what takes it past, the failure is the residency limit that banked R7 data lifts;
    /// otherwise it is a plain overflow, whose message ends with <paramref name="detail"/>.
    /// </summary>
    private static void RequirePinnedR7Fits(NesRomDataAllocator romData, int projectedEnd, string detail)
    {
        if (projectedEnd <= 0xC000)
        {
            return;
        }

        var bankable = romData.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.BankableR7).ToArray();
        var bankableBytes = bankable.Sum(blob => blob.Length);
        if (bankableBytes > 0 && projectedEnd - bankableBytes <= 0xC000)
        {
            var residentCapacity = 0xC000 - (projectedEnd - bankableBytes);
            var cumulativeBytes = 0;
            var owner = bankable.First(blob => (cumulativeBytes += blob.Length) > residentCapacity).Owner;
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mmc3PinnedR7Residency,
                $"NES MMC3/TVROM pinned R7 overflow: {projectedEnd - 0xA000} pinned bytes required, {8 * 1_024} bytes available; R7 banking is required for '{owner}'.");
        }

        throw Diagnostics.Error(
            SourceSpan.Program,
            DiagnosticCodes.TargetCapacityExceeded,
            $"NES MMC3/TVROM pinned R7 section overflow: {projectedEnd - 0xA000} bytes required, {8 * 1_024} bytes available.{detail}");
    }

    // The tables only a column prepare reads close the pinned R7 bank, after its data: the lowering
    // decides whether the camera streams columns, and a camera that streams none carries none. Bankable R7 data that
    // these tables push out of pinned R7 moves to R7 banks, as when that data alone overflows it.
    private static void DefinePinnedColumnTables(NesPrgEmission emission)
    {
        if (!emission.Plan.IsMmc3
            || emission.Plan.PayloadRuntime is not { } runtime
            || !emission.RuntimeCompiler.ScrollEmitter.PreparesPackedColumns)
        {
            return;
        }

        var emitsColumnAnimationTables = emission.Plan.EmitsColumnAnimationTables;
        var columnAnimationReserveBytes = emitsColumnAnimationTables && !emission.Plan.UsesSeparateTables
            ? runtime.BuildColumnAnimationTables(0).Length
            : 0;
        var (end, columnAnimationStart) = runtime.DefinePinnedColumnTableLabels(
            new NesCodeBuilderAdapter(emission.Builder),
            emission.PinnedR7End,
            emitsColumnAnimationTables,
            columnAnimationReserveBytes,
            usesSeparateTables: emission.Plan.UsesSeparateTables);
        RequirePinnedR7Fits(
            emission.RomDataAllocator,
            end,
            $" The column transfer closes it with {end - emission.PinnedR7End} bytes of column tables.");
        emission.PinnedColumnTables = (emission.PinnedR7End, end - emission.PinnedR7End);
        emission.ColumnAnimationStart = columnAnimationStart;
    }

    /// <summary>
    /// The boot runtime and the program's initialization, the render start, then the main
    /// program's placement units, fixed or in R6 banks.
    /// </summary>
    private static void EmitBootAndProgram(NesPrgEmission emission, bool failFastOnFixedOverflow = false)
    {
        var builder = emission.Builder;
        var plan = emission.Plan;
        byte prgRamClearStartPage = 0;
        var prgRamClearPages = 0;
        if (plan.Layout.HasVolatilePrgRam)
        {
            var volatileStart = plan.Layout.HasBatteryRam ? NesBatteryRam.PartitionedWorkRamStart : NesBatteryRam.Start;
            prgRamClearStartPage = checked((byte)(volatileStart >> 8));
            prgRamClearPages = (NesRuntimeMemoryLayout.PrgRam.EndExclusive - volatileStart) >> 8;
        }

        NesFixedRuntimeEmitter.EmitBoot(
            builder,
            plan.IsMmc3,
            emission.NameTableUploadByteCount,
            [.. emission.RuntimeCompiler.SdkOperationLowerer.PaletteCopies],
            prgRamClearStartPage,
            prgRamClearPages);
        emission.RuntimeCompiler.EmitInitialization();
        if (plan.PayloadRuntime is { } payload)
        {
            builder.CallSubroutine(payload.ValidateLabel);
            builder.CallSubroutine(payload.InitializeLabel);
        }

        NesFixedRuntimeEmitter.EmitRenderStart(
            builder,
            emission.FrameScheduler.PublishesScroll,
            emission.RuntimeCompiler.ScrollSplit,
            NesSdkOperationLowerer.PpuControlBaseFor(
                emission.Request.Program,
                emission.UsePackedColumns,
                emission.FrameScheduler.UsesFrameSignal,
                emission.RuntimeCompiler.HasExtensionVBlank),
            showsPicture: !emission.Request.Program.BootHoldsRendering);
        if (plan.LinksBankedProgram)
        {
            builder.JumpAbsolute(ProgramEntryLabel);
        }

        emission.PlacementPlan = NesProgramPhaseAnalyzer.Analyze(emission.Request.Program);
        if (failFastOnFixedOverflow)
        {
            var layout = plan.Layout;
            builder.SetFixedAddressLimit(
                layout.FixedTrailerStartAddress,
                () => throw FixedPrgOverflow(
                    emission,
                    NesLinkConstraint.Mmc3ProgramPrg,
                    builder.CurrentAddress - layout.FixedRuntimeCpuBaseAddress,
                    layout.FixedTrailerStartAddress - layout.FixedRuntimeCpuBaseAddress));
        }

        try
        {
            builder.MeasureFixedBankRoutines("program code", () => EmitProgramPlacementUnits(emission));
        }
        finally
        {
            if (failFastOnFixedOverflow)
            {
                builder.SetFixedAddressLimit(null, null);
            }
        }
        emission.MovableProgramBytes = builder.PlacementUnits.Sum(unit => unit.Size);
        if (!plan.LinksBankedProgram
            && emission.Request.Capacity.FixedPrgProgramBytes is { } fixedProgramCapacity
            && emission.MovableProgramBytes > fixedProgramCapacity)
        {
            // A test capacity (#1298): the program overflows fixed PRG as a larger one would.
            throw NesLinkConstraints.Failure(
                plan.IsMmc3 ? NesLinkConstraint.Mmc3ProgramPrg : NesLinkConstraint.Mapper0Prg,
                $"NES {plan.Layout.Name} fixed PRG section overflow: the program is {emission.MovableProgramBytes} bytes, and this build's capacity lets fixed PRG hold {fixedProgramCapacity}.");
        }
    }

    private static void EmitProgramPlacementUnits(NesPrgEmission emission)
    {
        var builder = emission.Builder;
        var linksBankedProgram = emission.Plan.LinksBankedProgram;
        var programResidence = linksBankedProgram ? NesPrgResidence.ProgramR6 : NesPrgResidence.Fixed;
        var emittedProgramEntry = false;
        builder.BeginOwner(BuildReportOwners.Main);
        foreach (var unit in emission.PlacementPlan.Units)
        {
            using (builder.EnterPlacementUnit(unit.Name, programResidence, unit.Phase))
            {
                if (!emittedProgramEntry)
                {
                    if (linksBankedProgram)
                    {
                        builder.Label(ProgramEntryLabel);
                    }

                    emittedProgramEntry = true;
                }

                emission.RuntimeCompiler.EmitPlacementUnit(unit);
                if (unit.EmitsTerminalIdleLoop)
                {
                    builder.Label("forever");
                    builder.JumpAbsolute("forever");
                }
            }
        }

        emission.RuntimeCompiler.FinishPlacementUnits();
        builder.BeginOwner(BuildReportOwners.Runtime);
    }

    /// <summary>
    /// The routines after the program: shared bodies and referenced subroutines, music bank tables, the
    /// animation, activation and packed-world runtimes, the MMC3 bank helpers, the NMI handler and the
    /// MMC3 IRQ handler. Those that run only under the pinned R7 bank go where the linker finds room
    /// (<see cref="PrgBuilder.MeasureResidentRoutines"/>); the rest are fixed.
    /// </summary>
    private static void EmitFixedRoutines(NesPrgEmission emission)
    {
        var builder = emission.Builder;
        var program = emission.Request.Program;
        var plan = emission.Plan;
        var runtimeCompiler = emission.RuntimeCompiler;
        var frameScheduler = emission.FrameScheduler;

        // Shared user bodies live in switchable R6 banks in code-banked builds (avoiding fixed-prg overflow and
        // full-expansion fallback, #4573) and stay in pinned R7 / fixed PRG on fixed-program builds. Emitted before
        // EmitReferencedSubroutines so SDK operations inside shared bodies register their helpers and column tables.
        if (plan.LinksBankedProgram)
        {
            runtimeCompiler.EmitSharedBodies(bankedInR6: true);
        }
        else
        {
            builder.MeasureResidentRoutines("shared user functions", () => runtimeCompiler.EmitSharedBodies(bankedInR6: false));
        }
        // A program that saves calls them from wherever its code runs; they read the PRG-RAM at $6000, which no bank hides.
        builder.MeasureResidentRoutines("cartridge RAM routines", runtimeCompiler.EmitBatteryRamRoutines);
        builder.MeasureResidentRoutines("sprite entry routine", runtimeCompiler.EmitSpriteEntrySetRoutine);
        runtimeCompiler.EmitReferencedSubroutines();
        runtimeCompiler.EmitExtensionFixedRoutines();
        builder.MeasureFixedBankRoutines("scroll and packed-column routines", () => runtimeCompiler.ScrollEmitter.EmitScrollRestartRoutine());
        builder.MeasureFixedBankRoutines("nametable rows routines", () => runtimeCompiler.ScrollEmitter.EmitNameTableRows(plan.IsMmc3));
        if (plan.PayloadRuntime is { } payloadRuntime)
        {
            runtimeCompiler.EmitPackedRuntime(
                payloadRuntime,
                plan.PayloadPlacement,
                program.StreamsColumnsAtRuntime ? runtimeCompiler.ScrollEmitter : null,
                // Spend the extra cache code on frames that also pay for
                // switching program or data banks beyond the packed world.
                optimizeBankedRawAccess: plan.LinksBankedProgram || plan.R7BankSegments.Count != 0,
                usesSeparateTables: plan.UsesSeparateTables,
                hasStraddlingVisualPlanes: plan.HasStraddlingVisualPlanes,
                emitsColumnAnimationTables: plan.EmitsColumnAnimationTables);
        }
        if (plan.IsMmc3)
        {
            if (NesBankRead.NeedsMmc3Helper(program.BankReadWork, plan))
            {
                builder.MeasureFixedBankRoutines("bank read routines", () => NesBankRead.EmitFixedRoutines(builder, program.BankReadWork, plan));
            }

            NesFixedRuntimeEmitter.EmitMmc3BankHelpers(builder);
        }
        if (emission.UsesNmiHandler)
        {
            EmitNmiHandler(emission);
        }
        if (plan.IsMmc3)
        {
            NesFixedRuntimeEmitter.EmitMmc3IrqHandler(builder, emission.RuntimeCompiler.ScrollSplit);
        }
    }

    private static void EmitNmiHandler(NesPrgEmission emission)
    {
        var frameScheduler = emission.FrameScheduler;
        if (!emission.RuntimeCompiler.HasExtensionVBlank)
        {
            frameScheduler.EmitFrameSignalNmiHandler(emission.RuntimeCompiler.ScrollSplit);
            return;
        }

        frameScheduler.EmitFrameSignalNmiHandler(emission.RuntimeCompiler.ScrollSplit, emission.RuntimeCompiler.EmitExtensionNmiVBlankWork);
    }

    /// <summary>
    /// The fixed data after the routines: generated ROM tables, world activation data, the mapper 0
    /// boot palette and nametables, the world-map tables and an inline packed world.
    /// </summary>
    private static void EmitFixedData(NesPrgEmission emission)
    {
        var builder = emission.Builder;
        var program = emission.Request.Program;
        var plan = emission.Plan;
        builder.MeasureFixedBankRoutines("generated ROM tables", () =>
        {
            var referencedBanked = program.BankReadWork.ReferencedBankedTables.Select(table => table.FunctionName).ToHashSet(StringComparer.Ordinal);
            foreach (var table in program.GeneratedRomTables.Values.OrderBy(table => table.FunctionName, StringComparer.Ordinal))
            {
                if (table.IsBanked && (plan.IsMmc3 || !referencedBanked.Contains(table.FunctionName)))
                {
                    continue;
                }

                builder.Label(table.Label);
                builder.Emit(table.Data);
            }
        });

        emission.RuntimeCompiler.EmitExtensionFixedData();

        if (!plan.IsMmc3)
        {
            builder.Label(NesFixedRuntimeEmitter.PaletteLabel);
            builder.Emit(program.BackgroundImage.PaletteRam);
            builder.Label(NesFixedRuntimeEmitter.NameTableLabel);
            builder.Emit(PadToLength(program.BackgroundImage.NameTables, emission.NameTableUploadByteCount));
        }

        var mapInput = CreateMapDataInput(program, plan.IncludeResidentData);
        var builderAdapter = new NesCodeBuilderAdapter(builder);
        builder.MeasureFixedBankRoutines("map data", () =>
        {
            foreach (var extension in emission.Request.MachineExtensions.Extensions)
            {
                extension.EmitFixedMapData(builderAdapter, mapInput, plan.IsMmc3);
            }
        });
        if (plan.InlinePayload is { } inlinePayload)
        {
            builder.MeasureFixedBankRoutines("packed data", () =>
            {
                builder.Label(PayloadLabel);
                builder.Emit(inlinePayload);
            });
        }

        if (plan.IsMmc3)
        {
            foreach (var blob in FixedPrgBlobs(emission))
            {
                ReserveFixedBlob(builder, blob);
            }
        }
        else
        {
            EmitMapper0Data(builder, emission.RomDataAllocator, plan.Layout);
        }
    }

    /// <summary>
    /// The mapper 0 fixed PRG holds every ROM data blob in submission order: pinned and bankable R7 data as fixed data,
    /// and each DPCM sample at the next 64-byte-aligned address at or above <c>$C000</c>. The link may lengthen what
    /// comes before, and moves a sample on to the next aligned address when it must, so
    /// <see cref="BuildFixedBlobs"/> builds every blob after it, once the samples have their addresses.
    /// </summary>
    private static void EmitMapper0Data(PrgBuilder builder, NesRomDataAllocator romData, NesCartridgeLayout layout)
    {
        var blobs = romData.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.Fixed
            or NesRomDataPlacementKind.PinnedR7
            or NesRomDataPlacementKind.BankableR7
            or NesRomDataPlacementKind.DpcmSample).ToArray();
        var addresses = new int[blobs.Length];
        var cursor = builder.CurrentAddress;
        var bankableBytes = 0;
        for (var i = 0; i < blobs.Length; i++)
        {
            var blob = blobs[i];
            if (blob.Placement is NesRomDataPlacementKind.DpcmSample)
            {
                var address = NesRomLayoutPlanner.DpcmSampleAddress(cursor);
                if (address + blob.Length > layout.FixedTrailerStartAddress)
                {
                    throw Mapper0DpcmOverflow(blobs, i, cursor, bankableBytes);
                }

                addresses[i] = address;
                cursor = address + blob.Length;
            }
            else
            {
                addresses[i] = cursor;
                cursor += blob.Length;
                if (cursor > layout.FixedTrailerStartAddress)
                {
                    throw NesLinkConstraints.Failure(
                        NesLinkConstraint.Mapper0Prg,
                        $"NES PRG ROM overflow: {cursor - layout.FixedRuntimeCpuBaseAddress} bytes emitted, {layout.FixedTrailerStartAddress - layout.FixedRuntimeCpuBaseAddress} bytes available.");
                }

                if (blob.Placement is NesRomDataPlacementKind.BankableR7)
                {
                    bankableBytes += blob.Length;
                }
            }
        }

        for (var i = 0; i < blobs.Length; i++)
        {
            if (blobs[i].Placement is NesRomDataPlacementKind.DpcmSample)
            {
                builder.PadToAddress(checked((ushort)addresses[i]), NesRomLayoutPlanner.DpcmSampleAlignment);
            }

            ReserveFixedBlob(builder, blobs[i]);
        }
    }

    // The blobs fixed PRG holds that are built after the link, in submission order.
    private static IEnumerable<NesRomDataBlob> FixedPrgBlobs(NesPrgEmission emission) =>
        emission.RomDataAllocator.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.Fixed
            || (!emission.Plan.IsMmc3 && blob.Placement is NesRomDataPlacementKind.PinnedR7 or NesRomDataPlacementKind.BankableR7 or NesRomDataPlacementKind.DpcmSample));

    /// <summary>
    /// Reserves a blob's bytes in fixed PRG with its labels, which the link places: the link may still lengthen the
    /// branches before it, so the blob's address is known, and the blob built, only after it.
    /// </summary>
    private static void ReserveFixedBlob(PrgBuilder builder, NesRomDataBlob blob)
    {
        var offset = 0;
        foreach (var (label, labelOffset) in FixedBlobLabels(blob).OrderBy(pair => pair.Offset))
        {
            builder.Emit(new byte[labelOffset - offset]);
            builder.Label(label);
            offset = labelOffset;
        }

        builder.Emit(new byte[blob.Length - offset]);
    }

    private static IEnumerable<(string Label, int Offset)> FixedBlobLabels(NesRomDataBlob blob) =>
        blob.Labels.ContainsKey(blob.Label)
            ? blob.Labels.Select(pair => (pair.Key, pair.Value))
            : blob.Labels.Select(pair => (pair.Key, pair.Value)).Prepend((blob.Label, 0));

    /// <summary>Builds each blob fixed PRG holds at the address the link gave it, into the linked fixed bytes.</summary>
    private static void BuildFixedBlobs(NesPrgEmission emission, NesPrgLinkResult linkedPrg)
    {
        ushort LinkedAddress(NesRomDataBlob blob)
        {
            var (label, offset) = FixedBlobLabels(blob).First();
            return checked((ushort)(linkedPrg.Symbols[label].CpuAddress - offset));
        }

        foreach (var sample in FixedPrgBlobs(emission).Where(blob => blob.Placement is NesRomDataPlacementKind.DpcmSample))
        {
            emission.RomDataAllocator.RecordPlacement(sample.Label, -1, LinkedAddress(sample));
        }

        foreach (var blob in FixedPrgBlobs(emission))
        {
            var address = LinkedAddress(blob);
            var data = blob.Build(address);
            if (data.Length != blob.Length)
            {
                throw new InternalCompilerError($"NES ROM data '{blob.Owner}' built {data.Length} bytes, not the {blob.Length} it reserved.");
            }

            data.CopyTo(linkedPrg.FixedBytes, address - emission.Plan.Layout.FixedRuntimeCpuBaseAddress);
        }
    }

    // A mapper 0 DPCM sample that does not fit: R7 banking lifts it when more than one R7 bank of bankable data
    // precedes it, and MMC3's fixed DPCM window otherwise.
    private static NesLinkCapacityException Mapper0DpcmOverflow(NesRomDataBlob[] blobs, int sampleIndex, int cursor, int bankableBytes)
    {
        var sample = blobs[sampleIndex];
        if (bankableBytes <= NesR7Window.Size)
        {
            return NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0Dpcm,
                $"NES DPCM sample '{sample.Owner}' with {sample.Length} bytes cannot fit in PRG ROM after the data ending at ${cursor:X4}.");
        }

        var cumulativeBytes = 0;
        var owner = blobs.Take(sampleIndex)
            .Where(blob => blob.Placement is NesRomDataPlacementKind.BankableR7)
            .First(blob => (cumulativeBytes += blob.Length) > NesR7Window.Size)
            .Owner;
        return NesLinkConstraints.Failure(
            NesLinkConstraint.Mapper0BankableR7,
            $"NES mapper-0 bankable R7 data owned by '{owner}' leaves no fixed DPCM window; R7 banking is required.");
    }

    /// <summary>
    /// On MMC3 the fixed-window checks and the reset trailer. Returns the fixed payload bytes before the trailer.
    /// </summary>
    private static int EmitTrailer(NesPrgEmission emission)
    {
        var builder = emission.Builder;
        var layout = emission.Plan.Layout;
        if (emission.Plan.IsMmc3)
        {
            EnsureFixedDataBeforeTrailer(emission);
        }

        var fixedPayloadBeforeTrailer = builder.CurrentAddress - layout.FixedRuntimeCpuBaseAddress;
        if (emission.Plan.IsMmc3)
        {
            byte? prgRamProtectInit = layout.HasVolatilePrgRam
                ? NesBatteryRam.Writable
                : layout.HasBatteryRam
                    ? (byte)0x00
                    : null;
            NesFixedRuntimeEmitter.EmitMmc3ResetTrampoline(builder, layout.FixedTrailerStartAddress, prgRamProtectInit);
        }

        return fixedPayloadBeforeTrailer;
    }

    /// <summary>
    /// Fails when the fixed runtime and data end past the MMC3 reset trailer, naming what owns the
    /// overflow: the DPCM samples, a movable fixed program that banked R6 code would lift, or the
    /// fixed PRG itself.
    /// </summary>
    private static void EnsureFixedDataBeforeTrailer(NesPrgEmission emission)
    {
        var layout = emission.Plan.Layout;
        var currentAddress = emission.Builder.CurrentAddress;
        if (currentAddress <= layout.FixedTrailerStartAddress)
        {
            return;
        }

        var samples = DpcmSamples(emission.RomDataAllocator).ToArray();
        var movableProgramCausesOverflow = layout.EmitMmc3Foundation &&
                                           !emission.Plan.LinksBankedProgram &&
                                           currentAddress - emission.MovableProgramBytes <= layout.FixedTrailerStartAddress;
        if (!movableProgramCausesOverflow && DpcmSamplesCauseFixedOverflow(emission.RomDataAllocator, layout, currentAddress, samples))
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Dpcm,
                $"NES {layout.Name} DPCM constraint: samples owned by {string.Join(", ", samples.Select(sample => sample.Owner))} " +
                $"leave fixed runtime/data ending at ${currentAddress:X4}, beyond reset trailer start ${layout.FixedTrailerStartAddress:X4}.");
        }

        var constraint = movableProgramCausesOverflow
            ? NesLinkConstraint.Mmc3ProgramPrg
            : NesLinkConstraint.FixedPrg;
        throw FixedPrgOverflow(
            emission,
            constraint,
            currentAddress - layout.FixedRuntimeCpuBaseAddress,
            layout.FixedTrailerStartAddress - layout.FixedRuntimeCpuBaseAddress);
    }

    private static NesLinkCapacityException FixedPrgOverflow(
        NesPrgEmission emission,
        NesLinkConstraint constraint,
        int usedBytes,
        int capacityBytes,
        IReadOnlyList<NesFixedBankRoutines>? residentRoutinesInFixed = null) =>
        NesCapacityReportProjection.FixedPrgExceeded(
            constraint,
            usedBytes,
            capacityBytes,
            [.. emission.Builder.FixedBankRoutines, .. residentRoutinesInFixed ?? []]);

    // Where the pinned R7 bank's data ends, and the room its routines may take begins: after the column tables when the
    // camera prepares columns, after the data the program's source decides otherwise.
    private static ushort PinnedR7RoomStart(NesPrgEmission emission) =>
        checked((ushort)(emission.PinnedColumnTables is { } columnTables
            ? columnTables.Start + columnTables.Length
            : emission.PinnedR7End));

    private static bool DpcmSamplesCauseFixedOverflow(
        NesRomDataAllocator romData,
        NesCartridgeLayout layout,
        int currentAddress,
        IReadOnlyList<NesRomDataBlob> samples)
    {
        if (samples.Count == 0)
        {
            return false;
        }

        var dpcmEndAddress = samples.Max(sample => PlacedAddress(romData, sample) + sample.Length);
        var dpcmOccupiedBytes = dpcmEndAddress - layout.FixedRuntimeCpuBaseAddress;
        return currentAddress - dpcmOccupiedBytes <= layout.FixedTrailerStartAddress;
    }

    /// <summary>
    /// Links the fixed and banked PRG and turns each capacity the linker measured into the link
    /// constraint the selector promotes on.
    /// </summary>
    private static NesPrgLinkResult Link(NesPrgEmission emission, int fixedPayloadBeforeTrailer)
    {
        var plan = emission.Plan;
        var layout = plan.Layout;
        try
        {
            return NesPrgLinker.Link(
                emission.Builder,
                new NesPrgLinkLayout(
                    layout.FixedRuntimePhysicalOffset,
                    layout.FixedTrailerStartAddress,
                    layout.FixedRuntimeCpuBaseAddress + fixedPayloadBeforeTrailer,
                    plan.LinksBankedProgram ? plan.ProgramBanks : [],
                    NesFixedRuntimeEmitter.Mmc3SelectR6Label)
                {
                    ProgramBankBytes = emission.Request.Capacity.R6BankBytes,
                    PinnedR7Room = plan.IsMmc3
                        ? new NesPinnedR7Room(
                            PinnedR7RoomStart(emission),
                            NesCartridgeLayout.PinnedR7Bank,
                            layout.PrgSections.Single(section => section.Kind is NesPrgSectionKind.PinnedR7).PhysicalOffset)
                        : null,
                });
        }
        catch (NesProgramBankCapacityException exception)
        {
            var r6Banks = layout.R6PoolBanks;
            var message = plan.R7BankCount == 0
                ? $"NES MMC3/TVROM R6 capacity overflow: Banked data owns {plan.OccupiedDataBankCount} bank(s) ({plan.PayloadByteCount} bytes) and program requires {exception.RequiredBanks} bank(s) ({exception.ProgramBytes} linked bytes), but R6 banks [{string.Join(", ", r6Banks)}] provide {r6Banks.Count} whole banks."
                : $"NES MMC3/TVROM PRG pool capacity overflow: Banked data owns {plan.OccupiedDataBankCount} bank(s) ({plan.PayloadByteCount} bytes), R7 banks own {plan.R7BankCount} bank(s) ({plan.R7BankBytes} bytes), and program requires {exception.RequiredBanks} bank(s) ({exception.ProgramBytes} linked bytes), but pool banks [{string.Join(", ", r6Banks)}] provide {r6Banks.Count} whole banks.";
            throw NesLinkConstraints.Failure(NesLinkConstraint.Mmc3R6Capacity, message);
        }
        catch (NesFixedPrgCapacityException exception)
        {
            throw layout.EmitMmc3Foundation
                ? FixedPrgOverflow(emission, NesLinkConstraint.FixedPrg, exception.PayloadBytes, exception.AvailableBytes, exception.ResidentRoutinesInFixed)
                : NesLinkConstraints.Failure(
                    NesLinkConstraint.Mapper0Prg,
                    $"NES PRG ROM overflow: {exception.PayloadBytes} bytes emitted, {exception.AvailableBytes} bytes available.");
        }
    }

    /// <summary>
    /// The MMC3 pinned R7 bank: shared packed-world lookups, world tables, and the pinned and bankable R7 data,
    /// after the fixed link resolved the flag rows they point at.
    /// </summary>
    private static byte[] BuildPinnedR7Data(
        NesPrgEmission emission,
        IReadOnlyDictionary<string, NesPrgSymbol> fixedSymbols,
        INesPackedRuntimePlan? payloadRuntime)
    {
        var plan = emission.Plan;
        if (!plan.IsMmc3)
        {
            return [];
        }

        var program = emission.Request.Program;
        var pinnedBuilder = new PrgBuilder(0xA000);
        var pinnedAdapter = new NesCodeBuilderAdapter(pinnedBuilder);
        if (payloadRuntime is not null)
        {
            payloadRuntime.EmitPinnedLookupData(
                pinnedAdapter,
                emission.UsePackedColumns,
                includeAttributes: !plan.UsesSeparateTables);
        }

        var mapInput = CreateMapDataInput(program, plan.IncludeResidentData);
        var fixedAddresses = fixedSymbols.ToDictionary(pair => pair.Key, pair => pair.Value.CpuAddress, StringComparer.Ordinal);
        foreach (var extension in emission.Request.MachineExtensions.Extensions)
        {
            extension.EmitPinnedMapData(pinnedAdapter, fixedAddresses, mapInput);
        }

        foreach (var blob in PinnedR7Blobs(emission.RomDataAllocator))
        {
            pinnedBuilder.Emit(blob.Build(checked((ushort)pinnedBuilder.CurrentAddress)));
        }
        if (emission.PinnedColumnTables is { } columnTables && payloadRuntime is { } columnRuntime)
        {
            if (pinnedBuilder.CurrentAddress != columnTables.Start)
            {
                throw new InternalCompilerError("NES pinned R7 data drifted from the addresses its labels name.");
            }

            columnRuntime.EmitPinnedColumnTables(
                pinnedAdapter,
                emission.Plan.EmitsColumnAnimationTables,
                emission.ColumnAnimationStart,
                usesSeparateTables: plan.UsesSeparateTables);
        }

        var pinnedDataBytes = pinnedBuilder.Build();
        if (pinnedDataBytes.Length > 8 * 1_024)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"NES MMC3/TVROM pinned R7 section overflow: {pinnedDataBytes.Length} bytes emitted, {8 * 1_024} bytes available.");
        }

        return pinnedDataBytes;
    }

    /// <summary>
    /// Writes the linked program banks, the fixed code, the R7 bank segments and the
    /// vectors into <paramref name="prg"/>, and returns the fixed code.
    /// </summary>
    private static byte[] WriteLinkedImage(NesPrgEmission emission, byte[] prg, NesPrgLinkResult linkedPrg)
    {
        var layout = emission.Plan.Layout;
        var code = linkedPrg.FixedBytes;
        foreach (var segment in linkedPrg.ProgramSegments)
        {
            segment.Bytes.CopyTo(prg, segment.PhysicalOffset);
        }

        if (code.Length > layout.FixedRuntimeSize - 6)
        {
            throw layout.EmitMmc3Foundation
                ? FixedPrgOverflow(emission, NesLinkConstraint.FixedPrg, code.Length, layout.FixedRuntimeSize - 6)
                : NesLinkConstraints.Failure(
                    NesLinkConstraint.Mapper0Prg,
                    $"NES PRG ROM overflow: {code.Length} bytes emitted, {layout.FixedRuntimeSize - 6} bytes available.");
        }

        code.CopyTo(prg, layout.FixedRuntimePhysicalOffset);
        foreach (var segment in emission.Plan.R7BankSegments)
        {
            segment.Data.CopyTo(prg, segment.PhysicalOffset);
        }

        var nmiVector = emission.UsesNmiHandler
            ? linkedPrg.Symbols[NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel].CpuAddress
            : layout.FixedRuntimeCpuBaseAddress;
        var irqVector = layout.EmitMmc3Foundation
            ? linkedPrg.Symbols[NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel].CpuAddress
            : layout.FixedRuntimeCpuBaseAddress;
        var resetVector = layout.EmitMmc3Foundation
            ? linkedPrg.Symbols[NesFixedRuntimeEmitter.Mmc3ResetLabel].CpuAddress
            : layout.FixedRuntimeCpuBaseAddress;
        SetVector(prg, layout.PrgRomSize - 6, nmiVector);
        SetVector(prg, layout.PrgRomSize - 4, resetVector);
        SetVector(prg, layout.PrgRomSize - 2, irqVector);
        return code;
    }

    private static NesPrgBuild DescribePrg(
        NesPrgEmission emission,
        byte[] prg,
        byte[] code,
        NesPrgLinkResult linkedPrg,
        byte[] pinnedDataBytes,
        NesStackUsage stackUsage)
    {
        var program = emission.Request.Program;
        var plan = emission.Plan;
        var layout = plan.Layout;
        var builder = emission.Builder;
        var runtimeCompiler = emission.RuntimeCompiler;
        int? inlinePayloadOffset = plan.InlinePayload is null
            ? null
            : linkedPrg.Symbols[PayloadLabel].CpuAddress - layout.FixedRuntimeCpuBaseAddress;
        var fixedSymbols = NesRomBuildReporter.CollectFixedSymbols(
            program,
            plan,
            linkedPrg.Symbols,
            emission.Request.MachineExtensions);
        var hasFrameLoop = emission.PlacementPlan.Units.Any(unit => unit.Phase is NesPrgPlacementPhase.Hot);
        var callAccounting = runtimeCompiler.CreateCallAccountingReport(hasFrameLoop);
        var cpuWork = emission.FrameScheduler.CreateCpuWorkReport();

        return new NesPrgBuild
        {
            Bytes = prg,
            UsedBytes = code.Length,
            InlinePayloadOffset = inlinePayloadOffset,
            PinnedDataBytes = pinnedDataBytes,
            PinnedR7Code = linkedPrg.PinnedR7Code,
            BatteryRam = runtimeCompiler.BatteryRam,
            R7Banks = NesR7BankReport.Of(plan.R7BankSegments),
            DpcmPlacements = plan.IsMmc3
                ? [.. DpcmSamples(emission.RomDataAllocator).Select(sample => new NesDpcmBuildPlacement(sample.Owner, PlacedAddress(emission.RomDataAllocator, sample), sample.Length))]
                : [],
            FixedPayloadBytes = checked(layout.FixedRuntimeSize - linkedPrg.FixedHeadroomBytes),
            FixedSymbols = fixedSymbols,
            ProgramR6Bytes = linkedPrg.ProgramBytes,
            FixedVeneerBytes = linkedPrg.FixedVeneerBytes,
            ProgramSegments = linkedPrg.ProgramSegments,
            ProgramSymbols = linkedPrg.Symbols
                .Where(pair => pair.Value.Residence is NesPrgResidence.ProgramR6)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            PlacementUnits = linkedPrg.PlacementUnits,
            CodeOwners = linkedPrg.CodeOwners,
            Functions = linkedPrg.Functions,
            FunctionEntries = linkedPrg.FunctionEntries,
            UserVariables = runtimeCompiler.UserVariables,
            SharedSdkSubroutines = NesRomBuildReporter.DescribeSharedSdkSubroutines(builder, runtimeCompiler.SdkOperationLowerer.SharedSubroutineLabels, linkedPrg.Symbols),
            FrameProfile = emission.FrameScheduler.SelectedProfile,
            FrameCpuWork = cpuWork,
            FixedHeadroomBytes = linkedPrg.FixedHeadroomBytes,
            BankPlacement = plan.LinksBankedProgram ? linkedPrg.BankPlacement : null,
            UserFunctionCalls = callAccounting,
            SharedUserBodies = NesRomBuildReporter.DescribeSharedUserBodies(builder, program.SharedBodyPlan.Bodies, linkedPrg.Symbols, plan.LinksBankedProgram ? linkedPrg.BankPlacement : null),
            UserLocalBytes = runtimeCompiler.UserLocalBytes,
            UserStorageBytes = runtimeCompiler.UserStorageBytes,
            UserStorageRange = runtimeCompiler.UserStorageRange,
            UserLocalsRange = runtimeCompiler.UserLocalsRange,
            PrgRam = BuildPrgRamUse(plan, emission.RamAllocator.Allocations, runtimeCompiler.UserStorageRange),
            StackUsage = stackUsage,
            StorageOrigins = runtimeCompiler.StorageOrigins,
            RuntimeArithmetic = RuntimeArithmeticReport.Create(runtimeCompiler.ArithmeticSequences, NesRuntimeArithmeticCosts.Table),
            CompilerStorage = runtimeCompiler.CompilerStorage,
            CodeSymbols = linkedPrg.Symbols,
            Libraries = emission.Libraries,
        };
    }

    // The save, the libraries' blocks the program's storage gave up, and what they left of it.
    private static NesPrgRamUse? BuildPrgRamUse(NesRomLayoutPlan plan, IReadOnlyList<NesRamAllocation> libraryBlocks, RuntimeRamRange userStorage)
    {
        if (!plan.Layout.HasVolatilePrgRam)
        {
            return null;
        }

        var regions = new List<NesPrgRamRegion>();
        if (plan.Layout.HasBatteryRam)
        {
            regions.Add(new NesPrgRamRegion("save", "PrgRam.Save", NesBatteryRam.Start, NesBatteryRam.PartitionedSaveBytes));
        }

        var spilled = libraryBlocks.Where(block => block.Space is NesRamSpace.PrgRam).ToArray();
        regions.AddRange(spilled.Select(block => new NesPrgRamRegion(block.Name, $"PrgRam.{block.Library}.{block.Name}", block.Start, block.Length)));
        if (userStorage.Start >= NesRuntimeMemoryLayout.PrgRam.Start)
        {
            regions.Add(new NesPrgRamRegion("user-storage", "PrgRam.UserStorage", userStorage.Start, userStorage.Length));
        }

        var overflowing = spilled.Length == 0
            ? "User storage overflows"
            : $"RAM block {string.Join(", ", spilled.Select(block => $"{block.Library}.{block.Name}"))} overflows";
        var reason = $"{overflowing} internal 2 KiB RAM, so the build selects MMC3 with 8 KiB cartridge PRG-RAM ($6000-$7FFF).";
        return new NesPrgRamUse(
            NesBatteryRam.CartridgeName,
            NesBatteryRam.Bytes,
            plan.Layout.HasBatteryRam,
            reason,
            regions);
    }

    private static byte[] PadToLength(IReadOnlyList<byte> bytes, int length)
    {
        var result = new byte[length];
        for (var index = 0; index < Math.Min(bytes.Count, length); index++)
        {
            result[index] = bytes[index];
        }

        return result;
    }

    private static void SeedMmc3SwitchableBanks(byte[] prg, IReadOnlyList<NesPrgSectionLayout> sections)
    {
        foreach (var section in sections.Where(section => section.Kind is not NesPrgSectionKind.FixedRuntime))
        {
            prg.AsSpan(section.PhysicalOffset, section.Size).Fill((byte)(0xA0 + section.PhysicalBank));
        }
    }

    // The CHR pages count as the MMC3's banks: sprites in pages 0-3, the background from page 4. The PPU sees the background
    // at $0000 and the sprites at $1000 (NesFixedRuntimeEmitter.Mmc3ChrInversion), so a mapper-0 image, which has no banks,
    // holds its two halves swapped.
    private static byte[] BuildChrRom(NesVideoProgram program, int chrRomSize, bool mapper0)
    {
        var chr = new byte[chrRomSize];
        var background = program.BackgroundImage;
        WriteBackgroundBuiltins(chr, chrPageBase: 0);
        if (background.PatternSets.Count == 0)
        {
            WriteBackgroundBuiltins(chr, chrPageBase: 4);
        }
        if (program.ObjectBanks.Count > 0)
        {
            // Every switched R0 bank repeats built-ins 1..5 and the resident R0 prefix before its own patterns (#4571).
            foreach (var (chrPage, tileData) in program.ObjectBanks)
            {
                WriteBackgroundBuiltins(chr, chrPage);
                var offset = (chrPage * 1_024) + (program.ObjectPatterns.FirstTile * NesObjectPatternTable.TileBytes);
                if (offset + tileData.Length > chr.Length)
                {
                    throw new InternalCompilerError("NES switched object CHR bank exceeds CHR ROM size.");
                }

                tileData.CopyTo(chr, offset);
            }
        }
        else if (program.ObjectPatterns.ResidentPatterns.Length != 0)
        {
            var offset = program.ObjectPatterns.FirstTile * NesObjectPatternTable.TileBytes;
            if (offset + program.ObjectPatterns.ResidentPatterns.Length > chr.Length)
            {
                throw new InternalCompilerError("NES resident object patterns exceed CHR ROM size.");
            }

            program.ObjectPatterns.ResidentPatterns.CopyTo(chr, offset);
        }

        foreach (var (chrPage, tileData) in program.ObjectWindowBanks)
        {
            var offset = chrPage * 1_024;
            if (offset + tileData.Length > chr.Length)
            {
                throw new InternalCompilerError("NES object window CHR bank exceeds CHR ROM size.");
            }

            tileData.CopyTo(chr, offset);
        }

        if (background.PatternSets.Count == 0 && program.ObjectPatterns.BackgroundPatterns.Length != 0)
        {
            // Transitional raw nametable programs (ADR 0012) reuse sequential sprite tile indexes
            // as background indexes. Copy the un-deduplicated patterns into table $0000 only when
            // no imported world owns the background working set and tilemap_set/tilemap_fill writes tiles >= 6.
            var bgOffset = (4 * 1_024) + (NesBackgroundPatternTable.FirstTile * 16);
            if (bgOffset + program.ObjectPatterns.BackgroundPatterns.Length > chr.Length)
            {
                throw new InternalCompilerError("NES background sprite tile copy exceeds CHR ROM size.");
            }

            program.ObjectPatterns.BackgroundPatterns.CopyTo(chr, bgOffset);
        }

        // The glyphs of the setup's prints, in the background table after the object patterns copied to it (#3232), or in
        // every scene's CHR set before the scene's own tiles (#3292).
        if (background.PatternSets.Count == 0)
        {
            background.GlyphPatterns.CopyTo(chr, (4 * 1_024) + (background.GlyphFirstTile * 16));
        }

        foreach (var set in background.PatternSets)
        {
            WriteBackgroundBuiltins(chr, set.ChrPageBase);
            background.GlyphPatterns.CopyTo(chr, (set.ChrPageBase * 1_024) + (background.GlyphFirstTile * 16));
            var offset = set.ChrPageBase * 1_024 + set.FirstTile * 16;
            if (offset + set.Patterns.Length > chr.Length)
            {
                throw new InternalCompilerError("NES generated background tiles exceed CHR ROM size.");
            }

            set.Patterns.CopyTo(chr, offset);
            if (set.BankedPages is { } pages)
            {
                pages.CopyTo(chr, (set.ChrPageBase + 3) * 1_024);
            }
        }

        return mapper0 ? [.. chr.AsSpan(4 * 1_024, 4 * 1_024), .. chr.AsSpan(0, 4 * 1_024)] : chr;
    }

    private static void WriteBackgroundBuiltins(byte[] chr, int chrPageBase)
    {
        var firstTile = chrPageBase * 1_024 / 16;
        for (var tile = 1; tile < BuiltinTilePatterns.Count; tile++)
        {
            for (var row = 0; row < BuiltinTilePatterns.Size; row++)
            {
                var plane0 = 0;
                var plane1 = 0;
                for (var col = 0; col < BuiltinTilePatterns.Size; col++)
                {
                    var color = BuiltinTilePatterns.PixelColor(tile, col, row);
                    var bit = 7 - col;
                    if ((color & 1) != 0) plane0 |= 1 << bit;
                    if ((color & 2) != 0) plane1 |= 1 << bit;
                }

                var offset = (firstTile + tile) * 16;
                chr[offset + row] = (byte)plane0;
                chr[offset + 8 + row] = (byte)plane1;
            }
        }
    }

    private static void SetVector(byte[] prg, int offset, ushort address)
    {
        prg[offset] = (byte)(address & 0xFF);
        prg[offset + 1] = (byte)(address >> 8);
    }

    /// <summary>
    /// The state one PRG emission carries from stage to stage: the builder, the plan, the reserved
    /// DPCM window and banked music, the frame scheduler and runtime compiler, and what the
    /// program's emission measured.
    /// </summary>
    private sealed class NesPrgEmission
    {
        public required PrgBuilder Builder { get; init; }

        public required NesRomBuildRequest Request { get; set; }

        public required NesRomLayoutPlan Plan { get; set; }

        public required bool UsePackedColumns { get; init; }

        /// <summary>The address after the pinned R7 data the program's source decides.</summary>
        public required int PinnedR7End { get; init; }

        /// <summary>Where the column prepare's pinned R7 tables start and their reserved length, when the camera prepares columns.</summary>
        public (int Start, int Length)? PinnedColumnTables { get; set; }

        /// <summary>Where the column animation table sits in Bank 1 (single-scene builds only; multi-scene builds keep each scene's tables in R6 and its header in RAM).</summary>
        public int? ColumnAnimationStart { get; set; }

        public required NesPhysicalFrameScheduler FrameScheduler { get; init; }

        public required NesRuntimeCompiler RuntimeCompiler { get; init; }

        public required NesRomDataAllocator RomDataAllocator { get; init; }

        public required NesRamAllocator RamAllocator { get; init; }

        /// <summary>What the libraries reserved and publish, which their extensions know only until another attempt starts.</summary>
        public NesLibraryState Libraries { get; set; } = NesLibraryState.Empty;

        /// <summary>The main program's placement units, analyzed once the boot code is emitted.</summary>
        public NesMainPlacementPlan PlacementPlan { get; set; } = null!;

        /// <summary>The main program's bytes, which banked R6 code could move out of fixed PRG.</summary>
        public int MovableProgramBytes { get; set; }

        /// <summary>
        /// A four-screen board provides the capacity, but a horizontal world still has only a
        /// two-nametable working set. Do not pin or upload two unused physical nametables merely
        /// because automatic profile promotion selected TVROM.
        /// </summary>
        public int NameTableUploadByteCount => Request.Program.BackgroundImage.NameTableUploadBytes;

        public bool UsesNmiHandler =>
            Plan.IsMmc3 || UsePackedColumns || FrameScheduler.UsesFrameSignal || RuntimeCompiler.HasExtensionVBlank;
    }

    /// <summary>
    /// Scoped to one <see cref="BuildWithReport"/> call: reuses already-emitted MMC3 PRG builders (and fixed-PRG
    /// capacity failures) across board-size escalations when every input to code/data emission is unchanged.
    /// </summary>
    private sealed class NesPrgEmissionCache
    {
        internal sealed record Entry(NesPrgEmission? Emission, int FixedPayloadBeforeTrailer, NesLinkCapacityException? Failure);

        private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

        internal bool TryGet(string key, out Entry entry) => entries.TryGetValue(key, out entry!);

        internal void RecordEmission(string key, NesPrgEmission emission, int fixedPayloadBeforeTrailer) =>
            entries[key] = new Entry(emission, fixedPayloadBeforeTrailer, null);

        internal void RecordFailure(string key, NesLinkCapacityException failure) =>
            entries[key] = new Entry(null, 0, failure);

        internal static string KeyOf(
            NesRomBuildRequest request,
            NesRomLayoutPlan plan,
            bool canPromoteUserStorage,
            int batteryRamBytes,
            int sharedBodyCallCycles)
        {
            var sb = new System.Text.StringBuilder(160);
            sb.Append((int)plan.ProgramLinkMode).Append('|')
              .Append((int)plan.R7DataMode).Append('|')
              .Append(canPromoteUserStorage ? '1' : '0').Append('|')
              .Append(plan.Layout.HasBatteryRam ? '1' : '0').Append('|')
              .Append(plan.Layout.HasVolatilePrgRam ? '1' : '0').Append('|')
              .Append(plan.Layout.UseFourScreenNametables ? '1' : '0').Append('|')
              .Append(batteryRamBytes).Append('|')
              .Append(sharedBodyCallCycles).Append('|')
              .Append((int)request.Program.SharedBodyRoom).Append('|')
              .Append(plan.UserStorageRange.Start).Append(':').Append(plan.UserStorageRange.Length).Append('|')
              .Append(plan.IncludeResidentData ? '1' : '0').Append('|')
              .Append(plan.UsesSeparateTables ? '1' : '0').Append('|')
              .Append(plan.EmitsColumnAnimationTables ? '1' : '0').Append('|')
              .Append(plan.HasStraddlingVisualPlanes ? '1' : '0').Append('|')
              .Append(plan.PayloadByteCount).Append('|');

            foreach (var segment in plan.ExtensionR6Segments)
            {
                sb.Append(segment.Owner).Append(':').Append(segment.PhysicalBank).Append(',').Append(segment.PhysicalOffset).Append(';');
            }

            sb.Append('|');
            foreach (var entry in plan.MultiBankReadPlacements.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                sb.Append(entry.Key).Append(':');
                foreach (var segment in entry.Value.Segments)
                {
                    sb.Append(segment.PhysicalBank).Append(',').Append(segment.PhysicalOffset).Append(';');
                }
            }

            sb.Append('|');
            if (plan.PayloadPlacement is { } payload)
            {
                foreach (var segment in payload.Segments)
                {
                    sb.Append(segment.PhysicalBank).Append(',').Append(segment.PhysicalOffset).Append(';');
                }
            }

            sb.Append('|');
            foreach (var packed in plan.AdditionalPayloads)
            {
                foreach (var segment in packed.Placement.Segments)
                {
                    sb.Append(segment.PhysicalBank).Append(',').Append(segment.PhysicalOffset).Append(';');
                }

                sb.Append('/');
            }

            // The R7 bank segments' banks and offsets: data built against them, such as far addresses, may reach the code.
            sb.Append('|');
            foreach (var segment in plan.R7BankSegments)
            {
                sb.Append(segment.PhysicalBank).Append(',').Append(segment.PhysicalOffset).Append(';');
            }

            return sb.ToString();
        }
    }
}
