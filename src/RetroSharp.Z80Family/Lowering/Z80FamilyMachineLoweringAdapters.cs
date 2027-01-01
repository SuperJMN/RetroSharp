namespace RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Z80Family;

internal sealed class Z80FamilyCodeBuilderAdapter(Z80FamilyBuilder builder) : IZ80FamilyCodeBuilder
{
    private readonly Z80FamilyBuilder builder = builder ?? throw new ArgumentNullException(nameof(builder));

    public Z80FamilyCpuKind CpuKind => ReferenceEquals(builder.Dialect, Sm83Dialect.Instance)
        ? Z80FamilyCpuKind.Sm83
        : Z80FamilyCpuKind.Z80;

    public int CurrentOffset => builder.Length;

    public string CreateLabel(string prefix) => builder.CreateLabel(prefix);

    public void Label(string name) => builder.Label(name);

    public void ExternalLabel(string name, ushort address) => builder.ExternalLabel(name, address);

    public bool TryLabelOffset(string name, out int offset) => builder.TryLabelOffset(name, out offset);

    public bool TryLabelAddress(string name, out ushort address) => builder.TryLabelAddress(name, out address);

    public void Emit(params byte[] values) => builder.Emit(values);

    public void EmitWord(ushort value) => builder.Emit((byte)(value & 0xFF), (byte)(value >> 8));

    public void EmitLabelLowByte(string label) => builder.EmitLabelLowByte(label);

    public void EmitLabelHighByte(string label) => builder.EmitLabelHighByte(label);

    public void EmitLabelAddress(string label)
    {
        builder.EmitLabelLowByte(label);
        builder.EmitLabelHighByte(label);
    }

    public void LoadAImmediate(byte value) => builder.LoadAImmediate(value);

    public void LoadAConstant(byte value) => builder.LoadAConstant(value);

    public void LoadA(ushort address) => builder.LoadA(address);

    public void StoreA(ushort address) => builder.StoreA(address);

    public void LoadHl(ushort value) => builder.LoadHl(value);

    public void LoadHlLabel(string label) => builder.LoadHl(label);

    public void LoadDe(ushort value) => builder.LoadDe(value);

    public void LoadDeLabel(string label) => builder.LoadDe(label);

    public void LoadDeAbsolute(ushort address) => builder.LoadDeAbsolute(address);

    public void LoadBc(ushort value) => builder.LoadBc(value);

    public void LoadAFromHl() => builder.LoadAFromHl();

    public void LoadAFromHlIncrement() => builder.LoadAFromHlIncrement();

    public void StoreAToHl() => builder.StoreHlA();

    public void StoreAToHlIncrement() => builder.StoreAToHlIncrement();

    public void CopyBBytesFromDeToHl() => builder.CopyBBytesFromDeToHl();

    public void LoadDFromHl() => builder.LoadDFromHl();

    public void LoadEFromHl() => builder.LoadEFromHl();

    public void LoadDeFromHl() => builder.LoadDeFromHl();

    public void LoadBcFromDe() => builder.LoadBcFromDe();

    public void LoadAFromB() => builder.LoadAFromB();

    public void LoadAFromC() => builder.LoadAFromC();

    public void LoadAFromD() => builder.LoadAFromD();

    public void LoadAFromE() => builder.LoadAFromE();

    public void LoadAFromH() => builder.LoadAFromH();

    public void LoadAFromL() => builder.LoadAFromL();

    public void LoadBFromA() => builder.LoadBFromA();

    public void LoadCFromA() => builder.LoadCFromA();

    public void LoadDFromA() => builder.LoadDFromA();

    public void LoadDImmediate(byte value) => builder.LoadDImmediate(value);

    public void LoadEFromA() => builder.LoadEFromA();

    public void LoadHFromA() => builder.LoadHFromA();

    public void LoadLFromA() => builder.LoadLFromA();

    public void LoadLFromE() => builder.LoadLFromE();

    public void LoadHImmediate(byte value) => builder.LoadHImmediate(value);

    public void LoadHlAbsolute(ushort address) => builder.LoadHlAbsolute(address);

    public void StoreHlAbsolute(ushort address) => builder.StoreHlAbsolute(address);

    public void StoreDeAbsolute(ushort address) => builder.StoreDeAbsolute(address);

    public void DecrementBJumpIfNotZero(string label) => builder.DecrementBJumpIfNotZero(label);

    public void XorA() => builder.XorA();

    public void XorImmediate(byte value) => builder.XorImmediate(value);

    public void OrAFromA() => builder.OrAFromA();

    public void OrAFromB() => builder.OrAFromB();

    public void OrAFromC() => builder.OrAFromC();

    public void CompareImmediate(byte value) => builder.CompareImmediate(value);

    public void CompareB() => builder.CompareB();

    public void CompareC() => builder.Emit(0xB9);

    public void AndImmediate(byte value) => builder.AndImmediate(value);

    public void AndAFromB() => builder.AndAFromB();

    public void AndAFromC() => builder.AndAFromC();

    public void OrImmediate(byte value) => builder.OrImmediate(value);

    public void AddAFromA() => builder.AddAFromA();

    public void AddAFromB() => builder.AddAFromB();

    public void AddAFromC() => builder.AddAFromC();

    public void AddAFromE() => builder.AddAFromE();

    public void AddAFromHl() => builder.AddAFromHl();

    public void OrAFromHl() => builder.OrAFromHl();

    public void MultiplyAByConstantUsingC(int factor) => builder.MultiplyAByConstantUsingC(factor);

    public void AddAImmediate(byte value) => builder.AddAImmediate(value);

    public void AdcAFromB() => builder.AdcAFromB();

    public void AdcAImmediate(byte value) => builder.AdcAImmediate(value);

    public void SubtractB() => builder.SubtractB();

    public void SubtractAFromC() => builder.SubtractAFromC();

    public void SubtractE() => builder.SubtractE();

    public void SubtractAImmediate(byte value) => builder.SubtractAImmediate(value);

    public void SbcAImmediate(byte value) => builder.SbcAImmediate(value);

    public void SbcAFromA() => builder.SbcAFromA();

    public void SbcB() => builder.SbcB();

    public void SbcC() => builder.Emit(0x99);

    public void SbcD() => builder.SbcD();

    public void IncrementA() => builder.IncrementA();

    public void DecrementA() => builder.DecrementA();

    public void ShiftRightLogicalA() => builder.ShiftRightLogicalA();

    public void Rlca() => builder.Emit(0x07);

    public void PushAf() => builder.PushAf();

    public void PopAf() => builder.PopAf();

    public void PushBc() => builder.PushBc();

    public void PopBc() => builder.PopBc();

    public void PushDe() => builder.PushDe();

    public void PopDe() => builder.PopDe();

    public void PushHl() => builder.PushHl();

    public void PopHl() => builder.PopHl();

    public void AddHlHl() => builder.Emit(0x29);

    public void AddHlDe() => builder.AddHlDe();

    public void AddHlBc() => builder.AddHlBc();

    public void IncrementHl() => builder.IncrementHl();

    public void DecrementHl() => builder.DecrementHl();

    public void DecrementDe() => builder.DecrementDe();

    public void JumpRelative(byte opcode, string label) => builder.JumpRelative(opcode, label);

    public void JumpAbsolute(string label) => builder.JumpAbsolute(label);

    public void JumpAbsolute(byte opcode, string label) => builder.JumpAbsolute(opcode, label);

    public void Call(string label) => builder.JumpAbsolute(0xCD, label);

    public void Return() => builder.Emit(0xC9);

    public void EmitBankedCall(string label) => builder.Banking.EmitBankedCall(label);

    public void EmitBankedJump(byte opcode, string label) => builder.Banking.EmitBankedJump(opcode, label);

    public Z80FamilyBankedData? BankedData(string name, string remedy) =>
        builder.Banking is Z80FamilyWindowedBankingModel mapper ? mapper.CreateData(name, remedy) : null;

    public void EmitBankedRoutine(Action emit, string? group = null) => builder.Banking.EmitBankedRoutine(emit, group);

    public void EmitInOneBank(string what, Action emit) => builder.Banking.EmitInOneBank(what, emit);

    public void LoadAImmediateBankOf(string label) => builder.Banking.LoadAImmediateBankOf(label);

    public void BeginOwner(string owner) => builder.BeginOwner(owner);

    public void Enter(string label) => builder.Enter(label);
}

internal sealed class Z80FamilyExpressionEmitterAdapter(Z80FamilyLanguageCompiler core) : IZ80FamilyExpressionEmitter
{
    private readonly Z80FamilyLanguageCompiler core = core ?? throw new ArgumentNullException(nameof(core));

    public void EmitRuntime(RuntimeRoutine routine) => core.EmitRuntime(routine);

    public bool IsSetupPosition => core.IsSetupPosition;

    public CompilerStorageRecorder StorageRecorder => core.StorageRecorder;

    public void EmitByteExpressionToA(SdkByteExpression expression) => core.EmitSdkByteExpressionToA(expression);

    public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) => core.EmitSdkWordExpressionToA(expression, highByte);

    public void EmitWordExpressionToDe(SdkWordExpression expression, int offset = 0) => core.EmitSdkWordExpressionToDe(expression, offset);

    public void EmitWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false) =>
        core.EmitSdkWordExpressionToHl(expression, offset, keepDe);

    public void EmitSourceExpressionToA(ExpressionSyntax expression) => core.LoadByteArgument(expression);

    public void EmitSourceWordExpressionToDe(ExpressionSyntax expression) => core.LoadWordArgument(expression);

    public void EmitStoreSplitWordImmediate(ushort lowAddress, ushort highAddress, int value) =>
        core.EmitStoreSplitWordImmediate(lowAddress, highAddress, value);

    public bool TrySourceConstant(ExpressionSyntax expression, out int value) => core.Operands.TryConstant(expression, out value);

    public bool IsWordStorage(SdkStorageLocation location) => core.IsSdkWordStorage(location);

    public void PushTemporaryDe() => core.PushTemporaryDe();

    public void PopTemporaryDe() => core.PopTemporaryDe();

    public void PushTemporaryHl() => core.PushTemporaryHl();

    public void PopTemporaryHl() => core.PopTemporaryHl();

    public void PushTemporaryBc() => core.PushTemporaryBc();

    public void PopTemporaryBc() => core.PopTemporaryBc();

    public void EmitWithIndexedAddressReuse(string baseName, string indexName, Action emit)
    {
        core.BeginRuntimeIndexedAddressReuse(new Z80FamilyIndexedAddressReuse(baseName, indexName));
        try
        {
            emit();
        }
        finally
        {
            core.EndRuntimeIndexedAddressReuse();
        }
    }
}

/// <summary>
/// Bump allocator that carves library RAM blocks by size, power-of-two alignment, and hardware memory class from
/// the start of a target's dynamic work-RAM (and optional HRAM) reserve so remaining bytes stay available to user
/// locals/storage with zero overlap. Supports <see cref="Seal"/> to verify deterministic replay across planning
/// and emission passes.
/// </summary>
internal sealed class Z80FamilyRamAllocator
{
    private readonly string targetName;
    private readonly RuntimeRamRange initialStorage;
    private readonly RuntimeRamRange? initialFastRam;
    private readonly LibraryRamReservations reservations = new();
    private readonly List<Z80FamilyRamAllocation> allocations = [];
    private readonly Dictionary<(string Library, string Name), Z80FamilyRamAllocation> byKey = [];
    private HashSet<(string Library, string Name)>? replayed;
    private int storageUsed;
    private int fastRamUsed;

    internal Z80FamilyRamAllocator(string targetName, RuntimeRamRange storage, RuntimeRamRange? fastRam = null)
    {
        this.targetName = targetName;
        initialStorage = storage;
        initialFastRam = fastRam;
    }

    internal static Z80FamilyRamAllocator ForLayout(Z80FamilyStorageLayout layout) =>
        new(layout.TargetName, layout.UserStorage ?? new RuntimeRamRange("user storage", 0, 0), layout.UserFastLocals);

    public IReadOnlyList<Z80FamilyRamAllocation> Allocations => allocations;

    internal int StorageUsed => storageUsed;

    internal int FastRamUsed => fastRamUsed;

    internal int StorageEndExclusive => storageUsed == 0 ? 0 : checked(initialStorage.Start + storageUsed);

    internal RuntimeRamRange RemainingStorage => new(
        initialStorage.Name,
        checked((ushort)(initialStorage.Start + storageUsed)),
        initialStorage.Length - storageUsed);

    internal RuntimeRamRange? RemainingFastRam => initialFastRam is { } fast
        ? new RuntimeRamRange(
            fast.Name,
            checked((ushort)(fast.Start + fastRamUsed)),
            fast.Length - fastRamUsed)
        : null;

    internal IZ80FamilyRamAllocator ForLibrary(string libraryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        return new ScopedLibraryRamAllocator(this, libraryId);
    }

    /// <summary>
    /// Seals the reservation pass so a subsequent emission pass replays the exact same blocks and fails if any
    /// reservation is added, duplicated, or changes size, alignment, or memory class.
    /// </summary>
    internal void Seal() => replayed = [];

    private Z80FamilyRamAllocation Allocate(
        string library,
        string name,
        int length,
        int alignment,
        Z80FamilyRamClass memoryClass,
        IReadOnlyList<RamBlockSymbol>? symbols)
    {
        LibraryRamReservations.RequireValid(library, name, length, alignment, symbols);
        var key = (library, name);
        if (replayed is not null)
        {
            if (!byKey.TryGetValue(key, out var prior))
            {
                throw new InternalCompilerError(
                    $"{targetName} RAM reservation '{library}.{name}' was requested during emission without being reserved during storage planning.");
            }

            if (!replayed.Add(key))
            {
                throw LibraryRamReservations.AlreadyReserved(library, name);
            }

            if (prior.Length != length || prior.Alignment != alignment || prior.MemoryClass != memoryClass)
            {
                throw new InternalCompilerError(
                    $"{targetName} RAM reservation '{library}.{name}' drifted between planning ({prior.Length} bytes, align {prior.Alignment}, {prior.MemoryClass}) and emission ({length} bytes, align {alignment}, {memoryClass}).");
            }

            return prior;
        }

        reservations.RequireNew(library, name);
        var allocation = memoryClass switch
        {
            Z80FamilyRamClass.HighRam => AllocateInHighRam(library, name, length, alignment),
            Z80FamilyRamClass.WorkRam => AllocateInWorkRam(library, name, length, alignment),
            _ => throw new ArgumentOutOfRangeException(nameof(memoryClass), memoryClass, "Unknown Z80-family RAM class."),
        };

        reservations.Add(library, name, allocation.Start, symbols);
        allocations.Add(allocation);
        byKey.Add(key, allocation);
        return allocation;
    }

    internal IReadOnlyList<ReservedRamBlock> ToReservedBlocks(Func<Z80FamilyRamClass, string> memoryClassName)
    {
        ArgumentNullException.ThrowIfNull(memoryClassName);
        return allocations
            .Select(allocation => new ReservedRamBlock(
                allocation.Library,
                allocation.Name,
                memoryClassName(allocation.MemoryClass),
                allocation.Start,
                allocation.Length,
                allocation.Alignment))
            .ToArray();
    }

    internal IEnumerable<(string Name, ushort Address)> Symbols() => reservations.Symbols();

    internal IEnumerable<RuntimeAbiAddress> AbiAddresses() => reservations.AbiAddresses();

    internal Z80FamilyStorageLayout ApplyTo(Z80FamilyStorageLayout layout)
    {
        if (storageUsed == 0 && fastRamUsed == 0)
        {
            return layout;
        }

        return new Z80FamilyStorageLayout(
            layout.UserLocals,
            RemainingStorage,
            layout.WordScratchLow,
            layout.TargetName,
            layout.ReserveName,
            RemainingFastRam ?? layout.UserFastLocals);
    }

    private Z80FamilyRamAllocation AllocateInHighRam(string library, string name, int length, int alignment)
    {
        if (initialFastRam is not { } fast)
        {
            throw new NotSupportedException($"{targetName} does not provide high RAM for library allocation '{name}'.");
        }

        var cursor = fast.Start + fastRamUsed;
        var aligned = LibraryRamReservations.AlignUp(cursor, alignment);
        var nextUsed = aligned - fast.Start + length;
        if (nextUsed > fast.Length)
        {
            throw new CapacityExceededException(
                targetName,
                fast.Name,
                CapacityResources.ByteUnit,
                nextUsed,
                fast.Length,
                $"Reduce high RAM requested by library '{library}' allocation '{name}'.");
        }

        fastRamUsed = nextUsed;
        return new Z80FamilyRamAllocation(library, name, Z80FamilyRamClass.HighRam, checked((ushort)aligned), length, alignment);
    }

    private Z80FamilyRamAllocation AllocateInWorkRam(string library, string name, int length, int alignment)
    {
        var cursor = initialStorage.Start + storageUsed;
        var aligned = LibraryRamReservations.AlignUp(cursor, alignment);
        var nextUsed = aligned - initialStorage.Start + length;
        if (nextUsed > initialStorage.Length)
        {
            throw new CapacityExceededException(
                targetName,
                initialStorage.Name,
                CapacityResources.ByteUnit,
                nextUsed,
                initialStorage.Length,
                $"Reduce RAM requested by library '{library}' allocation '{name}' or user storage.");
        }

        storageUsed = nextUsed;
        return new Z80FamilyRamAllocation(library, name, Z80FamilyRamClass.WorkRam, checked((ushort)aligned), length, alignment);
    }

    private sealed class ScopedLibraryRamAllocator(Z80FamilyRamAllocator inner, string library) : IZ80FamilyRamAllocator
    {
        public Z80FamilyRamAllocation Allocate(
            string name,
            int length,
            int alignment = 1,
            Z80FamilyRamClass memoryClass = Z80FamilyRamClass.WorkRam,
            IReadOnlyList<RamBlockSymbol>? symbols = null) =>
            inner.Allocate(library, name, length, alignment, memoryClass, symbols);
    }
}

/// <summary>Collects read-only blobs registered by Z80-family machine extensions and resolves their placements.</summary>
internal sealed class Z80FamilyRomDataAllocator : IZ80FamilyRomDataAllocator
{
    private readonly List<Z80FamilyRomDataBlob> blobs = [];
    private readonly HashSet<string> labels = new(StringComparer.Ordinal);
    private Func<string, (int Bank, ushort Address)?>? placementResolver;

    public IReadOnlyList<Z80FamilyRomDataBlob> Blobs => blobs;

    public void Add(Z80FamilyRomDataBlob blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentException.ThrowIfNullOrWhiteSpace(blob.Label);
        if (!labels.Add(blob.Label))
        {
            throw new ArgumentException($"ROM data label '{blob.Label}' is already registered.", nameof(blob));
        }

        blobs.Add(blob);
    }

    public bool TryGetPlacement(string label, out int bank, out ushort address)
    {
        if (placementResolver is not null && placementResolver(label) is { } placed)
        {
            bank = placed.Bank;
            address = placed.Address;
            return true;
        }

        bank = 0;
        address = 0;
        return false;
    }

    internal void BindPlacementResolver(Func<string, (int Bank, ushort Address)?> resolver) =>
        placementResolver = resolver;
}

/// <summary>Shared extension dispatch helpers reused by Z80-family target runtime compilers.</summary>
internal static class Z80FamilyMachineExtensionDispatch
{
    /// <summary>Lets each extension emit at one point, once the lowering context exists.</summary>
    internal static void Emit<TExtension, TContext>(
        MachineExtensionSet<TExtension> extensions,
        TContext? context,
        Action<TExtension, TContext> emit)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return;
        }

        foreach (var extension in extensions.Extensions)
        {
            emit(extension, context);
        }
    }

    internal static bool HasFixedRoutines<TExtension, TContext>(MachineExtensionSet<TExtension> extensions, TContext? context)
        where TExtension : Z80FamilyMachineExtension<TContext> =>
        context is not null && extensions.Extensions.Any(extension => extension.HasFixedRoutines(context));

    internal static void EmitFixedRoutinesAndData<TExtension, TContext>(
        MachineExtensionSet<TExtension> extensions,
        TContext? context,
        Action<Action>? measure = null)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return;
        }

        foreach (var extension in extensions.Extensions)
        {
            if (!extension.HasFixedRoutines(context))
            {
                continue;
            }

            Action emit = () => extension.EmitFixedRoutinesAndData(context);
            if (measure is not null)
            {
                measure(emit);
            }
            else
            {
                emit();
            }
        }
    }

    internal static bool TryEmitCall<TExtension, TContext>(MachineExtensionSet<TExtension> extensions, FunctionCall call, TContext? context)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return false;
        }

        foreach (var extension in extensions.Extensions)
        {
            if (extension.TryEmitCall(call, context))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryEmitValueCall<TExtension, TContext>(MachineExtensionSet<TExtension> extensions, FunctionCall call, TContext? context)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return false;
        }

        foreach (var extension in extensions.Extensions)
        {
            if (extension.TryEmitValueCall(call, context))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryEmitWordValueCall<TExtension, TContext>(MachineExtensionSet<TExtension> extensions, FunctionCall call, TContext? context)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return false;
        }

        foreach (var extension in extensions.Extensions)
        {
            if (extension.TryEmitWordValueCall(call, context))
            {
                return true;
            }
        }

        return false;
    }

    internal static void ValidateNarrowing<TExtension, TContext>(
        MachineExtensionSet<TExtension> extensions,
        ExpressionSyntax expression,
        string destinationType,
        TContext? context)
        where TExtension : Z80FamilyMachineExtension<TContext>
    {
        if (context is null)
        {
            return;
        }

        foreach (var extension in extensions.Extensions)
        {
            extension.ValidateNarrowing(expression, destinationType, context);
        }
    }

    internal static IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage<TExtension, TContext>(
        MachineExtensionSet<TExtension>? extensions,
        Z80FamilyStoragePublicationContext context,
        IEnumerable<KeyValuePair<string, SdkPluginLinkedStorage>>? extraStorage = null)
        where TExtension : Z80FamilyMachineExtension<TContext> =>
        (extensions ?? MachineExtensionSet<TExtension>.Empty).PublishStorage(
            extension => extension.PublishStorage(context),
            extraStorage);
}

/// <summary>
/// Convenience overloads over <see cref="IZ80FamilyCodeBuilder"/> matching <c>Z80FamilyBuilder</c>'s
/// integer-operand and label-target ergonomics.
/// </summary>
public static class Z80FamilyCodeBuilderExtensions
{
    public static void LoadAImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.LoadAImmediate((byte)value);

    public static void LoadAConstant(this IZ80FamilyCodeBuilder builder, int value) => builder.LoadAConstant((byte)value);

    public static void CompareImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.CompareImmediate((byte)value);

    public static void AddAImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.AddAImmediate((byte)value);

    /// <summary>A = A shifted left by <paramref name="shift"/>, plus <paramref name="add"/>, which takes no code when 0.</summary>
    public static void ShiftALeft(this IZ80FamilyCodeBuilder builder, int shift, int add = 0)
    {
        for (; shift > 0; shift--)
        {
            builder.AddAFromA();
        }

        if (add != 0)
        {
            builder.AddAImmediate(add);
        }
    }

    public static void ShiftHlLeft(this IZ80FamilyCodeBuilder builder, int shift)
    {
        for (; shift > 0; shift--)
        {
            builder.Emit(0x29); // ADD HL,HL
        }
    }

    public static void ShiftARight(this IZ80FamilyCodeBuilder builder, int shift)
    {
        for (; shift > 0; shift--)
        {
            builder.ShiftRightLogicalA();
        }
    }

    public static void AdcAImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.AdcAImmediate((byte)value);

    public static void SubtractAImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.SubtractAImmediate((byte)value);

    public static void SbcAImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.SbcAImmediate((byte)value);

    public static void AndImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.AndImmediate((byte)value);

    public static void OrImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.OrImmediate((byte)value);

    public static void LoadHImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.LoadHImmediate((byte)value);

    public static void LoadDImmediate(this IZ80FamilyCodeBuilder builder, int value) => builder.LoadDImmediate((byte)value);

    public static void LoadHl(this IZ80FamilyCodeBuilder builder, string label) => builder.LoadHlLabel(label);

    public static void LoadDe(this IZ80FamilyCodeBuilder builder, string label) => builder.LoadDeLabel(label);

    public static void StoreHlA(this IZ80FamilyCodeBuilder builder) => builder.StoreAToHl();

    public static void CallBanked(this IZ80FamilyCodeBuilder builder, string label) => builder.EmitBankedCall(label);

    public static void JumpBanked(this IZ80FamilyCodeBuilder builder, string label, byte opcode) => builder.EmitBankedJump(opcode, label);

    public static void BankedRoutine(this IZ80FamilyCodeBuilder builder, Action emit, string? group = null) => builder.EmitBankedRoutine(emit, group);

    public static void InOneBank(this IZ80FamilyCodeBuilder builder, string what, Action emit) => builder.EmitInOneBank(what, emit);
}
