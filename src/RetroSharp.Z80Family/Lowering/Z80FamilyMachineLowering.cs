namespace RetroSharp.Z80Family.Lowering;

using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>The Z80-family CPU dialect a code builder encodes for.</summary>
public enum Z80FamilyCpuKind
{
    Sm83,
    Z80,
}

/// <summary>
/// Library-neutral Z80-family assembler and code-building surface exposed to target machine extensions
/// without targets referencing any library assembly.
/// </summary>
public interface IZ80FamilyCodeBuilder : ICodeLabels
{
    Z80FamilyCpuKind CpuKind { get; }

    int CurrentOffset { get; }

    void ExternalLabel(string name, ushort address);

    bool TryLabelOffset(string name, out int offset);

    bool TryLabelAddress(string name, out ushort address);

    void Emit(params byte[] values);

    void EmitWord(ushort value);

    void EmitLabelLowByte(string label);

    void EmitLabelHighByte(string label);

    void EmitLabelAddress(string label);

    void LoadAImmediate(byte value);

    void LoadAConstant(byte value);

    void LoadA(ushort address);

    void StoreA(ushort address);

    void LoadHl(ushort value);

    void LoadHlLabel(string label);

    void LoadDe(ushort value);

    void LoadDeLabel(string label);

    void LoadDeAbsolute(ushort address);

    void LoadBc(ushort value);

    void LoadAFromHl();

    void LoadAFromHlIncrement();

    void StoreAToHl();

    void StoreAToHlIncrement();

    void CopyBBytesFromDeToHl();

    void LoadDFromHl();

    void LoadEFromHl();

    void LoadDeFromHl();

    void LoadBcFromDe();

    void LoadAFromB();

    void LoadAFromC();

    void LoadAFromD();

    void LoadAFromE();

    void LoadAFromH();

    void LoadAFromL();

    void LoadBFromA();

    void LoadCFromA();

    void LoadDFromA();

    void LoadDImmediate(byte value);

    void LoadEFromA();

    void LoadHFromA();

    void LoadLFromA();

    void LoadLFromE();

    void LoadHImmediate(byte value);

    void LoadHlAbsolute(ushort address);

    void StoreHlAbsolute(ushort address);

    void StoreDeAbsolute(ushort address);

    void DecrementBJumpIfNotZero(string label);

    void XorA();

    void XorImmediate(byte value);

    void OrAFromA();

    void OrAFromB();

    void OrAFromC();

    void CompareImmediate(byte value);

    void CompareB();

    void CompareC();

    void AndImmediate(byte value);

    void AndAFromB();

    void AndAFromC();

    void OrImmediate(byte value);

    void AddAFromA();

    void AddAFromB();

    void AddAFromC();

    void AddAFromE();

    void AddAFromHl();

    void OrAFromHl();

    /// <summary>A *= <paramref name="factor"/> (1..255), low byte, with shifts and adds; uses C.</summary>
    void MultiplyAByConstantUsingC(int factor);

    void AddAImmediate(byte value);

    void AdcAFromB();

    void AdcAImmediate(byte value);

    void SubtractB();

    void SubtractAFromC();

    void SubtractE();

    void SubtractAImmediate(byte value);

    void SbcAImmediate(byte value);

    void SbcAFromA();

    void SbcB();

    void SbcC();

    void SbcD();

    void IncrementA();

    void DecrementA();

    void ShiftRightLogicalA();

    void Rlca();

    void PushAf();

    void PopAf();

    void PushBc();

    void PopBc();

    void PushDe();

    void PopDe();

    void PushHl();

    void PopHl();

    void AddHlHl();

    void AddHlDe();

    void AddHlBc();

    void IncrementHl();

    void DecrementHl();

    void DecrementDe();

    void JumpRelative(byte opcode, string label);

    void JumpAbsolute(string label);

    void JumpAbsolute(byte opcode, string label);

    void Call(string label);

    void Return();

    void EmitBankedCall(string label);

    void EmitBankedJump(byte opcode, string label);

    Z80FamilyBankedData? BankedData(string name, string remedy);

    void EmitBankedRoutine(Action emit, string? group = null);

    void EmitInOneBank(string what, Action emit);

    void LoadAImmediateBankOf(string label);

    void BeginOwner(string owner);

    void Enter(string label);
}

/// <summary>
/// Library-neutral expression and operand services offered by the Z80-family language core to
/// per-target machine extensions.
/// </summary>
public interface IZ80FamilyExpressionEmitter
{
    /// <summary>Compile a leaf routine over bytes in the runtime's fixed RAM.</summary>
    void EmitRuntime(RuntimeRoutine routine);

    bool IsSetupPosition { get; }

    CompilerStorageRecorder StorageRecorder { get; }

    void EmitByteExpressionToA(SdkByteExpression expression);

    void EmitWordExpressionToA(SdkWordExpression expression, bool highByte);

    void EmitWordExpressionToDe(SdkWordExpression expression, int offset = 0);

    void EmitWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false);

    void EmitSourceExpressionToA(ExpressionSyntax expression);

    void EmitSourceWordExpressionToDe(ExpressionSyntax expression);

    void EmitStoreSplitWordImmediate(ushort lowAddress, ushort highAddress, int value);

    bool TrySourceConstant(ExpressionSyntax expression, out int value);

    bool IsWordStorage(SdkStorageLocation location);

    void PushTemporaryDe();

    void PopTemporaryDe();

    void PushTemporaryHl();

    void PopTemporaryHl();

    void PushTemporaryBc();

    void PopTemporaryBc();

    void EmitWithIndexedAddressReuse(string baseName, string indexName, Action emit);
}

/// <summary>Hardware RAM memory class offered by a Z80-family target for library RAM block reservations.</summary>
public enum Z80FamilyRamClass
{
    /// <summary>Main work RAM (Game Boy WRAM, Master System / Game Gear work RAM).</summary>
    WorkRam,

    /// <summary>Fast high RAM (Game Boy HRAM <c>$FF80-$FFFE</c>; unsupported on targets without HRAM).</summary>
    HighRam,
}

/// <summary>A contiguous RAM block carved for a machine extension from a target hardware memory class.</summary>
public readonly record struct Z80FamilyRamAllocation(
    string Library,
    string Name,
    Z80FamilyRamClass MemoryClass,
    ushort Start,
    int Length,
    int Alignment = 1)
{
    public int EndExclusive => checked(Start + Length);

    public ushort EndInclusive => checked((ushort)(EndExclusive - 1));
}

/// <summary>Library-neutral RAM block allocator backed by a Z80-family target's runtime memory layout.</summary>
public interface IZ80FamilyRamAllocator
{
    /// <summary>
    /// Reserves <paramref name="length"/> contiguous bytes aligned to power-of-two <paramref name="alignment"/>
    /// in <paramref name="memoryClass"/>. Optional <paramref name="symbols"/> publish named offsets inside the block
    /// to debugger symbols and the runtime ABI.
    /// </summary>
    Z80FamilyRamAllocation Allocate(
        string name,
        int length,
        int alignment = 1,
        Z80FamilyRamClass memoryClass = Z80FamilyRamClass.WorkRam,
        IReadOnlyList<RamBlockSymbol>? symbols = null);
}

public static class Z80FamilyRamBlocks
{
    /// <summary>The block <paramref name="declare"/> declares, reserved in <paramref name="memoryClass"/> under its own name and alignment.</summary>
    public static T Reserve<T>(this IZ80FamilyRamAllocator ram, Func<RamBlockFields, T> declare, Z80FamilyRamClass memoryClass = Z80FamilyRamClass.WorkRam)
        where T : RamBlock, IRamBlock
    {
        var fields = new RamBlockFields(T.Name);
        var block = declare(fields);
        fields.Place(ram.Allocate(T.Name, fields.Bytes, T.Alignment, memoryClass, fields.Symbols).Start);
        return block;
    }
}

/// <summary>
/// Read-only data contributed by a machine extension for fixed or banked ROM placement.
/// Plain blobs carry fixed bytes; relocatable blobs carry a length, label offsets, and a builder
/// evaluated at the resolved base address and bank.
/// </summary>
public sealed record Z80FamilyRomDataBlob
{
    public Z80FamilyRomDataBlob(string label, byte[] data)
        : this(label, data, new Dictionary<string, int> { [label] = 0 })
    {
    }

    /// <summary>Plain bytes with labels at offsets inside them; <paramref name="labels"/> maps <paramref name="label"/> to 0.</summary>
    public Z80FamilyRomDataBlob(string label, byte[] data, IReadOnlyDictionary<string, int> labels)
        : this(label, data?.Length ?? throw new ArgumentNullException(nameof(data)), labels, (_, _) => data, bankAligned: false, data)
    {
    }

    public Z80FamilyRomDataBlob(
        string label,
        int length,
        IReadOnlyDictionary<string, int> labels,
        Func<int, int, byte[]> build,
        bool bankAligned = false)
        : this(label, length, labels, build, bankAligned, data: null)
    {
    }

    private Z80FamilyRomDataBlob(
        string label,
        int length,
        IReadOnlyDictionary<string, int> labels,
        Func<int, int, byte[]> build,
        bool bankAligned,
        byte[]? data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(build);
        Label = label;
        Length = length;
        Labels = labels;
        Build = build;
        BankAligned = bankAligned;
        Data = data;
    }

    public string Label { get; }

    public int Length { get; }

    public IReadOnlyDictionary<string, int> Labels { get; }

    public Func<int, int, byte[]> Build { get; }

    public bool BankAligned { get; init; }

    /// <summary>Plain bytes when constructed from a byte array; null for relocatable blobs.</summary>
    public byte[]? Data { get; }

    /// <summary>What the build report names as the data's owner, such as the asset it holds; null keeps the target's name for it.</summary>
    public string? Owner { get; init; }
}

/// <summary>Library-neutral ROM/bank data allocator for Z80-family machine extensions.</summary>
public interface IZ80FamilyRomDataAllocator
{
    void Add(Z80FamilyRomDataBlob blob);

    IReadOnlyList<Z80FamilyRomDataBlob> Blobs { get; }

    bool TryGetPlacement(string label, out int bank, out ushort address);
}

/// <summary>Inputs handed to <see cref="Z80FamilyMachineExtension{TContext}.PublishStorage"/> after compilation.</summary>
public sealed class Z80FamilyStoragePublicationContext
{
    public Z80FamilyStoragePublicationContext(
        SdkPluginMemoryRegion region,
        bool hasMultiMap,
        bool hasOriginOffset = false)
    {
        Region = region;
        HasMultiMap = hasMultiMap;
        HasOriginOffset = hasOriginOffset;
    }

    public SdkPluginMemoryRegion Region { get; }

    public bool HasMultiMap { get; }

    public bool HasOriginOffset { get; }
}

/// <summary>
/// Shared lifecycle and call-lowering base class for Z80-family target machine extensions (Game Boy,
/// Master System, and Game Gear).
/// </summary>
public abstract class Z80FamilyMachineExtension<TContext> : MachineCallLoweringExtension<TContext>
{
    public virtual void AllocateRam(IZ80FamilyRamAllocator ram) { }

    /// <summary>The limits the extension's state holds the compiled program to, with what it uses, for the capacity report.</summary>
    public virtual IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits => [];

    /// <summary>What the capacity report says of the extension's state in the compiled program.</summary>
    public virtual IReadOnlyList<string> CapacityNotes => [];

    public virtual void EmitStartupDisplayOff(TContext context) { }

    public virtual void EmitStartupBeforeMain(TContext context) { }

    public virtual void EmitVBlankWork(TContext context) { }

    public virtual void EmitFixedRoutinesAndData(TContext context) { }

    public virtual bool HasFixedRoutines(TContext context) => false;

    /// <summary>Publishes library-owned RAM storage descriptions for runtime/AI sidecars.</summary>
    public virtual IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(Z80FamilyStoragePublicationContext context) =>
        new Dictionary<string, SdkPluginLinkedStorage>();
}

/// <summary>
/// Z80-family target machine extension parameterized by its target-specific ROM data collection context.
/// </summary>
public abstract class Z80FamilyMachineExtension<TContext, TRomDataContext> : Z80FamilyMachineExtension<TContext>
{
    public virtual void CollectRomData(TRomDataContext romData) { }
}
