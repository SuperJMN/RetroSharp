using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>
/// What one build of a program links, whatever cartridge the selector tries: the program, its
/// packed world and the test-only capacity.
/// </summary>
internal sealed record NesRomBuildRequest(
    NesVideoProgram Program,
    bool UseFourScreenNametables,
    byte[]? PayloadBytes,
    bool ShareRepeatedSdkOperations,
    NesProgramCapacity Capacity)
{
    public MachineExtensionSet<NesMachineExtension> MachineExtensions { get; init; } = MachineExtensionSet<NesMachineExtension>.Empty;
}

/// <summary>One relocatable data segment placed into an MMC3 R6 bank by <see cref="NesRomLayoutPlanner"/>.</summary>
internal sealed record NesR6PlacedSegment(
    string Owner,
    int PhysicalBank,
    int PhysicalOffset,
    int BankOffset,
    byte[] Data,
    IReadOnlyDictionary<string, ushort> Labels);

/// <summary>One segment placed into a switchable R7 bank by <see cref="NesRomLayoutPlanner"/>, built once every R7 bank and DPCM sample is placed.</summary>
internal sealed record NesR7PlacedSegment(
    string Owner,
    int PhysicalBank,
    int PhysicalOffset,
    int BankOffset,
    byte[] Data)
{
    public ushort CpuAddress => checked((ushort)(NesR7Window.CpuAddress + BankOffset));
}

/// <summary>
/// A world after the first of a program that packs its worlds (#2267, #4572): its pack in R6 banks of its own and
/// its runtime plan. Per-scene variable tables are submitted via <see cref="NesMachineExtension.CollectRomData"/> and
/// bin-packed into shared R6 banks by <see cref="NesRomLayoutPlanner"/>, while Bank 1 (pinned R7) stays shared.
/// </summary>
internal sealed record NesPlacedPayload(
    string Owner,
    NesR6PagedPlacement Placement);

/// <summary>
/// Where one link attempt puts everything that does not depend on the emitted code: the cartridge
/// layout, the world data and the R7 banks in the R6 pool, the MMC3 DPCM samples, and the pool banks left
/// for a banked program.
/// </summary>
internal sealed record NesRomLayoutPlan
{
    public required NesCartridgeLayout Layout { get; init; }

    public required NesProgramLinkMode ProgramLinkMode { get; init; }

    public required NesR7DataMode R7DataMode { get; init; }

    public required byte[]? PayloadBytes { get; init; }

    public required INesPackedRuntimePlan? PayloadRuntime { get; init; }

    public required NesR6PagedPlacement? PayloadPlacement { get; init; }

    public required bool IncludeResidentData { get; init; }

    /// <summary>The worlds after the first, in a program that packs its worlds; empty otherwise.</summary>
    public IReadOnlyList<NesPlacedPayload> AdditionalPayloads { get; init; } = [];

    /// <summary>ROM data collected from machine extensions during planning, including resolved R6 label placements.</summary>
    public required NesRomDataAllocator RomDataAllocator { get; init; }

    /// <summary>Relocatable R6 segments placed by <see cref="NesRomLayoutPlanner"/> from <see cref="NesMachineExtension.CollectRomData"/>.</summary>
    public IReadOnlyList<NesR6PlacedSegment> ExtensionR6Segments { get; init; } = [];

    /// <summary>Multi-bank (&gt; 8 KiB) R6 paged placements for banked ROM data tables read by <c>bank_read</c>.</summary>
    public IReadOnlyDictionary<string, NesR6PagedPlacement> MultiBankReadPlacements { get; init; } = new Dictionary<string, NesR6PagedPlacement>();

    /// <summary>Whether any packed scene has animated cells in its column rows, so column prepare stamps them and column animation tables are emitted.</summary>
    public required bool EmitsColumnAnimationTables { get; init; }

    /// <summary>
    /// Whether multiple packed activation scenes share the single pinned R7 bank (bank 1), storing per-scene
    /// column attributes, straddling visual plane copies, and column animation tables in R6 and keeping the
    /// active scene's pack banks and table pointers in RAM (#4572).
    /// </summary>
    public required bool UsesSeparateTables { get; init; }

    /// <summary>
    /// Whether per-scene packed tables carry straddling visual plane copies, so column preparation resolves
    /// relative copy offsets against the active scene's plane copies pointer the library keeps in RAM.
    /// </summary>
    public required bool HasStraddlingVisualPlanes { get; init; }

    /// <summary>The segments placed into switchable R7 banks, built.</summary>
    public IReadOnlyList<NesR7PlacedSegment> R7BankSegments { get; init; } = [];

    /// <summary>The R6 pool banks a banked program may take, after the world and the R7 banks.</summary>
    public required IReadOnlyList<NesPrgSectionLayout> ProgramBanks { get; init; }

    public required int OccupiedDataBankCount { get; init; }

    public int R7BankCount => R7BankSegments.Select(segment => segment.PhysicalBank).Distinct().Count();

    public int R7BankBytes => R7BankSegments.Sum(segment => segment.Data.Length);

    /// <summary>The packed world linked into fixed PRG, when no R6 placement holds it.</summary>
    public byte[]? InlinePayload => PayloadPlacement is null ? PayloadBytes : null;

    public int PayloadByteCount => PayloadBytes?.Length ?? 0;

    public bool IsMmc3 => Layout.EmitMmc3Foundation;

    public bool LinksBankedProgram => ProgramLinkMode is NesProgramLinkMode.BankedR6;

    /// <summary>The <c>user-storage</c> RAM range for this link attempt (internal page 1, PRG-RAM, or test override).</summary>
    public required RuntimeRamRange UserStorageRange { get; init; }
}

/// <summary>
/// Plans one link attempt's layout before any code is emitted: the cartridge, CHR size, the ROM data the
/// extensions submit, the MMC3 DPCM samples, extension R6 data and paged pack placement,
/// then the R6 pool banks left for R7 banks and a banked program, in that order of priority.
/// </summary>
internal static class NesRomLayoutPlanner
{
    private const int R6WindowSize = 8 * 1_024;
    private const ushort R6WindowCpuBase = 0x8000;

    internal static NesRomLayoutPlan Plan(NesRomBuildRequest request, NesLinkAttempt attempt)
    {
        var program = request.Program;
        var payloadBytes = request.PayloadBytes;
        var layout = NesCartridgeLayout.Create(attempt.Profile, request.UseFourScreenNametables, attempt.Mmc3PrgBankCount);
        var image = program.BackgroundImage;
        if (image.MapCount != 0 && payloadBytes is not null && !image.RequiresR6)
        {
            throw new InternalCompilerError("Unexpected packed data for a resident map set.");
        }

        if (image.RequiresR6 && !layout.EmitMmc3Foundation)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0R6Banking,
                "This map set requires R6 banking, which mapper 0 does not support.");
        }

        if (program.ScrollSchedule is not null && !layout.EmitMmc3Foundation)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0ScanlineIrq,
                "A change of scroll down the picture requires the MMC3's scanline interrupt, which mapper 0 lacks.");
        }

        if (program.SavesProgress && !layout.EmitMmc3Foundation)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0BatteryRam,
                "A NES program that saves keeps its save in battery-backed PRG-RAM, which only the MMC3 board has, and mapper 0 has none.");
        }

        if (!layout.EmitMmc3Foundation && program.BankReadWork.HasMultiBankTable(R6WindowSize))
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0Prg,
                "A NES program reading a banked data table larger than 8 KiB through bank_read uses MMC3 R6 banking, which mapper 0 does not have.");
        }

        // Only an MMC3 attempt uses PRG-RAM for the program's storage (NesCartridgeSelector), as mapper 0 has none.
        if (program.SavesProgress || attempt.UsePrgRamWorkRam)
        {
            layout = layout.WithPrgRam(batteryBacked: program.SavesProgress, volatileWorkRam: attempt.UsePrgRamWorkRam);
        }

        var userStorageRange = ResolveUserStorageRange(request, layout);

        layout = WithRequiredChr(program, layout);
        ValidateLinkModes(layout, attempt);

        var payloadRuntime = payloadBytes is null
            ? null
            : CreatePackedRuntimePlan(request.MachineExtensions, payloadBytes, 0);
        var extra = image.AdditionalPayloads;
        var usesSeparateTables = layout.EmitMmc3Foundation && extra.Count > 0;
        INesPackedRuntimePlan[]? payloadRuntimes = usesSeparateTables
            ? [payloadRuntime!, .. extra.Select((payload, index) =>
                CreatePackedRuntimePlan(request.MachineExtensions, payload.Bytes, index + 1))]
            : null;

        var emitsColumnAnimationTables = payloadRuntimes is not null
            ? payloadRuntimes.Any(runtime => runtime.EmitsColumnAnimationTables)
            : payloadRuntime is { EmitsColumnAnimationTables: true };
        var hasStraddlingVisualPlanes = usesSeparateTables
            && payloadRuntime is { SupportsDirectRawVisualRead: false } baseRuntime
            && baseRuntime.ColumnPlaneCopies.Length > 0;

        var orderedR6Sections = R6Sections(layout, _ => true);
        var romDataAllocator = new NesRomDataAllocator();
        var romDataContext = new NesRomDataContext(
            layout.EmitMmc3Foundation,
            romDataAllocator,
            program.BackgroundImage.NameTableUploadBytes,
            usesSeparateTables,
            emitsColumnAnimationTables,
            hasStraddlingVisualPlanes,
            payloadRuntimes,
            banksR7Data: attempt.R7DataMode is NesR7DataMode.Banked);
        foreach (var extension in request.MachineExtensions.Extensions)
        {
            extension.CollectRomData(romDataContext);
        }

        RequireSubmittedPlacementsFit(romDataAllocator, layout, romDataContext.BanksR7Data);
        if (layout.EmitMmc3Foundation)
        {
            PlaceDpcmSamples(romDataAllocator, layout);
        }

        if (layout.EmitMmc3Foundation)
        {
            foreach (var table in program.BankReadWork.ReferencedBankedTables)
            {
                if (table.Data.Length <= R6WindowSize)
                {
                    romDataAllocator.Add(new NesRomDataBlob(table.Label, table.Data, NesRomDataPlacementKind.R6, $"banked-data:{table.FunctionName}"));
                }
            }
        }

        var extensionR6Segments = layout.EmitMmc3Foundation
            ? PlaceExtensionR6Blobs(romDataAllocator, orderedR6Sections)
            : [];
        var extensionR6Banks = extensionR6Segments.Select(segment => segment.PhysicalBank).ToHashSet();
        var multiBankReadPlacements = new Dictionary<string, NesR6PagedPlacement>(StringComparer.Ordinal);
        if (layout.EmitMmc3Foundation)
        {
            foreach (var table in program.BankReadWork.ReferencedBankedTables.Where(table => table.Data.Length > R6WindowSize))
            {
                var available = orderedR6Sections.Where(section => !extensionR6Banks.Contains(section.PhysicalBank)).ToArray();
                var needed = (table.Data.Length + R6WindowSize - 1) / R6WindowSize;
                if (available.Length < needed)
                {
                    throw NesLinkConstraints.Failure(
                        NesLinkConstraint.Mmc3R6Capacity,
                        $"NES banked data table '{table.FunctionName}' requires {needed} R6 banks ({table.Data.Length} bytes), but this board has {available.Length} free.");
                }

                var placement = NesR6PagedPlacement.Create(table.Data, available);
                multiBankReadPlacements.Add(table.Label, placement);
                foreach (var segment in placement.Segments)
                {
                    extensionR6Banks.Add(segment.PhysicalBank);
                }
            }
        }
        var payloadPlacement = layout.EmitMmc3Foundation && payloadBytes is not null
            ? NesR6PagedPlacement.Create(
                payloadBytes,
                orderedR6Sections.Where(section => !extensionR6Banks.Contains(section.PhysicalBank)).ToArray())
            : null;

        var includeResidentData = !layout.EmitMmc3Foundation ||
                                     payloadBytes is null && image.MapCount == 0;
        var occupiedDataBanks = (payloadPlacement is null ? [] : new[] { payloadPlacement })
            .SelectMany(placement => placement.Segments.Select(segment => segment.PhysicalBank))
            .Concat(extensionR6Banks)
            .ToHashSet();
        var additionalPayloads = usesSeparateTables
            ? PlaceAdditionalPayloads(extra, layout, occupiedDataBanks)
            : [];
        var r7BankSegments = PlaceR7Banks(
            romDataAllocator,
            R6Sections(layout, section => !occupiedDataBanks.Contains(section.PhysicalBank)));
        var occupiedR7Banks = r7BankSegments.Select(segment => segment.PhysicalBank).ToHashSet();
        var programBanks = attempt.ProgramLinkMode is NesProgramLinkMode.BankedR6
            ? R6Sections(
                layout,
                section => !occupiedDataBanks.Contains(section.PhysicalBank) &&
                           !occupiedR7Banks.Contains(section.PhysicalBank))
            : [];
        return new NesRomLayoutPlan
        {
            Layout = layout,
            ProgramLinkMode = attempt.ProgramLinkMode,
            R7DataMode = attempt.R7DataMode,
            PayloadBytes = payloadBytes,
            PayloadRuntime = payloadRuntime,
            PayloadPlacement = payloadPlacement,
            IncludeResidentData = includeResidentData,
            AdditionalPayloads = additionalPayloads,
            RomDataAllocator = romDataAllocator,
            ExtensionR6Segments = extensionR6Segments,
            MultiBankReadPlacements = multiBankReadPlacements,
            EmitsColumnAnimationTables = emitsColumnAnimationTables,
            UsesSeparateTables = usesSeparateTables,
            HasStraddlingVisualPlanes = hasStraddlingVisualPlanes,
            R7BankSegments = r7BankSegments,
            ProgramBanks = programBanks,
            OccupiedDataBankCount = occupiedDataBanks.Count,
            UserStorageRange = userStorageRange,
        };
    }

    private static INesPackedRuntimePlan CreatePackedRuntimePlan(
        MachineExtensionSet<NesMachineExtension> extensions,
        byte[] serializedBytes,
        int index)
    {
        return extensions.SelectSingleOrDefault(
                extension => extension.CreatePackedRuntimePlan(serializedBytes, index),
                "NES packed runtime plan")
            ?? throw new InternalCompilerError("NES packed runtime requires a registered machine extension implementing CreatePackedRuntimePlan.");
    }

    /// <summary>
    /// Best-fit decreasing bin-packing of extension-submitted R6 blobs into available 8 KiB MMC3 R6 banks:
    /// largest blobs first (tie-breaking by submission order), into the bank leaving the smallest free tail
    /// (tie-breaking by physical offset). Evaluates each relocatable blob at its assigned CPU base address
    /// and records every label's physical bank and CPU address in <paramref name="allocator"/>.
    /// </summary>
    private static NesR6PlacedSegment[] PlaceExtensionR6Blobs(
        NesRomDataAllocator allocator,
        NesPrgSectionLayout[] orderedR6Sections)
    {
        var r6Blobs = allocator.Blobs
            .Select((blob, index) => (Blob: blob, Index: index))
            .Where(entry => entry.Blob.Placement is NesRomDataPlacementKind.R6)
            .ToArray();
        if (r6Blobs.Length == 0)
        {
            return [];
        }

        var usedBytesByBank = orderedR6Sections.ToDictionary(section => section.PhysicalBank, _ => 0);
        var ordered = r6Blobs
            .OrderByDescending(entry => entry.Blob.Length)
            .ThenBy(entry => entry.Index)
            .ToArray();
        var placed = new List<(int SubmissionIndex, NesR6PlacedSegment Segment)>(ordered.Length);
        foreach (var (blob, submissionIndex) in ordered)
        {
            var requiredBytes = blob.Length;
            if (requiredBytes > R6WindowSize)
            {
                throw NesLinkConstraints.Failure(
                    NesLinkConstraint.Mmc3BlobCapacity,
                    $"NES R6 data '{blob.Owner}' requires {requiredBytes} bytes; one R6 resource bank holds {R6WindowSize} bytes.");
            }

            var section = orderedR6Sections
                .Where(candidate => usedBytesByBank[candidate.PhysicalBank] + requiredBytes <= R6WindowSize)
                .OrderBy(candidate => R6WindowSize - usedBytesByBank[candidate.PhysicalBank] - requiredBytes)
                .ThenBy(candidate => candidate.PhysicalOffset)
                .FirstOrDefault();
            if (section is null)
            {
                throw NesLinkConstraints.Failure(
                    NesLinkConstraint.Mmc3BlobCapacity,
                    $"NES R6 placement cannot place its next {requiredBytes}-byte segment '{blob.Owner}' without crossing an R6 bank; " +
                    $"{usedBytesByBank.Values.Sum()} of {orderedR6Sections.Length * R6WindowSize} resource bytes are already occupied.");
            }

            if (section.Size != R6WindowSize)
            {
                throw new InternalCompilerError(
                    $"NES R6 data placement requires a full R6 bank; physical bank {section.PhysicalBank} has {section.Size} bytes.");
            }

            var bankOffset = usedBytesByBank[section.PhysicalBank];
            var cpuBase = checked((ushort)(R6WindowCpuBase + bankOffset));
            var data = blob.Build(cpuBase);
            if (data.Length != requiredBytes)
            {
                throw new InternalCompilerError(
                    $"NES R6 data '{blob.Owner}' declared {requiredBytes} bytes but built {data.Length} bytes at ${cpuBase:X4}.");
            }

            var resolvedLabels = new Dictionary<string, ushort>(blob.Labels.Count, StringComparer.Ordinal);
            foreach (var (label, offset) in blob.Labels)
            {
                if (offset < 0 || offset > requiredBytes)
                {
                    throw new InternalCompilerError(
                        $"NES R6 label '{label}' offset {offset} is outside '{blob.Owner}' ({requiredBytes} bytes).");
                }

                var address = checked((ushort)(cpuBase + offset));
                resolvedLabels[label] = address;
                allocator.RecordPlacement(label, section.PhysicalBank, address);
            }

            if (!resolvedLabels.ContainsKey(blob.Label))
            {
                resolvedLabels[blob.Label] = cpuBase;
                allocator.RecordPlacement(blob.Label, section.PhysicalBank, cpuBase);
            }

            usedBytesByBank[section.PhysicalBank] = bankOffset + requiredBytes;
            placed.Add((
                submissionIndex,
                new NesR6PlacedSegment(
                    blob.Owner,
                    section.PhysicalBank,
                    section.PhysicalOffset + bankOffset,
                    bankOffset,
                    data,
                    resolvedLabels)));
        }

        return placed
            .OrderBy(entry => entry.SubmissionIndex)
            .Select(entry => entry.Segment)
            .ToArray();
    }

    private static RuntimeRamRange ResolveUserStorageRange(NesRomBuildRequest request, NesCartridgeLayout layout)
    {
        if (request.Capacity.UserStorageBytes is { } storageBytes)
        {
            return NesRuntimeMemoryLayout.UserStorage with { Length = storageBytes };
        }

        if (!layout.HasVolatilePrgRam)
        {
            return NesRuntimeMemoryLayout.UserStorage;
        }

        var start = layout.HasBatteryRam ? NesBatteryRam.PartitionedWorkRamStart : NesBatteryRam.Start;
        return new RuntimeRamRange("cartridge PRG-RAM user storage", start, NesRuntimeMemoryLayout.PrgRam.EndExclusive - start);
    }

    private static NesPlacedPayload[] PlaceAdditionalPayloads(
        IReadOnlyList<(string Owner, byte[] Bytes)> extra,
        NesCartridgeLayout layout,
        HashSet<int> occupiedDataBanks)
    {
        var placed = new List<NesPlacedPayload>(extra.Count);
        foreach (var (owner, bytes) in extra)
        {
            var placement = NesR6PagedPlacement.Create(
                bytes,
                R6Sections(layout, section => !occupiedDataBanks.Contains(section.PhysicalBank)));
            occupiedDataBanks.UnionWith(placement.Segments.Select(segment => segment.PhysicalBank));
            placed.Add(new NesPlacedPayload(owner, placement));
        }

        return placed.ToArray();
    }

    internal const int DpcmSampleAlignment = 64;

    /// <summary>
    /// The address a DPCM sample takes at or after <paramref name="address"/>: the next one the DMC channel can
    /// read, 64-byte aligned at or above <c>$C000</c>.
    /// </summary>
    internal static int DpcmSampleAddress(int address)
    {
        return (Math.Max(address, 0xC000) + DpcmSampleAlignment - 1) / DpcmSampleAlignment * DpcmSampleAlignment;
    }

    // Each submitted blob suits this attempt: R6 data and R7 bank segments need MMC3, and the R7 data takes the
    // attempt's mode.
    private static void RequireSubmittedPlacementsFit(NesRomDataAllocator allocator, NesCartridgeLayout layout, bool banksR7Data)
    {
        foreach (var blob in allocator.Blobs)
        {
            if (!layout.EmitMmc3Foundation && blob.Placement is NesRomDataPlacementKind.R6 or NesRomDataPlacementKind.R7Bank)
            {
                throw new InternalCompilerError(
                    $"NES {blob.Placement} data '{blob.Owner}' requires MMC3, but this build uses mapper 0.");
            }

            if (blob.Placement is NesRomDataPlacementKind.BankableR7 && banksR7Data
                || blob.Placement is NesRomDataPlacementKind.R7Bank && !banksR7Data)
            {
                throw new InternalCompilerError(
                    $"NES {blob.Placement} data '{blob.Owner}' was submitted to a link attempt that {(banksR7Data ? "banks" : "pins")} its R7 data.");
            }

            if (blob.Placement is NesRomDataPlacementKind.R7Bank
                && (string.IsNullOrEmpty(blob.R7Bank) || blob.R7BankOffset < 0 || blob.R7BankOffset + blob.Length > NesR7Window.Size))
            {
                throw new InternalCompilerError(
                    $"NES R7 bank segment '{blob.Owner}' names no bank, or does not fit in its {NesR7Window.Size}-byte bank at offset {blob.R7BankOffset}.");
            }
        }

        foreach (var bank in allocator.Blobs
                     .Where(blob => blob.Placement is NesRomDataPlacementKind.R7Bank)
                     .GroupBy(blob => blob.R7Bank!, StringComparer.Ordinal))
        {
            var ordered = bank.OrderBy(blob => blob.R7BankOffset).ToArray();
            for (var i = 1; i < ordered.Length; i++)
            {
                var previous = ordered[i - 1];
                if (ordered[i].R7BankOffset < previous.R7BankOffset + previous.Length)
                {
                    throw new InternalCompilerError(
                        $"NES R7 bank segment '{ordered[i].Owner}' at offset {ordered[i].R7BankOffset} overlaps '{previous.Owner}' " +
                        $"({previous.Length} bytes at offset {previous.R7BankOffset}) in R7 bank '{bank.Key}'.");
                }
            }
        }
    }

    /// <summary>
    /// Places the MMC3 DPCM samples in submission order from <c>$C000</c>, before the fixed runtime, each at the
    /// next address the DMC channel can read; a sample that would reach the reset trailer is a DPCM limit.
    /// </summary>
    private static void PlaceDpcmSamples(NesRomDataAllocator allocator, NesCartridgeLayout layout)
    {
        var cursor = (int)layout.FixedRuntimeCpuBaseAddress;
        foreach (var blob in allocator.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.DpcmSample))
        {
            var address = DpcmSampleAddress(cursor);
            if (address + blob.Length > layout.FixedTrailerStartAddress)
            {
                throw NesLinkConstraints.Failure(
                    NesLinkConstraint.Dpcm,
                    $"NES {layout.Name} DPCM constraint: sample '{blob.Owner}' with {blob.Length} bytes cannot fit below ${layout.FixedTrailerStartAddress:X4} after the samples ending at ${cursor:X4}.");
            }

            allocator.RecordPlacement(blob.Label, bank: -1, checked((ushort)address));
            cursor = address + blob.Length;
        }
    }

    /// <summary>
    /// Gives each named R7 bank, in the order the names first appear, the next of <paramref name="freeBanks"/>,
    /// records where each segment went, then builds the segments, which may read any R7 bank or DPCM sample
    /// placement. More names than free banks is a capacity limit a larger board can lift.
    /// </summary>
    private static NesR7PlacedSegment[] PlaceR7Banks(NesRomDataAllocator allocator, IReadOnlyList<NesPrgSectionLayout> freeBanks)
    {
        var segments = allocator.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.R7Bank).ToArray();
        var names = segments.Select(blob => blob.R7Bank!).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length > freeBanks.Count)
        {
            var owner = segments.First(blob => blob.R7Bank == names[freeBanks.Count]).Owner;
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mmc3R7BankCapacity,
                $"NES MMC3/TVROM R7 bank capacity overflow at '{owner}': {segments.Sum(blob => blob.Length)} bytes require {names.Length} R7 bank(s), but pool banks " +
                $"[{string.Join(", ", freeBanks.Select(bank => bank.PhysicalBank))}] provide {freeBanks.Count} bank(s) ({freeBanks.Count * NesR7Window.Size} bytes).");
        }

        var banks = names
            .Select((name, index) => (Name: name, Bank: freeBanks[index]))
            .ToDictionary(entry => entry.Name, entry => entry.Bank, StringComparer.Ordinal);
        foreach (var blob in segments)
        {
            allocator.RecordPlacement(blob.Label, banks[blob.R7Bank!].PhysicalBank, R7Address(blob));
        }

        return segments
            .Select(blob =>
            {
                var bank = banks[blob.R7Bank!];
                var data = blob.Build(R7Address(blob));
                if (data.Length != blob.Length)
                {
                    throw new InternalCompilerError(
                        $"NES R7 bank segment '{blob.Owner}' built {data.Length} bytes, not the {blob.Length} it declared.");
                }

                return new NesR7PlacedSegment(blob.Owner, bank.PhysicalBank, bank.PhysicalOffset + blob.R7BankOffset, blob.R7BankOffset, data);
            })
            .ToArray();

        static ushort R7Address(NesRomDataBlob blob) =>
            checked((ushort)(NesR7Window.CpuAddress + blob.R7BankOffset));
    }

    private static NesCartridgeLayout WithRequiredChr(NesVideoProgram program, NesCartridgeLayout layout)
    {
        var requiredChr = program.RequiredChrRomSize;
        if (requiredChr <= layout.ChrRomSize)
        {
            return layout;
        }

        if (!layout.EmitMmc3Foundation)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mapper0Chr,
                $"NES video resources require {requiredChr / 1_024} KiB of banked CHR; mapper 0 exposes only one 8 KiB working set.");
        }

        if (requiredChr > 256 * 1_024)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                "NES MMC3 video resources exceed the mapper's 256 KiB CHR bank-address range.");
        }

        return layout with { ChrRomSize = requiredChr };
    }

    private static void ValidateLinkModes(NesCartridgeLayout layout, NesLinkAttempt attempt)
    {
        if (attempt.ProgramLinkMode is NesProgramLinkMode.BankedR6 && !layout.EmitMmc3Foundation)
        {
            throw new InternalCompilerError("NES banked program linking requires the MMC3/TVROM cartridge layout.");
        }

        if (attempt.R7DataMode is NesR7DataMode.Banked && !layout.EmitMmc3Foundation)
        {
            throw new InternalCompilerError("NES banked R7 data linking requires the MMC3/TVROM cartridge layout.");
        }
    }

    private static NesPrgSectionLayout[] R6Sections(
        NesCartridgeLayout layout,
        Func<NesPrgSectionLayout, bool> available) =>
        layout.PrgSections
            .Where(section => section.Kind is NesPrgSectionKind.PayloadR6 && available(section))
            .OrderBy(section => section.PhysicalOffset)
            .ToArray();
}
