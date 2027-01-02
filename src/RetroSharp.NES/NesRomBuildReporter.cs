using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
namespace RetroSharp.NES;

/// <summary>
/// Describes a linked NES image for the build report: every physical PRG segment and its owner,
/// the fixed symbols tools and tests read, the shared SDK subroutines and user bodies, and the capacity
/// figures the selected cartridge reports.
/// </summary>
internal static class NesRomBuildReporter
{
    private const string R6Window = "R6 $8000-$9FFF";
    private const string Mapper0Window = "mapper-0 $8000-$FFFF";
    private const string PinnedR7Window = "R7 pinned $A000-$BFFF";
    private const string FixedWindow = "fixed $C000-$FFFF";

    internal static NesRomBuildReport BuildReport(
        NesVideoProgram program,
        NesRomLayoutPlan plan,
        NesPrgBuild prgBuild)
    {
        var layout = plan.Layout;
        var orderedSegments = CollectSegments(program, plan, prgBuild)
            .OrderBy(segment => segment.PhysicalStart)
            .ToArray();
        ValidateReportedSegments(layout, orderedSegments);
        return new NesRomBuildReport
        {
            SelectedProfile = prgBuild.FrameProfile,
            PrgRomSize = layout.PrgRomSize,
            ChrRomSize = layout.ChrRomSize,
            FixedPayloadBytes = prgBuild.FixedPayloadBytes,
            ProgramR6Bytes = prgBuild.ProgramR6Bytes,
            FixedVeneerBytes = prgBuild.FixedVeneerBytes,
            PinnedR7Bytes = prgBuild.PinnedDataBytes.Length + (prgBuild.PinnedR7Code?.Bytes.Length ?? 0),
            BootR7Bytes = layout.EmitMmc3Foundation ? 4_128 : 0,
            ResidentChrBytes = CalculateResidentChrBytes(program),
            Segments = orderedSegments,
            FixedSymbols = prgBuild.FixedSymbols,
            BankedSymbols = prgBuild.ProgramSymbols,
            PlacementUnits = prgBuild.PlacementUnits,
            UserVariables = prgBuild.UserVariables,
            RuntimeRegions = [.. DescribeRuntimeRegions(prgBuild.PrgRam)],
            SharedSdkSubroutines = prgBuild.SharedSdkSubroutines,
            CpuWork = prgBuild.FrameCpuWork,
            FixedHeadroomBytes = prgBuild.FixedHeadroomBytes,
            BankPlacement = prgBuild.BankPlacement,
            R7Banks = prgBuild.R7Banks,
            UserFunctionCalls = prgBuild.UserFunctionCalls,
            SharedUserBodies = prgBuild.SharedUserBodies,
            SharedBodies = program.SharedBodies,
            Locations = program.Locations,
            AssetWarnings = program.BackgroundImage.Warnings
                .Concat(program.ObjectPatterns.Warnings)
                .ToArray(),
            PerformanceWarnings = [.. program.LanguageWarnings, .. plan.PayloadRuntime?.SlowLookupSizeWarning() is { } warning
                ? [Diagnostics.Warning(DiagnosticCodes.SlowBankedLookup, warning)]
                : Array.Empty<Diagnostic>()],
            UserLocalBytes = prgBuild.UserLocalBytes,
            UserStorageBytes = prgBuild.UserStorageBytes,
            UserStorageRange = prgBuild.UserStorageRange,
            UserLocalsRange = prgBuild.UserLocalsRange,
            PrgRam = prgBuild.PrgRam,
            StackUsage = prgBuild.StackUsage,
            StorageOrigins = prgBuild.StorageOrigins,
            Libraries = prgBuild.Libraries,
            ImageStartRow = program.BackgroundImage.ImageStartRow,
            RuntimeArithmetic = prgBuild.RuntimeArithmetic,
            CompilerStorage = prgBuild.CompilerStorage,
            Fonts = program.BackgroundImage.Fonts,
            ExtensionSections =
            [
                .. program.MachineExtensions.Extensions.SelectMany(extension =>
                    extension.ReportSections(program.ObjectPatterns, program.ScrollSchedule?.Reported)),
            ],
            CodeSymbols = prgBuild.CodeSymbols,
            BatteryRam = prgBuild.BatteryRam,
            CodeOwners = prgBuild.CodeOwners,
            Functions = prgBuild.Functions,
            FunctionEntries = prgBuild.FunctionEntries,
        };
    }

    /// <summary>
    /// The fixed-resident entry points of the packed world, world activation and generated ROM
    /// tables, by label, that the runtime ABI and tests read.
    /// </summary>
    internal static Dictionary<string, ushort> CollectFixedSymbols(
        NesVideoProgram program,
        NesRomLayoutPlan plan,
        IReadOnlyDictionary<string, NesPrgSymbol> symbols,
        MachineExtensionSet<NesMachineExtension> machineExtensions)
    {
        var fixedSymbols = new Dictionary<string, ushort>();
        foreach (var extension in machineExtensions.Extensions)
        {
            foreach (var label in extension.ReportedFixedSymbolLabels)
            {
                if (symbols.TryGetValue(label, out var symbol))
                {
                    fixedSymbols[label] = symbol.CpuAddress;
                }
            }
        }

        foreach (var table in program.GeneratedRomTables.Values)
        {
            if (symbols.TryGetValue(table.Label, out var symbol))
            {
                fixedSymbols[table.Label] = symbol.CpuAddress;
            }
        }

        return fixedSymbols;
    }

    internal static IReadOnlyList<NesSharedUserBody> DescribeSharedUserBodies(
        PrgBuilder builder,
        IReadOnlyList<SharedBody> sharedBodies,
        IReadOnlyDictionary<string, NesPrgSymbol> symbols,
        NesProgramBankPlacementReport? bankPlacement)
    {
        var banksByUnit = bankPlacement?.Phases.ToDictionary(phase => phase.UnitName, phase => phase.PhysicalBanks, StringComparer.Ordinal);
        return sharedBodies
            .OrderBy(body => body.Name, StringComparer.Ordinal)
            .Select(body => (Function: body.Name, Label: SdkSubroutineBody.Label(body.Name)))
            .Select(body => new NesSharedUserBody(
                body.Function,
                body.Label,
                symbols[body.Label].CpuAddress,
                builder.SubroutineCallSites.GetValueOrDefault(body.Label),
                banksByUnit?.GetValueOrDefault(NesRuntimeCompiler.SharedBodyPlacementUnitName(body.Function)) ?? []))
            .ToArray();
    }

    internal static IReadOnlyList<NesSharedSdkSubroutine> DescribeSharedSdkSubroutines(
        PrgBuilder builder,
        IReadOnlyList<string> sharedSubroutineLabels,
        IReadOnlyDictionary<string, NesPrgSymbol> symbols) =>
        sharedSubroutineLabels
            .Order(StringComparer.Ordinal)
            .Select(label => new NesSharedSdkSubroutine(label, symbols[label].CpuAddress, builder.SubroutineCallSites.GetValueOrDefault(label)))
            .ToArray();

    private static List<NesRomBuildSegment> CollectSegments(
        NesVideoProgram program,
        NesRomLayoutPlan plan,
        NesPrgBuild prgBuild)
    {
        var layout = plan.Layout;
        var segments = new List<NesRomBuildSegment>();
        AddExtensionR6Segments(segments, plan);
        AddMultiBankReadSegments(segments, program, plan);
        if (plan.PayloadPlacement is { } payloadPlacement)
        {
            foreach (var segment in payloadPlacement.Segments)
            {
                segments.Add(new NesRomBuildSegment(
                    $"{program.BackgroundImage.PayloadName}:default",
                    R6Window,
                    segment.RelativeOffset,
                    segment.PhysicalOffset,
                    segment.Length,
                    segment.PhysicalBank,
                    segment.CpuAddress));
            }

            foreach (var payload in plan.AdditionalPayloads)
            {
                foreach (var segment in payload.Placement.Segments)
                {
                    segments.Add(new NesRomBuildSegment(payload.Owner, R6Window,
                        segment.RelativeOffset, segment.PhysicalOffset, segment.Length, segment.PhysicalBank, segment.CpuAddress));
                }
            }

            AddMmc3BootReportSegments(segments, layout);
            AddMmc3PinnedReportSegments(segments, program, plan, prgBuild);
            AddFixedReportSegments(segments, layout, prgBuild);
        }
        else if (plan.PayloadBytes is { } payloadBytes && prgBuild.InlinePayloadOffset is { } inlineOffset)
        {
            AddInlinePayloadSegments(segments, program.BackgroundImage.PayloadName, prgBuild, payloadBytes.Length, inlineOffset);
        }
        else if (layout.EmitMmc3Foundation)
        {
            AddMmc3BootReportSegments(segments, layout);
            AddMmc3PinnedReportSegments(segments, program, plan, prgBuild);
            AddFixedReportSegments(segments, layout, prgBuild);
        }
        else
        {
            AddReportSegment(
                segments,
                "fixed:runtime-data-dpcm-vectors",
                Mapper0Window,
                relativeOffset: -1,
                layout.FixedRuntimePhysicalOffset,
                prgBuild.UsedBytes,
                layout.FixedRuntimeCpuBaseAddress);
        }

        AddR7BankSegments(segments, prgBuild);
        AddProgramSegments(segments, prgBuild);
        AddReportSegment(
            segments,
            "fixed:vectors",
            layout.EmitMmc3Foundation ? FixedWindow : Mapper0Window,
            relativeOffset: -1,
            layout.PrgRomSize - 6,
            6,
            0xFFFA);
        return segments;
    }

    private static void AddExtensionR6Segments(ICollection<NesRomBuildSegment> segments, NesRomLayoutPlan plan)
    {
        foreach (var segment in plan.ExtensionR6Segments)
        {
            segments.Add(new NesRomBuildSegment(
                segment.Owner,
                R6Window,
                segment.BankOffset,
                segment.PhysicalOffset,
                segment.Data.Length,
                segment.PhysicalBank,
                checked((ushort)(0x8000 + segment.BankOffset))));
        }
    }

    private static void AddMultiBankReadSegments(
        ICollection<NesRomBuildSegment> segments,
        NesVideoProgram program,
        NesRomLayoutPlan plan)
    {
        if (plan.MultiBankReadPlacements.Count == 0)
        {
            return;
        }

        var tableNamesByLabel = program.BankReadWork.ReferencedBankedTables
            .ToDictionary(table => table.Label, table => table.FunctionName, StringComparer.Ordinal);
        foreach (var (label, placement) in plan.MultiBankReadPlacements.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var owner = tableNamesByLabel.TryGetValue(label, out var tableName)
                ? $"banked-data:{tableName}"
                : $"banked-data:{label}";
            foreach (var segment in placement.Segments)
            {
                segments.Add(new NesRomBuildSegment(
                    owner,
                    R6Window,
                    segment.RelativeOffset,
                    segment.PhysicalOffset,
                    segment.Length,
                    segment.PhysicalBank,
                    segment.CpuAddress));
            }
        }
    }

    private static void AddInlinePayloadSegments(
        ICollection<NesRomBuildSegment> segments,
        string payloadName,
        NesPrgBuild prgBuild,
        int payloadLength,
        int inlineOffset)
    {
        AddReportSegment(
            segments,
            $"fixed:before-{payloadName}",
            Mapper0Window,
            relativeOffset: -1,
            physicalStart: 0,
            length: inlineOffset,
            cpuAddress: 0x8000);
        AddReportSegment(
            segments,
            $"{payloadName}:default",
            Mapper0Window,
            relativeOffset: 0,
            physicalStart: inlineOffset,
            length: payloadLength,
            cpuAddress: checked((ushort)(0x8000 + inlineOffset)));
        AddReportSegment(
            segments,
            $"fixed:after-{payloadName}",
            Mapper0Window,
            relativeOffset: -1,
            physicalStart: inlineOffset + payloadLength,
            length: prgBuild.UsedBytes - inlineOffset - payloadLength,
            cpuAddress: checked((ushort)(0x8000 + inlineOffset + payloadLength)));
    }

    private static void AddR7BankSegments(ICollection<NesRomBuildSegment> segments, NesPrgBuild prgBuild)
    {
        foreach (var segment in prgBuild.R7Banks?.Segments ?? [])
        {
            segments.Add(new NesRomBuildSegment(
                segment.Owner,
                "R7 bank $A000-$BFFF",
                RelativeOffset: -1,
                segment.PhysicalOffset,
                segment.Data.Length,
                segment.PhysicalBank,
                segment.CpuAddress));
        }
    }

    private static void AddProgramSegments(ICollection<NesRomBuildSegment> segments, NesPrgBuild prgBuild)
    {
        var programRelativeOffset = 0;
        for (var index = 0; index < prgBuild.ProgramSegments.Count; index++)
        {
            var programSegment = prgBuild.ProgramSegments[index];
            AddReportSegment(
                segments,
                $"program:r6:{index}",
                "R6 program $8000-$9FFF",
                programRelativeOffset,
                programSegment.PhysicalOffset,
                programSegment.Bytes.Length,
                programSegment.CpuAddress);
            programRelativeOffset += programSegment.Bytes.Length;
        }
    }

    private static IReadOnlyList<NesRuntimeRegion> DescribeRuntimeRegions(NesPrgRamUse? prgRam)
    {
        var regions = new List<NesRuntimeRegion>();
        if (prgRam is not null)
        {
            const string owner = nameof(NesRuntimeMemoryLayout.PrgRam);
            foreach (var region in prgRam.Regions)
            {
                regions.Add(new NesRuntimeRegion(region.RuntimeRegionName, region.Start, region.Bytes, owner));
            }
        }

        return regions;
    }

    private static void ValidateReportedSegments(
        NesCartridgeLayout layout,
        IReadOnlyList<NesRomBuildSegment> segments)
    {
        foreach (var segment in segments)
        {
            if (segment.PhysicalStart < 0 || segment.Length <= 0 ||
                segment.PhysicalStart + segment.Length > layout.PrgRomSize)
            {
                throw new InternalCompilerError(
                    $"NES {layout.Name} section '{segment.Owner}' is outside the {layout.PrgRomSize}-byte PRG image.");
            }
        }

        foreach (var pair in segments.Zip(segments.Skip(1)))
        {
            if (pair.First.PhysicalStart + pair.First.Length > pair.Second.PhysicalStart)
            {
                throw new InternalCompilerError(
                    $"NES {layout.Name} sections '{pair.First.Owner}' and '{pair.Second.Owner}' overlap in physical PRG.");
            }
        }
    }

    private static int CalculateResidentChrBytes(NesVideoProgram program)
    {
        var spriteEnd = (program.ObjectPatterns.FirstTile + program.ObjectPatterns.TileCount) * NesObjectPatternTable.TileBytes;

        var backgroundEnd = NesBackgroundPatternTable.FirstTile * 16;
        foreach (var set in program.BackgroundImage.PatternSets)
        {
            backgroundEnd = Math.Max(backgroundEnd, set.FirstTile * 16 + set.Patterns.Length);
        }

        return 4 * 1_024 + Math.Min(4 * 1_024, backgroundEnd);
    }

    private static void AddMmc3BootReportSegments(
        ICollection<NesRomBuildSegment> segments,
        NesCartridgeLayout layout)
    {
        var bootSection = layout.PrgSections.Single(section => section.Kind is NesPrgSectionKind.BootR7);
        AddReportSegment(
            segments,
            "boot:palette",
            "R7 boot-only $A000-$BFFF",
            relativeOffset: -1,
            bootSection.PhysicalOffset,
            32,
            NesFixedRuntimeEmitter.Mmc3BootPaletteAddress);
        AddReportSegment(
            segments,
            "boot:nametable",
            "R7 boot-only $A000-$BFFF",
            relativeOffset: -1,
            bootSection.PhysicalOffset + 32,
            4 * 1_024,
            NesFixedRuntimeEmitter.Mmc3BootNameTableAddress);
    }

    private static void AddMmc3PinnedReportSegments(
        ICollection<NesRomBuildSegment> segments,
        NesVideoProgram program,
        NesRomLayoutPlan plan,
        NesPrgBuild prgBuild)
    {
        var pinnedSection = plan.Layout.PrgSections.Single(section => section.Kind is NesPrgSectionKind.PinnedR7);
        var offset = 0;
        void AddPinned(string owner, int length)
        {
            AddReportSegment(
                segments,
                owner,
                PinnedR7Window,
                relativeOffset: -1,
                pinnedSection.PhysicalOffset + offset,
                length,
                checked((ushort)(0xA000 + offset)));
            offset += length;
        }

        if (plan.PayloadRuntime is { } runtime)
        {
            AddPinned(
                $"pinned:{program.BackgroundImage.PayloadName}-runtime-index",
                runtime.PinnedLookupDataLength(
                    program.StreamsColumnsAtRuntime,
                    includeAttributes: !plan.UsesSeparateTables));
        }

        foreach (var section in program.BackgroundImage.PinnedSections(plan.IncludeResidentData))
        {
            AddPinned(section.Owner, section.Length);
        }

        foreach (var blob in plan.RomDataAllocator.Blobs.Where(blob => blob.Placement is NesRomDataPlacementKind.PinnedR7 or NesRomDataPlacementKind.BankableR7))
        {
            AddPinned(blob.Owner, blob.Length);
        }

        if (prgBuild.PinnedColumnTableBytes > 0)
        {
            AddPinned($"pinned:{program.BackgroundImage.PayloadName}-column-tables", prgBuild.PinnedColumnTableBytes);
        }

        if (prgBuild.PinnedR7Code is { } code)
        {
            offset = code.CpuAddress - NesR7Window.CpuAddress;
            AddPinned("pinned:routines", code.Bytes.Length);
        }
    }

    private static void AddFixedReportSegments(
        ICollection<NesRomBuildSegment> segments,
        NesCartridgeLayout layout,
        NesPrgBuild prgBuild)
    {
        var cursor = layout.FixedRuntimePhysicalOffset;
        var end = checked(layout.FixedRuntimePhysicalOffset + prgBuild.UsedBytes);
        var gap = 0;
        foreach (var dpcm in prgBuild.DpcmPlacements.OrderBy(item => item.CpuAddress))
        {
            var physicalStart = checked(layout.FixedRuntimePhysicalOffset + dpcm.CpuAddress - layout.FixedRuntimeCpuBaseAddress);
            AddReportSegment(
                segments,
                $"fixed:runtime-data:{gap++}",
                FixedWindow,
                relativeOffset: -1,
                cursor,
                physicalStart - cursor,
                checked((ushort)(layout.FixedRuntimeCpuBaseAddress + cursor - layout.FixedRuntimePhysicalOffset)));
            AddReportSegment(
                segments,
                $"fixed:dpcm:{dpcm.Owner}",
                "fixed $C000-$FFF9",
                relativeOffset: -1,
                physicalStart,
                dpcm.Length,
                dpcm.CpuAddress);
            cursor = physicalStart + dpcm.Length;
        }

        AddReportSegment(
            segments,
            $"fixed:runtime-data:{gap}",
            FixedWindow,
            relativeOffset: -1,
            cursor,
            end - cursor,
            checked((ushort)(layout.FixedRuntimeCpuBaseAddress + cursor - layout.FixedRuntimePhysicalOffset)));
    }

    private static void AddReportSegment(
        ICollection<NesRomBuildSegment> segments,
        string owner,
        string window,
        int relativeOffset,
        int physicalStart,
        int length,
        ushort cpuAddress)
    {
        if (length <= 0)
        {
            return;
        }

        segments.Add(new NesRomBuildSegment(
            owner,
            window,
            relativeOffset,
            physicalStart,
            length,
            physicalStart / (8 * 1_024),
            cpuAddress));
    }
}
