namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Library-neutral 6502 assembler and PRG code-building surface exposed to NES machine extensions
/// without the NES target referencing any library assembly (ADR 0016 D3.4 keeps NES separate from Z80).
/// </summary>
public interface INesCodeBuilder : ICodeLabels
{
    int CurrentAddress { get; }

    void DefineExternalLabel(string name, ushort address);

    void Emit(params byte[] values);

    void EmitWord(ushort value);

    void EmitLabelLowByte(string label, int addend = 0);

    void EmitLabelHighByte(string label, int addend = 0);

    void EmitLabelAddress(string label, int addend = 0);

    void LoadAImmediate(int value);

    void LoadAImmediateLabelLowByte(string label, int addend = 0);

    void LoadAImmediateLabelHighByte(string label, int addend = 0);

    void AddImmediateLabelLowByte(string label, int addend = 0);

    void AddImmediateLabelHighByte(string label, int addend = 0);

    void LoadXImmediate(int value);

    void LoadYImmediate(int value);

    void LoadAZeroPage(byte address);

    void StoreAZeroPage(byte address);

    void LoadXZeroPage(byte address);

    void StoreXZeroPage(byte address);

    void LoadYZeroPage(byte address);

    void StoreYZeroPage(byte address);

    void LoadA(ushort address);

    void LoadAIndexedX(ushort address);

    void LoadAAbsolute(ushort address);

    void StoreAAbsolute(ushort address);

    void LoadAAbsoluteX(ushort address);

    void LoadAAbsoluteY(ushort address);

    void LoadAIndirectY(byte zeroPageAddress);

    void StoreAIndirectY(byte zeroPageAddress);

    void LdaAbsoluteX(string label, int addend = 0);

    void LdaAbsoluteY(string label);

    void LdyAbsoluteX(string label);

    void StoreAAbsoluteX(ushort address);

    void StoreAAbsoluteY(ushort address);

    void LoadXAbsolute(ushort address);

    void StoreXAbsolute(ushort address);

    void LoadYAbsolute(ushort address);

    void LoadYAbsoluteX(ushort address);

    void StoreYAbsolute(ushort address);

    /// <summary>Set Z according to A. Use CompareImmediate(0) if either path needs carry set.</summary>
    void TestA();

    void CompareImmediate(int value);

    void CompareZeroPage(byte address);

    void CompareAbsolute(ushort address);

    void CompareAbsolute(string label, int addend = 0);

    void CompareAbsoluteX(ushort address);

    void CompareAbsoluteX(string label);

    void CompareXImmediate(int value);

    void CompareXAbsolute(ushort address);

    void CompareYImmediate(int value);

    void CompareYAbsolute(ushort address);

    void BitAbsolute(ushort address);

    void And(ushort address);

    void AndImmediate(int value);

    void AndZeroPage(byte address);

    void AndAbsoluteX(string label);

    void AndAbsoluteY(string label);

    void OrImmediate(int value);

    void OrZeroPage(byte address);

    void OrAbsolute(ushort address);

    void OrAbsoluteX(string label);

    void OrAbsoluteY(string label);

    void XorImmediate(int value);

    void XorZeroPage(byte address);

    void XorAbsolute(ushort address);

    void ClearCarry();

    void SetCarry();

    void AddImmediate(int value);

    void AddZeroPage(byte address);

    void AddAbsolute(ushort address);

    void AddAbsolute(string label, int addend = 0);

    void AddAbsoluteX(string label);

    void SubtractImmediate(int value);

    void SubtractZeroPage(byte address);

    void SubtractAbsolute(ushort address);

    void SubtractAbsolute(string label, int addend = 0);

    void SubtractAbsoluteX(ushort address);

    void SubtractAbsoluteX(string label);

    void ShiftLeftA();

    void ShiftRightA();

    void RotateLeftA();

    void RotateRightA();

    void ShiftLeftZeroPage(byte address);

    void ShiftRightZeroPage(byte address);

    void ShiftLeftAbsolute(ushort address);

    void ShiftRightAbsolute(ushort address);

    void RotateLeftZeroPage(byte address);

    void RotateRightZeroPage(byte address);

    void RotateLeftAbsolute(ushort address);

    void RotateRightAbsolute(ushort address);

    void IncrementZeroPage(byte address);

    void DecrementZeroPage(byte address);

    void IncrementAbsolute(ushort address);

    void DecrementAbsolute(ushort address);

    void PushA();

    void PullA();

    void PushStatus();

    void PullStatus();

    void TransferAToX();

    void TransferXToA();

    void TransferStackPointerToX();

    void TransferAToY();

    void TransferYToA();

    void IncrementX();

    void DecrementX();

    void IncrementY();

    void DecrementY();

    void BranchRelative(byte opcode, string label);

    void JumpIf(byte branchOpcode, string label);

    void JumpAbsolute(string label);

    void CallSubroutine(string label);

    void Return();

    void BeginOwner(string owner);

    void MapsR7Away();

    void MeasureFixedBankRoutines(string group, Action emit);

    void MeasureResidentRoutines(string group, Action emit);

    /// <summary>
    /// Until disposed, an instruction that loads, transfers to, steps or may change Y (a call) is an internal error: the
    /// caller indexes with Y across code other emitters write. <paramref name="keeper"/> names the caller in the error.
    /// </summary>
    IDisposable KeepY(string keeper);
}

/// <summary>Library-neutral 6502 expression and storage services offered by the NES runtime compiler.</summary>
public interface INesExpressionEmitter
{
    /// <summary>Compile a leaf routine over bytes in the runtime's fixed RAM.</summary>
    void EmitRuntime(RuntimeRoutine routine);

    void EmitExpressionToA(ExpressionSyntax expression);

    bool TrySourceConstant(ExpressionSyntax expression, out int value);

    string VariableStorageType(SdkStorageLocation location);

    ushort VariableAddress(SdkStorageLocation location);

    void EmitRuntimeMemberIndexToX(string baseName, SdkByteExpression index);

    /// <summary>
    /// Until <see cref="ReleaseIndexInX"/>, X holds the index <see cref="EmitRuntimeMemberIndexToX"/> loaded for the
    /// fields of <paramref name="baseName"/> at <paramref name="index"/>, so reading one of them does not load X again.
    /// </summary>
    void HoldIndexInX(string baseName, SdkByteExpression index);

    /// <summary>Ends <see cref="HoldIndexInX"/>: X no longer holds an index the reads may reuse.</summary>
    void ReleaseIndexInX();

    void EmitExpressionToA(SdkByteExpression expression);

    void EmitWordExpressionToA(SdkWordExpression expression, bool highByte);

    bool IsWordStorage(SdkStorageLocation location);

    /// <summary>Pushes A on the hardware stack as an expression temporary, which <see cref="PopTemporaryA"/> takes back.</summary>
    void PushTemporaryA();

    /// <summary>Pulls into A the temporary <see cref="PushTemporaryA"/> pushed.</summary>
    void PopTemporaryA();

    /// <summary>Evaluates a source expression as a signed or unsigned word of its own type into the zero-page pair at <paramref name="low"/>.</summary>
    void EmitWordExpressionToZeroPage(ExpressionSyntax expression, byte low);

    /// <summary>Whether the statement being emitted runs once, outside any branch or loop of the program's main block.</summary>
    bool IsSetupPosition { get; }

    /// <summary>The build report's record of the storage the compiler keeps for a construct.</summary>
    CompilerStorageRecorder StorageRecorder { get; }
}

/// <summary>The NES memory a library RAM block is reserved in.</summary>
public enum NesRamSpace
{
    /// <summary>The zero page, taken from the top of the program's locals.</summary>
    ZeroPage,

    /// <summary>The bytes of <c>$0300-$07FF</c> the target's own state leaves free in this program.</summary>
    WorkRam,

    /// <summary>The cartridge's PRG-RAM (<c>$6000-$7FFF</c>); a build without it is retried on a cartridge that has it.</summary>
    PrgRam,
}

/// <summary>Physical facts known before library RAM reservation on this link attempt.</summary>
public sealed record NesRamSetup(
    int? UnavailableFlagGridLimit,
    bool WaitsForFrames,
    bool StagesPlainColumns,
    INesPackedRuntimePlan? PackedPlan,
    bool UsesSeparateTables);

/// <summary>A contiguous RAM block reserved for a machine extension.</summary>
public readonly record struct NesRamAllocation(string Library, string Name, NesRamSpace Space, ushort Start, int Length, int Alignment)
{
    public int EndExclusive => checked(Start + Length);

    public ushort EndInclusive => checked((ushort)(EndExclusive - 1));
}

/// <summary>Library-neutral RAM block allocator backed by the NES runtime memory layout.</summary>
public interface INesRamAllocator
{
    /// <summary>
    /// Reserves <paramref name="length"/> contiguous bytes aligned to power-of-two <paramref name="alignment"/> in
    /// <paramref name="space"/>. Optional <paramref name="symbols"/> publish named offsets inside the block to debugger
    /// symbols and the runtime ABI.
    /// </summary>
    NesRamAllocation Allocate(
        string name,
        int length,
        int alignment = 1,
        NesRamSpace space = NesRamSpace.WorkRam,
        IReadOnlyList<RamBlockSymbol>? symbols = null);
}

public static class NesRamBlocks
{
    /// <summary>The block <paramref name="declare"/> declares, reserved in <paramref name="space"/> under its own name and alignment.</summary>
    public static T Reserve<T>(this INesRamAllocator ram, Func<RamBlockFields, T> declare, NesRamSpace space = NesRamSpace.WorkRam)
        where T : RamBlock, IRamBlock
    {
        var fields = new RamBlockFields(T.Name);
        var block = declare(fields);
        fields.Place(ram.Allocate(T.Name, fields.Bytes, T.Alignment, space, fields.Symbols).Start);
        return block;
    }

    /// <summary>The address of a field of a <see cref="NesRamSpace.ZeroPage"/> block, as the byte a zero-page instruction takes.</summary>
    public static byte ZeroPage(this RamField field)
    {
        ushort address = field;
        return address <= byte.MaxValue
            ? (byte)address
            : throw new RetroSharp.Core.InternalCompilerError($"NES RAM field at ${address:X4} was read as zero page.");
    }
}

/// <summary>PRG ROM placement region requested for a library-contributed NES data blob.</summary>
public enum NesRomDataPlacementKind
{
    /// <summary>Fixed PRG ($C000-$FFFF on MMC3, $8000-$FFFF on mapper 0).</summary>
    Fixed,

    /// <summary>MMC3 pinned R7 bank ($A000-$BFFF); falls back to fixed PRG on mapper 0.</summary>
    PinnedR7,

    /// <summary>MMC3 switchable R6 bank ($8000-$9FFF), packed by the NES target without crossing an 8 KiB bank.</summary>
    R6,

    /// <summary>
    /// Bytes the DMC channel reads: at the next 64-byte-aligned address at or above $C000, in submission order, before
    /// the reset trailer. The placement is recorded with bank -1 (fixed PRG).
    /// </summary>
    DpcmSample,

    /// <summary>
    /// Data read through R7 that may bank: laid out with <see cref="PinnedR7"/> data in submission order when
    /// <see cref="NesRomDataContext.BanksR7Data"/> is false, and in fixed PRG on mapper 0. When pinned R7 overflows
    /// and would fit without it, the link retries with the R7 data banked.
    /// </summary>
    BankableR7,

    /// <summary>
    /// A segment of a switchable 8 KiB bank that R7 maps at $A000-$BFFF, submitted when
    /// <see cref="NesRomDataContext.BanksR7Data"/> is true. The blob names its bank (<see cref="NesRomDataBlob.R7Bank"/>)
    /// and its offset in it (<see cref="NesRomDataBlob.R7BankOffset"/>); each named bank takes, in the order the names
    /// first appear, the next free PRG bank. The segment is built once every R7 bank and DPCM sample is placed.
    /// </summary>
    R7Bank,
}

/// <summary>The MMC3 window R7 maps, where <see cref="NesRomDataPlacementKind.R7Bank"/> segments are read.</summary>
public static class NesR7Window
{
    /// <summary>The CPU address of the window.</summary>
    public const ushort CpuAddress = 0xA000;

    /// <summary>The bytes of the window, and so of one R7 bank.</summary>
    public const int Size = 8 * 1_024;
}

/// <summary>
/// Read-only data contributed by an NES machine extension for a PRG ROM region (<see cref="NesRomDataPlacementKind"/>).
/// Plain blobs carry fixed bytes; relocatable blobs carry a length, internal label offsets, and a builder evaluated
/// at the target-assigned CPU base address.
/// </summary>
public sealed record NesRomDataBlob
{
    public NesRomDataBlob(
        string label,
        byte[] data,
        NesRomDataPlacementKind placement = NesRomDataPlacementKind.Fixed,
        string? owner = null)
        : this(
            label,
            data?.Length ?? throw new ArgumentNullException(nameof(data)),
            new Dictionary<string, int>(StringComparer.Ordinal) { [label] = 0 },
            _ => data,
            placement,
            owner ?? label,
            data)
    {
    }

    public NesRomDataBlob(
        string label,
        int length,
        IReadOnlyDictionary<string, int> labels,
        Func<ushort, byte[]> build,
        NesRomDataPlacementKind placement = NesRomDataPlacementKind.R6,
        string? owner = null)
        : this(label, length, labels, build, placement, owner ?? label, data: null)
    {
    }

    private NesRomDataBlob(
        string label,
        int length,
        IReadOnlyDictionary<string, int> labels,
        Func<ushort, byte[]> build,
        NesRomDataPlacementKind placement,
        string owner,
        byte[]? data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        Label = label;
        Length = length;
        Labels = labels;
        Build = build;
        Placement = placement;
        Owner = owner;
        Data = data;
    }

    public string Label { get; }

    public int Length { get; }

    public IReadOnlyDictionary<string, int> Labels { get; }

    public Func<ushort, byte[]> Build { get; }

    public NesRomDataPlacementKind Placement { get; }

    public string Owner { get; }

    /// <summary>Plain bytes when constructed from a byte array; null for relocatable blobs.</summary>
    public byte[]? Data { get; }

    /// <summary>The switchable R7 bank an <see cref="NesRomDataPlacementKind.R7Bank"/> segment goes in, named by the extension.</summary>
    public string? R7Bank { get; init; }

    /// <summary>The offset of an <see cref="NesRomDataPlacementKind.R7Bank"/> segment in its bank.</summary>
    public int R7BankOffset { get; init; }
}

/// <summary>Library-neutral ROM data allocator for NES machine extensions.</summary>
public interface INesRomDataAllocator
{
    void Add(NesRomDataBlob blob);

    IReadOnlyList<NesRomDataBlob> Blobs { get; }

    bool TryGetPlacement(string label, out int bank, out ushort address);
}

/// <summary>Context handed to <see cref="NesMachineExtension.CollectRomData"/> during NES ROM layout planning.</summary>
public sealed class NesRomDataContext
{
    internal NesRomDataContext(
        bool isMmc3,
        INesRomDataAllocator romData,
        int nameTableByteCount,
        bool usesSeparateTables,
        bool emitsColumnAnimationTables,
        bool hasStraddlingVisualPlanes,
        IReadOnlyList<INesPackedRuntimePlan>? dataSets,
        bool banksR7Data = false)
    {
        IsMmc3 = isMmc3;
        BanksR7Data = banksR7Data;
        RomData = romData;
        NameTableByteCount = nameTableByteCount;
        UsesSeparateTables = usesSeparateTables;
        EmitsColumnAnimationTables = emitsColumnAnimationTables;
        HasStraddlingVisualPlanes = hasStraddlingVisualPlanes;
        DataSets = dataSets;
    }

    public bool IsMmc3 { get; }

    /// <summary>
    /// Whether this link attempt banks the R7 data: an extension then submits
    /// <see cref="NesRomDataPlacementKind.R7Bank"/> segments, and <see cref="NesRomDataPlacementKind.BankableR7"/> blobs otherwise.
    /// </summary>
    public bool BanksR7Data { get; }

    public INesRomDataAllocator RomData { get; }

    public int NameTableByteCount { get; }

    public bool UsesSeparateTables { get; }

    public bool EmitsColumnAnimationTables { get; }

    public bool HasStraddlingVisualPlanes { get; }

    public IReadOnlyList<INesPackedRuntimePlan>? DataSets { get; }
}

/// <summary>Hardware primitives exposed by the NES target to library-owned machine extensions, emitting the target's canonical hardware sequences.</summary>
public interface INesHardwarePrimitives
{
    bool IsMmc3 { get; }

    ushort OamShadowAddress { get; }

    ushort Mmc3R6ShadowAddress { get; }

    ushort PpuControlAddress { get; }

    ushort PpuMaskAddress { get; }

    ushort PpuStatusAddress { get; }

    ushort PpuScrollAddress { get; }

    ushort PpuDataAddress { get; }

    byte Mmc3ChrInversion { get; }

    byte BootR7Bank { get; }

    ushort Mmc3BootNameTableAddress { get; }

    string BootNameTableLabel { get; }

    string Mmc3SelectR6Label { get; }

    string Mmc3SelectR7Label { get; }

    string InlinePackLabel { get; }

    int MaximumStaticColumnsPerVerticalBlank { get; }

    void EmitOamDma();

    void EmitClearOamShadow();

    void EmitAwaitFrameSignal();

    void EmitConsumeFrameSignal();

    void EmitAwaitVerticalBlank(bool releasesBootHold = true);

    void EmitRenderingOnMaskToA();

    void EmitRenderStart(bool publishesScroll, byte ppuControlBase, bool showsPicture, string? label = null);

    /// <summary>Disables PPU rendering ($2001 = 0) and notifies any scroll split, leaving A = 0.</summary>
    void EmitPpuBlankRendering();

    /// <summary>
    /// Waits for the next vertical blank's frame signal and turns rendering off ($2001 = 0) at its top, so the name tables
    /// can be written whole. Clobbers A.
    /// </summary>
    void EmitRenderingOffInVBlank();

    /// <summary>
    /// Holds rendering off, after <see cref="EmitRenderingOffInVBlank"/>, until the next frame boundary's vertical blank,
    /// which turns it on again with the split's mask before its writes. Only in a program whose frame boundary publishes
    /// a held screen. Clobbers A.
    /// </summary>
    void EmitHoldRenderingOff();

    /// <summary>Sets PPUADDR ($2006) to <paramref name="address"/>, high byte first, leaving A = its low byte.</summary>
    void EmitPpuSetAddress(ushort address);

    /// <summary>
    /// With rendering off, writes A to PPUDATA ($2007) <paramref name="bytesPerCount"/> (1-256) times for each count in X
    /// (1-255), filling name-table rows or attribute bytes. Keeps A; clobbers X and, with <paramref name="bytesPerCount"/>
    /// above 1, Y.
    /// </summary>
    void EmitPpuWriteRepeated(int bytesPerCount);

    /// <summary>
    /// The scroll held at the first name table's corner, (0, 0), with the program's PPUCTRL, as written outside the frame
    /// boundary: after PPU address writes moved it in a program no frame wait writes the scroll of. Clobbers A.
    /// </summary>
    void EmitCornerScroll();

    /// <summary>Sets PPUADDR ($2006) to <c>$2000 + [chunkIndexAddress] * 32</c> after latching PPUSTATUS ($2002).</summary>
    void EmitPpuSetNameTableChunkAddressFromAddress(ushort chunkIndexAddress);

    /// <summary>Copies 32 bytes from <paramref name="sourceAddress"/> to PPUDATA ($2007). Clobbers A and X.</summary>
    void EmitPpuUploadChunk32(ushort sourceAddress);

    /// <summary>Uploads 32 palette bytes from <paramref name="sourceAddress"/> to PPU $3F00..$3F1F. Clobbers A and X.</summary>
    void EmitPpuUploadPalette32(ushort sourceAddress);

    /// <summary>Selects the MMC3 R6 PRG bank currently in A via the target's canonical helper.</summary>
    void EmitMmc3SelectR6FromA();

    /// <summary>Selects the MMC3 R7 PRG bank currently in A via the target's canonical helper.</summary>
    void EmitMmc3SelectR7FromA();

    /// <summary>Restores the previously pushed MMC3 R6 PRG bank from the CPU stack into R6 and its shadow. Clobbers A.</summary>
    void EmitMmc3RestoreR6FromStack();

    /// <summary>Selects the MMC3 R6 PRG bank stored at <paramref name="bankAddress"/> into R6 and its shadow. Clobbers A.</summary>
    void EmitMmc3SelectR6FromAddress(ushort bankAddress);

    /// <summary>Selects MMC3 background CHR banks R2..R5 from per-entry tables indexed by X. Preserves X; clobbers A and Y.</summary>
    void EmitMmc3SelectBackgroundChrFromTables(string chrBaseTableLabel, string chrPage3TableLabel);

    /// <summary>In a vertical blank, selects MMC3 R5 from the table entry at X.</summary>
    void EmitMmc3SelectBackgroundChrPageFromTable(string label);

    /// <summary>Selects MMC3 sprite CHR bank R1 ($1800..$1FFF) from a per-entry table indexed by X. Preserves X; clobbers A.</summary>
    void EmitMmc3SelectSpriteChrFromTable(string spriteChrTableLabel);

    void EmitArmScrollSplit(bool keepsScroll, bool frameWrite = false);

    void EmitWriteShownScroll(bool armSplit = true, bool frameWrite = false);

    NesVideoSafeSharing VideoSafeSharing(NesPackedColumnCommit commit);

    void RequirePackedColumnBandBudget(NesPackedColumnCommit commit, string configurationDescription);

    void RequireRawColumnCommitBudget(long cycles, int rows, int attributeRows, string configurationDescription);

    void ConfigureColumnUploadBudget(long cycles);
}

/// <summary>Read-only program validation facts handed to <see cref="NesMachineExtension.ValidateProgram"/>.</summary>
public sealed record NesProgramValidationContext(
    int MapCount,
    bool RequiresR6,
    long NtscVBlankCycles,
    long OamDmaCycles);

/// <summary>
/// The split of the picture a build takes, as its report tells it: the MMC3's scanline interrupt at
/// <paramref name="Line"/> shows <paramref name="Rows"/> name-table rows from <paramref name="NameTableRow"/>, of the
/// name tables at <paramref name="NameTableColumn"/>, in at most <paramref name="FrameCycles"/> CPU cycles a frame.
/// </summary>
public sealed record NesScreenSplit(int Line, int NameTableRow, int NameTableColumn, int Rows, int FrameCycles);

/// <summary>Inputs handed to <see cref="NesMachineExtension.PublishStorage"/> after compilation.</summary>
public sealed record NesStoragePublicationContext(
    SdkPluginMemoryRegion Region,
    bool HasMultiMap);

/// <summary>Linked access to the PPU, CHR, and bank placements.</summary>
public sealed class NesVideoServices
{
    internal NesVideoServices(
        NesBackgroundImage image,
        int nameTableUploadByteCount,
        IReadOnlyList<(int First, int Count)> splitChunks,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool emitsColumnAnimationTables,
        IReadOnlyList<IReadOnlyList<int>> payloadSegmentBanks,
        bool hasScrollSplit,
        Action<ushort> emitActivatedColors,
        Func<ushort, ushort> activatedColors,
        Action emitActivatedColorsShown,
        Action emitRestoreScrollAfterPpuWrites,
        Func<SdkStorageLocation, bool> isWordStorage,
        Action<string> recordSharedSubroutineLabel,
        NesSpriteDrawBridge sprites)
    {
        Image = image;
        NameTableUploadByteCount = nameTableUploadByteCount;
        SplitChunks = splitChunks;
        UsesSeparateTables = usesSeparateTables;
        HasStraddlingVisualPlanes = hasStraddlingVisualPlanes;
        EmitsColumnAnimationTables = emitsColumnAnimationTables;
        PayloadSegmentBanks = payloadSegmentBanks;
        HasScrollSplit = hasScrollSplit;
        EmitActivatedColors = emitActivatedColors;
        ActivatedColors = activatedColors;
        EmitActivatedColorsShown = emitActivatedColorsShown;
        EmitRestoreScrollAfterPpuWrites = emitRestoreScrollAfterPpuWrites;
        IsWordStorage = isWordStorage;
        RecordSharedSubroutineLabel = recordSharedSubroutineLabel;
        Sprites = sprites;
    }

    public NesBackgroundImage Image { get; }

    public int NameTableUploadByteCount { get; }

    public IReadOnlyList<(int First, int Count)> SplitChunks { get; }

    public bool UsesSeparateTables { get; }

    public bool HasStraddlingVisualPlanes { get; }

    public bool EmitsColumnAnimationTables { get; }

    public IReadOnlyList<IReadOnlyList<int>> PayloadSegmentBanks { get; }

    public bool HasScrollSplit { get; }

    /// <summary>
    /// At a scene activation's commit preparation, with rendering off: the 32 palette bytes at the given address, the
    /// scene's colors, become those vblank_palette_write keeps, which SDK source reads and writes before the commit.
    /// Emits nothing in a program that keeps none. Clobbers A and X.
    /// </summary>
    public Action<ushort> EmitActivatedColors { get; }

    /// <summary>
    /// The 32 bytes a scene activation's commit writes to the palette for the scene's colors at the given address: those
    /// vblank_palette_write keeps (<see cref="EmitActivatedColors"/>) in a program that keeps them, else those colors.
    /// </summary>
    public Func<ushort, ushort> ActivatedColors { get; }

    /// <summary>
    /// After the commit wrote <see cref="ActivatedColors"/> to the palette: those vblank_palette_write keeps no longer wait
    /// for a frame boundary. Emits nothing in a program that keeps none. Clobbers A.
    /// </summary>
    public Action EmitActivatedColorsShown { get; }

    /// <summary>
    /// In a vertical blank, after writes through $2006 and $2007, which overwrote the scroll: the scroll the frame shows,
    /// the camera's when it has one.
    /// </summary>
    public Action EmitRestoreScrollAfterPpuWrites { get; }

    public Func<SdkStorageLocation, bool> IsWordStorage { get; }

    public Action<string> RecordSharedSubroutineLabel { get; }

    /// <summary>The program's logical sprites and the target's plans for them.</summary>
    public NesSpriteDrawBridge Sprites { get; }
}

/// <summary>Target machine services handed to a <see cref="NesMachineExtension"/> during NES compilation.</summary>
public sealed class NesLoweringContext
{
    internal NesLoweringContext(
        INesCodeBuilder builder,
        INesExpressionEmitter expressions,
        INesRomDataAllocator romData,
        INesHardwarePrimitives hardware,
        ProgramFunctions functions,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyList<DeclarationSymbol> declarations,
        NesVideoServices video)
    {
        Builder = builder;
        Expressions = expressions;
        RomData = romData;
        Hardware = hardware;
        Functions = functions;
        Intrinsics = intrinsics;
        ResourceDeclarations = resourceDeclarations;
        Declarations = declarations;
        Video = video;
    }

    public INesCodeBuilder Builder { get; }

    public INesExpressionEmitter Expressions { get; }

    public INesRomDataAllocator RomData { get; }

    public INesHardwarePrimitives Hardware { get; }

    public ProgramFunctions Functions { get; }

    public TargetIntrinsicCatalog Intrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    public IReadOnlyList<DeclarationSymbol> Declarations { get; }

    public NesVideoServices Video { get; }
}

/// <summary>
/// Library-neutral NES machine-lowering extension. Implementations live in library-owned
/// per-target assemblies and plug into NES compilation through <see cref="MachineExtensionSet{TExtension}"/>.
/// </summary>
public abstract class NesMachineExtension : MachineCallLoweringExtension<NesLoweringContext>
{
    public virtual IReadOnlyList<NesAbiConstantGroup> AbiConstantGroups => [];

    /// <summary>Fixed symbol labels owned by this extension that should appear in the build report's fixed symbol table when defined.</summary>
    public virtual IEnumerable<string> ReportedFixedSymbolLabels => [];

    /// <summary>Validates target-budget constraints for the prepared program before ROM layout and emission.</summary>
    public virtual void ValidateProgram(NesProgramValidationContext context) { }

    /// <summary>Creates the tenant of the object pattern table for a program's video, or null if unhandled.</summary>
    public virtual INesObjectPatterns? CreateObjectPatterns(NesObjectPatternSetup setup) => null;

    /// <summary>Selects the program to emit after target constants and shared bodies settle, again on a link retry.</summary>
    public virtual CellWriteUsage? SelectProgram(SdkProgramIndex program, SharedBodyPlan sharedBodies, bool switchesMaps) => null;

    /// <summary>
    /// The sections the extension adds to the build report of the program whose object patterns are
    /// <paramref name="objectPatterns"/>, whose run-time background is <paramref name="background"/> and whose picture
    /// <paramref name="split"/> splits, if any, which the report lists without reading them; none by default.
    /// </summary>
    public virtual IEnumerable<BuildReportSection> ReportSections(INesObjectPatterns objectPatterns, NesScreenSplit? split) => [];

    /// <summary>
    /// Runs the program's static setup beside the object patterns of the same build and returns the background the boot
    /// loads and the run time reads, or null if unhandled: the NES then leaves the background blank
    /// (<see cref="NesBackgroundImage.Blank"/>).
    /// </summary>
    public virtual NesBackgroundImage? CreateBackgroundImage(NesBackgroundSetup setup) => null;

    /// <summary>Creates the per-build packed runtime plan before ROM layout, or null if unhandled.</summary>
    public virtual INesPackedRuntimePlan? CreatePackedRuntimePlan(byte[] bytes, int index) => null;

    public virtual INesScrollEmitter? CreateScrollEmitter(NesVideoSetup setup) => null;

    /// <summary>Flushes the extension's queued writes while the display is off. Returns true if scroll needs restoring.</summary>
    public virtual bool EmitCellFlush(NesLoweringContext context) => false;

    /// <summary>Initializes the per-build cell-write lowering state over the hardware queue (<see cref="NesCellWriteQueue"/>).</summary>
    public virtual void PrepareCellWrites(NesCellWriteSetup setup) { }

    /// <summary>
    /// Emits the extension's cell routines in place of the plain <see cref="NesCellWriteQueue.CellLabel"/>, calling
    /// <paramref name="emitQueueRoutines"/> where the queue's own routines go, or returns false.
    /// </summary>
    public virtual bool TryEmitCellWriteRoutines(NesLoweringContext context, Action emitQueueRoutines) => false;

    /// <summary>Declares the transfers and costs for the selected layout before lowering.</summary>
    public virtual NesVBlankWork? PlanVBlank(NesVBlankSetup setup) => null;

    /// <summary>Emits the planned transfer after cell and palette writes, before OAM.</summary>
    public virtual void EmitVBlankWork(NesLoweringContext context) { }

    /// <summary>Settles work after the OAM transfer, outside the video-safe write sequence.</summary>
    public virtual void EmitAfterVBlank(NesLoweringContext context) { }

    /// <summary>Bytes kept ahead of library blocks, sharing the target's transfer area with queued cells.</summary>
    public virtual int TransferScratchBytes(bool usesPackedColumns) => 0;

    /// <summary>Publishes RAM storage owned by this extension for tools and sidecars.</summary>
    public virtual IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(NesStoragePublicationContext context) =>
        new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);

    /// <summary>Initializes the per-build flag-query and tile-touch lowering state.</summary>
    public virtual void PrepareLookups(NesVideoSetup setup) { }

    /// <summary>Emits resident cell-redraw, tile-change, flag-query, column-step, and tile-touch subroutines.</summary>
    public virtual void EmitFlagQueryRoutines(NesLoweringContext context) { }

    /// <summary>Submits fixed, pinned R7, or switchable R6 read-only data blobs before ROM layout places R6 segments.</summary>
    public virtual void CollectRomData(NesRomDataContext context) { }

    /// <summary>
    /// Starts a build attempt's reservations: <paramref name="ram"/> places this extension's blocks. The program's locals
    /// take what its <see cref="NesRamSpace.ZeroPage"/> and <see cref="NesRamSpace.PrgRam"/> blocks leave, so those are
    /// reserved here, from the program <paramref name="setup"/> describes; a <see cref="NesRamSpace.WorkRam"/> block may be
    /// reserved at any point of the attempt.
    /// </summary>
    public virtual void AllocateRam(INesRamAllocator ram, NesRamSetup setup) { }

    /// <summary>
    /// The byte that is nonzero while the first name table's rows below the scroll split hold something other than what
    /// the split shows there, so that the split's interrupt stays unarmed and the picture runs down to the screen's last
    /// row; null when this extension writes none. Read once the attempt's RAM is reserved.
    /// </summary>
    public virtual ushort? SplitRowsCoveredFlag => null;

    /// <summary>
    /// The work RAM byte the main thread tests for zero again after a push, so that it pulls only on the branch that
    /// pushed; the stack analyzer follows that byte's value to pair the push with its pull. Null when this extension
    /// emits no such pair. Read once the attempt's RAM is reserved.
    /// </summary>
    public virtual ushort? StackTrackedFlag => null;

    /// <summary>
    /// The zero-page byte that is nonzero while the screen shows the first name table from its corner, with bit 0 set
    /// once it shows it whole, which the scroll split's arming and interrupt and the frame's scroll write read; null when
    /// this extension shows none. Read once the attempt's RAM is reserved.
    /// </summary>
    public virtual byte? FirstNameTableShownFlag => null;

    /// <summary>Optional lock for a transfer that owns shadow OAM. Read after RAM allocation.</summary>
    public virtual NesOamHold? OamHold => null;

    /// <summary>The limits this extension's reservations add to the capacity report, with what the program uses of each.</summary>
    public virtual IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits => [];

    /// <summary>The capacity report's notes about this extension's reservations.</summary>
    public virtual IReadOnlyList<string> CapacityNotes => [];

    /// <summary>Emits boot state initialization before the target's Tiled animations and camera setup.</summary>
    public virtual void EmitBootStateInitialization(NesLoweringContext context) { }

    /// <summary>Emits boot state initialization after the target's Tiled animations, before the camera setup.</summary>
    public virtual void EmitLateBootStateInitialization(NesLoweringContext context) { }

    public virtual void EmitStartupBeforeRender(NesLoweringContext context) { }

    /// <summary>Runs at the top of a vertical blank to release any unclaimed boot display hold.</summary>
    public virtual void EmitBootHoldRelease(NesLoweringContext context) { }

    /// <summary>Whether this extension emits NMI VBlank work for the current program; opt in explicitly by overriding.</summary>
    public virtual bool HasNmiVBlankWork => false;

    public virtual void EmitNmiVBlankWork(NesLoweringContext context) { }

    /// <summary>Emits resident subroutines at the start of the target's shared-subroutine section.</summary>
    public virtual void EmitResidentRoutines(NesLoweringContext context) { }

    /// <summary>Emits the routines and tables of palette entries the extension writes, after the target's palette routines.</summary>
    public virtual void EmitPaletteRoutines(NesLoweringContext context) { }

    /// <summary>Emits resident data past the subroutines the program's code referenced, before the Tiled animation's routines.</summary>
    public virtual void EmitResidentData(NesLoweringContext context) { }

    public virtual void EmitFixedRoutines(NesLoweringContext context) { }

    public virtual void EmitFixedData(NesLoweringContext context) { }

    /// <summary>Defines pinned R7 labels for resident map tables (before audio), returning the address after them.</summary>
    public virtual int DefinePinnedMapLabels(INesCodeBuilder builder, NesResidentMapDataInput input, int startAddress) => startAddress;

    /// <summary>Emits pinned R7 data for resident map tables (before audio) after fixed labels have been linked.</summary>
    public virtual void EmitPinnedMapData(INesCodeBuilder pinnedBuilder, IReadOnlyDictionary<string, ushort> fixedSymbolAddresses, NesResidentMapDataInput input) { }

    /// <summary>Emits fixed PRG resident map tables (after mapper-0 nametables).</summary>
    public virtual void EmitFixedMapData(INesCodeBuilder builder, NesResidentMapDataInput input, bool isMmc3) { }
}
