using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Sdk;

namespace RetroSharp.GameBoy;

internal sealed record GameBoyRomBuildResult(byte[] Rom, GameBoyRomBuildReport Report)
{
    internal IReadOnlyList<SdkDeclaredSidecar> Sidecars { get; init; } = [];

    internal SdkTrackedStorageBindings TrackedStorage { get; init; } = SdkTrackedStorageBindings.Empty;

    /// <summary>The RAM the libraries' lowering keeps and publishes for tools, by name (SdkPluginLinkedOutput.LibraryStorage).</summary>
    internal IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> LibraryStorage { get; init; } = new Dictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage>();

    internal IReadOnlyList<Lowering.GameBoyAbiConstantGroup> AbiConstantGroups { get; init; } = [];
}

internal sealed record GameBoyRomBuildReport(
    string SelectedProfile,
    int RomSize,
    IReadOnlyList<GameBoyRomBuildSegment> Segments,
    IReadOnlyList<int> OccupiedBanks,
    IReadOnlyDictionary<string, ushort> FixedSymbols,
    IReadOnlyList<GameBoyRuntimeUserVariable> UserVariables,
    SdkCpuWorkReport CpuWork,
    GameBoyReadOnlyDataPlan ReadOnlyDataPlan)
{
    /// <summary>
    /// Bytes allocated from the user-local reserve, named and unnamed. Diagnostic only: it feeds the
    /// capacity report and is not part of the runtime ABI.
    /// </summary>
    public int UserLocalBytes { get; init; }

    /// <summary>
    /// Bytes allocated from the user locals' high RAM range (<see cref="GameBoyRuntimeMemoryLayout.UserFastLocals"/>).
    /// Diagnostic only: it feeds the capacity report and is not part of the runtime ABI.
    /// </summary>
    public int UserFastLocalBytes { get; init; }

    /// <summary>
    /// Bytes allocated from the second user RAM region (<c>user-storage</c>). Diagnostic only: it feeds the
    /// capacity report and is not part of the runtime ABI.
    /// </summary>
    public int UserStorageBytes { get; init; }

    /// <summary>Remaining WRAM user-storage range after library RAM reservations.</summary>
    public RuntimeRamRange UserStorageRange { get; init; } = GameBoyRuntimeMemoryLayout.UserStorage;

    /// <summary>Remaining HRAM fast-locals range after library HRAM reservations.</summary>
    public RuntimeRamRange UserFastLocalsRange { get; init; } = GameBoyRuntimeMemoryLayout.UserFastLocals;

    /// <summary>Contiguous WRAM and HRAM blocks reserved by libraries for this build.</summary>
    public IReadOnlyList<ReservedRamBlock> LibraryRam { get; init; } = [];

    /// <summary>Debugger symbols published by library-reserved RAM blocks.</summary>
    internal IReadOnlyList<(string Name, ushort Address)> LibraryRamSymbols { get; init; } = [];

    /// <summary>Runtime ABI addresses published by library-reserved RAM blocks.</summary>
    internal IReadOnlyList<RuntimeAbiAddress> LibraryRamAbiAddresses { get; init; } = [];

    /// <summary>Library-declared capacity limits reported alongside target capacity resources.</summary>
    internal IReadOnlyList<(CapacityLimit Limit, int Used)> LibraryCapacityLimits { get; init; } = [];

    /// <summary>Diagnostic notes contributed by libraries for the capacity report.</summary>
    internal IReadOnlyList<string> LibraryCapacityNotes { get; init; } = [];

    /// <summary>
    /// What each variable is for, by its name, as the declaration that took its storage says. Diagnostic
    /// only: it feeds the capacity report's breakdown and is not part of the runtime ABI.
    /// </summary>
    public IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    /// <summary>Where the contiguous program landed and how much room its banks have left.</summary>
    public GameBoyProgramPlacement? ProgramPlacement { get; init; }

    /// <summary>The runtime multiply, divide and shift loops the program emits, priced at their worst case.</summary>
    public RuntimeArithmeticReport? RuntimeArithmetic { get; init; }

    /// <summary>The locals the compiler allocated for constructs it declared storage for.</summary>
    public IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>What the compiler chose for each void function with two copies or more: one shared body, or why not.</summary>
    public IReadOnlyList<SharedBodyChoice> SharedBodies { get; init; } = [];

    /// <summary>The glyphs each font loads for the setup's prints, and their bytes.</summary>
    public IReadOnlyList<BuildReportFont> Fonts { get; init; } = [];

    /// <summary>The sections the machine extensions add to the build report, which lists them as they are.</summary>
    public IReadOnlyList<BuildReportSection> ExtensionSections { get; init; } = [];

    /// <summary>The battery-backed cartridge RAM the build selected and what the program keeps there; null without one.</summary>
    public BatteryRamUse? BatteryRam { get; init; }

    /// <summary>
    /// Where each label of the contiguous program landed. Diagnostic only: the build report lists them so
    /// that tools can name the code at an address, and it is not part of the runtime ABI.
    /// </summary>
    public IReadOnlyList<GameBoyCodeSymbol> CodeSymbols { get; init; } = [];

    /// <summary>Who owns each run of the contiguous program's code bytes, as the compiler recorded while emitting.</summary>
    public IReadOnlyList<BuildReportCodeOwner> CodeOwners { get; init; } = [];

    /// <summary>What each function costs of the placed code (<see cref="FunctionCopies.Costs"/>).</summary>
    public BuildReportFunctionCosts? Functions { get; init; }

    /// <summary>Where <c>Main</c> and each copy of a function begin in the placed code (<see cref="FunctionCopies.Entries"/>), for the debugger symbols.</summary>
    public IReadOnlyList<BuildReportSymbol> FunctionEntries { get; init; } = [];

    /// <summary>The points of the code a tool must recognize.</summary>
    public IReadOnlyList<BuildReportMark> CodeMarks { get; init; } = [];

    /// <summary>The code-bank cuts placed by the linker (#4807); empty for a single-bank program.</summary>
    public IReadOnlyList<BuildReportBankCut> BankCuts { get; init; } = [];

    /// <summary>What the build lowered at a cost the program should hear about, such as animated tiles that take turns.</summary>
    public IReadOnlyList<Diagnostic> Warnings { get; init; } = [];

    /// <summary>Where the warnings that no line causes go.</summary>
    public ProgramLocations Locations { get; init; } = ProgramLocations.None;
}

/// <summary>A program label: <paramref name="Bank"/> is null in bank 0 or on a ROM-only cartridge, else the switchable bank seen at 0x4000.</summary>
internal sealed record GameBoyCodeSymbol(string Name, int? Bank, ushort Address);

/// <summary>The user variables a build allocated and the high-water marks reached in each user RAM region.</summary>
internal sealed record GameBoyUserStorage(IReadOnlyList<GameBoyRuntimeUserVariable> Variables, int UserLocalBytes, int UserStorageBytes = 0)
{
    /// <summary>The bytes used in the user locals' high RAM range.</summary>
    internal int UserFastLocalBytes { get; init; }

    internal RuntimeRamRange UserStorageRange { get; init; } = GameBoyRuntimeMemoryLayout.UserStorage;

    internal RuntimeRamRange UserFastLocalsRange { get; init; } = GameBoyRuntimeMemoryLayout.UserFastLocals;

    internal IReadOnlyList<ReservedRamBlock> LibraryRam { get; init; } = [];

    /// <summary>The emitted raster, whose handlers the cartridge's first bytes take.</summary>
    internal required GameBoyRaster Raster { get; init; }

    internal IReadOnlyList<(string Name, ushort Address)> LibraryRamSymbols { get; init; } = [];

    internal IReadOnlyList<RuntimeAbiAddress> LibraryRamAbiAddresses { get; init; } = [];

    internal IReadOnlyList<(CapacityLimit Limit, int Used)> LibraryCapacityLimits { get; init; } = [];

    internal IReadOnlyList<string> LibraryCapacityNotes { get; init; } = [];

    /// <summary>The runtime arithmetic loops the same compiler emitted, which the build report prices.</summary>
    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences { get; init; } = [];

    /// <summary>The locals the same compiler allocated for constructs it declared storage for.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    /// <summary>The same layout attempt's physical transfers and warnings.</summary>
    internal required GameBoyFramePlan Frame { get; init; }
    internal required IReadOnlyList<Diagnostic> FrameWarnings { get; init; }

    /// <summary>The cartridge RAM the same compiler emitted calls of; null for a program that calls none.</summary>
    internal BatteryRamUse? BatteryRam { get; init; }
}

/// <summary>
/// The linker's placement of the contiguous program on a ROM-only or MBC1 cartridge.
/// <see cref="ProgramBytes"/> start at the end of the cartridge header in bank 0 and continue into
/// <see cref="SwitchableProgramBanks"/> switchable banks; <see cref="Slices"/> is that split, which
/// the ROM writer copies and the capacity report shows. <see cref="CapacityBytes"/> is what the
/// selected layout holds: the ROM-only payload, or bank 0 plus the switchable banks the MBC1 layout
/// reserved. <see cref="FixedResidentBytes"/> are the helpers that must stay in bank 0 once the
/// program spans switchable banks; it is null when the program does not.
/// </summary>
internal sealed record GameBoyProgramPlacement(
    bool IsRomOnly,
    int ProgramBytes,
    int SwitchableProgramBanks,
    int? FixedResidentBytes)
{
    internal const int BankSize = 16 * 1024;

    /// <summary>Bank 0 after the cartridge header.</summary>
    internal const int FixedBankCapacityBytes = BankSize - GameBoyMbc1Banking.FixedBaseAddress;

    /// <summary>The flat 32 KiB ROM-only cartridge after the header.</summary>
    internal const int RomOnlyCapacityBytes = (2 * BankSize) - GameBoyMbc1Banking.FixedBaseAddress;

    /// <summary>
    /// The program bytes bank 0 holds: all of it after the header, unless a test capacity lowered it
    /// or ended it where the main program starts (Z80FamilyProgramCapacity).
    /// </summary>
    internal int FixedBankProgramBytes { get; init; } = FixedBankCapacityBytes;

    /// <summary>The program bytes each switchable bank holds: the whole bank, unless a test capacity lowered it.</summary>
    internal int SwitchableBankProgramBytes { get; init; } = BankSize;

    /// <summary>
    /// Where the data emitted after the code starts whole banks of its own, with small test banks;
    /// null when it simply follows the code.
    /// </summary>
    internal int? InlineDataStart { get; init; }

    internal int CapacityBytes => IsRomOnly
        ? RomOnlyCapacityBytes
        : Enumerable.Range(0, SwitchableProgramBanks + 1).Sum(BankCapacity);

    internal static GameBoyProgramPlacement RomOnly(int programBytes) => new(true, programBytes, 0, null);

    internal static GameBoyProgramPlacement Mbc1(
        int programBytes,
        int switchableProgramBanks,
        int? fixedResidentBytes,
        int fixedBankProgramBytes = FixedBankCapacityBytes,
        int switchableBankProgramBytes = BankSize,
        int? inlineDataStart = null) =>
        new(false, programBytes, switchableProgramBanks, switchableProgramBanks > 0 ? fixedResidentBytes : null)
        {
            FixedBankProgramBytes = fixedBankProgramBytes,
            SwitchableBankProgramBytes = switchableBankProgramBytes,
            InlineDataStart = inlineDataStart < programBytes ? inlineDataStart : null,
        };

    // The banks the code fills, small with a test capacity, before the data's whole banks.
    private int CodeBanks => InlineDataStart is { } dataStart
        ? (dataStart - FixedBankProgramBytes + SwitchableBankProgramBytes - 1) / SwitchableBankProgramBytes
        : int.MaxValue;

    private int BankCapacity(int bank) => bank switch
    {
        0 => FixedBankProgramBytes,
        _ when bank <= CodeBanks => SwitchableBankProgramBytes,
        _ => BankSize,
    };

    /// <summary>
    /// Where the program byte at <paramref name="programOffset"/> lands in the ROM image: after the
    /// header in bank 0, else in its switchable bank, which starts with the bank.
    /// </summary>
    internal int PhysicalStart(int programOffset)
    {
        if (IsRomOnly || programOffset < FixedBankProgramBytes)
        {
            return GameBoyMbc1Banking.FixedBaseAddress + programOffset;
        }

        if (InlineDataStart is { } dataStart && programOffset >= dataStart)
        {
            return ((CodeBanks + 1) * BankSize) + (programOffset - dataStart);
        }

        var tailOffset = programOffset - FixedBankProgramBytes;
        return ((1 + (tailOffset / SwitchableBankProgramBytes)) * BankSize) + (tailOffset % SwitchableBankProgramBytes);
    }

    /// <summary>How many program bytes from <paramref name="programOffset"/> on stay contiguous in the ROM image.</summary>
    internal int ContiguousBytesFrom(int programOffset)
    {
        if (IsRomOnly)
        {
            return int.MaxValue;
        }

        if (InlineDataStart is { } dataStart && programOffset >= dataStart)
        {
            return BankSize - ((programOffset - dataStart) % BankSize);
        }

        var contiguous = programOffset < FixedBankProgramBytes
            ? FixedBankProgramBytes - programOffset
            : SwitchableBankProgramBytes - ((programOffset - FixedBankProgramBytes) % SwitchableBankProgramBytes);
        return InlineDataStart is { } start ? Math.Min(contiguous, start - programOffset) : contiguous;
    }

    /// <summary>Each program bank in order: which program bytes it holds and how many it can hold.</summary>
    internal IReadOnlyList<GameBoyProgramBankSlice> Slices()
    {
        var slices = new List<GameBoyProgramBankSlice>();
        var offset = 0;
        var bank = 0;
        do
        {
            var capacity = IsRomOnly
                ? (bank == 0 ? FixedBankCapacityBytes : BankSize)
                : BankCapacity(bank);
            var end = InlineDataStart is { } dataStart && offset < dataStart ? dataStart : ProgramBytes;
            var length = Math.Min(end - offset, capacity);
            slices.Add(new GameBoyProgramBankSlice(bank, offset, length, capacity));
            offset += length;
            bank++;
        }
        while (offset < ProgramBytes);

        return slices;
    }
}

/// <summary>The program bytes <c>[ProgramOffset, ProgramOffset + Length)</c> placed in one bank.</summary>
internal readonly record struct GameBoyProgramBankSlice(int Bank, int ProgramOffset, int Length, int CapacityBytes)
{
    /// <summary>Where the slice starts in the ROM image: after the header in bank 0, else at the bank's start.</summary>
    internal int PhysicalStart => Bank == 0 ? GameBoyMbc1Banking.FixedBaseAddress : Bank * GameBoyProgramPlacement.BankSize;
}

internal sealed record GameBoyRuntimeUserVariable(
    string Name,
    string Type,
    ushort Address,
    int Size);

internal sealed record GameBoyRomBuildSegment(
    string Owner,
    int PhysicalStart,
    int Length,
    int Bank,
    ushort CpuAddress);

internal readonly record struct GameBoyFarAddress(byte Bank, ushort Address);

internal sealed record GameBoyPayloadSegment(int RelativeOffset, byte Bank, ushort Address, int Length);

internal sealed record GameBoyDirectoryPlacement(byte Bank, ushort Address, byte[] Bytes);

internal sealed record GameBoyColumnPlacement(byte Bank, ushort Address, byte[] Bytes);

internal sealed record GameBoyFlagPlacement(byte Bank, ushort Address, byte[] Bytes);

internal sealed class GameBoyPayloadPlacement
{
    private const int BankSize = 16 * 1024;
    private const int WindowStart = 0x4000;
    private const int WindowEnd = 0x8000;

    private GameBoyPayloadPlacement(
        byte baseBank,
        ushort baseAddress,
        byte[] serializedBytes,
        IReadOnlyList<GameBoyPayloadSegment> segments,
        GameBoyDirectoryPlacement directory)
    {
        BaseBank = baseBank;
        BaseAddress = baseAddress;
        SerializedBytes = serializedBytes;
        Segments = segments;
        Directory = directory;
    }

    public byte BaseBank { get; }

    public ushort BaseAddress { get; }

    public byte[] SerializedBytes { get; }

    public IReadOnlyList<GameBoyPayloadSegment> Segments { get; }

    /// <summary>
    /// The runtime's chunk directory, right after the pack and within one switchable bank, so the
    /// fixed bank keeps only runtime code whatever the size of the worlds (#2284).
    /// </summary>
    public GameBoyDirectoryPlacement Directory { get; }

    /// <summary>The first byte of the switchable window after the pack and its directory.</summary>
    public GameBoyFarAddress End => new(Directory.Bank, checked((ushort)(Directory.Address + Directory.Bytes.Length)));

    public static GameBoyPayloadPlacement Create(byte baseBank, ushort baseAddress, byte[] serializedBytes, byte[] directoryBytes)
    {
        ArgumentNullException.ThrowIfNull(serializedBytes);
        ArgumentNullException.ThrowIfNull(directoryBytes);
        if (baseBank is 0 or >= 32)
        {
            throw new InternalCompilerError($"Game Boy payload base bank must be 1..31; received {baseBank}.");
        }

        if (baseAddress is < WindowStart or >= WindowEnd)
        {
            throw new InternalCompilerError($"Game Boy payload base address must be $4000-$7FFF; received ${baseAddress:X4}.");
        }

        if (serializedBytes.Length == 0)
        {
            throw new InternalCompilerError("Game Boy payload placement requires at least one serialized byte.");
        }

        var final = TranslateOffset(baseBank, baseAddress, serializedBytes.Length - 1);
        if (final.Bank >= 32)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy payload placement ends in bank {final.Bank}, but the current MBC1 profile supports banks 1..31.");
        }

        var segments = new List<GameBoyPayloadSegment>();
        var relativeOffset = 0;
        while (relativeOffset < serializedBytes.Length)
        {
            var location = TranslateOffset(baseBank, baseAddress, relativeOffset);
            var length = Math.Min(serializedBytes.Length - relativeOffset, WindowEnd - location.Address);
            segments.Add(new GameBoyPayloadSegment(relativeOffset, location.Bank, location.Address, length));
            relativeOffset += length;
        }

        if (directoryBytes.Length > BankSize)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy payload runtime directory is {directoryBytes.Length} bytes, which exceeds one 16 KiB MBC1 bank; use fewer or smaller tile maps.");
        }

        var finalSegment = segments[^1];
        var directoryAddress = finalSegment.Address + finalSegment.Length;
        var directory = directoryAddress + directoryBytes.Length <= WindowEnd
            ? new GameBoyDirectoryPlacement(finalSegment.Bank, checked((ushort)directoryAddress), directoryBytes)
            : new GameBoyDirectoryPlacement(checked((byte)(finalSegment.Bank + 1)), WindowStart, directoryBytes);
        return new GameBoyPayloadPlacement(baseBank, baseAddress, serializedBytes, segments, directory);
    }

    public GameBoyFarAddress TranslateOffset(int relativeOffset)
    {
        if (relativeOffset < 0 || relativeOffset >= SerializedBytes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(relativeOffset));
        }

        return TranslateOffset(BaseBank, BaseAddress, relativeOffset);
    }

    private static GameBoyFarAddress TranslateOffset(byte baseBank, ushort baseAddress, int relativeOffset)
    {
        var linear = checked(baseAddress - WindowStart + relativeOffset);
        return new GameBoyFarAddress(
            checked((byte)(baseBank + linear / BankSize)),
            checked((ushort)(WindowStart + linear % BankSize)));
    }
}

internal sealed class GameBoyRomLayout
{
    private const int BankSize = 16 * 1024;
    private const int BankedWindowStart = 0x4000;
    private const int BankedWindowEnd = 0x8000;
    internal const int MaxSimpleMbc1BankCount = 32;
    public const int MaxProgramTailBankCount = MaxSimpleMbc1BankCount - 1;

    private GameBoyRomLayout(
        int programTailBankCount,
        int romSize,
        byte romSizeCode,
        GameBoyPayloadPlacement? payloadPlacement,
        GameBoyColumnPlacement? columnPlacement,
        GameBoyFlagPlacement? flagPlacement,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        IReadOnlyList<GameBoyRomStream> inlineStreams,
        IReadOnlyList<GameBoyBankedStreamPlacement> streamPlacements)
    {
        InlineStreams = inlineStreams;
        ProgramTailBankCount = programTailBankCount;
        RomSize = romSize;
        RomSizeCode = romSizeCode;
        PayloadPlacement = payloadPlacement;
        ColumnPlacement = columnPlacement;
        FlagPlacement = flagPlacement;
        ReadOnlyDataPlan = readOnlyDataPlan;
        ReadOnlyDataPlacements = readOnlyDataPlan.Entries
            .Where(entry => entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked)
            .ToDictionary(
                entry => entry.Label,
                entry => new GameBoyReadOnlyDataPlacement(
                    entry.Label,
                    entry.PhysicalRange!.Bank,
                    entry.PhysicalRange.Address),
                StringComparer.Ordinal);
        StreamPlacements = streamPlacements;
        streamPlacementsByLabel = streamPlacements.ToDictionary(placement => placement.Label, StringComparer.Ordinal);
    }

    private readonly IReadOnlyDictionary<string, GameBoyBankedStreamPlacement> streamPlacementsByLabel;

    public static GameBoyRomLayout RomOnly { get; } = new(
        programTailBankCount: 0,
        romSize: 32 * 1024,
        romSizeCode: 0x00,
        payloadPlacement: null,
        columnPlacement: null,
        flagPlacement: null,
        readOnlyDataPlan: GameBoyReadOnlyDataPlan.Empty,
        inlineStreams: [],
        streamPlacements: []);

    /// <summary>
    /// A 32 KB cartridge without a mapper. The world's planes, when the program uses them, sit at
    /// the top of the ROM, the collision plane above the camera's column plane (#1287, #1714): bank 1
    /// is always visible there, so the runtime reads them as it reads them from a banked cartridge,
    /// and its bank selects do nothing. <see cref="RomOnlyPlaneBytes"/> says how much of the ROM the
    /// planes take from the program. The extensions' <paramref name="streams"/> follow the program's
    /// generated tables inline.
    /// </summary>
    public static GameBoyRomLayout CreateRomOnly(
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        byte[]? flagBytes = null,
        byte[]? columnTiles = null,
        IReadOnlyList<GameBoyRomStream>? streams = null)
    {
        var flagsAddress = BankedWindowEnd - (flagBytes?.Length ?? 0);
        return new(
            programTailBankCount: 0,
            romSize: 32 * 1024,
            romSizeCode: 0x00,
            payloadPlacement: null,
            columnPlacement: columnTiles is null
                ? null
                : new GameBoyColumnPlacement(
                    1,
                    checked((ushort)(flagsAddress - columnTiles.Length)),
                    columnTiles),
            flagPlacement: flagBytes is null
                ? null
                : new GameBoyFlagPlacement(
                    1,
                    checked((ushort)flagsAddress),
                    flagBytes),
            readOnlyDataPlan,
            inlineStreams: streams ?? [],
            streamPlacements: []);
    }

    /// <summary>The bytes the world's planes take at the top of a ROM-only cartridge.</summary>
    public int RomOnlyPlaneBytes =>
        (ColumnPlacement?.Bytes.Length ?? 0) + (FlagPlacement?.Bytes.Length ?? 0);

    /// <summary>Whether the extensions' streams sit in switchable banks rather than inline in bank 0.</summary>
    public bool UsesBankedStreams => StreamPlacements.Count != 0;

    public int ProgramTailBankCount { get; }

    public int RomSize { get; }

    public byte RomSizeCode { get; }

    public GameBoyPayloadPlacement? PayloadPlacement { get; }

    public GameBoyColumnPlacement? ColumnPlacement { get; }

    public GameBoyFlagPlacement? FlagPlacement { get; }

    public bool UsesBankedPayload => PayloadPlacement is not null;

    public bool UsesBankedReadOnlyData => ReadOnlyDataPlacements.Count != 0;

    public GameBoyReadOnlyDataPlan ReadOnlyDataPlan { get; }

    public IReadOnlyDictionary<string, GameBoyReadOnlyDataPlacement> ReadOnlyDataPlacements { get; }

    /// <summary>The extensions' streams a cartridge without a mapper emits after its generated tables, in the order they were added.</summary>
    public IReadOnlyList<GameBoyRomStream> InlineStreams { get; }

    /// <summary>The extensions' streams in the banks they were placed in, in the order they were added.</summary>
    public IReadOnlyList<GameBoyBankedStreamPlacement> StreamPlacements { get; }

    public bool TryReadOnlyDataPlacement(string label, out GameBoyReadOnlyDataPlacement placement)
    {
        return ReadOnlyDataPlacements.TryGetValue(label, out placement!);
    }

    public bool TryStreamPlacement(string label, out GameBoyBankedStreamPlacement placement)
    {
        return streamPlacementsByLabel.TryGetValue(label, out placement!);
    }

    /// <summary>
    /// A cartridge with an MBC1 mapper. After the program's tail banks come the banked world pack and
    /// read-only data, then the extensions' <paramref name="streams"/> in the order they were added:
    /// each one packed into the current bank when it fits, or starting a bank of its own and spanning
    /// as many banks as it needs when it is larger than one.
    /// </summary>
    public static GameBoyRomLayout CreateBankedLayout(
        GameBoyVideoProgram program,
        GameBoyReadOnlyDataPlan readOnlyDataPlan,
        byte[]? payloadBytes,
        byte[]? columnTiles,
        int programTailBankCount = 0,
        bool bankReadOnlyData = false,
        bool packEligibleLoadTileMaps = true,
        byte[]? flagBytes = null,
        byte[]? packedRuntimeDirectoryBytes = null,
        IReadOnlyList<GameBoyRomStream>? streams = null)
    {
        var readOnlyPlacements = new Dictionary<string, GameBoyReadOnlyDataBankedPlacement>(StringComparer.Ordinal);
        var streamPlacements = new List<GameBoyBankedStreamPlacement>();
        var nextBank = 1 + programTailBankCount;
        var nextAddress = BankedWindowStart;
        GameBoyPayloadPlacement? payloadPlacement = null;
        GameBoyColumnPlacement? columnPlacement = null;
        GameBoyFlagPlacement? flagPlacement = null;
        if (payloadBytes is not null)
        {
            var directoryBytes = packedRuntimeDirectoryBytes
                ?? throw new InternalCompilerError("Game Boy banked payload layout requires runtime directory bytes from the machine extension.");
            payloadPlacement = GameBoyPayloadPlacement.Create(
                checked((byte)nextBank),
                checked((ushort)nextAddress),
                payloadBytes,
                directoryBytes);
            var packEnd = payloadPlacement.End;
            if (columnTiles is { Length: <= BankSize })
            {
                if (packEnd.Address + columnTiles.Length <= BankedWindowEnd)
                {
                    columnPlacement = new GameBoyColumnPlacement(
                        packEnd.Bank,
                        packEnd.Address,
                        columnTiles);
                }
                else
                {
                    columnPlacement = new GameBoyColumnPlacement(
                        checked((byte)(packEnd.Bank + 1)),
                        BankedWindowStart,
                        columnTiles);
                }
            }

            nextBank = (columnPlacement?.Bank ?? packEnd.Bank) + 1;
            if (flagBytes is { Length: <= BankSize })
            {
                flagPlacement = new GameBoyFlagPlacement(
                    checked((byte)nextBank),
                    BankedWindowStart,
                    flagBytes);
                nextBank++;
            }

            nextAddress = BankedWindowStart;
        }

        if (bankReadOnlyData)
        {
            var inPackedLoadTileMapRun = false;
            foreach (var data in readOnlyDataPlan.Entries.Where(entry => entry.Kind != GameBoyReadOnlyDataEntryKind.FixedRomTable))
            {
                if (data.Bytes.Length > BankSize)
                {
                    throw Diagnostics.Error(
                        SourceSpan.Program,
                        DiagnosticCodes.TargetCapacityExceeded,
                        $"Game Boy read-only data block '{data.Label}' is {data.Bytes.Length} bytes, which exceeds one 16 KiB MBC1 bank.");
                }

                var packsWithAdjacentLoadTileMaps = packEligibleLoadTileMaps
                                                     && GameBoyTileMapBankPacking.IsEligible(
                                                         data,
                                                         readOnlyDataPlan,
                                                         program);
                var isLoadTileMap = data.LoadTileMapRuntimeId is not null;
                if (packsWithAdjacentLoadTileMaps)
                {
                    if (!inPackedLoadTileMapRun && nextAddress != BankedWindowStart)
                    {
                        nextBank++;
                        nextAddress = BankedWindowStart;
                    }

                    inPackedLoadTileMapRun = true;
                }
                else
                {
                    inPackedLoadTileMapRun = false;
                    if (isLoadTileMap && nextAddress != BankedWindowStart)
                    {
                        // Preserve the old exclusive placement for every world tilemap
                        // that cannot prove the one-window activation-reader contract.
                        nextBank++;
                        nextAddress = BankedWindowStart;
                    }
                }

                if (nextAddress + data.Bytes.Length > BankedWindowEnd)
                {
                    nextBank++;
                    nextAddress = BankedWindowStart;
                }

                var candidate = CreateAliasRange(
                    data,
                    checked((byte)nextBank),
                    checked((ushort)nextAddress),
                    readOnlyDataPlan,
                    programTailBankCount);
                var alias = readOnlyPlacements
                    .Where(placement => placement.Value.BlobLabel == placement.Key)
                    .Select(placement => new
                    {
                        Placement = placement.Value,
                        Decision = GameBoyReadOnlyDataAliasResolver.Resolve(
                            CreateAliasRange(
                                readOnlyDataPlan.Entry(placement.Key),
                                placement.Value.Bank,
                                placement.Value.Address,
                                readOnlyDataPlan,
                                programTailBankCount),
                            candidate),
                    })
                    .FirstOrDefault(result => result.Decision.IsAlias);
                if (alias is not null)
                {
                    readOnlyPlacements[data.Label] = new GameBoyReadOnlyDataBankedPlacement(
                        alias.Placement.Bank,
                        checked((ushort)(alias.Placement.Address + alias.Decision.SourceOffset)),
                        alias.Placement.BlobLabel);
                    continue;
                }

                readOnlyPlacements[data.Label] = new GameBoyReadOnlyDataBankedPlacement(
                    checked((byte)nextBank),
                    checked((ushort)nextAddress),
                    data.Label);
                nextAddress += data.Bytes.Length;
                if (isLoadTileMap && !packsWithAdjacentLoadTileMaps)
                {
                    nextBank++;
                    nextAddress = BankedWindowStart;
                }
            }

            if (readOnlyPlacements.Count != 0)
            {
                nextBank++;
            }
        }

        var streamBank = nextBank;
        var streamOffset = 0;

        GameBoyBankedStreamPlacement PlaceStream(GameBoyRomStream stream)
        {
            var data = stream.Data;
            if (data.Length > BankSize)
            {
                if (streamOffset > 0)
                {
                    streamBank++;
                    streamOffset = 0;
                }

                var placement = new GameBoyBankedStreamPlacement(stream.Label, checked((byte)streamBank), BankedWindowStart, data, stream.Owner);
                streamBank += (data.Length + BankSize - 1) / BankSize;
                return placement;
            }

            if (streamOffset + data.Length > BankSize)
            {
                streamBank++;
                streamOffset = 0;
            }

            var packed = new GameBoyBankedStreamPlacement(
                stream.Label,
                checked((byte)streamBank),
                checked((ushort)(BankedWindowStart + streamOffset)),
                data,
                stream.Owner);
            streamOffset += data.Length;
            return packed;
        }

        foreach (var stream in streams ?? [])
        {
            streamPlacements.Add(PlaceStream(stream));
        }

        nextBank = streamOffset > 0 ? streamBank + 1 : streamBank;

        var bankCount = RoundBankCount(nextBank);
        if (bankCount > MaxSimpleMbc1BankCount)
        {
            throw GameBoyCapacityReportProjection.Mbc1BanksExceeded(nextBank, string.Empty);
        }

        return new GameBoyRomLayout(
            programTailBankCount: programTailBankCount,
            romSize: bankCount * BankSize,
            romSizeCode: ToRomSizeCode(bankCount),
            payloadPlacement: payloadPlacement,
            columnPlacement: columnPlacement,
            flagPlacement: flagPlacement,
            readOnlyDataPlan: readOnlyDataPlan.WithBankedPlacements(readOnlyPlacements),
            inlineStreams: [],
            streamPlacements: streamPlacements);
    }

    private static GameBoyReadOnlyDataAliasRange CreateAliasRange(
        GameBoyReadOnlyDataEntry entry,
        byte bank,
        ushort address,
        GameBoyReadOnlyDataPlan plan,
        int programTailBankCount)
    {
        var transfers = plan.Transfers
            .Where(transfer => transfer.SourceLabel == entry.Label)
            .OrderBy(transfer => transfer.Kind)
            .ThenBy(transfer => transfer.Destination)
            .ThenBy(transfer => transfer.MapId)
            .Select(transfer => $"{transfer.Kind}|{transfer.Destination}|{transfer.Length}|{transfer.CopyLabel}|{transfer.MapId}");
        var activationCost = plan.ActivationTransfers
            .Where(transfer => transfer.SourceLabel == entry.Label)
            .Sum(transfer => transfer.Length);
        return new GameBoyReadOnlyDataAliasRange(
            entry.Label,
            bank,
            address,
            Alignment: 1,
            entry.Content.Bytes.ToArray(),
            entry.Slice,
            Convert.ToHexStringLower(SHA256.HashData(entry.Bytes)),
            new GameBoyReadOnlyDataAliasSemantics(
                "gb-banked-read-only",
                string.Join(';', transfers),
                entry.TransferLength,
                activationCost,
                programTailBankCount > 0 ? 1 : 0,
                0));
    }

    private static int RoundBankCount(int requiredBanks)
    {
        var banks = 2;
        while (banks < requiredBanks)
        {
            banks *= 2;
        }

        return banks;
    }

    private static byte ToRomSizeCode(int bankCount) => bankCount switch
    {
        2 => 0x00,
        4 => 0x01,
        8 => 0x02,
        16 => 0x03,
        32 => 0x04,
        _ => throw new InternalCompilerError($"Unsupported Game Boy ROM bank count '{bankCount}'."),
    };
}

internal sealed record GameBoyReadOnlyDataPlacement(string Label, byte Bank, ushort Address);

internal sealed record GameBoyBankedStreamPlacement(string Label, byte Bank, ushort Address, byte[] Data, string Owner);
