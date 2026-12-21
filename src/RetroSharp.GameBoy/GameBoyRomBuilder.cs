using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;
using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.GameBoy;

internal static class GameBoyRomBuilder
{
    private const int RomOnlySize = 32 * 1024;
    private const int BankSize = 16 * 1024;
    private const int FixedBankProgramStart = GameBoyMbc1Banking.FixedBaseAddress;
    private const int BankedWindowStart = GameBoyMbc1Banking.WindowAddress;
    private const int RomOnlyPayloadLimit = GameBoyProgramPlacement.RomOnlyCapacityBytes;
    internal const int FixedBankPayloadLimit = GameBoyProgramPlacement.FixedBankCapacityBytes;
    private const byte CartridgeTypeRomOnly = 0x00;
    private const byte CartridgeTypeMbc1 = 0x01;
    internal const string PayloadLabel = "payload_default";
    private const string ProgramStartLabel = "program_start";
    private const string ProgramMainEndLabel = "program_main_end";
    internal const string ProgramBankContinuationLabel = GameBoyMbc1Banking.ContinuationLabel;
    internal const string ProgramBankJumpLabel = GameBoyMbc1Banking.FarJumpLabel;
    internal const string Mbc1FarReadByteLabel = "mbc1_far_read_byte";

    private static readonly byte[] NintendoLogo =
    [
        0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B,
        0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D,
        0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E,
        0xDC, 0xCC, 0x6E, 0xE6, 0xDD, 0xDD, 0xD9, 0x99,
        0xBB, 0xBB, 0x67, 0x63, 0x6E, 0x0E, 0xEC, 0xCC,
        0xDD, 0xDC, 0x99, 0x9F, 0xBB, 0xB9, 0x33, 0x3E,
    ];

    public static byte[] Build(GameBoyVideoProgram program)
    {
        return BuildWithReport(program).Rom;
    }

    internal static GameBoyRomBuildResult BuildWithReport(
        GameBoyVideoProgram program,
        byte[]? payloadOverride = null,
        Z80FamilyProgramCapacity? programCapacity = null)
    {
        var extensions = program.MachineExtensions;
        var romData = CollectExtensionRomData(program, extensions);
        var capacity = programCapacity ?? Z80FamilyProgramCapacity.Cartridge;
        var background = program.BackgroundImage;
        var payloadBytes = payloadOverride ?? (background.UsePackedData ? background.PackedMap?.Bytes : null);
        return BuildWithReportCore(
            program,
            GameBoyReadOnlyDataPlan.Create(program, payloadOverride is not null || background.OmitColumns, romData.Allocator.Blobs),
            payloadBytes,
            packEligibleLoadTileMaps: true,
            capacity,
            extensions,
            romData);
    }

    private static GameBoyRomDataContext CollectExtensionRomData(
        GameBoyVideoProgram program,
        MachineExtensionSet<GameBoyMachineExtension> extensions)
    {
        var context = new GameBoyRomDataContext(
            new Z80FamilyRomDataAllocator(),
            program.ObjectPatterns);
        foreach (var extension in extensions.Extensions)
        {
            extension.CollectRomData(context);
        }

        return context;
    }

    internal static GameBoyRomBuildResult BuildWithReport(
        GameBoyVideoProgram program,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        byte[]? payloadBytes,
        bool packEligibleLoadTileMaps = true)
    {
        var extensions = program.MachineExtensions;
        return BuildWithReportCore(
            program,
            readOnlyDataPlan,
            payloadBytes,
            packEligibleLoadTileMaps,
            Z80FamilyProgramCapacity.Cartridge,
            extensions,
            CollectExtensionRomData(program, extensions));
    }

    private static GameBoyBankedData PrepareData(
        MachineExtensionSet<GameBoyMachineExtension> extensions, byte[] bytes,
        bool placeFlags = false, Z80FamilyRamAllocator? allocator = null) =>
        extensions.SelectSingleOrDefault(
            extension => extension.PrepareBankedData(bytes, placeFlags, allocator?.ForLibrary(extension.Id)), "Game Boy banked data")
        ?? throw new InternalCompilerError("Banked data requires a registered machine extension.");

    private static GameBoyRomBuildResult BuildWithReportCore(
        GameBoyVideoProgram program,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        byte[]? payloadBytes,
        bool packEligibleLoadTileMaps,
        Z80FamilyProgramCapacity capacity,
        MachineExtensionSet<GameBoyMachineExtension> extensions,
        GameBoyRomDataContext romData)
    {
        var romDataAllocator = romData.Allocator;
        var abiConstantGroups = extensions.Extensions.SelectMany(extension => extension.AbiConstantGroups).ToArray();
        var extraFixedSymbolLabels = extensions.Extensions.SelectMany(extension => extension.FixedSymbolLabels).ToArray();
        var data = payloadBytes is null ? null : PrepareData(extensions, payloadBytes);
        var columnTiles = data?.ColumnTiles;
        var flagBytes = data?.FlagBytes;
        GbBuilder builder;
        byte[] programBytes;
        // A program that fits in 32 KB keeps its world's planes at the top of the ROM, so its
        // collision queries and camera edges are as fast as in a larger, banked one (#1287, #1714).
        if (!program.BankReadWork.HasMultiBankTable(GameBoyBankRead.BankSize)
            && (payloadBytes is null
                || (payloadBytes.Length <= ushort.MaxValue
                    && (flagBytes?.Length ?? 0) + (columnTiles?.Length ?? 0) <= BankSize)))
        {
            var romOnlyLayout = GameBoyRomLayout.CreateRomOnly(readOnlyDataPlan, flagBytes, columnTiles, romData.Streams);
            builder = BuildPlacedProgram(
                program,
                romOnlyLayout,
                payloadBytes,
                capacity,
                extensions,
                romDataAllocator,
                out programBytes,
                out var userStorage);
            if (programBytes.Length <= capacity.UnbankedBytes(RomOnlyPayloadLimit) - romOnlyLayout.RomOnlyPlaneBytes)
            {
                var rom = new byte[RomOnlySize];
                WriteHeaderSkeleton(rom, CartridgeTypeRomOnly, romSizeCode: 0x00, userStorage.BatteryRam);
                WritePageBandHandlers(rom, userStorage.Frame, program.BackgroundImage.WindowRows);
                programBytes.CopyTo(rom, FixedBankProgramStart);
                CopyDataPlanes(romOnlyLayout, rom);
                WriteHeaderChecksums(rom);
                return new GameBoyRomBuildResult(
                    rom,
                    BuildRomOnlyReport(
                        builder,
                        program,
                        romOnlyLayout,
                        programBytes.Length,
                        payloadBytes,
                        userStorage,
                        extraFixedSymbolLabels))
                {
                    AbiConstantGroups = abiConstantGroups,
                };
            }
        }

        var packedRuntimeDirectoryBytes = data?.RuntimeDirectoryBytes;
        var bankReadOnlyData = program.BackgroundImage.Activations is not null
            || romData.BanksReadOnlyData
            || program.BankReadWork.HasMultiBankTable(GameBoyBankRead.BankSize);
        var bankedLayout = GameBoyRomLayout.CreateBankedLayout(
            program,
            readOnlyDataPlan,
            payloadBytes,
            columnTiles,
            bankReadOnlyData: bankReadOnlyData,
            packEligibleLoadTileMaps: packEligibleLoadTileMaps,
            flagBytes: flagBytes,
            packedRuntimeDirectoryBytes: packedRuntimeDirectoryBytes,
            streams: romData.Streams);
        builder = BuildPlacedProgram(
            program,
            bankedLayout,
            payloadBytes,
            capacity,
            extensions,
            romDataAllocator,
            out programBytes,
            out var bankedUserStorage);
        var programTailBanks = CalculateProgramTailBanks(builder, programBytes.Length, capacity);
        if (programTailBanks > 1)
        {
            bankReadOnlyData = true;
            bankedLayout = GameBoyRomLayout.CreateBankedLayout(
                program,
                readOnlyDataPlan,
                payloadBytes,
                columnTiles,
                bankReadOnlyData: bankReadOnlyData,
                packEligibleLoadTileMaps: packEligibleLoadTileMaps,
                flagBytes: flagBytes,
                packedRuntimeDirectoryBytes: packedRuntimeDirectoryBytes,
                streams: romData.Streams);
            builder = BuildPlacedProgram(
                program,
                bankedLayout,
                payloadBytes,
                capacity,
                extensions,
                romDataAllocator,
                out programBytes,
                out bankedUserStorage);
            programTailBanks = CalculateProgramTailBanks(builder, programBytes.Length, capacity);
        }

        EnsureSupportedProgramTailBanks(programTailBanks, bankedLayout.UsesBankedReadOnlyData);
        // The code depends on the tail banks the layout reserves (a banked read calls a shared reader once there is
        // one), so a program can need a tail bank without one and none with one (#4595). Each layout is tried once:
        // when the next one was tried, the builds cycle, and the fewest tail banks of a tried build that fits them win.
        // A layout is its tail banks and whether it was asked to bank its read-only data, the inputs the loop varies.
        var tried = new List<(GameBoyRomLayout Layout, bool BankReadOnlyData, GbBuilder Builder, byte[] Bytes, GameBoyUserStorage Storage, int Needs)>();
        while (programTailBanks != bankedLayout.ProgramTailBankCount)
        {
            tried.Add((bankedLayout, bankReadOnlyData, builder, programBytes, bankedUserStorage, programTailBanks));
            bankReadOnlyData = bankedLayout.UsesBankedReadOnlyData || programTailBanks > 1;
            if (tried.Any(build => build.Layout.ProgramTailBankCount == programTailBanks && build.BankReadOnlyData == bankReadOnlyData))
            {
                (bankedLayout, _, builder, programBytes, bankedUserStorage, _) = tried
                    .Where(build => build.Needs <= build.Layout.ProgramTailBankCount)
                    .MinBy(build => build.Layout.ProgramTailBankCount);
                programTailBanks = bankedLayout.ProgramTailBankCount;
                break;
            }

            // Inline data past the first tail bank would sit where the startup copies, which select no bank, cannot
            // read it, so a program that grows past one tail bank banks its read-only data as above.
            bankedLayout = GameBoyRomLayout.CreateBankedLayout(
                program,
                readOnlyDataPlan,
                payloadBytes,
                columnTiles,
                programTailBanks,
                bankReadOnlyData,
                packEligibleLoadTileMaps,
                flagBytes,
                packedRuntimeDirectoryBytes,
                romData.Streams);
            builder = BuildPlacedProgram(
                program,
                bankedLayout,
                payloadBytes,
                capacity,
                extensions,
                romDataAllocator,
                out programBytes,
                out bankedUserStorage);
            programTailBanks = CalculateProgramTailBanks(builder, programBytes.Length, capacity);
            EnsureSupportedProgramTailBanks(programTailBanks, bankedLayout.UsesBankedReadOnlyData);
        }

        var fixedProgramLimit = FixedProgramLimit(builder, capacity);
        var programPlacement = GameBoyProgramPlacement.Mbc1(
            programBytes.Length,
            programTailBanks,
            builder.TryLabelOffset(ProgramStartLabel, out var fixedResidentBytes) ? fixedResidentBytes : null,
            fixedProgramLimit,
            capacity.SwitchableBankBytes(BankSize),
            builder.Mbc1?.InlineDataStart);
        var programCapacity = programPlacement.CapacityBytes;
        if (programBytes.Length > programCapacity)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Generated Game Boy banked program is {programBytes.Length} bytes, but the current contiguous MBC1 program layout fits {programCapacity} bytes.");
        }

        if (programTailBanks != 0)
        {
            builder.LabelOffset(ProgramMainEndLabel);
        }

        var bankedRom = new byte[bankedLayout.RomSize];
        WriteHeaderSkeleton(bankedRom, CartridgeTypeMbc1, bankedLayout.RomSizeCode, bankedUserStorage.BatteryRam);
        WritePageBandHandlers(bankedRom, bankedUserStorage.Frame, program.BackgroundImage.WindowRows);
        CopyProgramToBankedRom(programBytes, bankedRom, programPlacement);

        if (bankedLayout.PayloadPlacement is { } payloadPlacement)
        {
            foreach (var segment in payloadPlacement.Segments)
            {
                payloadPlacement.SerializedBytes.AsSpan(segment.RelativeOffset, segment.Length).CopyTo(
                    bankedRom.AsSpan(segment.Bank * BankSize + segment.Address - BankedWindowStart, segment.Length));
            }
        }

        CopyDataPlanes(bankedLayout, bankedRom);

        foreach (var entry in bankedLayout.ReadOnlyDataPlan.Entries.Where(entry =>
                     entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked
                     && !entry.PhysicalRange.IsPhysicalAlias))
        {
            entry.Bytes.CopyTo(bankedRom.AsSpan(entry.PhysicalRange!.PhysicalStart, entry.Bytes.Length));
        }

        foreach (var placement in bankedLayout.StreamPlacements)
        {
            CopyBankedStream(bankedRom, placement);
        }

        WriteHeaderChecksums(bankedRom);
        return new GameBoyRomBuildResult(
            bankedRom,
            BuildBankedReport(
                builder,
                program,
                bankedLayout,
                bankedLayout.ReadOnlyDataPlan.ResolveInlinePlacements(builder, programPlacement.PhysicalStart),
                programBytes.Length,
                payloadBytes,
                bankedUserStorage,
                programPlacement,
                extraFixedSymbolLabels))
        {
            AbiConstantGroups = abiConstantGroups,
        };
    }

    private static void CopyBankedStream(byte[] bankedRom, GameBoyBankedStreamPlacement placement)
    {
        var physicalStart = placement.Bank * BankSize + (placement.Address - BankedWindowStart);
        placement.Data.CopyTo(bankedRom.AsSpan(physicalStart, placement.Data.Length));
    }

    private static void CopyDataPlanes(GameBoyRomLayout layout, byte[] rom)
    {
        if (layout.PayloadPlacement?.Directory is { } directory)
        {
            directory.Bytes.CopyTo(rom.AsSpan(directory.Bank * BankSize + directory.Address - BankedWindowStart, directory.Bytes.Length));
        }

        if (layout.ColumnPlacement is { } columnPlanePlacement)
        {
            columnPlanePlacement.Bytes.CopyTo(
                rom.AsSpan(
                    columnPlanePlacement.Bank * BankSize + columnPlanePlacement.Address - BankedWindowStart,
                    columnPlanePlacement.Bytes.Length));
        }

        if (layout.FlagPlacement is { } flagPlanePlacement)
        {
            flagPlanePlacement.Bytes.CopyTo(
                rom.AsSpan(
                    flagPlanePlacement.Bank * BankSize + flagPlanePlacement.Address - BankedWindowStart,
                    flagPlanePlacement.Bytes.Length));
        }
    }

    // The planes' report segments, wherever the layout placed them.
    private static void AddDataPlaneSegments(List<GameBoyRomBuildSegment> segments, GameBoyRomLayout layout, GameBoyBackgroundImage image)
    {
        if (layout.PayloadPlacement?.Directory is { } directory)
        {
            AddPhysicalSegments(
                segments,
                $"{image.PayloadName}-directory:default",
                directory.Bank * BankSize + directory.Address - BankedWindowStart,
                directory.Bytes.Length);
        }

        if (layout.ColumnPlacement is { } columnPlanePlacement)
        {
            AddPhysicalSegments(
                segments,
                $"{image.PayloadName}-column-plane:default",
                columnPlanePlacement.Bank * BankSize + columnPlanePlacement.Address - BankedWindowStart,
                columnPlanePlacement.Bytes.Length);
        }
        if (layout.FlagPlacement is { } flagPlanePlacement)
        {
            AddPhysicalSegments(
                segments,
                $"{image.PayloadName}-{image.FlagPlaneName}:default",
                flagPlanePlacement.Bank * BankSize + flagPlanePlacement.Address - BankedWindowStart,
                flagPlanePlacement.Bytes.Length);
        }
    }

    private static GameBoyRomBuildReport BuildRomOnlyReport(
        GbBuilder builder,
        GameBoyVideoProgram program,
        GameBoyRomLayout layout,
        int programLength,
        byte[]? inlinePayload,
        GameBoyUserStorage userStorage,
        IReadOnlyList<string> extraFixedSymbolLabels)
    {
        var readOnlyDataPlan = layout.ReadOnlyDataPlan.ResolveInlinePlacements(builder);
        var segments = BuildInlineProgramSegments(
            program.BackgroundImage.PayloadName,
            builder,
            layout,
            readOnlyDataPlan,
            programLength,
            inlinePayload,
            GameBoyProgramPlacement.RomOnly(programLength)).ToList();
        AddDataPlaneSegments(segments, layout, program.BackgroundImage);
        return CreateBuildReport(
            "gb-rom-only-current",
            RomOnlySize,
            segments,
            BuildFixedSymbols(builder, extraFixedSymbolLabels),
            userStorage,
            GameBoyProgramPlacement.RomOnly(programLength),
            program,
            readOnlyDataPlan).WithCodeMap(builder, GameBoyProgramPlacement.RomOnly(programLength));
    }

    private static GameBoyRomBuildReport BuildBankedReport(
        GbBuilder builder,
        GameBoyVideoProgram program,
        GameBoyRomLayout layout,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        int programLength,
        byte[]? payloadBytes,
        GameBoyUserStorage userStorage,
        GameBoyProgramPlacement programPlacement,
        IReadOnlyList<string> extraFixedSymbolLabels)
    {
        var segments = BuildInlineProgramSegments(
            program.BackgroundImage.PayloadName,
            builder,
            layout,
            readOnlyDataPlan,
            programLength,
            layout.PayloadPlacement is null ? payloadBytes : null,
            programPlacement).ToList();
        if (layout.PayloadPlacement is { } payloadPlacement)
        {
            foreach (var segment in payloadPlacement.Segments)
            {
                AddPhysicalSegments(
                    segments,
                    $"{program.BackgroundImage.PayloadName}:default",
                    segment.Bank * BankSize + segment.Address - BankedWindowStart,
                    segment.Length);
            }
        }
        AddDataPlaneSegments(segments, layout, program.BackgroundImage);
        foreach (var entry in readOnlyDataPlan.Entries
                     .Where(entry => entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked
                                     && !entry.PhysicalRange.IsPhysicalAlias)
                     .OrderBy(entry => entry.PhysicalRange!.Bank)
                     .ThenBy(entry => entry.PhysicalRange!.Address)
                     .ThenBy(entry => entry.Label, StringComparer.Ordinal))
        {
            AddPhysicalSegments(
                segments,
                entry.PhysicalRange!.ReportOwner,
                entry.PhysicalRange.PhysicalStart,
                entry.PhysicalRange.Length);
        }

        // The layout places the streams in the order they were added, each after the one before.
        foreach (var placement in layout.StreamPlacements)
        {
            AddPhysicalSegments(
                segments,
                placement.Owner,
                placement.Bank * BankSize + (placement.Address - BankedWindowStart),
                placement.Data.Length);
        }

        return CreateBuildReport(
            "gb-simple-mbc1-current",
            layout.RomSize,
            segments,
            BuildFixedSymbols(builder, extraFixedSymbolLabels),
            userStorage,
            programPlacement,
            program,
            readOnlyDataPlan).WithCodeMap(builder, programPlacement);
    }

    private static IReadOnlyList<GameBoyRomBuildSegment> BuildInlineProgramSegments(
        string payloadName,
        GbBuilder builder,
        GameBoyRomLayout layout,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        int programLength,
        byte[]? inlinePayload,
        GameBoyProgramPlacement programPlacement)
    {
        var known = new List<(int Start, int Length, string Owner)>();
        foreach (var entry in readOnlyDataPlan.PrimaryEntries)
        {
            if (entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Inline)
            {
                AddKnownInlineRange(
                    known,
                    builder,
                    entry.Label,
                    entry.PhysicalRange.Length,
                    entry.PhysicalRange.ReportOwner);
            }
        }

        if (inlinePayload is not null)
        {
            AddKnownInlineRange(known, builder, PayloadLabel, inlinePayload.Length, $"{payloadName}:default");
        }
        else if (readOnlyDataPlan.HasLegacyMapData
                 && builder.TryLabelOffset(GameBoyReadOnlyDataPlan.MapDataLabel, out var mapStart))
        {
            var nextAsset = layout.InlineStreams
                .Select(stream => builder.TryLabelOffset(stream.Label, out var offset) ? offset : int.MaxValue)
                .Concat(readOnlyDataPlan.GeneratedRomTableEntries.Select(entry => builder.TryLabelOffset(entry.Label, out var offset) ? offset : int.MaxValue))
                .Where(offset => offset > mapStart) // A table read in place sits in the fixed region, before the map.
                .Append(programLength)
                .Min();
            known.Add((mapStart, nextAsset - mapStart, "map-data:default"));
        }

        foreach (var entry in readOnlyDataPlan.GeneratedRomTableEntries)
        {
            if (entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Inline)
            {
                AddKnownInlineRange(
                    known,
                    builder,
                    entry.Label,
                    entry.PhysicalRange.Length,
                    entry.PhysicalRange.ReportOwner);
            }
        }

        foreach (var stream in layout.InlineStreams)
        {
            AddKnownInlineRange(known, builder, stream.Label, stream.Data.Length, stream.Owner);
        }

        var segments = new List<GameBoyRomBuildSegment>();
        AddPhysicalSegments(segments, "fixed-bank/header", 0, FixedBankProgramStart);
        var cursor = 0;
        foreach (var range in known.OrderBy(item => item.Start).ThenBy(item => item.Owner, StringComparer.Ordinal))
        {
            if (range.Start > cursor)
            {
                AddProgramSegments(segments, "program", programPlacement, cursor, range.Start - cursor);
            }

            AddProgramSegments(segments, range.Owner, programPlacement, range.Start, range.Length);
            cursor = checked(range.Start + range.Length);
        }

        if (cursor < programLength)
        {
            AddProgramSegments(segments, "program", programPlacement, cursor, programLength - cursor);
        }

        return segments;
    }

    // The program bytes [programOffset, programOffset + length) where the placement put them.
    private static void AddProgramSegments(
        ICollection<GameBoyRomBuildSegment> segments,
        string owner,
        GameBoyProgramPlacement placement,
        int programOffset,
        int length)
    {
        while (length > 0)
        {
            var part = Math.Min(length, placement.ContiguousBytesFrom(programOffset));
            AddPhysicalSegments(segments, owner, placement.PhysicalStart(programOffset), part);
            programOffset += part;
            length -= part;
        }
    }

    private static void AddKnownInlineRange(
        List<(int Start, int Length, string Owner)> ranges,
        GbBuilder builder,
        string label,
        int length,
        string owner)
    {
        if (builder.TryLabelOffset(label, out var offset))
        {
            ranges.Add((offset, length, owner));
        }
    }

    private static void AddPhysicalSegments(
        ICollection<GameBoyRomBuildSegment> segments,
        string owner,
        int physicalStart,
        int length)
    {
        var remaining = length;
        var current = physicalStart;
        while (remaining > 0)
        {
            var bank = current / BankSize;
            var bankOffset = current % BankSize;
            var partLength = Math.Min(remaining, BankSize - bankOffset);
            var cpuAddress = checked((ushort)(bank == 0 ? bankOffset : BankedWindowStart + bankOffset));
            segments.Add(new GameBoyRomBuildSegment(owner, current, partLength, bank, cpuAddress));
            current += partLength;
            remaining -= partLength;
        }
    }

    private static GameBoyRomBuildReport CreateBuildReport(
        string profile,
        int romSize,
        IEnumerable<GameBoyRomBuildSegment> segments,
        IReadOnlyDictionary<string, ushort> fixedSymbols,
        GameBoyUserStorage userStorage,
        GameBoyProgramPlacement programPlacement,
        GameBoyVideoProgram program,
        GameBoyReadOnlyDataPlan readOnlyDataPlan)
    {
        var ordered = segments
            .OrderBy(segment => segment.PhysicalStart)
            .ThenBy(segment => segment.Owner, StringComparer.Ordinal)
            .ToArray();
        var occupiedBanks = ordered.Select(segment => segment.Bank).Distinct().Order().ToArray();
        return new GameBoyRomBuildReport(
            profile,
            romSize,
            ordered,
            occupiedBanks,
            fixedSymbols,
            userStorage.Variables,
            userStorage.Frame.CreateCpuWorkReport(profile),
            readOnlyDataPlan)
        {
            UserLocalBytes = userStorage.UserLocalBytes,
            UserFastLocalBytes = userStorage.UserFastLocalBytes,
            UserStorageBytes = userStorage.UserStorageBytes,
            UserStorageRange = userStorage.UserStorageRange,
            UserFastLocalsRange = userStorage.UserFastLocalsRange,
            LibraryRam = userStorage.LibraryRam,
            LibraryRamSymbols = userStorage.LibraryRamSymbols,
            LibraryRamAbiAddresses = userStorage.LibraryRamAbiAddresses,
            LibraryCapacityLimits = userStorage.LibraryCapacityLimits,
            LibraryCapacityNotes = userStorage.LibraryCapacityNotes,
            StorageOrigins = userStorage.StorageOrigins,
            ProgramPlacement = programPlacement,
            RuntimeArithmetic = RuntimeArithmeticReport.Create(userStorage.ArithmeticSequences, GameBoyRuntimeArithmeticCosts.Table),
            CompilerStorage = userStorage.CompilerStorage,
            SharedBodies = program.SharedBodies,
            Fonts = program.BackgroundImage.Fonts,
            ExtensionSections = [.. program.MachineExtensions.Extensions.SelectMany(extension => extension.ReportSections(program.ObjectPatterns))],
            BatteryRam = userStorage.BatteryRam,
            Locations = program.Locations,
            Warnings = [.. program.LanguageWarnings, .. userStorage.FrameWarnings],
        };
    }

    // Where every label of the contiguous program landed, who owns each run of its code and the points
    // tools must recognize, for the build report: bank 0 and a ROM-only cartridge are fixed (no bank),
    // a switchable bank is seen at 0x4000.
    private static GameBoyRomBuildReport WithCodeMap(this GameBoyRomBuildReport report, GbBuilder builder, GameBoyProgramPlacement placement)
    {
        (int? Bank, ushort Address)? Locate(int offset)
        {
            if (offset >= placement.ProgramBytes)
            {
                return null;
            }

            var physical = placement.PhysicalStart(offset);
            var bank = physical / BankSize;
            return placement.IsRomOnly || bank == 0
                ? (null, checked((ushort)physical))
                : (bank, checked((ushort)(BankedWindowStart + (physical % BankSize))));
        }

        var symbols = new List<GameBoyCodeSymbol>(builder.Labels.Count);
        foreach (var (name, offset) in builder.Labels)
        {
            if (Locate(offset) is { } at)
            {
                symbols.Add(new GameBoyCodeSymbol(name, at.Bank, at.Address));
            }
        }

        var segments = builder.CodeSegments();
        return report with
        {
            CodeSymbols = symbols,
            CodeOwners = Z80FamilyOwnerRun.Place(builder.OwnerRuns(), Locate).ToArray(),
            Functions = segments.Costs(Locate),
            FunctionEntries = segments.Entries(Locate),
            CodeMarks = builder.Marks
                .Select(mark => (mark.Kind, At: Locate(builder.LabelOffset(mark.Label))))
                .Where(mark => mark.At is not null)
                .Select(mark => new BuildReportMark(mark.Kind, mark.At!.Value.Bank, mark.At.Value.Address))
                .ToArray(),
            BankCuts = builder.Banking.BankCuts(),
        };
    }

    private static IReadOnlyDictionary<string, ushort> BuildFixedSymbols(
        GbBuilder builder,
        IReadOnlyList<string> extraFixedSymbolLabels)
    {
        var result = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var label in new[] { Mbc1FarReadByteLabel }.Concat(extraFixedSymbolLabels))
        {
            if (builder.TryLabelAddress(label, out var address) && address < BankedWindowStart)
            {
                result[label] = address;
                // A published routine is entered from outside; this runs before WithCodeMap reads the owner runs.
                builder.Enter(label);
            }
        }

        return result;
    }

    private static int CalculateProgramTailBanks(GbBuilder builder, int programLength, Z80FamilyProgramCapacity capacity)
    {
        var fixedLimit = FixedProgramLimit(builder, capacity);
        if (programLength <= fixedLimit)
        {
            return 0;
        }

        var bankBytes = capacity.SwitchableBankBytes(BankSize);
        if (builder.Mbc1?.InlineDataStart is { } dataStart && dataStart < programLength)
        {
            // Small test banks: the data after the code starts whole banks of its own.
            return ((dataStart - fixedLimit + bankBytes - 1) / bankBytes) + ((programLength - dataStart + BankSize - 1) / BankSize);
        }

        return (programLength - fixedLimit + bankBytes - 1) / bankBytes;
    }

    // How many program bytes bank 0 holds. A banked build knows it; before one, a capacity that
    // starts the main program in a switchable bank expects bank 0 to end where the main program
    // starts, at the latest.
    private static int FixedProgramLimit(GbBuilder builder, Z80FamilyProgramCapacity capacity)
    {
        if (builder.Mbc1?.FixedPayloadLimit is { } limit)
        {
            return limit;
        }

        var fixedBankBytes = capacity.FixedBankBytes(FixedBankPayloadLimit);
        if (!capacity.MainStartsInSwitchableBank)
        {
            return fixedBankBytes;
        }

        return builder.TryLabelOffset(ProgramStartLabel, out var programStart)
            ? Math.Min(fixedBankBytes, programStart)
            : 0;
    }

    private static void EnsureSupportedProgramTailBanks(int programTailBanks, bool bankedReadOnlyData)
    {
        if (programTailBanks <= GameBoyRomLayout.MaxProgramTailBankCount)
        {
            return;
        }

        var kind = bankedReadOnlyData ? "code" : "code/data";
        throw GameBoyCapacityReportProjection.Mbc1BanksExceeded(
            programTailBanks + 1,
            $"The program alone needs bank 0 and {programTailBanks} switchable {kind} banks. ");
    }

    private static void CopyProgramToBankedRom(byte[] programBytes, byte[] bankedRom, GameBoyProgramPlacement placement)
    {
        foreach (var slice in placement.Slices())
        {
            programBytes.AsSpan(slice.ProgramOffset, slice.Length).CopyTo(bankedRom.AsSpan(slice.PhysicalStart, slice.Length));
        }
    }

    private static GbBuilder BuildPlacedProgram(
        GameBoyVideoProgram program,
        GameBoyRomLayout layout,
        byte[]? payloadBytes,
        Z80FamilyProgramCapacity capacity,
        MachineExtensionSet<GameBoyMachineExtension> extensions,
        Z80FamilyRomDataAllocator romDataAllocator,
        out byte[] programBytes,
        out GameBoyUserStorage userStorage)
    {
        var builder = BuildProgram(program, layout, payloadBytes, capacity, extensions, romDataAllocator, out userStorage);
        programBytes = builder.Build();
        return builder;
    }

    private static GbBuilder BuildProgram(
        GameBoyVideoProgram program,
        GameBoyRomLayout layout,
        byte[]? payloadBytes,
        Z80FamilyProgramCapacity capacity,
        MachineExtensionSet<GameBoyMachineExtension> extensions,
        Z80FamilyRomDataAllocator romDataAllocator,
        out GameBoyUserStorage userStorage)
    {
        var ramAllocator = Z80FamilyRamAllocator.ForLayout(GameBoyRuntimeMemoryLayout.CoreStorage.WithCapacity(capacity));
        foreach (var extension in extensions.Extensions)
        {
            extension.AllocateRam(ramAllocator.ForLibrary(extension.Id));
        }

        // The sprites before every other family, the world's included: the pass table's alignment then pads from the
        // pool's own start, not from wherever the other blocks end.
        foreach (var extension in extensions.Extensions)
        {
            extension.PrepareSprites(new GameBoySpriteSetup(
                program.ObjectPatterns,
                ramAllocator.ForLibrary(extension.Id)));
        }

        var payloadRuntime = payloadBytes is null ? null
            : PrepareData(extensions, payloadBytes, layout.FlagPlacement is not null, ramAllocator);
        var framePlan = GameBoyFramePlan.Create(program, payloadRuntime is not null && program.BackgroundImage.StreamsMap);
        var builder = layout.ProgramTailBankCount > 0
            ? new GbBuilder()
            : new GbBuilder(new Z80FamilyFlatBankingModel(GameBoyMbc1Banking.FixedBaseAddress));

        romDataAllocator.BindPlacementResolver(label =>
            layout.TryReadOnlyDataPlacement(label, out var placed)
                ? (placed.Bank, placed.Address)
                : layout.TryStreamPlacement(label, out var stream)
                    ? (stream.Bank, stream.Address)
                : builder.TryLabelAddress(label, out var address)
                    ? (0, address)
                    : null);
        var storagePlan = PlanUserVariables(program, layout, payloadRuntime, framePlan, capacity, extensions, ramAllocator, romDataAllocator);
        ramAllocator.Seal();
        var runtime = new GameBoyRuntimeCompiler(
            builder,
            program,
            layout,
            payloadRuntime,
            framePlan,
            storagePlan,
            programCapacity: capacity,
            machineExtensions: extensions,
            ramAllocator: ramAllocator,
            romDataAllocator: romDataAllocator);
        var readOnlyDataPlan = layout.ReadOnlyDataPlan;
        readOnlyDataPlan.RegisterBankedLabels(builder);

        if (layout.ProgramTailBankCount > 0)
        {
            builder.Mbc1!.EnableBankedAddressing(
                capacity.FixedBankBytes(FixedBankPayloadLimit),
                capacity.SwitchableBankBytes(BankSize),
                capacity.HasSmallSwitchableBanks(BankSize) ? BankSize : null);
        }

        builder.Emit(0xF3);                         // DI
        var initialStackPointer = GameBoyRuntimeMemoryLayout.InitialStackPointer;
        builder.Emit(0x31, (byte)initialStackPointer, (byte)(initialStackPointer >> 8)); // LD SP,end of the stack in WRAM
        EmitClearRam(builder, GameBoyRuntimeMemoryLayout.ClearedWramEnd(storagePlan, ramAllocator.StorageEndExclusive));

        EmitWaitVBlank(builder, "startup_wait_vblank", frameBoundary: true);

        builder.Emit(0xAF);                         // XOR A
        builder.StoreHighRamA(0x40); // LDH ($40),A
        if (framePlan.RetainsSprites)
        {
            EmitInstallOamDmaRoutine(builder);
        }
        builder.Emit(0x3E, program.BackgroundImage.Bgp);
        builder.StoreHighRamA(0x47); // LDH ($47),A
        builder.Emit(0x3E, program.BackgroundImage.Obp0);
        builder.StoreHighRamA(0x48); // LDH ($48),A
        builder.Emit(0x3E, program.BackgroundImage.Obp1);
        builder.StoreHighRamA(0x49); // LDH ($49),A
        if (framePlan.PublishesPalette)
        {
            GameBoyPaletteWrites.EmitBootInitialization(builder);
        }
        EmitWindowRegisters(builder, program.BackgroundImage);
        runtime.SdkOperationLowerer.MapPublication.EmitSplitInitialization();
        EmitBootScroll(builder, framePlan.PublishesScroll, runtime.Video.BootScrollX, runtime.Video.BootScrollY);

        foreach (var transfer in readOnlyDataPlan.StartupTransfers)
        {
            EmitStartupCopy(builder, layout, transfer);
        }

        EmitClearOam(builder, "clear_oam");
        runtime.EmitExtensionStartupDisplayOff();

        var lcdControl = (byte)0x97;
        if (program.UsesSplitVideoTileRegions)
        {
            lcdControl &= 0xEF; // Select signed background tile addressing at $8800-$97FF; sprites remain at $8000.
        }
        if (program.BackgroundImage.WindowRows != 0)
        {
            lcdControl |= GameBoySdkOperationLowerer.WindowLcdc; // The window, the HUD's (#1225).
        }
        if (payloadRuntime is null)
        {
            EmitTurnLcdOn(builder, program, extensions, lcdControl);
        }

        var usesMbc1Foundation = layout.ProgramTailBankCount > 0 || layout.UsesBankedReadOnlyData || layout.UsesBankedStreams || layout.UsesBankedPayload;
        runtime.EmitProgramBankInitialization(usesMbc1Foundation);
        runtime.EmitExtensionStartupBeforeProgram();

        var usesBankContinuationHelper = layout.ProgramTailBankCount > 0;
        if (usesMbc1Foundation || program.UploadsTiles || payloadRuntime is not null || framePlan.RetainsSprites
            || runtime.UsesReadOnlyDataHelpers || runtime.CallsSharedBodiesAcrossBanks || runtime.SdkOperationLowerer.CellWriteQueue.IsUsed
            || framePlan.WritesPalette || runtime.Video.HasFixedRoutines || readOnlyDataPlan.HasFixedRomTables
            || runtime.UsesBatteryRam || runtime.HasExtensionFixedRoutines)
        {
            // Boot has mapped the first switchable bank, where the program start moves when the
            // fixed region ends right at it.
            builder.JumpAbsoluteIntoSelectedBank(0xC3, ProgramStartLabel);

            // Each group records its size, so a fixed bank that overflows names what fills it.
            runtime.EmitExtensionLeadingFixedRoutines();

            if (framePlan.WritesSpriteEntries)
            {
                builder.MeasureFixedBankRoutines("sprite entry routine", () => GameBoySpriteEntries.EmitRoutine(builder));
            }

            if (framePlan.WritesPalette)
            {
                builder.MeasureFixedBankRoutines("palette write routines", () => GameBoyPaletteWrites.EmitRoutines(builder, framePlan));
            }

            if (usesMbc1Foundation)
            {
                builder.MeasureFixedBankRoutines("bank read helper", () => EmitMbc1FarReadByteHelper(builder));
            }

            if (payloadRuntime is not null)
            {
                builder.MeasureFixedBankRoutines("packed data runtime", () => runtime.EmitBankedRuntime(layout));
            }

            if (runtime.SdkOperationLowerer.TileUploads is { } uploads)
            {
                builder.MeasureFixedBankRoutines("tile upload queue", uploads.EmitRoutines);
            }

            if (usesBankContinuationHelper)
            {
                builder.MeasureFixedBankRoutines("bank continuation helpers", () =>
                {
                    builder.Mbc1!.EmitContinuationHelper();
                    builder.Mbc1.EmitFarJumpHelper();
                });
            }

            builder.MeasureFixedBankRoutines("read-only data helpers", runtime.EmitReadOnlyDataHelpers);
            runtime.EmitExtensionServiceRoutines();
            builder.MeasureFixedBankRoutines("tilemap write and scroll routines", () =>
            {
                runtime.SdkOperationLowerer.EmitTilemapWriteRoutines();
                runtime.Video.EmitRoutines();
            });
            if (runtime.CallsSharedBodiesAcrossBanks)
            {
                builder.MeasureFixedBankRoutines("shared body call helper", builder.Mbc1!.EmitSubroutineCallHelper);
            }

            builder.MeasureFixedBankRoutines("scroll restart routine", runtime.Video.EmitRestart);
            builder.MeasureFixedBankRoutines("cartridge RAM routines", runtime.EmitBatteryRamRoutines);

            // Tables a runtime index reads in place: the fixed bank keeps them mapped.
            builder.MeasureFixedBankRoutines("read-only tables", () => readOnlyDataPlan.EmitFixedRomTables(builder));

            if (runtime.HasExtensionFixedRoutines)
            {
                runtime.EmitExtensionFixedRoutinesAndData();
            }
            if (builder.Mbc1 is { HasBankedRoutines: true } banking)
            {
                builder.MeasureFixedBankRoutines("bank call helper", banking.EmitFarCallHelper);
            }

            builder.Label(ProgramStartLabel);
            if (capacity.MainStartsInSwitchableBank)
            {
                builder.Mbc1?.EndFixedRegionHere();
            }
            else
            {
                builder.Mbc1?.EnableFixedBankContinuationStub();
            }
        }

        if (payloadRuntime is not null)
        {
            payloadRuntime.EmitStartupValidation(new Z80FamilyCodeBuilderAdapter(builder));
            EmitTurnLcdOn(builder, program, extensions, lcdControl); // after packed validation
        }

        builder.Unit = "Main";
        builder.BeginOwner(BuildReportOwners.Main);
        builder.Mbc1?.EnableProgramMainJumpFixups();
        runtime.EmitMain(program.MainBlock);

        builder.Label("forever");
        builder.JumpRelative(0x18, "forever");     // JR forever
        builder.Label(ProgramMainEndLabel);

        // A jump inside a shared body that crosses banks goes through a far transfer as one of Main's does: the far
        // jump records and maps its target's bank, and the body's return maps the caller's again whatever bank the body
        // ends in.
        runtime.EmitSubroutines();
        builder.Mbc1?.DisableProgramMainJumpFixups();
        builder.BeginOwner(BuildReportOwners.Runtime);
        builder.Unit = "the program";

        // The runtime routines that left bank 0 (GameBoyMbc1Banking), in switchable banks (one per named group) after the program's code.
        builder.Mbc1?.EmitBankedRoutines();
        builder.Mbc1?.DisableBankContinuationStubs();

        if (!layout.UsesBankedReadOnlyData)
        {
            readOnlyDataPlan.EmitPrimaryInline(builder);
        }

        if (payloadBytes is not null)
        {
            if (layout.PayloadPlacement is null)
            {
                builder.Label(PayloadLabel);
                builder.Emit(payloadBytes);
            }
        }
        else
        {
            readOnlyDataPlan.EmitLegacyMapData(builder);
        }
        if (!layout.UsesBankedReadOnlyData)
        {
            readOnlyDataPlan.EmitGeneratedRomTables(builder);
        }
        foreach (var stream in layout.InlineStreams)
        {
            builder.Label(stream.Label);
            builder.Emit(stream.Data);
        }

        userStorage = new GameBoyUserStorage(runtime.UserVariables, runtime.UserLocalBytes, runtime.UserStorageBytes)
        {
            UserFastLocalBytes = runtime.UserFastLocalBytes,
            UserStorageRange = ramAllocator.RemainingStorage,
            UserFastLocalsRange = ramAllocator.RemainingFastRam ?? GameBoyRuntimeMemoryLayout.UserFastLocals,
            LibraryRam = ramAllocator.ToReservedBlocks(memoryClass => memoryClass == Z80FamilyRamClass.HighRam ? "HRAM" : "WRAM"),
            LibraryRamSymbols = [.. ramAllocator.Symbols()],
            LibraryRamAbiAddresses = [.. ramAllocator.AbiAddresses()],
            LibraryCapacityLimits = extensions.Extensions.SelectMany(extension => extension.CapacityLimits).ToArray(),
            LibraryCapacityNotes = extensions.Extensions.SelectMany(extension => extension.CapacityNotes).ToArray(),
            ArithmeticSequences = runtime.ArithmeticSequences,
            CompilerStorage = runtime.CompilerStorage,
            StorageOrigins = runtime.StorageOrigins,
            Frame = framePlan,
            FrameWarnings = [.. extensions.Extensions.SelectMany(extension => extension.FrameWarnings(framePlan))],
            BatteryRam = runtime.BatteryRam,
        };
        return builder;
    }

    private static IReadOnlyList<GameBoyRuntimeUserVariable> PlanUserVariables(
        GameBoyVideoProgram program,
        GameBoyRomLayout layout,
        GameBoyBankedData? payloadPlan,
        GameBoyFramePlan framePlan,
        Z80FamilyProgramCapacity capacity,
        MachineExtensionSet<GameBoyMachineExtension> extensions,
        Z80FamilyRamAllocator ramAllocator,
        Z80FamilyRomDataAllocator romDataAllocator)
    {
        var planner = new GameBoyRuntimeCompiler(
            new GbBuilder(),
            program,
            layout,
            payloadPlan,
            framePlan,
            isStoragePlanning: true,
            programCapacity: capacity,
            machineExtensions: extensions,
            ramAllocator: ramAllocator,
            romDataAllocator: romDataAllocator);
        planner.EmitMain(program.MainBlock);
        planner.EmitSubroutines();
        return planner.UserVariables;
    }

    private static void EmitMbc1FarReadByteHelper(GbBuilder builder)
    {
        var missLabel = builder.CreateLabel("mbc1_far_read_miss");
        var errorLabel = builder.CreateLabel("mbc1_far_read_error");
        var restoreLabel = builder.CreateLabel("mbc1_far_read_restore");

        // Private ABI: input A=bank and HL=$4000-$7FFF. Output A=data, B=status
        // (0 success, 1 miss for bank zero, 2 malformed bank/window), Z=miss/error,
        // and C=error. The actual entry bank is stacked so nested/re-entrant reads restore LIFO.
        builder.Label(Mbc1FarReadByteLabel);
        builder.LoadEFromA();
        builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.LoadCFromA();
        builder.Emit(0xC5);                         // PUSH BC (C=actual entry bank)
        builder.LoadAFromE();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, missLabel);      // JP Z,miss
        builder.CompareImmediate(32);
        builder.JumpAbsolute(0xD2, errorLabel);     // JP NC,error
        builder.LoadAFromH();
        builder.CompareImmediate(0x40);
        builder.JumpAbsolute(0xDA, errorLabel);     // JP C,error
        builder.CompareImmediate(0x80);
        builder.JumpAbsolute(0xD2, errorLabel);     // JP NC,error

        builder.LoadAFromE();
        EmitSelectRomBankFromA(builder);
        builder.LoadAFromHl();
        builder.LoadDFromA();
        builder.Emit(0x1E, 0x00);                  // LD E,0 (status=success)
        builder.LoadAImmediate(1);
        builder.CompareImmediate(0);                // Z=0,C=0 independent of data
        builder.JumpAbsolute(restoreLabel);

        builder.Label(missLabel);
        builder.LoadDImmediate(0);
        builder.Emit(0x1E, 0x01);                  // LD E,1 (status=miss)
        builder.XorA();                             // Z=1,C=0
        builder.JumpAbsolute(restoreLabel);

        builder.Label(errorLabel);
        builder.LoadDImmediate(0);
        builder.Emit(0x1E, 0x02);                  // LD E,2 (status=error)
        builder.XorA();                             // Z=1
        builder.Emit(0x37);                         // SCF => C=1

        builder.Label(restoreLabel);
        builder.Emit(0xC1);                         // POP BC (C=actual entry bank)
        builder.LoadAFromC();
        EmitSelectRomBankFromA(builder);
        builder.Emit(0x43);                         // LD B,E (returned status)
        builder.LoadAFromD();
        builder.Emit(0xC9);                         // RET
    }

    /// <summary>
    /// SCX and SCY at boot, <paramref name="x"/> and <paramref name="y"/> (GameBoyCameraStart.BootScrollX and
    /// BootScrollY), and the scroll shadow the frame boundary publishes when <paramref name="publishesScroll"/>, as frame
    /// waits write it to SCX and SCY: the boot's scroll, which a camera that restarts puts back. A loads each byte only
    /// where it differs from the one before, which the builder does not track across LDH.
    /// </summary>
    internal static void EmitBootScroll(GbBuilder builder, bool publishesScroll, int x, int y)
    {
        var (scx, scy) = (x & 0xFF, y & 0xFF);
        builder.LoadAConstant(scy);
        builder.StoreHighRamA(0x42); // LDH (SCY),A
        if (scx != scy)
        {
            builder.LoadAConstant(scx);
        }

        builder.StoreHighRamA(0x43); // LDH (SCX),A
        if (publishesScroll)
        {
            builder.StoreA(GameBoyRuntimeMemoryLayout.VBlankScroll.X);
            if (scy != scx)
            {
                builder.LoadAConstant(scy);
            }

            builder.StoreA(GameBoyRuntimeMemoryLayout.VBlankScroll.Y);
        }
    }

    internal static void EmitStartupCopy(
        GbBuilder builder,
        GameBoyRomLayout layout,
        GameBoyReadOnlyDataTransfer transfer,
        string? copyLabel = null)
    {
        var source = layout.ReadOnlyDataPlan.Entry(transfer.SourceLabel);
        var sourceLabel = source.Label;
        var length = transfer.Length;
        if (length is < 0 or > ushort.MaxValue)
        {
            throw new InternalCompilerError($"Game Boy startup data '{sourceLabel}' is too large to copy in one block.");
        }

        if (layout.TryReadOnlyDataPlacement(sourceLabel, out var placement))
        {
            EmitSelectRomBank(builder, placement.Bank);
            builder.LoadDe(placement.Address);
        }
        else
        {
            builder.LoadDe(sourceLabel);
        }

        builder.LoadHl(transfer.Destination);
        builder.LoadBc((ushort)length);
        EmitCopyLoop(builder, copyLabel ?? transfer.CopyLabel!);
    }

    private static void EmitSelectRomBank(GbBuilder builder, byte bank)
    {
        builder.LoadAImmediate(bank);
        EmitSelectRomBankFromA(builder);
    }

    internal static void EmitSelectRomBankFromA(GbBuilder builder)
    {
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
    }

    // A source wait starts before preparation and completes after publication. The budget tool also
    // needs the shorter idle interval: from the first marked poll through the read that sees VBlank.
    internal const string FrameWaitEntryMark = "frame-wait-entry";
    internal const string FrameWaitEndMark = "frame-wait-end";
    internal const string FrameWaitPollMark = "frame-wait-poll";
    internal const string FrameVBlankPollMark = "frame-vblank-poll";

    internal static void MarkHere(GbBuilder builder, string kind)
    {
        var label = builder.CreateLabel("frame_wait_boundary");
        builder.Mark(kind, label);
        builder.Label(label);
    }

    // Only the boot and camera waits that stand in for a frame wait are boundaries.
    internal static void EmitWaitVBlank(GbBuilder builder, string label, bool frameBoundary)
    {
        EmitWaitForPicture(builder, label, frameBoundary);
        EmitWaitForVBlankStart(builder, label, frameBoundary);
        if (frameBoundary)
        {
            MarkHere(builder, FrameWaitEndMark);
        }
    }

    internal static void EmitWaitForPicture(GbBuilder builder, string label, bool frameBoundary)
    {
        EmitPollLabel(builder, $"{label}_wait_visible", frameBoundary ? FrameWaitPollMark : null);
        builder.LoadHighRamA(0x44); // LDH A,($44)
        builder.Emit(0xFE, 0x90);                   // CP $90
        builder.JumpRelative(0x30, $"{label}_wait_visible"); // JR NC,label
    }

    internal static void EmitWaitForVBlankStart(GbBuilder builder, string label, bool frameBoundary)
    {
        EmitPollLabel(builder, $"{label}_wait_vblank", frameBoundary ? FrameVBlankPollMark : null);
        builder.LoadHighRamA(0x44); // LDH A,($44)
        builder.Emit(0xFE, 0x90);                   // CP $90
        builder.JumpRelative(0x38, $"{label}_wait_vblank"); // JR C,label
    }

    // The label of an LY read, marked as a frame wait's poll when the wait is at a frame boundary.
    private static void EmitPollLabel(GbBuilder builder, string label, string? kind)
    {
        if (kind is not null)
        {
            builder.Mark(kind, label);
        }

        builder.Label(label);
    }

    internal static void EmitPublishShadowOam(GbBuilder builder)
    {
        builder.Emit(
            0xCD,
            (byte)(GameBoyRuntimeMemoryLayout.Sprites.DmaRoutineAddress & 0xFF),
            (byte)(GameBoyRuntimeMemoryLayout.Sprites.DmaRoutineAddress >> 8));
    }

    // The boot turns the LCD on with lcdControl, unless a follow camera shows the one scene once it is on its
    // target (#2370): the boot then leaves the LCD off, and the follow's show restores lcdControl.
    private static void EmitTurnLcdOn(GbBuilder builder, GameBoyVideoProgram program, MachineExtensionSet<GameBoyMachineExtension> extensions, byte lcdControl)
    {
        builder.Emit(0x3E, lcdControl);
        if (program.BackgroundImage.HoldsBootDisplay)
        {
            builder.StoreA(GameBoyDisplayHoldAddresses.Required(extensions).SavedLcdc);
            return;
        }

        builder.StoreHighRamA(0x40); // LDH ($40),A
    }

    // SCX and SCY from the scroll shadow that vblank_scroll_set and the camera's application keep.
    internal static void EmitPublishScrollShadow(GbBuilder builder)
    {
        builder.LoadA(GameBoyRuntimeMemoryLayout.VBlankScroll.X);
        builder.StoreHighRamA(0x43); // LDH (SCX),A
        builder.LoadA(GameBoyRuntimeMemoryLayout.VBlankScroll.Y);
        builder.StoreHighRamA(0x42); // LDH (SCY),A
    }

    // With A = LCDC, waits for a vertical blank (LY >= 144) when the LCD is on, so the LCD may safely turn off.
    internal static void EmitWaitForVBlankWhileShown(GbBuilder builder, string labelPrefix)
    {
        builder.AndImmediate(0x80);
        var safe = builder.CreateLabel(labelPrefix + "_safe");
        builder.JumpAbsolute(0xCA, safe); // LCD already disabled.
        var wait = builder.CreateLabel(labelPrefix + "_wait");
        builder.Label(wait);
        builder.LoadHighRamA(0x44); // LY
        builder.CompareImmediate(144);
        builder.JumpAbsolute(0xDA, wait);
        builder.Label(safe);
    }

    private static readonly RuntimeRamRange HardwareOam = new("OAM", 0xFE00, 0x00A0);

    // Clears hardware OAM ($FE00..$FE9F) while the LCD is off, and shadow OAM when it is retained.
    internal static void EmitClearOam(GbBuilder builder, bool retainsSprites)
    {
        EmitZeroRamRange(builder, HardwareOam);
        if (retainsSprites)
        {
            EmitZeroRamRange(builder, GameBoyRuntimeMemoryLayout.SpriteOamShadow);
        }
    }

    private static void EmitZeroRamRange(GbBuilder builder, RuntimeRamRange range)
    {
        if (range.Length > byte.MaxValue)
        {
            throw new InternalCompilerError($"Game Boy clear range '{range.Name}' exceeds one bounded 8-bit loop.");
        }

        builder.LoadHl(range.Start);
        builder.Emit(0x06, checked((byte)range.Length)); // LD B,length
        builder.XorA();
        var loop = builder.CreateLabel("clear_oam");
        builder.Label(loop);
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ,loop
    }

    // The OAM DMA routine waits out the transfer in this many DEC A / JR NZ iterations;
    // GameBoyFramePlan counts the sprite publication from it.
    internal const byte OamDmaWaitIterations = 40;

    private static void EmitInstallOamDmaRoutine(GbBuilder builder)
    {
        // The routine runs from high RAM while DMA owns the bus, so it is Game Boy code written as
        // data; its one divergent instruction still comes from the dialect.
        byte[] routine =
        [
            0x3E, GameBoyRuntimeMemoryLayout.Sprites.OamShadowPage, // LD A,$C2
            .. builder.Dialect.StoreAHighPage(0x46).Bytes,          // LDH ($46),A
            0x3E, OamDmaWaitIterations,                          // LD A,40
            0x3D,                                                // wait: DEC A
            0x20, 0xFD,                                          // JR NZ,wait
            0xC9,                                                // RET
        ];
        for (var index = 0; index < routine.Length; index++)
        {
            builder.LoadAImmediate(routine[index]);
            builder.StoreA(checked((ushort)(GameBoyRuntimeMemoryLayout.Sprites.DmaRoutineAddress + index)));
        }
    }

    // The last line of the window in which a packed commit starts in the vertical blank it finds.
    internal const int PackedCommitWindowLastLine = 147;

    // The LY read of a packed commit's entry into the vertical blank.
    internal const string CommitAdmissionLabel = "packed_column_vblank_admission";

    // A visible line starts a wait. In VBlank the commit checks the remaining room instead.
    internal const string CommitProbeMark = "commit-probe";
    internal const string CommitAdmittedMark = "commit-admitted";

    // A packed commit enters the vertical blank it finds while LY is at most lastAdmittedLine, the last
    // line from which its work, after the publication below, still ends before line 0 (#1512); otherwise it
    // waits for the next one. With lcdMayBeOff (a program whose commits hold the LCD off, #1507) an LCD that
    // is off counts as safe: video memory is open and LY stays 0, so waiting for the vertical blank would never end.
    // Once in the vertical blank it runs publish, a frame wait's publication when a frame wait commits (#2089); an LCD
    // that is off publishes nothing, as a frame wait does while the display is held.
    internal static void EmitEnterVBlank(GbBuilder builder, int lastAdmittedLine, bool lcdMayBeOff, Action? publish)
    {
        var waitForVisible = builder.CreateLabel("packed_column_wait_for_visible");
        var waitForVBlank = builder.CreateLabel("packed_column_wait_for_vblank");
        var entered = builder.CreateLabel("packed_column_vblank_publish");
        var safe = builder.CreateLabel("packed_column_vblank_safe");
        if (lcdMayBeOff)
        {
            builder.LoadHighRamA(0x40); // LDH A,(LCDC)
            builder.AndImmediate(0x80);
            builder.JumpAbsolute(0xCA, safe); // JP Z,safe
        }

        // Every read of LY here is a frame wait's: only a frame boundary enters a commit.
        builder.RequireOneBank("a packed column transfer's entry into the vertical blank");
        EmitPollLabel(builder, builder.CreateLabel(CommitAdmissionLabel), lastAdmittedLine >= 144 ? CommitProbeMark : FrameWaitPollMark);
        builder.LoadHighRamA(0x44); // LDH A,($44)
        builder.Emit(0xFE, 0x90);                   // CP $90
        builder.JumpAbsolute(0xDA, waitForVBlank);  // JP C,waitForVBlank
        if (lastAdmittedLine >= 0x90)
        {
            // A commit that finds a vertical blank too late for its work lets it pass and waits for the next one.
            var admitted = builder.CreateLabel("packed_column_vblank_admitted");
            builder.Emit(0xFE, checked((byte)(lastAdmittedLine + 1)));
            builder.JumpAbsolute(0xD2, waitForVisible); // JP NC,waitForVisible
            builder.Mark(CommitAdmittedMark, admitted);
            builder.Label(admitted);
            builder.JumpRelative(0x18, entered); // JR entered
        }

        EmitPollLabel(builder, waitForVisible, FrameWaitPollMark);
        builder.LoadHighRamA(0x44); // LDH A,($44)
        builder.Emit(0xFE, 0x90);                   // CP $90
        builder.JumpAbsolute(0xD2, waitForVisible); // JP NC,waitForVisible

        EmitPollLabel(builder, waitForVBlank, FrameVBlankPollMark);
        builder.LoadHighRamA(0x44); // LDH A,($44)
        builder.Emit(0xFE, 0x90);                   // CP $90
        builder.JumpAbsolute(0xDA, waitForVBlank);  // JP C,waitForVBlank

        builder.Label(entered);
        if (publish is null)
        {
            // A standalone camera application has no enclosing frame wait to return to.
            MarkHere(builder, FrameWaitEndMark);
        }
        else
        {
            publish();
        }

        builder.Label(safe);
    }

    /// <summary>Copies BC bytes from (DE) to (HL), advancing both.</summary>
    internal static void EmitCopyLoop(GbBuilder builder, string label)
    {
        builder.Label(label);
        builder.Emit(0x1A);                         // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13);                         // INC DE
        builder.Emit(0x0B);                         // DEC BC
        builder.Emit(0x78);                         // LD A,B
        builder.Emit(0xB1);                         // OR C
        builder.JumpRelative(0x20, label);          // JR NZ,label
    }

    internal static void EmitClearOam(GbBuilder builder, string label)
    {
        EmitClearMemory(builder, 0xFE00, 160, label);
    }

    // The HUD is the window (#1225), which stays still whatever the camera scrolls: at boot the window starts at the
    // screen's row of the HUD's first (WY) and its left edge (WX 7). Its map, which nothing else writes, holds tile 0,
    // the blank background the HUD's cells hold before a print, from the boot ROM's clear of video memory until the
    // frame boundaries write what is printed there. A program without a HUD leaves the window off.
    private static void EmitWindowRegisters(GbBuilder builder, GameBoyBackgroundImage image)
    {
        if (image.WindowRows == 0)
        {
            return;
        }

        builder.Emit(0x3E, checked((byte)(image.PlayfieldRows * 8)));
        builder.StoreHighRamA(0x4A); // LDH (WY),A
        builder.Emit(0x3E, 7);
        builder.StoreHighRamA(0x4B); // LDH (WX),A
    }

    private static void EmitClearMemory(GbBuilder builder, ushort start, ushort length, string label)
    {
        builder.LoadHl(start);
        builder.LoadBc(length);
        builder.Label(label);
        builder.Emit(0x36, 0x00);                   // LD (HL),$00
        builder.Emit(0x23);                         // INC HL
        builder.Emit(0x0B);                         // DEC BC
        builder.Emit(0x78);                         // LD A,B
        builder.Emit(0xB1);                         // OR C
        builder.JumpRelative(0x20, label);          // JR NZ,label
    }

    /// <summary>
    /// Zeroes work RAM from $C000 through <paramref name="clearEnd"/> (the fixed runtime state plus every page of
    /// <see cref="GameBoyRuntimeMemoryLayout.UserStorage"/> the program uses), to the end of its last page, and high
    /// RAM up to the interrupt-enable register, which it leaves at zero, before anything else reads or writes them:
    /// a DMG's RAM holds whatever it powers on with, and every runtime state and every variable of the program starts
    /// at zero, as a C runtime's startup zeroes its static storage (#3265). About 12 T-cycles a byte, which the boot's
    /// first wait for a vertical blank absorbs.
    /// </summary>
    private static void EmitClearRam(GbBuilder builder, int clearEnd)
    {
        var endPage = (byte)((clearEnd + 0xFF) >> 8);
        builder.XorA();
        builder.LoadHl(0xC000);
        var workRam = builder.CreateLabel("boot_clear_wram");
        builder.Label(workRam);
        for (var store = 0; store < 8; store++)
        {
            builder.StoreAToHlIncrement();          // LD (HL+),A
        }

        builder.Emit(0x7C);                         // LD A,H
        builder.Emit(0xFE, endPage);                // CP endPage
        builder.Emit(0x3E, 0x00);                   // LD A,0, which keeps the flags
        builder.JumpRelative(0x20, workRam);        // JR NZ,workRam
        builder.Emit(0x0E, 0x80);                   // LD C,$80
        var highRam = builder.CreateLabel("boot_clear_hram");
        builder.Label(highRam);
        builder.StoreHighRamCFromA();               // LDH (C),A
        builder.Emit(0x0C);                         // INC C
        builder.JumpRelative(0x20, highRam);        // JR NZ,highRam: $FFFF, IE, is the last byte
    }

    // The video memory the boot loads from $8000. A program whose sprites and background split keeps each background
    // tile where the hardware reads its number (GameBoyBackgroundTiles): from $9000 below 128, and from $8800 past the
    // sprite tiles beyond 128 on.
    internal static byte[] BuildTileData(GameBoyVideoProgram program)
    {
        if (program.UsesSplitVideoTileRegions)
        {
            var backgrounds = BuildBackgroundTileData(program);
            var runs = BackgroundTileRuns(program).ToArray();
            var image = new byte[runs.Max(run => run.Address - 0x8000 + run.Count * 16)];
            WriteSpriteTiles(image, program);
            foreach (var run in runs)
            {
                backgrounds.AsSpan(run.Slot * 16, run.Count * 16).CopyTo(image.AsSpan(run.Address - 0x8000));
            }

            return image;
        }

        var background = program.BackgroundImage;
        var glyphs = background.GlyphPatterns;
        var tiles = new byte[((program.FirstSpriteTile + program.SpriteTileCount) * 16) + glyphs.Length];
        BuildBackgroundTileData(program).CopyTo(tiles, 0);
        if (program.WritesSpriteEntries && background.TileCount == 0)
        {
            GameBoySpriteEntries.WriteBuiltinTiles(tiles);
        }

        WriteSpriteTiles(tiles, program);
        glyphs.CopyTo(tiles, background.GlyphFirstTile * 16);
        return tiles;
    }

    // The runs of the background's tiles at boot, from tile 0, consecutive in video memory.
    internal static IEnumerable<(int Slot, int Count, ushort Address)> BackgroundTileRuns(GameBoyVideoProgram program) =>
        program.BackgroundTiles.Runs(
            0,
            GameBoyBackgroundImage.FirstTile + program.BackgroundImage.TileCount,
            program.UsesSplitVideoTileRegions);

    private static void WriteSpriteTiles(byte[] tiles, GameBoyVideoProgram program)
    {
        foreach (var run in program.ObjectPatterns.BootPatterns(program.BackgroundImage.Activations?.StartupSymbol))
        {
            run.Data.Span.CopyTo(tiles.AsSpan(run.FirstTile * 16));
        }
    }

    // The background's tiles at boot by slot, from tile 0: the glyphs, then the scenes' own.
    private static byte[] BuildBackgroundTileData(GameBoyVideoProgram program)
    {
        var background = program.BackgroundImage;
        var tiles = new byte[(GameBoyBackgroundImage.FirstTile + background.TileCount) * 16];
        background.Patterns.CopyTo(tiles, GameBoyBackgroundImage.FirstTile * 16);
        return tiles;
    }

    // A program that keeps bytes in battery-backed RAM gets an MBC1 cartridge with it, whatever its size: on a ROM of 32 KiB
    // the mapper keeps bank 1 in view, as the cartridge without one does.
    private static void WriteHeaderSkeleton(byte[] rom, byte cartridgeType, byte romSizeCode, BatteryRamUse? batteryRam)
    {
        rom[0x0100] = 0x00;                         // NOP
        rom[0x0101] = 0xC3;                         // JP $0150
        rom[0x0102] = 0x50;
        rom[0x0103] = 0x01;
        NintendoLogo.CopyTo(rom, 0x0104);

        var title = Encoding.ASCII.GetBytes("RETROSHARPGB");
        title.CopyTo(rom, 0x0134);

        rom[0x0147] = batteryRam is null ? cartridgeType : GameBoyBatteryRam.CartridgeType;
        rom[0x0148] = romSizeCode;
        rom[0x0149] = batteryRam is null ? (byte)0x00 : GameBoyBatteryRam.RamSizeCode;
        rom[0x014A] = 0x01;                         // Non-Japanese
        rom[0x014B] = 0x00;                         // No old licensee
        rom[0x014C] = 0x00;                         // Version
    }

    // The interrupt handlers of a program whose page shows over a band of rows (#3704).
    private static void WritePageBandHandlers(byte[] rom, GameBoyFramePlan frame, int windowRows)
    {
        if (frame.SplitsMap)
        {
            GameBoyPageBand.WriteHandlers(rom, windowRows);
        }
    }

    private static void WriteHeaderChecksums(byte[] rom)
    {
        var headerChecksum = 0;
        for (var i = 0x0134; i <= 0x014C; i++)
        {
            headerChecksum = headerChecksum - rom[i] - 1;
        }

        rom[0x014D] = (byte)headerChecksum;

        var globalChecksum = 0;
        for (var i = 0; i < rom.Length; i++)
        {
            if (i is 0x014E or 0x014F)
            {
                continue;
            }

            globalChecksum = (globalChecksum + rom[i]) & 0xFFFF;
        }

        rom[0x014E] = (byte)(globalChecksum >> 8);
        rom[0x014F] = (byte)(globalChecksum & 0xFF);
    }
}
