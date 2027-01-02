namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed class NesCodeBuilderAdapter(PrgBuilder builder) : INesCodeBuilder
{
    private readonly PrgBuilder builder = builder ?? throw new ArgumentNullException(nameof(builder));

    public int CurrentAddress => builder.CurrentAddress;

    public string CreateLabel(string prefix) => builder.CreateLabel(prefix);

    public void Label(string name) => builder.Label(name);

    public void DefineExternalLabel(string name, ushort address) => builder.DefineExternalLabel(name, address);

    public void Emit(params byte[] values) => builder.Emit(values);

    public void EmitWord(ushort value) => builder.Emit((byte)(value & 0xFF), (byte)(value >> 8));

    public void EmitLabelLowByte(string label, int addend = 0) => builder.EmitLabelLowByte(label, addend);

    public void EmitLabelHighByte(string label, int addend = 0) => builder.EmitLabelHighByte(label, addend);

    public void EmitLabelAddress(string label, int addend = 0)
    {
        builder.EmitLabelLowByte(label, addend);
        builder.EmitLabelHighByte(label, addend);
    }

    public void LoadAImmediate(int value) => builder.LoadAImmediate(value);

    public void LoadAImmediateLabelLowByte(string label, int addend = 0) => builder.LoadAImmediateLabelLowByte(label, addend);

    public void LoadAImmediateLabelHighByte(string label, int addend = 0) => builder.LoadAImmediateLabelHighByte(label, addend);

    public void AddImmediateLabelLowByte(string label, int addend = 0) => builder.AddImmediateLabelLowByte(label, addend);

    public void AddImmediateLabelHighByte(string label, int addend = 0) => builder.AddImmediateLabelHighByte(label, addend);

    public void LoadXImmediate(int value) => builder.LoadXImmediate(value);

    public void LoadYImmediate(int value) => builder.LoadYImmediate(value);

    public void LoadAZeroPage(byte address) => builder.LoadAZeroPage(address);

    public void StoreAZeroPage(byte address) => builder.StoreAZeroPage(address);

    public void LoadXZeroPage(byte address) => builder.LoadXZeroPage(address);

    public void StoreXZeroPage(byte address) => builder.StoreXZeroPage(address);

    public void LoadYZeroPage(byte address) => builder.LoadYZeroPage(address);

    public void StoreYZeroPage(byte address) => builder.StoreYZeroPage(address);

    public void LoadA(ushort address) => builder.LoadA(address);

    public void LoadAIndexedX(ushort address) => builder.LoadAIndexedX(address);

    public void LoadAAbsolute(ushort address) => builder.LoadAAbsolute(address);

    public void StoreAAbsolute(ushort address) => builder.StoreAAbsolute(address);

    public void LoadAAbsoluteX(ushort address) => builder.LoadAAbsoluteX(address);

    public void LoadAAbsoluteY(ushort address) => builder.LoadAAbsoluteY(address);

    public void LoadAIndirectY(byte zeroPageAddress) => builder.LoadAIndirectY(zeroPageAddress);

    public void StoreAIndirectY(byte zeroPageAddress) => builder.StoreAIndirectY(zeroPageAddress);

    public void LdaAbsoluteX(string label, int addend = 0) => builder.LdaAbsoluteX(label, addend);

    public void LdaAbsoluteY(string label) => builder.LdaAbsoluteY(label);

    public void LdyAbsoluteX(string label) => builder.LdyAbsoluteX(label);

    public void StoreAAbsoluteX(ushort address) => builder.StoreAAbsoluteX(address);

    public void StoreAAbsoluteY(ushort address) => builder.StoreAAbsoluteY(address);

    public void LoadXAbsolute(ushort address) => builder.LoadXAbsolute(address);

    public void StoreXAbsolute(ushort address) => builder.StoreXAbsolute(address);

    public void LoadYAbsolute(ushort address) => builder.LoadYAbsolute(address);

    public void LoadYAbsoluteX(ushort address) => builder.LoadYAbsoluteX(address);

    public void StoreYAbsolute(ushort address) => builder.StoreYAbsolute(address);

    public void TestA() => builder.TestA();

    public void CompareImmediate(int value) => builder.CompareImmediate(value);

    public void CompareZeroPage(byte address) => builder.CompareZeroPage(address);

    public void CompareAbsolute(ushort address) => builder.CompareAbsolute(address);

    public void CompareAbsolute(string label, int addend = 0) => builder.CompareAbsolute(label, addend);

    public void CompareAbsoluteX(ushort address) => builder.CompareAbsoluteX(address);

    public void CompareAbsoluteX(string label) => builder.CompareAbsoluteX(label);

    public void CompareXImmediate(int value) => builder.CompareXImmediate(value);

    public void CompareXAbsolute(ushort address) => builder.CompareXAbsolute(address);

    public void CompareYImmediate(int value) => builder.CompareYImmediate(value);

    public void CompareYAbsolute(ushort address) => builder.CompareYAbsolute(address);

    public void BitAbsolute(ushort address) => builder.BitAbsolute(address);

    public void And(ushort address) => builder.And(address);

    public void AndImmediate(int value) => builder.AndImmediate(value);

    public void AndZeroPage(byte address) => builder.AndZeroPage(address);

    public void AndAbsoluteX(string label) => builder.AndAbsoluteX(label);

    public void AndAbsoluteY(string label) => builder.AndAbsoluteY(label);

    public void OrImmediate(int value) => builder.OrImmediate(value);

    public void OrZeroPage(byte address) => builder.OrZeroPage(address);

    public void OrAbsolute(ushort address) => builder.OrAbsolute(address);

    public void OrAbsoluteX(string label) => builder.OrAbsoluteX(label);

    public void OrAbsoluteY(string label) => builder.OrAbsoluteY(label);

    public void XorImmediate(int value) => builder.XorImmediate(value);

    public void XorZeroPage(byte address) => builder.XorZeroPage(address);

    public void XorAbsolute(ushort address) => builder.XorAbsolute(address);

    public void ClearCarry() => builder.ClearCarry();

    public void SetCarry() => builder.SetCarry();

    public void AddImmediate(int value) => builder.AddImmediate(value);

    public void AddZeroPage(byte address) => builder.AddZeroPage(address);

    public void AddAbsolute(ushort address) => builder.AddAbsolute(address);

    public void AddAbsolute(string label, int addend = 0) => builder.AddAbsolute(label, addend);

    public void AddAbsoluteX(string label) => builder.AddAbsoluteX(label);

    public void SubtractImmediate(int value) => builder.SubtractImmediate(value);

    public void SubtractZeroPage(byte address) => builder.SubtractZeroPage(address);

    public void SubtractAbsolute(ushort address) => builder.SubtractAbsolute(address);

    public void SubtractAbsolute(string label, int addend = 0) => builder.SubtractAbsolute(label, addend);

    public void SubtractAbsoluteX(ushort address) => builder.SubtractAbsoluteX(address);

    public void SubtractAbsoluteX(string label) => builder.SubtractAbsoluteX(label);

    public void ShiftLeftA() => builder.ShiftLeftA();

    public void ShiftRightA() => builder.ShiftRightA();

    public void RotateLeftA() => builder.RotateLeftA();

    public void RotateRightA() => builder.RotateRightA();

    public void ShiftLeftZeroPage(byte address) => builder.ShiftLeftZeroPage(address);

    public void ShiftRightZeroPage(byte address) => builder.ShiftRightZeroPage(address);

    public void ShiftLeftAbsolute(ushort address) => builder.ShiftLeftAbsolute(address);

    public void ShiftRightAbsolute(ushort address) => builder.ShiftRightAbsolute(address);

    public void RotateLeftZeroPage(byte address) => builder.RotateLeftZeroPage(address);

    public void RotateRightZeroPage(byte address) => builder.RotateRightZeroPage(address);

    public void RotateLeftAbsolute(ushort address) => builder.RotateLeftAbsolute(address);

    public void RotateRightAbsolute(ushort address) => builder.RotateRightAbsolute(address);

    public void IncrementZeroPage(byte address) => builder.IncrementZeroPage(address);

    public void DecrementZeroPage(byte address) => builder.DecrementZeroPage(address);

    public void IncrementAbsolute(ushort address) => builder.IncrementAbsolute(address);

    public void DecrementAbsolute(ushort address) => builder.DecrementAbsolute(address);

    public void PushA() => builder.PushA();

    public void PullA() => builder.PullA();

    public void PushStatus() => builder.PushStatus();

    public void PullStatus() => builder.PullStatus();

    public void TransferAToX() => builder.TransferAToX();

    public void TransferXToA() => builder.TransferXToA();

    public void TransferStackPointerToX() => builder.TransferStackPointerToX();

    public void TransferAToY() => builder.TransferAToY();

    public void TransferYToA() => builder.TransferYToA();

    public void IncrementX() => builder.IncrementX();

    public void DecrementX() => builder.DecrementX();

    public void IncrementY() => builder.IncrementY();

    public void DecrementY() => builder.DecrementY();

    public void BranchRelative(byte opcode, string label) => builder.BranchRelative(opcode, label);

    public void JumpIf(byte branchOpcode, string label) => builder.JumpIf(branchOpcode, label);

    public void JumpAbsolute(string label) => builder.JumpAbsolute(label);

    public void CallSubroutine(string label) => builder.CallSubroutine(label);

    public void Return() => builder.Return();

    public void BeginOwner(string owner) => builder.BeginOwner(owner);

    public void MapsR7Away() => builder.MapsR7Away();

    public void MeasureFixedBankRoutines(string group, Action emit) => builder.MeasureFixedBankRoutines(group, emit);

    public void MeasureResidentRoutines(string group, Action emit) => builder.MeasureResidentRoutines(group, emit);

    public IDisposable KeepY(string keeper) => builder.KeepY(keeper);
}

internal sealed class NesExpressionEmitterAdapter(
    Action<RuntimeRoutine> emitRuntime,
    Action<ExpressionSyntax> emitExpressionToA,
    TryNesSourceConstant trySourceConstant,
    Func<SdkStorageLocation, string> variableStorageType,
    Func<SdkStorageLocation, ushort> variableAddress,
    Action<string, SdkByteExpression> emitRuntimeMemberIndexToX,
    Action<string, SdkByteExpression> holdIndexInX,
    Action releaseIndexInX,
    Action<SdkByteExpression> emitByteExpressionToA,
    Action<SdkWordExpression, bool> emitWordExpressionToA,
    Func<SdkStorageLocation, bool> isWordStorage,
    Action pushTemporaryA,
    Action popTemporaryA,
    Action<ExpressionSyntax, byte> emitWordExpressionToZeroPage,
    Func<bool> isSetupPosition,
    CompilerStorageRecorder storageRecorder) : INesExpressionEmitter
{
    public void EmitRuntime(RuntimeRoutine routine) => emitRuntime(routine);

    public void PushTemporaryA() => pushTemporaryA();

    public void PopTemporaryA() => popTemporaryA();

    public void EmitWordExpressionToZeroPage(ExpressionSyntax expression, byte low) => emitWordExpressionToZeroPage(expression, low);

    public bool IsSetupPosition => isSetupPosition();

    public CompilerStorageRecorder StorageRecorder => storageRecorder;

    public void EmitExpressionToA(ExpressionSyntax expression) => emitExpressionToA(expression);

    public bool TrySourceConstant(ExpressionSyntax expression, out int value) => trySourceConstant(expression, out value);

    public string VariableStorageType(SdkStorageLocation location) => variableStorageType(location);

    public ushort VariableAddress(SdkStorageLocation location) => variableAddress(location);

    public void EmitRuntimeMemberIndexToX(string baseName, SdkByteExpression index) => emitRuntimeMemberIndexToX(baseName, index);

    public void HoldIndexInX(string baseName, SdkByteExpression index) => holdIndexInX(baseName, index);

    public void ReleaseIndexInX() => releaseIndexInX();

    public void EmitExpressionToA(SdkByteExpression expression) => emitByteExpressionToA(expression);

    public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) => emitWordExpressionToA(expression, highByte);

    public bool IsWordStorage(SdkStorageLocation location) => isWordStorage(location);
}

/// <summary>
/// Places the libraries' RAM blocks of one build attempt. Zero page and PRG-RAM blocks come out of the program's own
/// storage, so they are taken before <see cref="TakeUserStorage"/> hands it over.
/// </summary>
internal sealed class NesRamAllocator(
    RuntimeRamRange zeroPage,
    RuntimeRamRange userStorage,
    RuntimeRamRange workRam,
    bool userStorageIsPrgRam = false,
    bool canPromoteToPrgRam = false)
{
    private readonly LibraryRamReservations reservations = new();
    private readonly List<NesRamAllocation> allocations = [];
    private readonly List<(int Start, int End)> freeWorkRam = [(workRam.Start, workRam.EndExclusive)];
    private int zeroPageEnd = zeroPage.EndExclusive;
    private int userStorageStart = userStorage.Start;
    private bool userStorageTaken;

    internal IReadOnlyList<NesRamAllocation> Allocations => allocations;

    internal INesRamAllocator ForLibrary(string library)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(library);
        return new ScopedLibraryRamAllocator(this, library);
    }

    /// <summary>What the libraries leave of the program's locals and second region, which no later block may take.</summary>
    internal (RuntimeRamRange ZeroPage, RuntimeRamRange Storage) TakeUserStorage()
    {
        userStorageTaken = true;
        return (
            new RuntimeRamRange(zeroPage.Name, zeroPage.Start, zeroPageEnd - zeroPage.Start),
            new RuntimeRamRange(userStorage.Name, checked((ushort)userStorageStart), userStorage.EndExclusive - userStorageStart));
    }

    internal IReadOnlyList<ReservedRamBlock> ToReservedBlocks() =>
        [.. allocations.Select(allocation => new ReservedRamBlock(
            allocation.Library,
            allocation.Name,
            allocation.Space switch
            {
                NesRamSpace.ZeroPage => "ZP",
                NesRamSpace.PrgRam => "PRG-RAM",
                _ => "RAM",
            },
            allocation.Start,
            allocation.Length,
            allocation.Alignment))];

    internal IEnumerable<(string Name, ushort Address)> Symbols() => reservations.Symbols();

    internal IEnumerable<RuntimeAbiAddress> AbiAddresses() => reservations.AbiAddresses();

    private NesRamAllocation Allocate(string library, string name, int length, int alignment, NesRamSpace space, IReadOnlyList<RamBlockSymbol>? symbols)
    {
        LibraryRamReservations.RequireValid(library, name, length, alignment, symbols);
        reservations.RequireNew(library, name);
        if (userStorageTaken && space is not NesRamSpace.WorkRam)
        {
            throw new InternalCompilerError($"NES RAM block '{library}.{name}' was requested in {space} after the program's locals took what was left of it; reserve it in AllocateRam.");
        }

        var start = space switch
        {
            NesRamSpace.ZeroPage => PlaceInZeroPage(library, name, length, alignment),
            NesRamSpace.WorkRam => PlaceInWorkRam(library, name, length, alignment),
            NesRamSpace.PrgRam => PlaceInPrgRam(library, name, length, alignment),
            _ => throw new ArgumentOutOfRangeException(nameof(space), space, "Unknown NES RAM space."),
        };
        var allocation = new NesRamAllocation(library, name, space, checked((ushort)start), length, alignment);
        reservations.Add(library, name, allocation.Start, symbols);
        allocations.Add(allocation);
        return allocation;
    }

    private int PlaceInZeroPage(string library, string name, int length, int alignment)
    {
        var start = (zeroPageEnd - length) & ~(alignment - 1);
        if (start < zeroPage.Start)
        {
            throw Exhausted(zeroPage.Name, zeroPage.EndExclusive - start, zeroPage.Length, $"Reduce the zero page requested by library '{library}' allocation '{name}' or the user locals.");
        }

        return zeroPageEnd = start;
    }

    // The first free run that holds the block; what the block leaves on either side stays free.
    private int PlaceInWorkRam(string library, string name, int length, int alignment)
    {
        for (var index = 0; index < freeWorkRam.Count; index++)
        {
            var (freeStart, freeEnd) = freeWorkRam[index];
            var start = LibraryRamReservations.AlignUp(freeStart, alignment);
            if (start + length > freeEnd)
            {
                continue;
            }

            (int Start, int End)[] left = [(freeStart, start), (start + length, freeEnd)];
            freeWorkRam.RemoveAt(index);
            freeWorkRam.InsertRange(index, left.Where(run => run.End > run.Start));
            return start;
        }

        throw Exhausted(
            NesRuntimeMemoryLayout.WorkRamName,
            length,
            freeWorkRam.Select(run => Math.Max(0, run.End - LibraryRamReservations.AlignUp(run.Start, alignment))).DefaultIfEmpty(0).Max(),
            $"Library '{library}' needs these contiguous bytes for its block '{name}'. Use fewer of the library's features together, or animate fewer background tiles: the current tile numbers share these bytes.");
    }

    private int PlaceInPrgRam(string library, string name, int length, int alignment)
    {
        if (!userStorageIsPrgRam)
        {
            throw canPromoteToPrgRam
                ? NesLinkConstraints.Failure(
                    NesLinkConstraint.InternalUserRam,
                    $"NES extension allocation '{name}' requires cartridge PRG-RAM ($6000-$7FFF); retrying with volatile PRG-RAM.")
                : Exhausted("cartridge PRG-RAM", length, 0, $"Cartridge PRG-RAM is not enabled for library '{library}' allocation '{name}'.");
        }

        var start = LibraryRamReservations.AlignUp(userStorageStart, alignment);
        if (start + length > userStorage.EndExclusive)
        {
            throw Exhausted(userStorage.Name, start + length - userStorage.Start, userStorage.Length, $"Reduce RAM requested by library '{library}' allocation '{name}' or user storage.");
        }

        userStorageStart = start + length;
        return start;
    }

    private static CapacityExceededException Exhausted(string resource, int needed, int capacity, string remedy) =>
        new("NES", resource, CapacityResources.ByteUnit, needed, capacity, remedy);

    private sealed class ScopedLibraryRamAllocator(NesRamAllocator inner, string library) : INesRamAllocator
    {
        public NesRamAllocation Allocate(
            string name,
            int length,
            int alignment = 1,
            NesRamSpace space = NesRamSpace.WorkRam,
            IReadOnlyList<RamBlockSymbol>? symbols = null) =>
            inner.Allocate(library, name, length, alignment, space, symbols);
    }
}

internal sealed class NesRomDataAllocator : INesRomDataAllocator
{
    private readonly List<NesRomDataBlob> blobs = [];
    private readonly HashSet<string> labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Bank, ushort Address)> placements = new(StringComparer.Ordinal);

    public IReadOnlyList<NesRomDataBlob> Blobs => blobs;

    public void Add(NesRomDataBlob blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (!labels.Add(blob.Label))
        {
            throw new InternalCompilerError($"ROM data label '{blob.Label}' is already registered.");
        }

        foreach (var label in blob.Labels.Keys)
        {
            if (!string.Equals(label, blob.Label, StringComparison.Ordinal) && !labels.Add(label))
            {
                throw new InternalCompilerError($"ROM data label '{label}' is already registered.");
            }
        }

        blobs.Add(blob);
    }

    public bool TryGetPlacement(string label, out int bank, out ushort address)
    {
        if (placements.TryGetValue(label, out var placed))
        {
            bank = placed.Bank;
            address = placed.Address;
            return true;
        }

        bank = -1;
        address = 0;
        return false;
    }

    internal void RecordPlacement(string label, int bank, ushort address)
    {
        if (!placements.TryAdd(label, (bank, address)))
        {
            throw new InternalCompilerError($"NES ROM data label '{label}' was placed more than once.");
        }
    }
}

internal sealed class NesHardwarePrimitives(
    PrgBuilder builder,
    bool isMmc3,
    NesScrollSchedule? scrollSchedule,
    NesPhysicalFrameScheduler frameScheduler,
    byte ppuControlBase) : INesHardwarePrimitives
{
    private const ushort PpuControl = 0x2000;
    private const ushort PpuMask = 0x2001;
    private const ushort PpuStatus = 0x2002;
    private const ushort PpuScroll = 0x2005;
    private const ushort PpuAddress = 0x2006;
    private const ushort PpuData = 0x2007;

    public bool IsMmc3 => isMmc3;

    public ushort OamShadowAddress => NesRuntimeMemoryLayout.OamShadow.Start;

    public ushort Mmc3R6ShadowAddress => NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow;

    public ushort PpuControlAddress => PpuControl;

    public ushort PpuMaskAddress => PpuMask;

    public ushort PpuStatusAddress => PpuStatus;

    public ushort PpuScrollAddress => PpuScroll;

    public ushort PpuDataAddress => PpuData;

    public byte Mmc3ChrInversion => NesFixedRuntimeEmitter.Mmc3ChrInversion;

    public byte BootR7Bank => NesCartridgeLayout.BootR7Bank;

    public ushort Mmc3BootNameTableAddress => NesFixedRuntimeEmitter.Mmc3BootNameTableAddress;

    public string BootNameTableLabel => NesFixedRuntimeEmitter.NameTableLabel;

    public string Mmc3SelectR6Label => NesFixedRuntimeEmitter.Mmc3SelectR6Label;

    public string Mmc3SelectR7Label => NesFixedRuntimeEmitter.Mmc3SelectR7Label;

    public string InlinePackLabel => NesRomBuilder.PayloadLabel;

    public int MaximumStaticColumnsPerVerticalBlank => NesFramePlan.MaximumStaticColumnsPerVerticalBlank;

    public void EmitOamDma() => NesPhysicalFrameScheduler.EmitOamDma(builder);

    public void EmitClearOamShadow() => frameScheduler.EmitOamShadowReset();

    public void EmitAwaitFrameSignal() => NesPhysicalFrameScheduler.EmitAwaitFrameSignal(builder);

    public void EmitConsumeFrameSignal() => NesPhysicalFrameScheduler.EmitConsumeFrameSignal(builder);

    public void EmitAwaitVerticalBlank(bool releasesBootHold = true) =>
        frameScheduler.EmitAwaitVerticalBlank(releasesBootHold);

    public void EmitRenderingOnMaskToA() => NesScrollSchedule.EmitRenderingOnMaskToA(builder, scrollSchedule);

    public void EmitRenderStart(bool publishesScroll, byte ppuControlBase, bool showsPicture, string? label = null) =>
        NesFixedRuntimeEmitter.EmitRenderStart(builder, publishesScroll, scrollSchedule, ppuControlBase, label ?? "vblank_render_start", showsPicture);

    public void EmitPpuBlankRendering()
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(PpuMask);
        scrollSchedule?.EmitBlanked(builder);
    }

    public void EmitRenderingOffInVBlank()
    {
        NesPhysicalFrameScheduler.EmitAwaitFrameSignal(builder);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(PpuMask);
    }

    public void EmitHoldRenderingOff()
    {
        builder.LoadAImmediate(1);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.RenderingHold.Held);
    }

    public void EmitPpuSetAddress(ushort address)
    {
        builder.LoadAImmediate(address >> 8);
        builder.StoreAAbsolute(PpuAddress);
        builder.LoadAImmediate(address & 0xFF);
        builder.StoreAAbsolute(PpuAddress);
    }

    public void EmitPpuWriteRepeated(int bytesPerCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bytesPerCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytesPerCount, 256);
        var count = builder.CreateLabel("nes_hw_ppu_write_repeated");
        builder.Label(count);
        if (bytesPerCount > 1)
        {
            var bytes = builder.CreateLabel("nes_hw_ppu_write_repeated_bytes");
            builder.LoadYImmediate(bytesPerCount & 0xFF);
            builder.Label(bytes);
            builder.StoreAAbsolute(PpuData);
            builder.DecrementY();
            builder.BranchRelative(0xD0, bytes); // BNE
        }
        else
        {
            builder.StoreAAbsolute(PpuData);
        }

        builder.DecrementX();
        builder.BranchRelative(0xD0, count); // BNE
    }

    public void EmitCornerScroll() => NesFixedRuntimeEmitter.EmitCornerScroll(builder, ppuControlBase);

    public void EmitPpuSetNameTableChunkAddressFromAddress(ushort chunkIndexAddress)
    {
        builder.LoadAAbsolute(PpuStatus);
        builder.LoadAAbsolute(chunkIndexAddress);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ClearCarry();
        builder.AddImmediate(0x20);
        builder.StoreAAbsolute(PpuAddress);
        builder.LoadAAbsolute(chunkIndexAddress);
        builder.AndImmediate(0x07);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(PpuAddress);
    }

    public void EmitPpuUploadChunk32(ushort sourceAddress)
    {
        var upload = builder.CreateLabel("nes_hw_ppu_chunk_upload");
        builder.LoadXImmediate(0);
        builder.Label(upload);
        builder.LoadAAbsoluteX(sourceAddress);
        builder.StoreAAbsolute(PpuData);
        builder.IncrementX();
        builder.TransferXToA();
        builder.CompareImmediate(0x20);
        builder.BranchRelative(0xD0, upload); // BNE
    }

    public void EmitPpuUploadPalette32(ushort sourceAddress)
    {
        builder.LoadAAbsolute(PpuStatus);
        builder.LoadAImmediate(0x3F);
        builder.StoreAAbsolute(PpuAddress);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(PpuAddress);
        var loop = builder.CreateLabel("nes_hw_ppu_palette_upload");
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.LoadAAbsoluteX(sourceAddress);
        builder.StoreAAbsolute(PpuData);
        builder.IncrementX();
        builder.CompareXImmediate(32);
        builder.BranchRelative(0xD0, loop); // BNE
    }

    public void EmitMmc3SelectR6FromA() => builder.CallSubroutine(NesFixedRuntimeEmitter.Mmc3SelectR6Label);

    public void EmitMmc3SelectR7FromA() => builder.CallSubroutine(NesFixedRuntimeEmitter.Mmc3SelectR7Label);

    public void EmitMmc3RestoreR6FromStack()
    {
        builder.LoadAImmediate(6 | NesFixedRuntimeEmitter.Mmc3ChrInversion);
        builder.StoreAAbsolute(0x8000);
        builder.PullA();
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
        builder.StoreAAbsolute(0x8001);
    }

    public void EmitMmc3SelectR6FromAddress(ushort bankAddress)
    {
        builder.LoadAImmediate(6 | NesFixedRuntimeEmitter.Mmc3ChrInversion);
        builder.StoreAAbsolute(0x8000);
        builder.LoadAAbsolute(bankAddress);
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
        builder.StoreAAbsolute(0x8001);
    }

    public void EmitMmc3SelectBackgroundChrFromTables(string chrBaseTableLabel, string chrPage3TableLabel)
    {
        builder.LdaAbsoluteX(chrBaseTableLabel);
        builder.LoadYImmediate((byte)(2 | NesFixedRuntimeEmitter.Mmc3ChrInversion));
        builder.StoreYAbsolute(0x8000);
        builder.StoreAAbsolute(0x8001);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.IncrementY();
        builder.StoreYAbsolute(0x8000);
        builder.StoreAAbsolute(0x8001);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.IncrementY();
        builder.StoreYAbsolute(0x8000);
        builder.StoreAAbsolute(0x8001);
        EmitMmc3SelectBackgroundChrPageFromTable(chrPage3TableLabel);
    }

    public void EmitMmc3SelectBackgroundChrPageFromTable(string label) => EmitMmc3SelectChrFromTable(5, label);

    public void EmitMmc3SelectSpriteChrFromTable(string spriteChrTableLabel) => EmitMmc3SelectChrFromTable(1, spriteChrTableLabel);

    private void EmitMmc3SelectChrFromTable(byte register, string label)
    {
        builder.LoadAImmediate((byte)(register | NesFixedRuntimeEmitter.Mmc3ChrInversion));
        builder.StoreAAbsolute(0x8000);
        builder.LdaAbsoluteX(label);
        builder.StoreAAbsolute(0x8001);
    }

    public void EmitArmScrollSplit(bool keepsScroll, bool frameWrite = false) =>
        scrollSchedule?.EmitArm(builder, keepsScroll, frameWrite);

    public void EmitWriteShownScroll(bool armSplit = true, bool frameWrite = false) =>
        NesFixedRuntimeEmitter.EmitWriteShownScroll(builder, armSplit ? scrollSchedule : null, frameWrite);

    public NesVideoSafeSharing VideoSafeSharing(NesPackedColumnCommit commit) =>
        frameScheduler.VideoSafeSharing(commit);

    public void RequirePackedColumnBandBudget(NesPackedColumnCommit commit, string configurationDescription) =>
        frameScheduler.RequirePackedColumnBandBudget(commit, configurationDescription);

    public void RequireRawColumnCommitBudget(long cycles, int rows, int attributeRows, string configurationDescription) =>
        frameScheduler.RequireRawColumnCommitBudget(cycles, rows, attributeRows, configurationDescription);

    public void ConfigureColumnUploadBudget(long cycles) =>
        frameScheduler.ConfigureColumnUploadBudget(cycles);
}
