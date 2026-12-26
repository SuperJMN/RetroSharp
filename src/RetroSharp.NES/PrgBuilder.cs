using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal enum NesPrgResidence
{
    Fixed,
    ProgramR6,

    /// <summary>
    /// A unit of routines that run only while R7 holds the pinned bank or a world's copy of it: the linker places it in
    /// the room the pinned R7 bank leaves after its data, or in fixed PRG when that room cannot hold it.
    /// </summary>
    Resident,

    /// <summary>Where the linker placed a <see cref="Resident"/> unit it gave the pinned R7 room: always mapped, as fixed PRG is.</summary>
    PinnedR7,
}

internal enum NesPrgPlacementPhase
{
    Unknown,
    Cold,
    Hot,
    OneShot,
}

internal enum NesPrgRelocationKind
{
    AbsoluteAddress,
    AbsoluteJump,
    AbsoluteCall,
    RelativeBranch,
    LowByte,
    HighByte,
}

/// <summary>
/// One indivisible run of emitted bytes, with the owner segment (see <see cref="CodeOwnerTracker"/>) that emitted it. Padding
/// ends at <paramref name="PadToOffset"/> or, when it has an <paramref name="Alignment"/> and the link lengthens what comes
/// before past that, at the next multiple of the alignment.
/// </summary>
internal sealed record NesPrgAtom(int Offset, int Length, int OwnerSegment, int? PadToOffset = null, int? Alignment = null);

internal sealed record NesPrgLabelDefinition(
    string? PlacementUnitName,
    int Offset,
    ushort? ExternalAddress);

internal sealed record NesPrgRelocation(
    string? PlacementUnitName,
    int Offset,
    string Label,
    int Addend,
    NesPrgRelocationKind Kind);

internal sealed record NesPrgSectionEmission(
    byte[] Bytes,
    IReadOnlyList<NesPrgAtom> Atoms);

internal sealed record NesPrgPlacementUnitEmission(
    string Name,
    NesPrgResidence Residence,
    NesPrgPlacementPhase Phase,
    byte[] Bytes,
    IReadOnlyList<NesPrgAtom> Atoms)
{
    /// <summary>Loops of a hot unit, as atom ranges the bank planner keeps in one bank when it can.</summary>
    public IReadOnlyList<NesPrgAtomSpan> Loops { get; init; } = [];

    /// <summary>The routine group a <see cref="NesPrgResidence.Resident"/> unit holds, as a fixed PRG overflow names it.</summary>
    public string? RoutineGroup { get; init; }

    /// <summary>A <see cref="NesPrgResidence.Resident"/> unit whose code maps away the pinned R7 bank and goes on running, so only fixed PRG can hold it.</summary>
    public bool MapsR7Away { get; init; }
}

/// <summary>The atoms from <paramref name="FirstAtom"/> up to, not including, <paramref name="EndAtom"/>.</summary>
internal readonly record struct NesPrgAtomSpan(int FirstAtom, int EndAtom);

internal sealed record NesPrgFixedPlacementUnitEmission(
    string Name,
    NesPrgPlacementPhase Phase,
    int Offset,
    int Size);

internal sealed record NesPrgPlacementUnit(
    string Name,
    NesPrgResidence Residence,
    int Size,
    NesPrgPlacementPhase Phase = NesPrgPlacementPhase.Unknown);

internal sealed record NesPrgEmission(
    ushort FixedBaseAddress,
    NesPrgSectionEmission FixedSection,
    IReadOnlyList<NesPrgFixedPlacementUnitEmission> FixedPlacementUnits,
    IReadOnlyList<NesPrgPlacementUnitEmission> PlacementUnits,
    IReadOnlyDictionary<string, NesPrgLabelDefinition> Labels,
    IReadOnlyList<NesPrgRelocation> Relocations,
    IReadOnlyList<string> OwnerBySegment,
    FunctionCopies Copies);

internal sealed class PrgBuilder : IFunctionCopies
{
    private sealed class RecordedSection
    {
        public List<byte> Bytes { get; } = [];

        public List<NesPrgAtom> Atoms { get; } = [];
    }

    private sealed class RecordedPlacementUnit(
        string name,
        NesPrgResidence residence,
        NesPrgPlacementPhase phase,
        int flatStartOffset)
    {
        public string Name { get; } = name;

        public NesPrgResidence Residence { get; } = residence;

        public NesPrgPlacementPhase Phase { get; } = phase;

        public int FlatStartOffset { get; } = flatStartOffset;

        public int? FlatSize { get; set; }

        public string? RoutineGroup { get; init; }

        public bool MapsR7Away { get; set; }

        public RecordedSection Section { get; } = new();

        public List<NesPrgAtomSpan> Loops { get; } = [];
    }

    private sealed class PlacementUnitScope(PrgBuilder owner, RecordedPlacementUnit unit) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            owner.ExitPlacementUnit(unit);
            disposed = true;
        }
    }

    private readonly ushort baseAddress;
    private readonly List<byte> bytes = [];
    private readonly Dictionary<string, int> labels = [];
    private readonly List<(int Offset, string Label, int Addend)> absoluteFixups = [];
    private readonly List<(int Offset, string Label, int Addend, bool High)> byteFixups = [];
    private readonly List<(int Offset, string Label)> relativeFixups = [];
    private readonly bool sectioned;
    internal bool MayBankCalls => sectioned;
    private readonly bool pinnedR7;
    private readonly RecordedSection recordedFixedSection = new();
    private readonly List<RecordedPlacementUnit> recordedPlacementUnits = [];
    private readonly Dictionary<string, RecordedPlacementUnit> placementUnitsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NesPrgLabelDefinition> recordedLabels = [];
    private readonly List<NesPrgRelocation> recordedRelocations = [];
    private readonly Dictionary<string, int> subroutineCallSites = new(StringComparer.Ordinal);
    private RecordedPlacementUnit? currentPlacementUnit;
    private readonly CodeOwnerTracker owners = new();
    private readonly List<NesFixedBankRoutines> fixedBankRoutines = [];
    private bool measuringFixedBankRoutines;
    private readonly NesXRegisterContents xRegister = new();
    private bool zeroReflectsA;
    private int nextLabelId;
    private int? fixedAddressLimit;
    private Action? onFixedAddressLimitExceeded;

    internal void SetFixedAddressLimit(int? limit, Action? onExceeded)
    {
        fixedAddressLimit = limit;
        onFixedAddressLimitExceeded = onExceeded;
    }

    public PrgBuilder(ushort baseAddress = 0x8000) : this(baseAddress, sectioned: false)
    {
    }

    internal IReadOnlyDictionary<string, ushort> DefinedLabelAddresses => labels.Keys.ToDictionary(
        label => label,
        AddressOfLabel,
        StringComparer.Ordinal);

    private PrgBuilder(ushort baseAddress, bool sectioned, bool pinnedR7 = false)
    {
        this.baseAddress = baseAddress;
        this.sectioned = sectioned;
        this.pinnedR7 = pinnedR7;
    }

    /// <param name="pinnedR7">
    /// Whether the cartridge pins an R7 bank under gameplay, whose room after its data
    /// <see cref="MeasureResidentRoutines"/> may give its routines.
    /// </param>
    internal static PrgBuilder CreateSectioned(ushort fixedBaseAddress, bool pinnedR7 = false) =>
        new(fixedBaseAddress, sectioned: true, pinnedR7);

    /// <summary>
    /// The address the next byte takes: final in fixed PRG, provisional in a unit the linker places (its window's base
    /// plus the bytes of the units of its residence before it).
    /// </summary>
    public int CurrentAddress => sectioned
        ? CurrentResidence switch
        {
            NesPrgResidence.ProgramR6 => 0x8000,
            NesPrgResidence.Resident => NesR7Window.CpuAddress,
            _ => baseAddress,
        } + CurrentResidenceOffset
        : baseAddress + bytes.Count;

    /// <summary>
    /// Monotone byte cursor of the section currently being emitted, so that an observer can size an
    /// emitted region without depending on residence-relative CPU addresses.
    /// </summary>
    internal int EmittedByteCursor => CurrentBytes.Count;

    internal string CurrentPlacementUnitLabel => currentPlacementUnit?.Name ?? FixedPlacementUnitLabel;

    internal NesPrgPlacementPhase CurrentPlacementPhase =>
        currentPlacementUnit?.Phase ?? NesPrgPlacementPhase.Unknown;

    /// <summary>
    /// Marks where a loop starts in a hot banked unit, for <see cref="EndLoop"/>; -1 elsewhere. A
    /// loop the bank planner keeps in one bank costs no bank switch on any pass (#1277).
    /// </summary>
    internal int StartLoop() =>
        currentPlacementUnit is { Residence: NesPrgResidence.ProgramR6, Phase: NesPrgPlacementPhase.Hot } unit
            ? unit.Section.Atoms.Count
            : -1;

    internal void EndLoop(int firstAtom)
    {
        if (firstAtom >= 0
            && currentPlacementUnit is { Residence: NesPrgResidence.ProgramR6 } unit
            && unit.Section.Atoms.Count > firstAtom)
        {
            unit.Loops.Add(new NesPrgAtomSpan(firstAtom, unit.Section.Atoms.Count));
        }
    }

    /// <summary>
    /// From here on, the bytes emitted belong to <paramref name="owner"/> in the build report, whatever
    /// labels they place; <see cref="BuildReportOwners.Runtime"/> hands the ownership back to the
    /// routines entered from outside.
    /// </summary>
    internal void BeginOwner(string owner) => owners.Begin(owner);

    /// <summary>The bytes emitted from here on are a copy of <paramref name="function"/> (<see cref="CodeOwnerTracker.EnterCopy"/>).</summary>
    public void EnterCopy(string function) => owners.EnterCopy(function);

    /// <summary>The copy of <paramref name="function"/> ends here (<see cref="CodeOwnerTracker.LeaveCopy"/>).</summary>
    public void LeaveCopy(string function) => owners.LeaveCopy(function);

    /// <summary>The routine and data groups recorded in the fixed section, in emission order.</summary>
    internal IReadOnlyList<NesFixedBankRoutines> FixedBankRoutines => fixedBankRoutines;

    /// <summary>
    /// Records the fixed-section bytes emitted by <paramref name="emit"/> under <paramref name="name"/>,
    /// so a fixed PRG overflow names what fills the bank without recovering groups from label names.
    /// </summary>
    internal void MeasureFixedBankRoutines(string name, Action emit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(emit);
        if (measuringFixedBankRoutines)
        {
            throw new InternalCompilerError($"Nested fixed-bank routine measurement '{name}' would double-count bytes.");
        }

        var start = FixedByteCount;
        measuringFixedBankRoutines = true;
        try
        {
            emit();
        }
        finally
        {
            measuringFixedBankRoutines = false;
        }

        var length = FixedByteCount - start;
        if (length > 0)
        {
            fixedBankRoutines.Add(new NesFixedBankRoutines(name, length));
        }
    }

    /// <summary>
    /// Emits <paramref name="emit"/>, a group of routines no interrupt and no boot code before R7 is pinned runs. On a
    /// cartridge that pins R7 they form a <see cref="NesPrgResidence.Resident"/> unit the linker places in that bank's
    /// room, which every world's copy of it keeps at the same address, or in fixed PRG when the room is full or the
    /// code maps the pinned bank away (<see cref="MapsR7Away"/>); elsewhere they are fixed routines, as
    /// <see cref="MeasureFixedBankRoutines"/> records them.
    /// </summary>
    internal void MeasureResidentRoutines(string name, Action emit)
    {
        if (!sectioned || !pinnedR7)
        {
            MeasureFixedBankRoutines(name, emit);
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(emit);
        if (measuringFixedBankRoutines)
        {
            throw new InternalCompilerError($"Nested routine measurement '{name}' would double-count bytes.");
        }

        measuringFixedBankRoutines = true;
        try
        {
            using (EnterPlacementUnit($"resident:{recordedPlacementUnits.Count}:{name}", NesPrgResidence.Resident, routineGroup: name))
            {
                emit();
            }
        }
        finally
        {
            measuringFixedBankRoutines = false;
        }
    }

    /// <summary>
    /// Records that the code emitted here maps into R7 a bank that is neither the pinned one nor a world's copy of it,
    /// and goes on running before it maps the pinned bank back: the resident routines it is part of run from fixed PRG.
    /// </summary>
    internal void MapsR7Away()
    {
        if (currentPlacementUnit is { Residence: NesPrgResidence.Resident } unit)
        {
            unit.MapsR7Away = true;
        }
    }

    private int FixedByteCount => sectioned ? recordedFixedSection.Bytes.Count : bytes.Count;

    /// <summary>
    /// Records that control enters the routine at <paramref name="label"/> from outside it: a call, or an
    /// entry point the hardware vectors name. A data pointer to a label is not an entry.
    /// </summary>
    internal void Enter(string label) => owners.Entered(label);

    internal const string FixedPlacementUnitLabel = "fixed";

    internal IReadOnlyList<NesPrgPlacementUnit> PlacementUnits => recordedPlacementUnits
        .Select(unit => new NesPrgPlacementUnit(
            unit.Name,
            unit.Residence,
            sectioned && unit.Residence is not NesPrgResidence.Fixed
                ? unit.Section.Bytes.Count
                : unit.FlatSize ?? CurrentBytes.Count - unit.FlatStartOffset,
            unit.Phase))
        .ToArray();

    public void Label(string name)
    {
        owners.OnLabel(name);
        xRegister.Forget();
        zeroReflectsA = false;
        if (!sectioned)
        {
            labels[name] = bytes.Count;
            return;
        }

        recordedLabels[name] = new NesPrgLabelDefinition(
            CurrentPlacementUnitName,
            CurrentBytes.Count,
            ExternalAddress: null);
    }

    public void DefineExternalLabel(string name, ushort address)
    {
        if (!sectioned)
        {
            labels[name] = address - baseAddress;
            return;
        }

        recordedLabels[name] = new NesPrgLabelDefinition(
            PlacementUnitName: null,
            Offset: 0,
            ExternalAddress: address);
    }

    public string CreateLabel(string prefix)
    {
        var label = $"{prefix}_{nextLabelId++}";
        owners.Generated(label, prefix);
        return label;
    }

    private string? yKeeper;

    /// <summary>
    /// Until disposed, an instruction that loads, transfers to, steps or may change Y (a call) is an
    /// internal error: the caller indexes with Y across code other emitters write. Each emitted
    /// instruction is checked by its opcode, so an emitter must pass one instruction per call.
    /// </summary>
    internal IDisposable KeepY(string keeper)
    {
        if (yKeeper is not null)
        {
            throw new InternalCompilerError($"{keeper} needs Y, which {yKeeper} already keeps.");
        }

        yKeeper = keeper;
        return new YKeeperScope(this);
    }

    // LDY in every mode, TAY, INY, DEY, and JSR, whose callee may change Y.
    private static bool WritesY(byte opcode) =>
        opcode is 0xA0 or 0xA4 or 0xAC or 0xB4 or 0xBC or 0xA8 or 0xC8 or 0x88 or 0x20;

    private sealed class YKeeperScope(PrgBuilder builder) : IDisposable
    {
        public void Dispose() => builder.yKeeper = null;
    }

    public void Emit(params byte[] values) => Emit(false, values);

    private void Emit(bool zeroForA, params byte[] values)
    {
        if (yKeeper is not null && values.Length > 0 && WritesY(values[0]))
        {
            throw new InternalCompilerError(
                $"Opcode ${values[0]:X2} changes Y while {yKeeper} indexes with it.");
        }

        zeroReflectsA = zeroForA;
        xRegister.Observe(values);
        if (!sectioned)
        {
            bytes.AddRange(values);
            return;
        }

        EmitRecordedAtom(values);
        if (fixedAddressLimit is { } limit && CurrentAddress > limit)
        {
            onFixedAddressLimitExceeded!();
        }
    }

    internal IDisposable EnterPlacementUnit(
        string name,
        NesPrgResidence residence,
        NesPrgPlacementPhase phase = NesPrgPlacementPhase.Unknown) =>
        EnterPlacementUnit(name, residence, phase, routineGroup: null);

    private IDisposable EnterPlacementUnit(
        string name,
        NesPrgResidence residence,
        NesPrgPlacementPhase phase = NesPrgPlacementPhase.Unknown,
        string? routineGroup = null)
    {
        if (residence is NesPrgResidence.PinnedR7)
        {
            throw new InternalCompilerError($"NES PRG placement unit '{name}' asks for a placement only the linker gives.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (currentPlacementUnit is not null)
        {
            throw new InternalCompilerError(
                $"NES PRG placement unit '{currentPlacementUnit.Name}' cannot contain another placement unit.");
        }

        if (placementUnitsByName.ContainsKey(name))
        {
            throw new InternalCompilerError($"NES PRG placement unit '{name}' has already been emitted.");
        }

        var startOffset = sectioned && residence is NesPrgResidence.Fixed
            ? recordedFixedSection.Bytes.Count
            : bytes.Count;
        var unit = new RecordedPlacementUnit(name, residence, phase, startOffset) { RoutineGroup = routineGroup };
        recordedPlacementUnits.Add(unit);
        placementUnitsByName.Add(name, unit);
        currentPlacementUnit = unit;
        owners.Continue();
        xRegister.Forget();
        zeroReflectsA = false;
        return new PlacementUnitScope(this, unit);
    }

    internal NesPrgEmission FreezeForLink()
    {
        if (!sectioned)
        {
            throw new InternalCompilerError("A flat NES PRG builder cannot be passed to the sectioned linker.");
        }

        return new NesPrgEmission(
            baseAddress,
            new NesPrgSectionEmission(recordedFixedSection.Bytes.ToArray(), recordedFixedSection.Atoms.ToArray()),
            recordedPlacementUnits
                .Where(unit => unit.Residence is NesPrgResidence.Fixed)
                .Select(unit => new NesPrgFixedPlacementUnitEmission(
                    unit.Name,
                    unit.Phase,
                    unit.FlatStartOffset,
                    unit.FlatSize ?? recordedFixedSection.Bytes.Count - unit.FlatStartOffset))
                .ToArray(),
            recordedPlacementUnits
                .Where(unit => unit.Residence is not NesPrgResidence.Fixed)
                .Select(unit => new NesPrgPlacementUnitEmission(
                    unit.Name,
                    unit.Residence,
                    unit.Phase,
                    unit.Section.Bytes.ToArray(),
                    unit.Section.Atoms.ToArray())
                {
                    Loops = unit.Loops.ToArray(),
                    RoutineGroup = unit.RoutineGroup,
                    MapsR7Away = unit.MapsR7Away,
                })
                .ToArray(),
            new Dictionary<string, NesPrgLabelDefinition>(recordedLabels, StringComparer.Ordinal),
            recordedRelocations.ToArray(),
            owners.Owners(),
            owners.Copies());
    }

    /// <param name="alignment">Lets the link move the end of the padding on, in steps of this many bytes (see <see cref="NesPrgAtom"/>).</param>
    public void PadToAddress(ushort address, int? alignment = null)
    {
        if (address < baseAddress)
        {
            throw new InternalCompilerError($"NES PRG address ${address:X4} is below PRG ROM base ${baseAddress:X4}.");
        }

        if (sectioned && currentPlacementUnit is not null)
        {
            throw new InternalCompilerError("NES PRG address padding is valid only in the fixed section.");
        }

        xRegister.Forget();
        zeroReflectsA = false;

        var targetOffset = address - baseAddress;
        if (targetOffset < CurrentBytes.Count)
        {
            throw new InternalCompilerError($"NES PRG address ${address:X4} has already been emitted.");
        }

        if (sectioned)
        {
            var padding = targetOffset - CurrentBytes.Count;
            if (padding > 0 || alignment is not null)
            {
                EmitRecordedPadding(padding, targetOffset, alignment);
            }

            return;
        }

        while (bytes.Count < targetOffset)
        {
            bytes.Add(0);
        }
    }

    public void EmitLabelLowByte(string label, int addend = 0)
    {
        Emit(0x00);
        AddByteRelocation(label, addend, high: false);
    }

    public void EmitLabelHighByte(string label, int addend = 0)
    {
        Emit(0x00);
        AddByteRelocation(label, addend, high: true);
    }

    public void LoadAImmediate(int value) => Emit(true, 0xA9, CheckedByte(value));

    public void LoadAImmediateLabelLowByte(string label, int addend = 0) =>
        EmitImmediateLabelByte(0xA9, label, addend, high: false);

    public void LoadAImmediateLabelHighByte(string label, int addend = 0) =>
        EmitImmediateLabelByte(0xA9, label, addend, high: true);

    public void AddImmediateLabelLowByte(string label, int addend = 0) =>
        EmitImmediateLabelByte(0x69, label, addend, high: false);

    public void AddImmediateLabelHighByte(string label, int addend = 0) =>
        EmitImmediateLabelByte(0x69, label, addend, high: true);

    private void EmitImmediateLabelByte(byte opcode, string label, int addend, bool high)
    {
        if (sectioned)
        {
            var offset = EmitRecordedAtom(opcode, 0x00);
            recordedRelocations.Add(new NesPrgRelocation(
                CurrentPlacementUnitName,
                offset + 1,
                label,
                addend,
                high ? NesPrgRelocationKind.HighByte : NesPrgRelocationKind.LowByte));
            return;
        }

        Emit(opcode);
        if (high)
        {
            EmitLabelHighByte(label, addend);
        }
        else
        {
            EmitLabelLowByte(label, addend);
        }
    }

    public void LoadXImmediate(int value) => Emit(0xA2, CheckedByte(value));

    public void LoadYImmediate(int value) => Emit(0xA0, CheckedByte(value));

    public void LoadXZeroPage(byte address)
    {
        Emit(0xA6, address);
        xRegister.Loaded(address);
    }

    /// <summary>
    /// LDX zp, left out when X already holds that byte: loaded from it with nothing since that
    /// could change X or the byte, or reach this point from elsewhere. Only for compiler-owned
    /// bytes that nothing outside the emitted code writes.
    /// </summary>
    public void LoadXZeroPageUnlessHeld(byte address)
    {
        if (!xRegister.Holds(address))
        {
            LoadXZeroPage(address);
        }
    }

    public void LoadXUnlessHeld(ushort address)
    {
        if (address <= 0xFF)
        {
            LoadXZeroPageUnlessHeld((byte)address);
        }
        else
        {
            LoadXAbsolute(address);
        }
    }

    public void LoadXAbsolute(ushort address) => Emit(0xAE, Low(address), High(address));

    public void LoadYZeroPage(byte address) => Emit(0xA4, address);

    public void LoadAZeroPage(byte address) => Emit(true, 0xA5, address);

    public void LoadAZeroPageX(byte address) => Emit(true, 0xB5, address);

    public void StoreAZeroPage(byte address) => Emit(zeroReflectsA, 0x85, address);

    public void StoreXZeroPage(byte address) => Emit(zeroReflectsA, 0x86, address);

    public void StoreAZeroPageX(byte address) => Emit(zeroReflectsA, 0x95, address);

    public void StoreYZeroPage(byte address) => Emit(zeroReflectsA, 0x84, address);

    public void LoadAAbsolute(ushort address) => Emit(true, 0xAD, Low(address), High(address));

    public void StoreAAbsolute(ushort address) => Emit(zeroReflectsA, 0x8D, Low(address), High(address));

    public void StoreAAbsoluteX(ushort address) => Emit(zeroReflectsA, 0x9D, Low(address), High(address));


    public void StoreAAbsoluteY(ushort address) => Emit(zeroReflectsA, 0x99, Low(address), High(address));

    public void StoreAIndirectY(byte address) => Emit(zeroReflectsA, 0x91, address);

    public void StoreYAbsolute(ushort address) => Emit(zeroReflectsA, 0x8C, Low(address), High(address));

    public void StoreXAbsolute(ushort address) => Emit(zeroReflectsA, 0x8E, Low(address), High(address));

    public void LoadYAbsolute(ushort address) => Emit(0xAC, Low(address), High(address));

    public void LoadYAbsoluteX(ushort address) => Emit(0xBC, Low(address), High(address));

    public void AndImmediate(int value) => Emit(true, 0x29, CheckedByte(value));

    public void AndZeroPage(byte address) => Emit(true, 0x25, address);

    public void OrImmediate(int value) => Emit(true, 0x09, CheckedByte(value));

    public void OrZeroPage(byte address) => Emit(true, 0x05, address);

    public void OrAbsolute(ushort address) => Emit(true, 0x0D, Low(address), High(address));

    public void XorImmediate(int value) => Emit(true, 0x49, CheckedByte(value));

    public void XorAbsolute(ushort address) => Emit(true, 0x4D, Low(address), High(address));

    public void XorZeroPage(byte address) => Emit(true, 0x45, address);

    /// <summary>Set Z for A. Use only when the carry from CMP is dead on both paths.</summary>
    public void TestA()
    {
        if (!zeroReflectsA) CompareImmediate(0);
    }

    public void CompareImmediate(int value) => Emit(0xC9, CheckedByte(value));

    public void CompareZeroPage(byte address) => Emit(0xC5, address);

    public void CompareAbsolute(ushort address) => Emit(0xCD, Low(address), High(address));

    public void ClearCarry() => Emit(zeroReflectsA, 0x18);

    public void SetCarry() => Emit(zeroReflectsA, 0x38);

    public void AddImmediate(int value) => Emit(true, 0x69, CheckedByte(value));

    public void AddZeroPage(byte address) => Emit(true, 0x65, address);

    public void AddAbsolute(ushort address) => Emit(true, 0x6D, Low(address), High(address));

    public void SubtractImmediate(int value) => Emit(true, 0xE9, CheckedByte(value));

    public void SubtractZeroPage(byte address) => Emit(true, 0xE5, address);

    public void SubtractAbsolute(ushort address) => Emit(true, 0xED, Low(address), High(address));

    public void SubtractAbsoluteX(ushort address) => Emit(true, 0xFD, Low(address), High(address));

    public void PushA() => Emit(zeroReflectsA, 0x48);

    public void PullA() => Emit(true, 0x68);

    public void PushStatus() => Emit(zeroReflectsA, 0x08);

    public void PullStatus() => Emit(0x28);

    public void TransferStackPointerToX() => Emit(0xBA);

    public void LoadAAbsoluteX(ushort address) => Emit(true, 0xBD, Low(address), High(address));

    public void LoadAAbsoluteY(ushort address) => Emit(true, 0xB9, Low(address), High(address));

    public void DecrementZeroPage(byte address) => Emit(0xC6, address);

    public void DecrementAbsolute(ushort address) => Emit(0xCE, Low(address), High(address));

    public void IncrementZeroPage(byte address) => Emit(0xE6, address);

    public void IncrementAbsolute(ushort address) => Emit(0xEE, Low(address), High(address));

    public void LoadA(ushort address) => EmitMemory(true, 0xA5, 0xAD, address);

    public void LoadAIndexedX(ushort address) => EmitMemory(true, 0xB5, 0xBD, address);

    public void StoreA(ushort address) => EmitMemory(zeroReflectsA, 0x85, 0x8D, address);

    public void StoreAIndexedX(ushort address) => EmitMemory(zeroReflectsA, 0x95, 0x9D, address);

    public void StoreX(ushort address) => EmitMemory(zeroReflectsA, 0x86, 0x8E, address);

    public void Add(ushort address) => EmitMemory(true, 0x65, 0x6D, address);

    public void AddIndexedX(ushort address) => EmitMemory(true, 0x75, 0x7D, address);

    public void Subtract(ushort address) => EmitMemory(true, 0xE5, 0xED, address);

    public void And(ushort address) => EmitMemory(true, 0x25, 0x2D, address);

    public void AndIndexedX(ushort address) => EmitMemory(true, 0x35, 0x3D, address);

    public void Or(ushort address) => EmitMemory(true, 0x05, 0x0D, address);

    public void OrIndexedX(ushort address) => EmitMemory(true, 0x15, 0x1D, address);

    public void Xor(ushort address) => EmitMemory(true, 0x45, 0x4D, address);

    public void XorIndexedX(ushort address) => EmitMemory(true, 0x55, 0x5D, address);

    public void Compare(ushort address) => EmitMemory(false, 0xC5, 0xCD, address);

    public void Increment(ushort address) => EmitMemory(false, 0xE6, 0xEE, address);

    public void Decrement(ushort address) => EmitMemory(false, 0xC6, 0xCE, address);

    public void ShiftLeft(ushort address) => EmitMemory(false, 0x06, 0x0E, address);

    public void ShiftRight(ushort address) => EmitMemory(false, 0x46, 0x4E, address);

    public void RotateLeft(ushort address) => EmitMemory(false, 0x26, 0x2E, address);

    public void RotateRight(ushort address) => EmitMemory(false, 0x66, 0x6E, address);

    private void EmitMemory(bool zeroForA, byte zeroPageOpcode, byte absoluteOpcode, ushort address)
    {
        if (address <= 0xFF)
        {
            Emit(zeroForA, zeroPageOpcode, (byte)address);
        }
        else
        {
            Emit(zeroForA, absoluteOpcode, Low(address), High(address));
        }
    }

    public void IncrementX() => Emit(0xE8);

    public void DecrementX() => Emit(0xCA);

    public void IncrementY() => Emit(0xC8);

    public void TransferAToX() => Emit(true, 0xAA);

    public void TransferXToA() => Emit(true, 0x8A);

    public void TransferAToY() => Emit(true, 0xA8);

    public void TransferYToA() => Emit(true, 0x98);

    public void CompareXImmediate(int value) => Emit(0xE0, CheckedByte(value));

    public void CompareYImmediate(int value) => Emit(0xC0, CheckedByte(value));

    public void Return() => Emit(0x60);

    public void ShiftLeftA() => Emit(true, 0x0A);

    public void ShiftRightA() => Emit(true, 0x4A);

    public void RotateLeftA() => Emit(true, 0x2A);

    public void BitZeroPage(byte address) => Emit(0x24, address);

    public void BitAbsolute(ushort address) => Emit(0x2C, Low(address), High(address));

    public void RotateRightA() => Emit(true, 0x6A);

    public void ShiftLeftZeroPage(byte address) => Emit(0x06, address);

    public void RotateLeftZeroPage(byte address) => Emit(0x26, address);

    public void ShiftRightZeroPage(byte address) => Emit(0x46, address);

    public void RotateRightZeroPage(byte address) => Emit(0x66, address);

    public void ShiftRightAbsolute(ushort address) => Emit(0x4E, Low(address), High(address));

    public void ShiftLeftAbsolute(ushort address) => Emit(0x0E, Low(address), High(address));

    public void RotateLeftAbsolute(ushort address) => Emit(0x2E, Low(address), High(address));

    public void DecrementY() => Emit(0x88);

    public void RotateRightAbsolute(ushort address) => Emit(0x6E, Low(address), High(address));

    public void LdaAbsoluteX(string label, int addend = 0) => EmitAbsoluteLabel(true, 0xBD, label, addend);

    public void LdaAbsoluteY(string label) => EmitAbsoluteLabel(true, 0xB9, label, 0);

    public void LdyAbsoluteX(string label) => EmitAbsoluteLabel(false, 0xBC, label, 0);

    public void AndAbsoluteX(string label) => EmitAbsoluteLabel(true, 0x3D, label, 0);

    public void AndAbsoluteY(string label) => EmitAbsoluteLabel(true, 0x39, label, 0);

    public void OrAbsoluteX(string label) => EmitAbsoluteLabel(true, 0x1D, label, 0);

    public void OrAbsoluteY(string label) => EmitAbsoluteLabel(true, 0x19, label, 0);

    public void AddAbsoluteX(string label) => EmitAbsoluteLabel(true, 0x7D, label, 0);

    public void SubtractAbsoluteX(string label) => EmitAbsoluteLabel(true, 0xFD, label, 0);

    public void CompareAbsoluteX(ushort address) => Emit(0xDD, Low(address), High(address));

    public void CompareAbsoluteX(string label) => EmitAbsoluteLabel(false, 0xDD, label, 0);

    public void CompareAbsolute(string label, int addend = 0) => EmitAbsoluteLabel(false, 0xCD, label, addend);

    public void AddAbsolute(string label, int addend = 0) => EmitAbsoluteLabel(true, 0x6D, label, addend);

    public void SubtractAbsolute(string label, int addend = 0) => EmitAbsoluteLabel(true, 0xED, label, addend);

    public void CompareXAbsolute(ushort address) => Emit(0xEC, Low(address), High(address));

    public void CompareYAbsolute(ushort address) => Emit(0xCC, Low(address), High(address));

    private void EmitAbsoluteLabel(bool zeroForA, byte opcode, string label, int addend)
    {
        Emit(zeroForA, opcode, 0x00, 0x00);
        AddAbsoluteRelocation(label, addend, NesPrgRelocationKind.AbsoluteAddress);
    }

    public void LoadAIndirectY(byte address) => Emit(true, 0xB1, address);

    public void JumpAbsolute(string label)
    {
        Emit(0x4C, 0x00, 0x00);
        AddAbsoluteRelocation(label, 0, NesPrgRelocationKind.AbsoluteJump);
    }

    // Call sites are counted for every residence so that the build report can describe
    // shared SDK bodies identically on mapper 0 (single fixed section) and on MMC3, where
    // the sectioned relocation table would otherwise be the only witness.
    public IReadOnlyDictionary<string, int> SubroutineCallSites => subroutineCallSites;

    public void CallSubroutine(string label)
    {
        Enter(label);
        Emit(0x20, 0x00, 0x00);
        AddAbsoluteRelocation(label, 0, NesPrgRelocationKind.AbsoluteCall);
        subroutineCallSites[label] = subroutineCallSites.GetValueOrDefault(label) + 1;
    }

    public void BranchRelative(byte opcode, string label)
    {
        Emit(zeroReflectsA, opcode, 0x00);
        if (sectioned)
        {
            recordedRelocations.Add(new NesPrgRelocation(
                CurrentPlacementUnitName,
                CurrentBytes.Count - 1,
                label,
                Addend: 0,
                NesPrgRelocationKind.RelativeBranch));
        }
        else
        {
            relativeFixups.Add((bytes.Count - 1, label));
        }
    }

    internal void BranchTo(byte opcode, string label)
    {
        if (sectioned) BranchRelative(opcode, label);
        else JumpIf(opcode, label);
    }

    public void JumpIf(byte branchOpcode, string label)
    {
        var inverse = branchOpcode switch
        {
            0x90 => 0xB0, // BCC -> BCS
            0xB0 => 0x90, // BCS -> BCC
            0xD0 => 0xF0, // BNE -> BEQ
            0xF0 => 0xD0, // BEQ -> BNE
            0x10 => 0x30, // BPL -> BMI
            0x30 => 0x10, // BMI -> BPL
            _ => throw new ArgumentOutOfRangeException(nameof(branchOpcode), branchOpcode, "Unsupported 6502 condition branch."),
        };
        if (sectioned)
        {
            var offset = EmitRecordedAtom((byte)inverse, 0x03, 0x4C, 0x00, 0x00);
            recordedRelocations.Add(new NesPrgRelocation(
                CurrentPlacementUnitName,
                offset + 3,
                label,
                Addend: 0,
                NesPrgRelocationKind.AbsoluteJump));
            return;
        }

        Emit((byte)inverse, 0x03); // Skip the following absolute JMP when the condition is false.
        JumpAbsolute(label);
    }

    public byte[] Build()
    {
        if (sectioned)
        {
            throw new InternalCompilerError("A sectioned NES PRG builder must be linked with NesPrgLinker.");
        }

        foreach (var fixup in byteFixups)
        {
            var address = AddressOf(fixup.Label, fixup.Addend);
            bytes[fixup.Offset] = (byte)(fixup.High ? address >> 8 : address & 0xFF);
        }

        foreach (var fixup in absoluteFixups)
        {
            var address = AddressOf(fixup.Label, fixup.Addend);
            bytes[fixup.Offset] = (byte)(address & 0xFF);
            bytes[fixup.Offset + 1] = (byte)(address >> 8);
        }

        foreach (var fixup in relativeFixups)
        {
            var target = AddressOf(fixup.Label);
            var branchFrom = baseAddress + fixup.Offset + 1;
            var delta = target - branchFrom;
            if (delta is < -128 or > 127)
            {
                throw new BranchOutOfRangeException(fixup.Label, delta);
            }

            bytes[fixup.Offset] = unchecked((byte)(sbyte)delta);
        }

        return bytes.ToArray();
    }

    public ushort AddressOfLabel(string label)
    {
        if (!sectioned)
        {
            return checked((ushort)AddressOf(label));
        }

        if (!recordedLabels.TryGetValue(label, out var definition))
        {
            throw new InternalCompilerError($"Unknown NES PRG label '{label}'.");
        }

        if (definition.ExternalAddress is { } externalAddress)
        {
            return externalAddress;
        }

        if (definition.PlacementUnitName is not null)
        {
            throw new InternalCompilerError(
                $"NES PRG label '{label}' lies in a unit the linker places, so only the link gives its address.");
        }

        return checked((ushort)(baseAddress + definition.Offset));
    }

    private List<byte> CurrentBytes => sectioned
        ? CurrentRecordedSection.Bytes
        : bytes;

    // A unit the linker places keeps its own section; a fixed one is a range of the fixed section.
    private RecordedSection CurrentRecordedSection => currentPlacementUnit is { Residence: not NesPrgResidence.Fixed } unit
        ? unit.Section
        : recordedFixedSection;

    private string? CurrentPlacementUnitName => currentPlacementUnit is { Residence: not NesPrgResidence.Fixed } unit
        ? unit.Name
        : null;

    private NesPrgResidence CurrentResidence => currentPlacementUnit?.Residence ?? NesPrgResidence.Fixed;

    private int CurrentResidenceOffset
    {
        get
        {
            if (currentPlacementUnit is null)
            {
                return recordedFixedSection.Bytes.Count;
            }

            if (currentPlacementUnit.Residence is NesPrgResidence.Fixed)
            {
                return recordedFixedSection.Bytes.Count;
            }

            var offset = 0;
            foreach (var unit in recordedPlacementUnits)
            {
                if (ReferenceEquals(unit, currentPlacementUnit))
                {
                    break;
                }

                if (unit.Residence == currentPlacementUnit.Residence)
                {
                    offset = checked(offset + unit.Section.Bytes.Count);
                }
            }

            return checked(offset + currentPlacementUnit.Section.Bytes.Count);
        }
    }

    private int EmitRecordedAtom(params byte[] values)
    {
        var section = CurrentRecordedSection;
        var offset = section.Bytes.Count;
        section.Bytes.AddRange(values);
        if (values.Length > 0)
        {
            section.Atoms.Add(new NesPrgAtom(offset, values.Length, owners.Segment));
        }

        return offset;
    }

    private int EmitRecordedPadding(int length, int targetOffset, int? alignment)
    {
        var section = CurrentRecordedSection;
        var offset = section.Bytes.Count;
        section.Bytes.AddRange(new byte[length]);
        section.Atoms.Add(new NesPrgAtom(offset, length, owners.Segment, targetOffset, alignment));
        return offset;
    }

    private void AddAbsoluteRelocation(string label, int addend, NesPrgRelocationKind kind)
    {
        if (sectioned)
        {
            recordedRelocations.Add(new NesPrgRelocation(
                CurrentPlacementUnitName,
                CurrentBytes.Count - 2,
                label,
                addend,
                kind));
        }
        else
        {
            absoluteFixups.Add((bytes.Count - 2, label, addend));
        }
    }

    private void AddByteRelocation(string label, int addend, bool high)
    {
        if (sectioned)
        {
            recordedRelocations.Add(new NesPrgRelocation(
                CurrentPlacementUnitName,
                CurrentBytes.Count - 1,
                label,
                addend,
                high ? NesPrgRelocationKind.HighByte : NesPrgRelocationKind.LowByte));
        }
        else
        {
            byteFixups.Add((bytes.Count - 1, label, addend, High: high));
        }
    }

    private void ExitPlacementUnit(RecordedPlacementUnit unit)
    {
        xRegister.Forget();
        zeroReflectsA = false;
        if (!ReferenceEquals(currentPlacementUnit, unit))
        {
            throw new InternalCompilerError($"NES PRG placement unit '{unit.Name}' is not active.");
        }

        if (!sectioned)
        {
            unit.FlatSize = checked(bytes.Count - unit.FlatStartOffset);
        }
        else if (unit.Residence is NesPrgResidence.Fixed)
        {
            unit.FlatSize = checked(recordedFixedSection.Bytes.Count - unit.FlatStartOffset);
        }

        currentPlacementUnit = null;
        owners.Continue();
    }

    private static byte CheckedByte(int value)
    {
        if (value is < -128 or > 255)
        {
            throw new InternalCompilerError($"NES byte immediate must be between -128 and 255, got {value}.");
        }

        return (byte)value;
    }

    private static byte Low(ushort value) => (byte)(value & 0xFF);

    private static byte High(ushort value) => (byte)(value >> 8);

    private int AddressOf(string label, int addend = 0)
    {
        if (!labels.TryGetValue(label, out var offset))
        {
            throw new InternalCompilerError($"Unknown NES PRG label '{label}'.");
        }

        return baseAddress + offset + addend;
    }
}
