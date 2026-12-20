namespace RetroSharp.MasterSystem;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What a finished Master System or Game Gear build spent of its user-local RAM reserve, and how
/// much is left. Diagnostic only: nothing here fails a build, and no field is a gate.
/// </summary>
internal sealed record MasterSystemCapacityReport(
    string Schema,
    string Target,
    CapacityBindingConstraint BindingConstraint,
    string SelectedProfile,
    int RomSizeBytes,
    UserLocalsCapacity Locals,
    UserLocalsCapacity? UserStorage,
    IReadOnlyList<ReservedRamBlock> LibraryRam,
    IReadOnlyList<CapacityResource> Resources,
    IReadOnlyList<CapacityWarning> Warnings,
    IReadOnlyList<string> Notes);

/// <summary>
/// Projects a finished Master System or Game Gear build into the capacity report an author reads
/// to see how close the user-local reserve is to full and what fills it, in the vocabulary of the
/// Game Boy and NES reports.
/// </summary>
/// <remarks>
/// It reads the storage plan's high-water mark and named slots the build already returns. It never
/// measures, never changes placement, and never fails a build. ROM banks are not reported yet.
/// </remarks>
internal static class MasterSystemCapacityReportProjection
{
    internal const string Schema = "retrosharp.sms-capacity/v1";

    /// <summary>A program that fits before the header: a 32 KiB ROM without banking.</summary>
    internal const string RomOnlyProfile = "rom-only";

    /// <summary>A larger program, banked through the Sega mapper.</summary>
    internal const string SegaMapperProfile = "sega-mapper";

    internal const string FixedBankName = "fixed-bank";

    private const int RomOnlyBytes = 0x8000;

    private const string FixedBankRemedy =
        "Write fewer tile maps or fewer animated tiles, and keep less read-only data " +
        "that a runtime index reads in place: the code and tables that serve them stay in the fixed banks 0 and 1 " +
        "while the program spans switchable banks.";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>
    /// The fixed-resident code and data no longer leave room, in banks 0 and 1, for the stub that
    /// continues the program in the first switchable bank.
    /// </summary>
    internal static CapacityExceededException FixedBankExceeded(string target, int usedBytes, int capacityBytes) =>
        new(target, FixedBankName, CapacityResources.ByteUnit, usedBytes, capacityBytes, FixedBankRemedy);

    internal static string Serialize(MasterSystemCapacityReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, Json);
    }

    /// <summary>The near-cliff warning messages the CLI repeats on stderr.</summary>
    internal static IReadOnlyList<string> WarningMessages(MasterSystemCapacityReport report) =>
        CapacityResources.Messages(report.Warnings);

    internal static MasterSystemCapacityReport Create(MasterSystemCompileResult result, MasterSystemProfile profile)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(profile);
        var userVariables = result.UserVariables
            .Select(variable => new UserStorageVariable(variable.Name, variable.Address, variable.Size))
            .ToArray();
        var locals = CapacityResources.UserLocals(
            result.UserLocalBytes,
            MasterSystemRuntimeMemoryLayout.UserLocals.Length,
            MasterSystemRuntimeMemoryLayout.UserLocals.Start,
            userVariables,
            result.StorageOrigins);
        var userStorage = CapacityResources.UserLocals(
            result.UserStorageBytes,
            result.UserStorageRange.Length,
            result.UserStorageRange.Start,
            userVariables,
            result.StorageOrigins);
        var resourcesList = new List<CapacityResource> { CapacityResources.UserLocalsResource(locals) };
        if (userStorage is not null)
        {
            resourcesList.Add(CapacityResources.UserStorageResource(userStorage));
        }

        resourcesList.AddRange(result.LibraryCapacityLimits.Select(item => CapacityResources.LimitResource(item.Limit, item.Used)));
        IReadOnlyList<CapacityResource> resources = resourcesList;
        IReadOnlyList<string> notes = [.. Notes(result.UserStorageRange, result.LibraryRam), .. result.LibraryCapacityNotes];

        if (result.BatteryRam is { } batteryRam)
        {
            var cartridgeRam = CartridgeRam(batteryRam.Cartridge.Bytes);
            resources = [.. resources, CapacityResources.LimitResource(cartridgeRam, batteryRam.StorageBytes)];
            notes = [.. notes, cartridgeRam.Note];
        }

        resources = CapacityResources.MarkBinding(resources);

        return new MasterSystemCapacityReport(
            Schema,
            profile.Id,
            CapacityResources.BindingConstraint(profile.DisplayName, resources),
            result.Rom.Length > RomOnlyBytes ? SegaMapperProfile : RomOnlyProfile,
            result.Rom.Length,
            locals,
            userStorage,
            result.LibraryRam,
            resources,
            CapacityResources.Warnings(profile.DisplayName, resources),
            notes);
    }

    private static IReadOnlyList<string> Notes(RuntimeRamRange userStorage, IReadOnlyList<ReservedRamBlock> libraryRam)
    {
        List<string> notes =
        [
            "Diagnostic only. Nothing in this report fails or gates a build.",
            $"locals is the RAM user-local reserve (${MasterSystemRuntimeMemoryLayout.UserLocals.Start:X4}-${MasterSystemRuntimeMemoryLayout.UserLocals.EndInclusive:X4}, " +
            $"{MasterSystemRuntimeMemoryLayout.UserLocals.Length} bytes) for scalars and scoped temporaries; " +
            $"userStorage is the remaining RAM user-storage reserve (${userStorage.Start:X4}-${userStorage.EndInclusive:X4}, " +
            $"{userStorage.Length} bytes) for whole-program arrays, pools and source-declared library state.",
            CapacityResources.UserLocalsBreakdownNote,
            "ROM bank occupancy and per-frame CPU work are not part of this report yet, so bindingConstraint " +
            "and warnings cover RAM reserves only: they say nothing about how full the ROM is.",
            "selectedProfile is rom-only for a 32 KiB ROM without banking and sega-mapper for a larger one, or for one that saves.",
        ];
        if (libraryRam.Count > 0)
        {
            notes.Add(
                "libraryRam lists each RAM block reserved by a library for this build, under the library that reserved it; " +
                "userStorage reports the space remaining after those reservations.");
        }

        return notes;
    }

    // The cartridge RAM a program that saves gets with the Sega mapper.
    private static CapacityLimit CartridgeRam(int bytes) => CapacityLimit.Bytes(
        "cartridge RAM",
        bytes,
        $"cartridge RAM: the program saves, so the build selects the Sega mapper with its cartridge RAM, of which it uses {bytes} bytes; " +
        "used counts the bytes the values the program copies there take (battery_ram_out and battery_ram_in, two copies of each value Save keeps), " +
        "and not the few bytes it writes one at a time.",
        "Keep fewer bytes in the save.");
}
