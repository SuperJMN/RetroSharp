namespace RetroSharp.GameBoy;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A group of runtime routines the builder emitted into the fixed bank, and its size.</summary>
internal sealed record GameBoyFixedBankRoutines(string Name, int Bytes);

/// <summary>One bank the contiguous program occupies, with the room left in it.</summary>
internal sealed record GameBoyCapacityProgramBank(int Bank, int UsedBytes, int CapacityBytes, int HeadroomBytes);

/// <summary>
/// Where the linker placed the contiguous program. <see cref="LastBankHeadroomBytes"/> is the free space
/// in the last program bank; past it the program continues into the next bank, which on MBC1 moves
/// every banked asset placed after the program.
/// </summary>
internal sealed record GameBoyCapacityProgram(
    string Layout,
    int ProgramBytes,
    int CapacityBytes,
    int HeadroomBytes,
    int SwitchableProgramBanks,
    int LastBankHeadroomBytes,
    int? FixedResidentBytes,
    int FixedBankCapacityBytes,
    IReadOnlyList<GameBoyCapacityProgramBank> Banks);

/// <summary>One cartridge bank's occupancy and the owners whose segments landed in it.</summary>
internal sealed record GameBoyCapacityBank(
    int Bank,
    int UsedBytes,
    int CapacityBytes,
    double UsedPercent,
    IReadOnlyList<string> Owners);

/// <summary>
/// What a finished Game Boy build spent on user locals and ROM banks, and how much room is left.
/// Diagnostic only: nothing here fails a build, and no field is a gate.
/// </summary>
internal sealed record GameBoyCapacityReport(
    string Schema,
    string Target,
    CapacityBindingConstraint BindingConstraint,
    string SelectedProfile,
    int RomSizeBytes,
    UserLocalsCapacity Locals,
    UserLocalsCapacity? UserStorage,
    UserLocalsCapacity FastLocals,
    IReadOnlyList<ReservedRamBlock> LibraryRam,
    GameBoyCapacityProgram Program,
    IReadOnlyList<GameBoyCapacityBank> Banks,
    IReadOnlyList<CapacityResource> Resources,
    IReadOnlyList<CapacityWarning> Warnings,
    IReadOnlyList<string> Notes);

/// <summary>
/// Projects a finished Game Boy build into the capacity report an author reads to see how close the
/// user-local reserve and the cartridge banks are to full.
/// </summary>
/// <remarks>
/// Everything here already exists on <see cref="GameBoyRomBuildReport"/>: the storage plan's
/// high-water mark and named slots, the linker's program placement, and the ROM segments by bank.
/// It never measures, never changes placement, and never fails a build. Per-frame CPU work stays in
/// the build report; this report covers memory and ROM capacity only.
/// </remarks>
internal static class GameBoyCapacityReportProjection
{
    internal const string Schema = "retrosharp.gb-capacity/v1";

    internal const string RomOnlyProgramName = "rom-only-program";

    internal const string FixedBankHelpersName = "fixed-bank-helpers";

    internal const string Mbc1BanksName = "mbc1-banks";

    private const string TargetDisplayName = "Game Boy";

    private const string RomOnlyLayout = "rom-only";

    private const string Mbc1Layout = "mbc1";

    private const string RomOnlyProgramRemedy =
        "Past the ROM-only payload the compiler moves the program to an MBC1 cartridge automatically; " +
        "reduce code or inline data to stay ROM-only.";

    private const string FixedBankHelpersRemedy =
        "Write fewer tile maps, fewer animated tiles, or less music and sound, and keep less read-only data " +
        "that a runtime index reads in place: the routines and tables that serve them stay in bank 0 while the program spans switchable banks.";

    private const string Mbc1BanksRemedy =
        "Reduce banked program code, tile maps, read-only data or audio; the current MBC1 lowering " +
        "addresses up to 32 banks.";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal static string Serialize(GameBoyRomBuildResult result) => Serialize(Create(result));

    internal static string Serialize(GameBoyCapacityReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, Json);
    }

    /// <summary>The near-cliff warning messages the CLI repeats on stderr.</summary>
    internal static IReadOnlyList<string> WarningMessages(GameBoyCapacityReport report) =>
        CapacityResources.Messages(report.Warnings);

    /// <summary>
    /// The fixed-resident helpers no longer fit in bank 0 beside the switchable window. The message
    /// lists what bank 0 holds, largest first; the bytes no routine group claims are the startup code.
    /// </summary>
    internal static CapacityExceededException FixedBankHelpersExceeded(
        int helperBytes,
        int capacityBytes,
        IReadOnlyList<GameBoyFixedBankRoutines> routines)
    {
        var startupBytes = helperBytes - routines.Sum(routine => routine.Bytes);
        var held = routines
            .Append(new GameBoyFixedBankRoutines("startup code", startupBytes))
            .Where(routine => routine.Bytes > 0)
            .OrderByDescending(routine => routine.Bytes)
            .Select(routine => $"{routine.Name} ({CapacityResources.Quantity(routine.Bytes, CapacityResources.ByteUnit)})");
        return new(
            TargetDisplayName,
            FixedBankHelpersName,
            CapacityResources.ByteUnit,
            helperBytes,
            capacityBytes,
            $"Bank 0 holds {string.Join(", ", held)}. {FixedBankHelpersRemedy}");
    }

    /// <summary>The cartridge needs more banks than the MBC1 lowering addresses.</summary>
    /// <param name="detail">Why the banks are needed, ending with a space, or empty.</param>
    internal static CapacityExceededException Mbc1BanksExceeded(int requiredBanks, string detail) =>
        new(
            TargetDisplayName,
            Mbc1BanksName,
            CapacityResources.BankUnit,
            requiredBanks,
            GameBoyRomLayout.MaxSimpleMbc1BankCount,
            detail + Mbc1BanksRemedy);

    internal static GameBoyCapacityReport Create(GameBoyRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var report = result.Report;
        var placement = report.ProgramPlacement
                        ?? throw new InternalCompilerError("Game Boy build report has no program placement.");
        var userVariables = report.UserVariables
            .Select(variable => new UserStorageVariable(variable.Name, variable.Address, variable.Size))
            .ToArray();
        var locals = CapacityResources.UserLocals(
            report.UserLocalBytes,
            GameBoyRuntimeMemoryLayout.UserLocals.Length,
            GameBoyRuntimeMemoryLayout.UserLocals.Start,
            userVariables,
            report.StorageOrigins);
        var userStorage = CapacityResources.UserLocals(
            report.UserStorageBytes,
            report.UserStorageRange.Length,
            report.UserStorageRange.Start,
            userVariables,
            report.StorageOrigins);

        // The high RAM range the scoped locals take first: a region apart, as no span straddles it and work RAM. It is
        // no resource, as a local that finds no room there takes the reserve's.
        var fastLocals = CapacityResources.UserLocals(
            report.UserFastLocalBytes,
            report.UserFastLocalsRange.Length,
            report.UserFastLocalsRange.Start,
            userVariables,
            report.StorageOrigins);
        var program = Program(placement);
        var banks = Banks(report.Segments);
        IReadOnlyList<CapacityResource> resources =
        [
            .. Resources(locals, userStorage, placement, banks),
            .. report.LibraryCapacityLimits.Select(item => CapacityResources.LimitResource(item.Limit, item.Used)),
        ];

        resources = CapacityResources.MarkBinding(resources);

        return new GameBoyCapacityReport(
            Schema,
            "gb",
            CapacityResources.BindingConstraint(TargetDisplayName, resources),
            report.SelectedProfile,
            report.RomSize,
            locals,
            userStorage,
            fastLocals,
            report.LibraryRam,
            program,
            banks,
            resources,
            CapacityResources.Warnings(TargetDisplayName, resources),
            Notes(placement, report.UserStorageRange, report.UserFastLocalsRange, report.LibraryRam, report.LibraryCapacityNotes));
    }

    private static GameBoyCapacityProgram Program(GameBoyProgramPlacement placement)
    {
        var banks = placement.Slices()
            .Select(slice => new GameBoyCapacityProgramBank(
                slice.Bank,
                slice.Length,
                slice.CapacityBytes,
                slice.CapacityBytes - slice.Length))
            .ToArray();
        return new GameBoyCapacityProgram(
            placement.IsRomOnly ? RomOnlyLayout : Mbc1Layout,
            placement.ProgramBytes,
            placement.CapacityBytes,
            placement.CapacityBytes - placement.ProgramBytes,
            placement.SwitchableProgramBanks,
            banks[^1].HeadroomBytes,
            placement.FixedResidentBytes,
            placement.FixedBankProgramBytes,
            banks);
    }

    private static IReadOnlyList<GameBoyCapacityBank> Banks(IReadOnlyList<GameBoyRomBuildSegment> segments) =>
        segments
            .GroupBy(segment => segment.Bank)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var used = group.Sum(segment => segment.Length);
                return new GameBoyCapacityBank(
                    group.Key,
                    used,
                    GameBoyProgramPlacement.BankSize,
                    CapacityResources.Percent(used, GameBoyProgramPlacement.BankSize) ?? 0,
                    group.Select(segment => segment.Owner).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
            })
            .ToArray();

    private static IReadOnlyList<CapacityResource> Resources(
        UserLocalsCapacity locals,
        UserLocalsCapacity? userStorage,
        GameBoyProgramPlacement placement,
        IReadOnlyList<GameBoyCapacityBank> banks)
    {
        var resources = new List<CapacityResource> { CapacityResources.UserLocalsResource(locals) };
        if (userStorage is not null)
        {
            resources.Add(CapacityResources.UserStorageResource(userStorage));
        }
        if (placement.IsRomOnly)
        {
            resources.Add(CapacityResources.Resource(
                RomOnlyProgramName,
                CapacityResources.ByteUnit,
                placement.ProgramBytes,
                placement.CapacityBytes,
                CapacityResources.ByteNextUnit,
                1,
                RomOnlyProgramRemedy));
            return resources;
        }

        if (placement.FixedResidentBytes is { } fixedResident)
        {
            resources.Add(CapacityResources.Resource(
                FixedBankHelpersName,
                CapacityResources.ByteUnit,
                fixedResident,
                GameBoyProgramPlacement.FixedBankCapacityBytes,
                CapacityResources.ByteNextUnit,
                1,
                FixedBankHelpersRemedy));
        }

        resources.Add(CapacityResources.Resource(
            Mbc1BanksName,
            CapacityResources.BankUnit,
            banks.Count == 0 ? 0 : banks[^1].Bank + 1,
            GameBoyRomLayout.MaxSimpleMbc1BankCount,
            CapacityResources.BankNextUnit,
            1,
            Mbc1BanksRemedy));
        return resources;
    }

    private static IReadOnlyList<string> Notes(
        GameBoyProgramPlacement placement,
        RuntimeRamRange userStorageRange,
        RuntimeRamRange fastLocalsRange,
        IReadOnlyList<ReservedRamBlock> libraryRam,
        IReadOnlyList<string> libraryNotes)
    {
        var notes = new List<string>
        {
            "Diagnostic only. Nothing in this report fails or gates a build.",
            "locals is the WRAM user-local reserve ($C000-$C0DF, 224 bytes) for scalars and scoped temporaries; " +
            $"userStorage is the remaining WRAM user-storage reserve (${userStorageRange.Start:X4}-${userStorageRange.EndInclusive:X4}, " +
            $"{userStorageRange.Length} bytes) for whole-program arrays, pools and source-declared library state. " +
            "A build past either fails with an error that names the exhausted region and shows both.",
            $"fastLocals is the remaining high RAM the scoped temporaries take first (${fastLocalsRange.Start:X4}-" +
            $"${fastLocalsRange.EndInclusive:X4}, {fastLocalsRange.Length} bytes), " +
            "a machine cycle sooner to reach than WRAM; it is no resource, as a temporary that finds no room there takes locals.",
            CapacityResources.UserLocalsBreakdownNote,
            "program is the contiguous generated program with its inline data, as the linker placed it from " +
            "the end of the cartridge header. capacityBytes is what the selected layout holds: the ROM-only " +
            "payload, or bank 0 plus the switchable banks the MBC1 layout reserved. lastBankHeadroomBytes is " +
            "the free space in its last bank; past it the program continues into the next bank, and on " +
            "MBC1 the compiler reserves another switchable bank.",
            "banks lists every cartridge bank's measured segments, the header included, and the owners " +
            "placed in it.",
            "Per-frame CPU work is not part of this report; --build-report-out carries the frame estimate.",
        };

        if (libraryRam.Count > 0)
        {
            notes.Add(
                "libraryRam lists each WRAM and HRAM block reserved by a library for this build, under the library that reserved it; " +
                "userStorage and fastLocals report the space remaining after those reservations.");
        }

        if (placement.SwitchableProgramBanks == 0)
        {
            notes.Add(
                "The program does not span switchable banks, so no fixed-bank helper limit applies yet.");
        }

        notes.AddRange(libraryNotes);
        return notes;
    }
}
