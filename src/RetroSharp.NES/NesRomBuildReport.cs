using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>
/// The linked PRG image and what the PRG build measured on the way, for the ROM image and its report.
/// </summary>
internal sealed record NesPrgBuild
{
    public required byte[] Bytes { get; init; }

    public required int UsedBytes { get; init; }

    public required int? InlinePayloadOffset { get; init; }

    public required byte[] PinnedDataBytes { get; init; }

    /// <summary>The routines linked in the room the pinned R7 bank leaves after its data, or null when none went there.</summary>
    public NesLinkedProgramSegment? PinnedR7Code { get; init; }

    /// <summary>The battery-backed PRG-RAM of a program that saves, and what it copies there; null for any other program.</summary>
    public RetroSharp.Sdk.BatteryRamUse? BatteryRam { get; init; }

    /// <summary>The bytes of the column prepare's tables that close the pinned R7 bank, or 0.</summary>
    public int PinnedColumnTableBytes { get; init; }

    /// <summary>The R7 bank segments the link placed, or null when no data is banked through R7.</summary>
    public required NesR7BankReport? R7Banks { get; init; }

    public required IReadOnlyList<NesDpcmBuildPlacement> DpcmPlacements { get; init; }

    public required int FixedPayloadBytes { get; init; }

    public required IReadOnlyDictionary<string, ushort> FixedSymbols { get; init; }

    public required int ProgramR6Bytes { get; init; }

    public required int FixedVeneerBytes { get; init; }

    public required IReadOnlyList<NesLinkedProgramSegment> ProgramSegments { get; init; }

    public required IReadOnlyDictionary<string, NesPrgSymbol> ProgramSymbols { get; init; }

    public required IReadOnlyList<NesPrgPlacementUnit> PlacementUnits { get; init; }

    /// <summary>Who emitted each placed run of code, as the link placed it.</summary>
    public required IReadOnlyList<BuildReportCodeOwner> CodeOwners { get; init; }

    /// <summary>What each function costs of the placed code (<see cref="FunctionCopies.Costs"/>).</summary>
    public required BuildReportFunctionCosts Functions { get; init; }

    /// <summary>Where <c>Main</c> and each copy of a function begin in the placed code (<see cref="FunctionCopies.Entries"/>).</summary>
    public required IReadOnlyList<BuildReportSymbol> FunctionEntries { get; init; }

    public required IReadOnlyList<NesRuntimeUserVariable> UserVariables { get; init; }

    public required IReadOnlyList<NesSharedSdkSubroutine> SharedSdkSubroutines { get; init; }

    public required string FrameProfile { get; init; }

    public required SdkCpuWorkReport FrameCpuWork { get; init; }

    public required int FixedHeadroomBytes { get; init; }

    public required NesProgramBankPlacementReport? BankPlacement { get; init; }

    public required NesUserFunctionCallAccountingReport UserFunctionCalls { get; init; }

    public required IReadOnlyList<NesSharedUserBody> SharedUserBodies { get; init; }

    /// <summary>The user-local high-water mark of the compiler that emitted this PRG.</summary>
    public int UserLocalBytes { get; init; }

    /// <summary>The bytes allocated from the second user RAM region (<c>user-storage</c>), when present.</summary>
    public int UserStorageBytes { get; init; }

    /// <summary>The address range of the <c>user-storage</c> region used by this build (internal page 1, PRG-RAM, or test override).</summary>
    public RuntimeRamRange UserStorageRange { get; init; } = NesRuntimeMemoryLayout.UserStorage;

    /// <summary>The zero page the program's locals had in this build: what the libraries' zero-page blocks left of <c>user-locals</c>.</summary>
    public RuntimeRamRange UserLocalsRange { get; init; } = NesRuntimeMemoryLayout.UserLocals;

    /// <summary>The 8 KiB cartridge PRG-RAM layout when volatile work storage spilled into <c>$6000-$7FFF</c>; null otherwise.</summary>
    public NesPrgRamUse? PrgRam { get; init; }

    /// <summary>The build-time static upper bound of the 6502 hardware stack.</summary>
    public NesStackUsage StackUsage { get; init; } = NesStackUsage.Empty;

    /// <summary>
    /// What each variable is for, by its name, as the declaration that took its storage says. Diagnostic
    /// only: it feeds the capacity report's breakdown and is not part of the runtime ABI.
    /// </summary>
    public IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    /// <summary>The runtime multiply, divide and shift loops the compiler emitted, priced at their worst case.</summary>
    public RuntimeArithmeticReport? RuntimeArithmetic { get; init; }

    /// <summary>The locals the compiler allocated for constructs it declared storage for.</summary>
    public IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>Every label of the linked PRG, fixed and banked, for the build report.</summary>
    public IReadOnlyDictionary<string, NesPrgSymbol> CodeSymbols { get; init; } = new Dictionary<string, NesPrgSymbol>();

    public NesLibraryState Libraries { get; init; } = NesLibraryState.Empty;
}

/// <summary>What the libraries' machine extensions reserved for one build and tell its reports and tools about it.</summary>
internal sealed record NesLibraryState
{
    public static NesLibraryState Empty { get; } = new();

    public IReadOnlyList<ReservedRamBlock> Ram { get; init; } = [];

    /// <summary>Every block's start under its name, and every symbol the block publishes.</summary>
    public IReadOnlyList<(string Name, ushort Address)> RamSymbols { get; init; } = [];

    public IReadOnlyList<RuntimeAbiAddress> RamAddresses { get; init; } = [];

    public IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits { get; init; } = [];

    public IReadOnlyList<string> CapacityNotes { get; init; } = [];

    /// <summary>The extensions' <see cref="Lowering.NesMachineExtension.StackTrackedFlag"/>, captured with this attempt's RAM.</summary>
    public ushort? StackTrackedFlag { get; init; }

    /// <summary>
    /// The RAM tools read by name (SdkPluginLinkedOutput.LibraryStorage), with what they need to place the console's frame
    /// in the scene.
    /// </summary>
    public IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> Storage { get; init; } = new Dictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage>();
}

internal sealed record NesDpcmBuildPlacement(string Owner, ushort CpuAddress, int Length);

/// <summary>The R7 bank segments the link placed, the PRG banks they take, and the bytes they use and leave there.</summary>
internal sealed record NesR7BankReport(IReadOnlyList<NesR7PlacedSegment> Segments)
{
    internal IReadOnlyList<int> PhysicalBanks { get; } = [.. Segments.Select(segment => segment.PhysicalBank).Distinct().Order()];

    internal int UsedBytes { get; } = Segments.Sum(segment => segment.Data.Length);

    internal int HeadroomBytes => checked(PhysicalBanks.Count * NesR7Window.Size - UsedBytes);

    internal static NesR7BankReport? Of(IReadOnlyList<NesR7PlacedSegment> segments) =>
        segments.Count == 0 ? null : new NesR7BankReport(segments);
}

internal sealed record NesRomBuildResult(byte[] Rom, NesRomBuildReport Report)
{
    internal IReadOnlyList<SdkDeclaredSidecar> Sidecars { get; init; } = [];

    internal SdkTrackedStorageBindings TrackedStorage { get; init; } = SdkTrackedStorageBindings.Empty;

    /// <summary>The RAM the libraries' lowering keeps and publishes for tools, by name (SdkPluginLinkedOutput.LibraryStorage).</summary>
    internal IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> LibraryStorage { get; init; } = new Dictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage>();

    internal IReadOnlyList<RetroSharp.NES.Lowering.NesAbiConstantGroup> AbiConstantGroups { get; init; } = [];
}

/// <summary>
/// What a NES build placed where and what it costs: the build report and the capacity report read it.
/// </summary>
internal sealed record NesRomBuildReport
{
    public NesLibraryState Libraries { get; init; } = NesLibraryState.Empty;

    /// <summary>
    /// The scene row the name tables' row 0 shows (#3666): 0, or the negative row the camera starts at above a scene
    /// shorter than the playfield, where the image holds that start (<see cref="NesBackgroundImage.ImageStartRow"/>).
    /// </summary>
    public int ImageStartRow { get; init; }

    public required string SelectedProfile { get; init; }

    public required int PrgRomSize { get; init; }

    public required int ChrRomSize { get; init; }

    public required int FixedPayloadBytes { get; init; }

    public required int ProgramR6Bytes { get; init; }

    public required int FixedVeneerBytes { get; init; }

    public required int PinnedR7Bytes { get; init; }

    public required int BootR7Bytes { get; init; }

    public required int ResidentChrBytes { get; init; }

    public required IReadOnlyList<NesRomBuildSegment> Segments { get; init; }

    public required IReadOnlyDictionary<string, ushort> FixedSymbols { get; init; }

    public required IReadOnlyDictionary<string, NesPrgSymbol> BankedSymbols { get; init; }

    public required IReadOnlyList<NesPrgPlacementUnit> PlacementUnits { get; init; }

    public required IReadOnlyList<NesRuntimeUserVariable> UserVariables { get; init; }

    public required IReadOnlyList<NesRuntimeRegion> RuntimeRegions { get; init; }

    public required IReadOnlyList<NesSharedSdkSubroutine> SharedSdkSubroutines { get; init; }

    public required SdkCpuWorkReport CpuWork { get; init; }

    public required int FixedHeadroomBytes { get; init; }

    public required NesProgramBankPlacementReport? BankPlacement { get; init; }

    public required NesR7BankReport? R7Banks { get; init; }

    public required NesUserFunctionCallAccountingReport UserFunctionCalls { get; init; }

    public required IReadOnlyList<NesSharedUserBody> SharedUserBodies { get; init; }

    /// <summary>The build report's <c>sharedBodies</c>: the choice for each void function with two copies or more.</summary>
    public IReadOnlyList<SharedBodyChoice> SharedBodies { get; init; } = [];

    /// <summary>Where the warnings that no line causes go.</summary>
    public ProgramLocations Locations { get; init; } = ProgramLocations.None;

    public IReadOnlyList<Diagnostic> AssetWarnings { get; init; } = [];
    public IReadOnlyList<Diagnostic> PerformanceWarnings { get; init; } = [];

    /// <summary>
    /// Bytes allocated from the user-local reserve, named and unnamed. Diagnostic only: it feeds the
    /// capacity report and is not part of the runtime ABI.
    /// </summary>
    public int UserLocalBytes { get; init; }

    /// <summary>
    /// Bytes allocated from the second user RAM region (<c>user-storage</c>), when present. Diagnostic only.
    /// </summary>
    public int UserStorageBytes { get; init; }

    /// <summary>The address range of the <c>user-storage</c> region used by this build (internal page 1, PRG-RAM, or test override).</summary>
    public RuntimeRamRange UserStorageRange { get; init; } = NesRuntimeMemoryLayout.UserStorage;

    /// <summary>The zero page the program's locals had in this build: what the libraries' zero-page blocks left of <c>user-locals</c>.</summary>
    public RuntimeRamRange UserLocalsRange { get; init; } = NesRuntimeMemoryLayout.UserLocals;

    /// <summary>The 8 KiB cartridge PRG-RAM layout when volatile work storage spilled into <c>$6000-$7FFF</c>; null otherwise.</summary>
    public NesPrgRamUse? PrgRam { get; init; }

    /// <summary>The build-time static upper bound of the 6502 hardware stack.</summary>
    public NesStackUsage StackUsage { get; init; } = NesStackUsage.Empty;

    /// <summary>
    /// What each variable is for, by its name, as the declaration that took its storage says. Diagnostic
    /// only: it feeds the capacity report's breakdown and is not part of the runtime ABI.
    /// </summary>
    public IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    /// <summary>The runtime multiply, divide and shift loops the program emits, priced at their worst case.</summary>
    public RuntimeArithmeticReport? RuntimeArithmetic { get; init; }

    /// <summary>The locals the compiler allocated for constructs it declared storage for.</summary>
    public IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>The glyphs each font loads for the setup's prints, and their bytes.</summary>
    public IReadOnlyList<BuildReportFont> Fonts { get; init; } = [];

    /// <summary>The sections the machine extensions add to the build report, which lists them as they are.</summary>
    public IReadOnlyList<BuildReportSection> ExtensionSections { get; init; } = [];

    /// <summary>
    /// Every label of the linked PRG, fixed and banked. Diagnostic only: the build report lists them so
    /// that tools can name the code at an address, and it is not part of the runtime ABI.
    /// </summary>
    public IReadOnlyDictionary<string, NesPrgSymbol> CodeSymbols { get; init; } = new Dictionary<string, NesPrgSymbol>();

    /// <summary>Who emitted each placed run of code.</summary>
    public IReadOnlyList<BuildReportCodeOwner> CodeOwners { get; init; } = [];

    /// <summary>What each function costs of the placed code.</summary>
    public BuildReportFunctionCosts? Functions { get; init; }

    /// <summary>Where <c>Main</c> and each copy of a function begin in the placed code, for the debugger symbols.</summary>
    public IReadOnlyList<BuildReportSymbol> FunctionEntries { get; init; } = [];

    /// <summary>The battery-backed PRG-RAM of a program that saves, and what it copies there, for the build report's <c>batteryRam</c> section; null for any other program.</summary>
    public RetroSharp.Sdk.BatteryRamUse? BatteryRam { get; init; }
}

/// <summary>
/// One function the program shares a body of (<see cref="NesVideoProgram.SharedBodyPlan"/>): the body, emitted once
/// in switchable R6 bank(s) on code-banked builds (or fixed PRG / pinned R7 on flat builds), and the
/// <see cref="CallSites"/> calls that reach it.
/// </summary>
internal sealed record NesSharedUserBody(
    string Function,
    string Label,
    ushort CpuAddress,
    int CallSites,
    IReadOnlyList<int> PhysicalBanks);

/// <summary>
/// One shared SDK operation body emitted once and reached by <see cref="CallSites"/> JSRs.
/// Reported so that deduplication is auditable from a production build instead of from
/// emitted-byte inspection.
/// </summary>
internal sealed record NesSharedSdkSubroutine(string Label, ushort CpuAddress, int CallSites);

internal sealed record NesRuntimeUserVariable(
    string Name,
    string Type,
    ushort Address,
    int Size);

internal sealed record NesRuntimeRegion(
    string Name,
    ushort Start,
    int Length,
    string Owner);

internal sealed record NesRomBuildSegment(
    string Owner,
    string Window,
    int RelativeOffset,
    int PhysicalStart,
    int Length,
    int PhysicalBank,
    ushort CpuAddress);
