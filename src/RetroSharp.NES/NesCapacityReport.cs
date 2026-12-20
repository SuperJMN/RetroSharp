namespace RetroSharp.NES;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A group of runtime routines or tables the builder emitted into fixed PRG, and its size.</summary>
internal sealed record NesFixedBankRoutines(string Name, int Bytes);

/// <summary>
/// One PRG region an author can run out of, with the room that is left in it.
/// <see cref="CapacityBytes"/> is <see cref="UsedBytes"/> plus <see cref="HeadroomBytes"/>, which is
/// how the build itself measures the region rather than a re-derived board constant.
/// </summary>
internal sealed record NesCapacityRegion(
    string Region,
    int UsedBytes,
    int HeadroomBytes,
    int CapacityBytes,
    double UsedPercent);

/// <summary>One placement unit's phase and the R6 banks it landed in.</summary>
internal sealed record NesCapacityPhase(
    string Unit,
    string Phase,
    IReadOnlyList<int> PhysicalBanks,
    int Bytes,
    bool IsHotFramePhase);

/// <summary>One R6 program bank's occupancy.</summary>
internal sealed record NesCapacityBank(int PhysicalBank, int UsedBytes, int CapacityBytes, double UsedPercent);

/// <summary>The banked half of the program: where phases went and what R6 has left.</summary>
internal sealed record NesCapacityBankedProgram(
    NesCapacityRegion Region,
    string? HotPhaseUnit,
    int? HotPhasePhysicalBank,
    int HotPhaseBytes,
    IReadOnlyList<NesCapacityPhase> Phases,
    IReadOnlyList<NesCapacityBank> Banks);

internal sealed record NesCapacityR7Segment(
    int PhysicalBank,
    ushort CpuAddress,
    int Bytes);

/// <summary>The R7 bank segments one owner placed, and the banks they take.</summary>
internal sealed record NesCapacityR7Owner(
    string Owner,
    int Bytes,
    IReadOnlyList<int> PhysicalBanks,
    IReadOnlyList<NesCapacityR7Segment> Segments);

internal sealed record NesCapacityR7Banks(
    NesCapacityRegion Region,
    IReadOnlyList<NesCapacityR7Owner> Owners);

/// <summary>
/// Bytes an author pays for indirectly rather than by writing them. Shared SDK subroutines and
/// shared user bodies are counted, not sized: the build measures no byte total for either, and
/// this report never invents one.
/// </summary>
internal sealed record NesCapacityAttribution(
    int FixedVeneerBytes,
    int PinnedR7Bytes,
    int BootR7Bytes,
    int ProgramR6Bytes,
    int R7BankBytes,
    int ResidentChrBytes,
    int SharedSdkSubroutines,
    int SharedSdkSubroutineCallSites,
    int SharedUserBodies,
    int SharedUserBodyCallSites);

/// <summary>One user function and the bytes inline expansion spends beyond a single body.</summary>
internal sealed record NesCapacityDuplicationHolder(
    string Function,
    string Phase,
    int EmittedCopies,
    int DuplicatedBytes,
    int BodyBytes,
    int CallsPerFrame,
    bool RepeatsPerFrame);

/// <summary>
/// What inline expansion and bank placement spent on repetition. <see cref="Coverage"/> names what
/// this figure cannot see, so it is never read as total recoverable headroom.
/// </summary>
internal sealed record NesCapacityDuplication(
    int InlineDuplicatedBytes,
    int BankDuplicatedSharedBytes,
    IReadOnlyList<NesCapacityDuplicationHolder> TopFunctions,
    string Coverage);

/// <summary>One CPU-work window, named so a cycle figure is never read against the wrong budget.</summary>
internal sealed record NesCapacityCpuWindow(
    string Window,
    long CapacityCycles,
    long KnownLowerCycles,
    long? KnownUpperCycles,
    string Status,
    double? UsedPercent);

/// <summary>
/// Peak per-frame CPU work, as an observation. This report never gates on it.
/// <see cref="UncalibratedContributors"/> names the work the model cannot cost yet, which is why a
/// window's status can be <c>incomplete</c> even when its known cycles fit.
/// </summary>
internal sealed record NesCapacityCpuWork(
    string Profile,
    string Unit,
    IReadOnlyList<NesCapacityCpuWindow> Windows,
    IReadOnlyList<string> UncalibratedContributors);

/// <summary>
/// Build-time static upper bound of the NES 6502 hardware stack (<c>$01C0-$01FF</c>), proved over
/// the linked PRG image: the deepest mainline path plus the enabled interrupt handlers.
/// </summary>
internal sealed record NesCapacityStack(
    int BoundBytes,
    int CapacityBytes,
    int HeadroomBytes,
    double UsedPercent,
    int MainBytes,
    int NmiBytes,
    int IrqBytes,
    IReadOnlyList<string> DeepestCallChain);

/// <summary>
/// What a finished NES build spent, where it spent it, and how much room is left. Diagnostic only:
/// nothing here fails a build, and no field is a gate.
/// </summary>
internal sealed record NesCapacityReport(
    string Schema,
    string Target,
    CapacityBindingConstraint BindingConstraint,
    string SelectedProfile,
    int PrgRomSizeBytes,
    int ChrRomSizeBytes,
    UserLocalsCapacity Locals,
    UserLocalsCapacity? UserStorage,
    IReadOnlyList<ReservedRamBlock> LibraryRam,
    NesCapacityStack Stack,
    NesCapacityRegion FixedRegion,
    NesCapacityBankedProgram? BankedProgram,
    NesCapacityR7Banks? R7Banks,
    NesCapacityAttribution Attribution,
    NesCapacityDuplication Duplication,
    NesCapacityCpuWork CpuWork,
    IReadOnlyList<CapacityResource> Resources,
    IReadOnlyList<CapacityWarning> Warnings,
    IReadOnlyList<string> Notes);

/// <summary>
/// Projects a finished NES build into the capacity and placement report an author reads to see how
/// close the cartridge is to full and which phase is about to move.
/// </summary>
/// <remarks>
/// Everything here already exists on <see cref="NesRomBuildReport"/>; this type only names it,
/// relates each headroom figure to the resource that owns it, and raises near-cliff warnings.
/// It never measures, never changes placement, and never fails a build: the only build-time
/// failures in this area stay <see cref="NesProgramBankCapacityException"/>,
/// <see cref="FixedPrgExceeded"/> (raising <c>NES fixed-prg is exhausted</c>),
/// <see cref="NesFramePlan.RequireVideoSafeBudget"/> and the user-local overflow
/// (<see cref="CapacityExceededException"/>) raised by <see cref="NesRuntimeMemoryLayout"/>.
/// </remarks>
internal static class NesCapacityReportProjection
{
    internal const string Schema = "retrosharp.nes-capacity/v1";

    /// <summary>Headroom below this share of a region is reported as a near-cliff warning.</summary>
    internal const double NearCliffHeadroomPercent = CapacityResources.NearCliffHeadroomPercent;

    internal const string FixedRegionName = "fixed-prg";

    internal const string BankedRegionName = "program-r6";

    internal const string R7BankRegionName = "r7-banks";

    internal const string HotPhaseBankPrefix = "hot-phase:";

    internal const string NearCliffCategory = CapacityResources.NearCliffCategory;

    private const string TargetDisplayName = "NES";

    private const int TopDuplicationHolders = 5;

    internal const string FixedPrgRemedy =
        "Use fewer features that require resident code (such as scrolling, pattern uploads or DPCM audio), " +
        "or reduce fixed tables. Their " +
        "routines and data stay in fixed PRG ($C000-$FFFF) and in the room the pinned R7 bank leaves after its data " +
        "($A000-$BFFF), which no larger cartridge widens, while gameplay and shared user function bodies span R6 banks.";

    private const string ProgramR6Remedy =
        "Reduce banked program code, or let the compiler escalate to a larger MMC3 board when the R6 pool is the only exhausted resource.";

    private const string FrameWindowRemedy =
        "Reduce per-frame code, scroll, or audio work; keep incomplete CPU-work figures diagnostic until their contributors are calibrated.";

    private const string VideoSafeWindowRemedy =
        "Reduce retained sprites, shrink the packed streamed band height, or switch to a flatter OAM publication path when that target observer is available.";

    private const string DuplicationCoverage =
        "Lower bound. Pure functions the compiler answered from a generated ROM table never reach " +
        "the user-function path, so they are absent from this accounting; reported duplication is " +
        "not total recoverable headroom.";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal static string Serialize(NesRomBuildResult result) => Serialize(Create(result));

    internal static string Serialize(NesCapacityReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, Json);
    }

    /// <summary>The near-cliff warning messages the CLI repeats on stderr.</summary>
    internal static IReadOnlyList<string> WarningMessages(NesCapacityReport report) =>
        CapacityResources.Messages(report.Warnings);

    /// <summary>
    /// Fixed PRG ($C000-$FFFF) no longer fits its routines and data. The message names the
    /// exhausted resource, lists what fixed PRG holds largest first, and gives the remedy; any
    /// bytes no routine group claims are the startup and runtime code.
    /// </summary>
    internal static NesLinkCapacityException FixedPrgExceeded(
        NesLinkConstraint constraint,
        int usedBytes,
        int capacityBytes,
        IReadOnlyList<NesFixedBankRoutines> routines)
    {
        ArgumentNullException.ThrowIfNull(routines);
        var startupBytes = usedBytes - routines.Where(routine => routine.Bytes > 0).Sum(routine => routine.Bytes);
        var held = routines
            .Append(new NesFixedBankRoutines("startup and runtime code", startupBytes))
            .Where(routine => routine.Bytes > 0)
            .GroupBy(routine => routine.Name, StringComparer.Ordinal)
            .Select(group => new NesFixedBankRoutines(group.Key, group.Sum(routine => routine.Bytes)))
            .OrderByDescending(routine => routine.Bytes)
            .ThenBy(routine => routine.Name, StringComparer.Ordinal)
            .Select(routine => $"{routine.Name} ({CapacityResources.Quantity(routine.Bytes, CapacityResources.ByteUnit)})")
            .ToArray();
        var holding = held.Length > 0 ? $" Fixed PRG holds {string.Join(", ", held)}." : string.Empty;
        return NesLinkConstraints.Failure(
            constraint,
            $"{TargetDisplayName} {FixedRegionName} is exhausted: the program needs at least {CapacityResources.Quantity(usedBytes, CapacityResources.ByteUnit)}, " +
            $"but its capacity is {CapacityResources.Quantity(capacityBytes, CapacityResources.ByteUnit)}.{holding} {FixedPrgRemedy}");
    }

    internal static NesCapacityReport Create(NesRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var report = result.Report;
        var fixedRegion = Region(FixedRegionName, report.FixedPayloadBytes, report.FixedHeadroomBytes);
        var banked = BankedProgram(report.BankPlacement);
        var r7Banks = R7Banks(report.R7Banks);
        var cpuWork = CpuWork(report.CpuWork);
        var userVariables = report.UserVariables
            .Select(variable => new UserStorageVariable(variable.Name, variable.Address, variable.Size))
            .ToArray();
        var locals = CapacityResources.UserLocals(
            report.UserLocalBytes,
            report.UserLocalsRange.Length,
            report.UserLocalsRange.Start,
            userVariables,
            report.StorageOrigins);
        var userStorage = CapacityResources.UserLocals(
            report.UserStorageBytes,
            report.UserStorageRange.Length,
            report.UserStorageRange.Start,
            userVariables,
            report.StorageOrigins);
        var stack = Stack(report.StackUsage);
        var resources = Resources(locals, userStorage, stack, fixedRegion, report.BankPlacement, banked?.Region, r7Banks?.Region, cpuWork, report.Libraries.CapacityLimits);
        var binding = CapacityResources.BindingConstraint(TargetDisplayName, resources);

        return new NesCapacityReport(
            Schema,
            "nes",
            binding,
            report.SelectedProfile,
            report.PrgRomSize,
            report.ChrRomSize,
            locals,
            userStorage,
            report.Libraries.Ram,
            stack,
            fixedRegion,
            banked,
            r7Banks,
            Attribution(report),
            Duplication(report),
            cpuWork,
            resources,
            CapacityResources.Warnings(TargetDisplayName, resources),
            Notes(report));
    }

    private static NesCapacityStack Stack(NesStackUsage usage) => new(
        usage.TotalBytes,
        usage.CapacityBytes,
        checked(usage.CapacityBytes - usage.TotalBytes),
        CapacityResources.Percent(usage.TotalBytes, usage.CapacityBytes) ?? 0,
        usage.MainBytes,
        usage.NmiBytes,
        usage.IrqBytes,
        usage.DeepestCallChain);

    private static NesCapacityR7Banks? R7Banks(NesR7BankReport? r7Banks)
    {
        if (r7Banks is null)
        {
            return null;
        }

        return new NesCapacityR7Banks(
            Region(R7BankRegionName, r7Banks.UsedBytes, r7Banks.HeadroomBytes),
            r7Banks.Segments
                .GroupBy(segment => segment.Owner, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new NesCapacityR7Owner(
                    group.Key,
                    group.Sum(segment => segment.Data.Length),
                    group.Select(segment => segment.PhysicalBank).Distinct().ToArray(),
                    group.Select(segment => new NesCapacityR7Segment(
                            segment.PhysicalBank,
                            segment.CpuAddress,
                            segment.Data.Length))
                        .ToArray()))
                .ToArray());
    }

    private static NesCapacityRegion Region(string name, int usedBytes, int headroomBytes)
    {
        var capacity = checked(usedBytes + headroomBytes);
        return new NesCapacityRegion(name, usedBytes, headroomBytes, capacity, CapacityResources.Percent(usedBytes, capacity) ?? 0);
    }

    private static NesCapacityBankedProgram? BankedProgram(NesProgramBankPlacementReport? placement)
    {
        if (placement is null)
        {
            return null;
        }

        var used = placement.Banks.Sum(bank => bank.UsedBytes);
        return new NesCapacityBankedProgram(
            Region(BankedRegionName, used, placement.ProgramR6HeadroomBytes),
            placement.HotPhaseUnitName,
            placement.HotPhasePhysicalBank,
            placement.HotPhaseBytes,
            placement.Phases
                .Select(phase => new NesCapacityPhase(
                    phase.UnitName,
                    phase.Phase.ToString(),
                    phase.PhysicalBanks,
                    phase.Bytes,
                    string.Equals(phase.UnitName, placement.HotPhaseUnitName, StringComparison.Ordinal)))
                .ToArray(),
            placement.Banks
                .Select(bank => new NesCapacityBank(
                    bank.PhysicalBank,
                    bank.UsedBytes,
                    bank.CapacityBytes,
                    CapacityResources.Percent(bank.UsedBytes, bank.CapacityBytes) ?? 0))
                .ToArray());
    }

    private static NesCapacityAttribution Attribution(NesRomBuildReport report) => new(
        report.FixedVeneerBytes,
        report.PinnedR7Bytes,
        report.BootR7Bytes,
        report.ProgramR6Bytes,
        report.R7Banks?.UsedBytes ?? 0,
        report.ResidentChrBytes,
        report.SharedSdkSubroutines.Count,
        report.SharedSdkSubroutines.Sum(subroutine => subroutine.CallSites),
        report.SharedUserBodies.Count,
        report.SharedUserBodies.Sum(function => function.CallSites));

    private static NesCapacityDuplication Duplication(NesRomBuildReport report) => new(
        report.UserFunctionCalls.DuplicatedBytes,
        report.BankPlacement?.DuplicatedSharedBytes ?? 0,
        report.UserFunctionCalls.Functions
            .Where(function => function.DuplicatedBytes > 0)
            .OrderByDescending(function => function.DuplicatedBytes)
            .ThenBy(function => function.Name, StringComparer.Ordinal)
            .Take(TopDuplicationHolders)
            .Select(function => new NesCapacityDuplicationHolder(
                function.Name,
                function.Phase.ToString(),
                function.EmittedCopies,
                function.DuplicatedBytes,
                function.EmittedBodyBytes,
                function.CallsPerFrame,
                function.RepeatsPerFrame))
            .ToArray(),
        DuplicationCoverage);

    private static NesCapacityCpuWork CpuWork(SdkCpuWorkReport work)
    {
        var windows = new List<NesCapacityCpuWindow>
        {
            new(
                SdkCpuWorkWindowIds.Frame,
                work.FrameWindow,
                work.KnownLower,
                work.KnownUpper,
                work.Status,
                CapacityResources.Percent(work.KnownUpper ?? work.KnownLower, work.FrameWindow)),
        };
        windows.AddRange(work.Windows
            .Where(window => !string.Equals(window.Id, SdkCpuWorkWindowIds.Frame, StringComparison.Ordinal))
            .Select(window => new NesCapacityCpuWindow(
                window.Id,
                window.Capacity,
                window.KnownLower,
                window.KnownUpper,
                window.Status,
                CapacityResources.Percent(window.KnownUpper ?? window.KnownLower, window.Capacity))));

        return new NesCapacityCpuWork(
            work.Profile,
            work.Unit,
            windows,
            work.Unknowns.Select(unknown => unknown.Id).ToArray());
    }

    private static IReadOnlyList<CapacityResource> Resources(
        UserLocalsCapacity locals,
        UserLocalsCapacity? userStorage,
        NesCapacityStack stack,
        NesCapacityRegion fixedRegion,
        NesProgramBankPlacementReport? placement,
        NesCapacityRegion? bankedRegion,
        NesCapacityRegion? r7BankRegion,
        NesCapacityCpuWork cpuWork,
        IReadOnlyList<(CapacityLimit Limit, int Used)> libraryLimits)
    {
        var resources = new List<CapacityResource>
        {
            CapacityResources.UserLocalsResource(locals),
        };
        if (userStorage is not null)
        {
            resources.Add(CapacityResources.UserStorageResource(userStorage));
        }

        resources.Add(CapacityResources.Resource(
            CapacityResources.StackName,
            CapacityResources.ByteUnit,
            stack.BoundBytes,
            stack.CapacityBytes,
            CapacityResources.ByteNextUnit,
            1,
            CapacityResources.StackRemedy));

        resources.Add(CapacityResources.Resource(
            FixedRegionName,
            CapacityResources.ByteUnit,
            fixedRegion.UsedBytes,
            fixedRegion.CapacityBytes,
            CapacityResources.ByteNextUnit,
            1,
            FixedPrgRemedy));

        if (bankedRegion is not null)
        {
            resources.Add(CapacityResources.Resource(
                BankedRegionName,
                CapacityResources.ByteUnit,
                bankedRegion.UsedBytes,
                bankedRegion.CapacityBytes,
                CapacityResources.ByteNextUnit,
                1,
                ProgramR6Remedy));
        }

        if (r7BankRegion is not null)
        {
            resources.Add(CapacityResources.Resource(
                R7BankRegionName,
                CapacityResources.ByteUnit,
                r7BankRegion.UsedBytes,
                r7BankRegion.CapacityBytes,
                CapacityResources.ByteNextUnit,
                1,
                "Reduce the data the R7 banks hold, or leave the final linker free PRG banks for another R7 bank."));
        }

        if (HotPhaseResource(placement) is { } hotPhase)
        {
            resources.Add(hotPhase);
        }

        resources.AddRange(cpuWork.Windows.Select(CpuWindowResource));
        resources.AddRange(libraryLimits.Select(item => CapacityResources.LimitResource(item.Limit, item.Used)));

        return CapacityResources.MarkBinding(resources);
    }

    private static CapacityResource? HotPhaseResource(NesProgramBankPlacementReport? placement)
    {
        if (placement?.HotPhaseUnitName is not { } unitName ||
            placement.HotPhasePhysicalBank is null ||
            placement.HotPhaseBytes <= 0)
        {
            return null;
        }

        var nonEmptyPhases = placement.Phases.Where(phase => phase.Bytes > 0).ToArray();
        var hotPhaseIndex = Array.FindIndex(
            nonEmptyPhases,
            phase => string.Equals(phase.UnitName, unitName, StringComparison.Ordinal));
        var hotPhaseEndsProgram = hotPhaseIndex >= 0 && hotPhaseIndex == nonEmptyPhases.Length - 1;
        var capacity = hotPhaseEndsProgram
            ? NesProgramBankPlanner.ProgramBankSize
            : NesProgramBankPlanner.ProgramBankSize - NesProgramBankPlanner.BankEdgeJumpSize;
        return CapacityResources.Resource(
            HotPhaseBankPrefix + unitName,
            CapacityResources.ByteUnit,
            placement.HotPhaseBytes,
            capacity,
            CapacityResources.ByteNextUnit,
            1,
            HotPhaseRemedy(unitName));
    }

    private static string HotPhaseRemedy(string unitName) =>
        $"To preserve single-bank placement for {unitName}, reduce its hot work, apply runtime-indexed " +
        "retained-OAM slots, or move work it repeats into a function the compiler shares (the build report's " +
        "sharedBodies), whose one body lives in a switchable R6 bank (or fixed PRG / pinned R7 in a fixed-program " +
        "build). Hot phases larger than one bank automatically span R6 banks.";

    private static CapacityResource CpuWindowResource(NesCapacityCpuWindow window)
    {
        var used = window.KnownUpperCycles ?? window.KnownLowerCycles;
        var remedy = string.Equals(window.Window, SdkCpuWorkWindowIds.VideoSafe, StringComparison.Ordinal)
            ? VideoSafeWindowRemedy
            : FrameWindowRemedy;
        return CapacityResources.Resource(
            window.Window,
            CapacityResources.CycleUnit,
            used,
            window.CapacityCycles,
            CapacityResources.CycleNextUnit,
            1,
            remedy);
    }

    private static IReadOnlyList<string> Notes(NesRomBuildReport report)
    {
        var notes = new List<string>
        {
            "Diagnostic only. Nothing in this report fails or gates a build.",
            "Region capacity is used plus headroom as the build measured it, not a board constant.",
            "locals is the zero-page user-local reserve ($0000-$00F7, less the zero-page blocks libraries reserve from its top) and userStorage is the second user RAM " +
            $"region in the bottom of the stack page (${NesRuntimeMemoryLayout.UserStorage.Start:X4}-${NesRuntimeMemoryLayout.UserStorage.Start + NesRuntimeMemoryLayout.UserStorage.Length - 1:X4}): usedBytes is each allocator's high-water " +
            "mark, the figure the build checks against capacityBytes, and locals includes runtime scratch " +
            "reserved from zero page (such as the seven bytes the arithmetic loops reserve the first time a " +
            "program needs them). A build past either region fails with an error that names the exhausted " +
            "region and both regions' occupancy.",
            "stack is the build-time static upper bound of the 6502 hardware stack ($01C0-$01FF, 64 bytes), " +
            "summed from the linked program's deepest call chain (return addresses, expression transients, " +
            "bank veneers and linked runtime routines) plus the enabled NMI and MMC3 IRQ handlers. A program " +
            "whose bound exceeds 64 bytes fails the build naming the deepest call chain.",
            CapacityResources.UserLocalsBreakdownNote,
            "cpuWork is an observation, never a gate. The frame window is the whole NTSC frame and " +
            "video-safe is the VBlank window; both capacities are the ones the build already uses. The " +
            "video-safe window reports the complete cost imposed by the frame plan, while incomplete " +
            "frame status still means uncalibrated whole-frame work is higher than the known figure shown. " +
            "Read each figure against its own window.",
            "resources repeats the scarce budgets with one vocabulary: name, capacity, use, headroom, " +
            "binding status, next unit cost, and named remedy. Warnings come from this diagnostic surface " +
            "and never add a build gate.",
            "callsPerFrame is static: it is not path sensitive and does not multiply loop iterations, so " +
            "it is a lower bound where repeatsPerFrame is set and an upper bound over mutually exclusive " +
            "branches otherwise.",
            "The build measures no size for a shared SDK subroutine or a shared user-function body, so " +
            "attribution names how many exist and how many call sites they serve rather than claiming bytes " +
            "for them.",
        };

        if (report.PrgRam is { } prgRam)
        {
            notes.Add(prgRam.Reason);
        }

        if (report.Libraries.Ram.Count > 0)
        {
            notes.Add(
                "libraryRam lists each RAM block reserved by a library for this build, under the library that reserved it. " +
                "A RAM block lies in the bytes of $0300-$07FF the target's own state leaves free in this program; a ZP or " +
                "PRG-RAM block comes out of locals or userStorage.");
        }

        notes.AddRange(report.Libraries.CapacityNotes);

        if (report.BankPlacement is null)
        {
            notes.Add(
                "The program is entirely fixed-resident, so there is no phase-to-bank map and no R6 " +
                "program region to report.");
        }

        if (!report.UserFunctionCalls.HasFrameLoop)
        {
            notes.Add("This program has no frame loop, so every user-function call is one-shot.");
        }

        return notes;
    }
}
