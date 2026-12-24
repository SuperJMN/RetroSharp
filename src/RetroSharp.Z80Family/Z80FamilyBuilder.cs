using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Z80Family;

/// <summary>
/// A pending 16-bit address of a label, written when the program is built.
/// <paramref name="ChecksTargetBank"/> marks a jump or call the banking model checks reaches its
/// target's bank; an address used as data, or a jump whose code selects that bank first, is not.
/// </summary>
internal readonly record struct Z80FamilyAbsoluteFixup(
    int Offset,
    string Label,
    bool ChecksTargetBank,
    int EmitIndex = -1,
    string Unit = "the program");

/// <summary>A pending relative branch displacement, written when the program is built.</summary>
internal readonly record struct Z80FamilyRelativeFixup(int Offset, string Label, int EmitIndex, string Unit);

/// <summary>
/// A JP or JP cc both CPUs share, emitted in its three-byte form by the emission <paramref name="Item"/>: the
/// placement of the program decides whether it is relative, absolute or, when <paramref name="CanUseFarJump"/>
/// and its target lands in another bank, a jump through that bank's far transfer (<see cref="Z80FamilyLayout"/>).
/// </summary>
internal readonly record struct Z80FamilyJump(int Item, string Label, bool CanUseFarJump, string Unit);

/// <summary>The bytes <paramref name="Owner"/> emitted: <paramref name="Length"/> from offset <paramref name="Start"/>.</summary>
internal readonly record struct Z80FamilyOwnerRun(string Owner, int Start, int Length)
{
    /// <summary>
    /// The runs of <paramref name="owners"/> placed by <paramref name="locate"/>, each split where it
    /// moves to another bank or breaks the address sequence; a byte it cannot place is left out.
    /// </summary>
    internal static IEnumerable<BuildReportCodeOwner> Place(
        IEnumerable<Z80FamilyOwnerRun> owners,
        Func<int, (int? Bank, ushort Address)?> locate)
    {
        foreach (var (owner, start, length) in owners)
        {
            BuildReportCodeOwner? run = null;
            for (var offset = start; offset < start + length; offset++)
            {
                if (locate(offset) is not { } at)
                {
                    continue;
                }

                if (run is not null && run.Bank == at.Bank && run.Address + run.Length == at.Address)
                {
                    run = run with { Length = run.Length + 1 };
                    continue;
                }

                if (run is not null)
                {
                    yield return run;
                }

                run = new BuildReportCodeOwner(owner, at.Bank, at.Address, 1);
            }

            if (run is not null)
            {
                yield return run;
            }
        }
    }
}

/// <summary>
/// The copies of functions a builder emitted (<see cref="Copies"/>) and the bytes of each of its segments,
/// <c>Length</c> from offset <c>Start</c>, in order (<see cref="Runs"/>).
/// </summary>
internal sealed record Z80FamilyCodeSegments(FunctionCopies Copies, IReadOnlyList<(int Segment, int Start, int Length)> Runs)
{
    /// <summary>What each function costs of the bytes <paramref name="locate"/> places; a byte it cannot place is left out, as a code owner leaves it.</summary>
    internal BuildReportFunctionCosts Costs(Func<int, (int? Bank, ushort Address)?> locate) =>
        Copies.Costs(Runs.Select(run => (run.Segment, Enumerable.Range(run.Start, run.Length).Count(offset => locate(offset) is not null))));

    /// <summary>Where <c>Main</c> and each copy of a function begin among the bytes <paramref name="locate"/> places (<see cref="FunctionCopies.Entries"/>).</summary>
    internal IReadOnlyList<BuildReportSymbol> Entries(Func<int, (int? Bank, ushort Address)?> locate) =>
        Copies.Entries(Runs
            .Select(run => (run.Segment, At: Enumerable.Range(run.Start, run.Length).Select(locate).FirstOrDefault(at => at is not null)))
            .Where(run => run.At is not null)
            .Select(run => (run.Segment, run.At!.Value.Bank, run.At.Value.Address)));

    /// <summary>The function a cut between the byte at <paramref name="beforeOffset"/> and the byte at <paramref name="afterOffset"/> falls in.</summary>
    internal string FunctionAtCut(int beforeOffset, int afterOffset) =>
        Copies.FunctionAtCut(SegmentAt(beforeOffset), SegmentAt(afterOffset));

    private int SegmentAt(int offset)
    {
        var lo = 0;
        var hi = Runs.Count - 1;
        var found = 0;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (Runs[mid].Start <= offset)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return Runs[found].Segment;
    }
}

/// <summary>A placed jump or call: where its instruction starts, and which emission and unit made it.</summary>
internal readonly record struct Z80FamilyControlFlowSource(int Offset, int EmitIndex, string Unit);

/// <summary>
/// The Z80-family instruction builder (ADR 0004): labels, fixups, and named instruction helpers.
/// Helpers whose encoding differs between CPUs go through <see cref="Dialect"/>; every other helper
/// emits bytes identical on the SM83 and the Z80. Placement in the address space, including banks,
/// belongs to the injected <see cref="Banking"/> model.
/// </summary>
internal abstract class Z80FamilyBuilder : IFunctionCopies
{
    private readonly Dictionary<string, ushort> externalLabels = [];
    private readonly List<(int Offset, string Label, bool HighByte)> labelByteFixups = [];
    private int nextLabelId;
    // The work/high RAM address whose byte A currently holds (only when Dialect.ReadsBackStores(address)).
    private ushort? aRamAddress;
    // The constant byte A currently holds.
    private byte? aConstant;

    protected Z80FamilyBuilder(Z80FamilyDialect dialect, Z80FamilyBankingModel banking)
    {
        Dialect = dialect;
        Banking = banking;
        ElementAddresses = new Z80FamilyElementAddresses();
        banking.Attach(this);
    }

    public Z80FamilyDialect Dialect { get; }

    /// <summary>Which element address HL holds along the emitted code (#1166).</summary>
    public Z80FamilyElementAddresses ElementAddresses { get; }

    public Z80FamilyBankingModel Banking { get; }

    /// <summary>The source unit, such as a subroutine, that diagnostics name for emitted control flow.</summary>
    public string Unit { get; set; } = "the program";

    /// <summary>The bytes emitted so far, each jump whose form the placement decides counted as three.</summary>
    internal int Length => Bytes.Count;

    // The program as emitted until Build places it (Z80FamilyLayout): no bank stub or padding, and every jump
    // whose form the placement decides in its three-byte form. Offsets into it are unplaced until then.
    internal List<byte> Bytes { get; } = [];

    internal Dictionary<string, int> Labels { get; } = [];

    // Where each emission starts: the unit the placement moves and never splits.
    internal List<int> ItemStarts { get; } = [];

    internal List<Z80FamilyJump> Jumps { get; } = [];

    internal int FlatLimit { get; set; }
    internal HashSet<int> UnreachableJumps { get; } = [];

    // The address the emission with the given index starts at, which the placement pads up to.
    internal List<(int Item, int Address)> Pads { get; } = [];

    // Emissions whose bytes depend on the address the placement gives them.
    internal List<(int Offset, Func<int, byte[]> Build)> AddressedItems { get; } = [];

    // Who owns the bytes from each offset on, as the builder records it while emitting (the build
    // report's code owners): the tracker's segment each offset starts, resolved once the program is
    // complete (see CodeOwnerTracker).
    private readonly CodeOwnerTracker owners = new();

    internal List<(int Offset, int Segment)> OwnerStarts { get; } = [(0, 0)];

    // Points a tool must recognize by kind, each placed at a label.
    internal List<(string Kind, string Label)> Marks { get; } = [];

    internal List<Z80FamilyAbsoluteFixup> AbsoluteFixups { get; } = [];

    internal List<Z80FamilyRelativeFixup> RelativeFixups { get; } = [];

    internal int EmitCount => ItemStarts.Count;

    /// <summary>How diagnostics name this builder's labels, for example "Game Boy ROM".</summary>
    protected abstract string LabelScope { get; }

    public string CreateLabel(string prefix)
    {
        var label = $"{prefix}_{nextLabelId++}";
        owners.Generated(label, prefix);
        return label;
    }

    /// <summary>
    /// The bytes emitted from here on belong to <paramref name="owner"/>, whatever labels they place,
    /// until the next owner begins; <see cref="BuildReportOwners.Runtime"/> hands the ownership back to
    /// the routines entered from outside.
    /// </summary>
    public void BeginOwner(string owner)
    {
        owners.Begin(owner);
        StartSegment();
    }

    /// <summary>The bytes emitted from here on are a copy of <paramref name="function"/> (<see cref="CodeOwnerTracker.EnterCopy"/>).</summary>
    public void EnterCopy(string function)
    {
        owners.EnterCopy(function);
        StartSegment();
    }

    /// <summary>The copy of <paramref name="function"/> ends here (<see cref="CodeOwnerTracker.LeaveCopy"/>).</summary>
    public void LeaveCopy(string function)
    {
        owners.LeaveCopy(function);
        StartSegment();
    }

    /// <summary>
    /// Records that control enters the routine at <paramref name="label"/> from outside it: a call, a jump
    /// the compiler generates into a helper or another bank, or an entry point published to the hardware
    /// or the runtime. Loading the address of data is not an entry.
    /// </summary>
    public void Enter(string label) => owners.Entered(label);

    private void StartSegment()
    {
        if (OwnerStarts[^1].Offset == Bytes.Count)
        {
            OwnerStarts.RemoveAt(OwnerStarts.Count - 1);
        }

        OwnerStarts.Add((Bytes.Count, owners.Segment));
    }

    // Attributes placement bytes [start, end) (such as inter-group bank padding before a banked routine) to the
    // runtime (segment 0) so they are not billed to the routine emitted right before them.
    internal void AttributeRangeToRuntime(int start, int end)
    {
        if (start >= end)
        {
            return;
        }

        var insertAt = OwnerStarts.Count;
        while (insertAt > 0 && OwnerStarts[insertAt - 1].Offset >= end)
        {
            insertAt--;
        }

        if (insertAt == 0 || OwnerStarts[insertAt - 1].Offset < start)
        {
            OwnerStarts.Insert(insertAt, (start, 0));
        }
        else
        {
            OwnerStarts[insertAt - 1] = (start, 0);
        }
    }

    /// <summary>Marks the generated <paramref name="label"/> as a point of <paramref name="kind"/> for tools reading the build report.</summary>
    public void Mark(string kind, string label) => Marks.Add((kind, label));

    /// <summary>The copies of functions emitted and what each segment emitted, as offsets of the bytes so far.</summary>
    internal Z80FamilyCodeSegments CodeSegments()
    {
        var runs = new List<(int Segment, int Start, int Length)>();
        for (var index = 0; index < OwnerStarts.Count; index++)
        {
            var (start, segment) = OwnerStarts[index];
            var end = index + 1 < OwnerStarts.Count ? OwnerStarts[index + 1].Offset : Bytes.Count;
            runs.Add((segment, start, end - start));
        }

        return new Z80FamilyCodeSegments(owners.Copies(), runs);
    }

    /// <summary>What each owner emitted, in order, as offsets of the bytes so far.</summary>
    internal IReadOnlyList<Z80FamilyOwnerRun> OwnerRuns()
    {
        var segmentOwners = owners.Owners();
        var runs = new List<Z80FamilyOwnerRun>();
        for (var index = 0; index < OwnerStarts.Count; index++)
        {
            var (start, segment) = OwnerStarts[index];
            var end = index + 1 < OwnerStarts.Count ? OwnerStarts[index + 1].Offset : Bytes.Count;
            if (end == start)
            {
                continue;
            }

            if (runs.Count > 0 && runs[^1].Owner == segmentOwners[segment])
            {
                runs[^1] = runs[^1] with { Length = end - runs[^1].Start };
            }
            else
            {
                runs.Add(new Z80FamilyOwnerRun(segmentOwners[segment], start, end - start));
            }
        }

        return runs;
    }

    public void Label(string name)
    {
        PlaceLabel(name);
        ElementAddresses.OnLabel(name);
    }

    /// <summary>
    /// A label no jump will ever reach backward, such as the return label of an inline call: with no
    /// jump recorded to it, it keeps the element address the code falling into it holds (#1374).
    /// </summary>
    public void ForwardLabel(string name)
    {
        PlaceLabel(name);
        ElementAddresses.OnLabel(name, forwardOnly: true);
    }

    /// <summary>
    /// The head of a loop that only the code falling into it and the loop's own jumps back reach.
    /// It returns the element address it assumes HL holds, which the core withdraws or holds again
    /// before every jump back (#1374).
    /// </summary>
    internal Z80FamilyLoopAssumption? LoopHead(string name)
    {
        PlaceLabel(name);
        return ElementAddresses.OnLoopHead(name);
    }

    private void PlaceLabel(string name)
    {
        AlignHlTo(name);
        owners.OnLabel(name);
        StartSegment();

        Labels[name] = Bytes.Count;
        aRamAddress = null;
        aConstant = null;
    }

    public void ExternalLabel(string name, ushort address) => externalLabels[name] = address;

    internal bool TryExternalAddress(string name, out ushort address) => externalLabels.TryGetValue(name, out address);

    /// <summary>Zero bytes from here up to <paramref name="address"/>, as many as the placement finds it needs.</summary>
    public void PadTo(int address) => Pads.Add((EmitCount, address));

    /// <summary>Emits <paramref name="length"/> bytes that <paramref name="build"/> makes for the address the placement gives them.</summary>
    public void EmitAtAddress(int length, Func<int, byte[]> build)
    {
        AddressedItems.Add((Bytes.Count, build));
        Emit(new byte[length]);
    }

    public int LabelOffset(string label)
    {
        if (!Labels.TryGetValue(label, out var offset))
        {
            throw new InternalCompilerError($"Unknown {LabelScope} label '{label}'.");
        }

        return offset;
    }

    public bool TryLabelOffset(string label, out int offset)
    {
        return Labels.TryGetValue(label, out offset);
    }

    public bool TryLabelAddress(string label, out ushort address)
    {
        if (!Labels.ContainsKey(label) && !externalLabels.ContainsKey(label))
        {
            address = 0;
            return false;
        }

        address = checked((ushort)AddressOf(label));
        return true;
    }

    /// <summary>Emits bytes the builder does not read: they may write HL and any memory.</summary>
    public void Emit(params byte[] values) => Emit(values, Z80FamilyHlEffect.Unknown);

    public void Emit(Z80FamilyInstruction instruction) => Emit(instruction.Bytes);

    // Emits bytes whose effect on HL and A the calling helper declares, for ElementAddresses and A tracking.
    private void Emit(byte[] values, Z80FamilyHlEffect hl, bool keepsA = false)
    {
        if (values.Length == 0)
        {
            return;
        }

        ItemStarts.Add(Bytes.Count);
        Bytes.AddRange(values);
        ElementAddresses.OnEmit(hl);
        if (!keepsA)
        {
            aRamAddress = null;
            aConstant = null;
        }
    }

    // Emits one instruction of a helper that leaves H and L alone and clobbers A.
    internal void EmitKeepingHl(params byte[] values) => Emit(values, Z80FamilyHlEffect.Keeps);

    private void EmitKeepingHl(Z80FamilyInstruction instruction) => Emit(instruction.Bytes, Z80FamilyHlEffect.Keeps);

    // Emits one instruction of a helper that leaves H, L, A and RAM alone.
    private void EmitKeepingHlAndA(params byte[] values) => Emit(values, Z80FamilyHlEffect.Keeps, keepsA: true);

    private void EmitKeepingHlAndA(Z80FamilyInstruction instruction) => Emit(instruction.Bytes, Z80FamilyHlEffect.Keeps, keepsA: true);

    // Emits one instruction of a helper that writes H or L, leaves no memory modified and clobbers A.
    private void EmitWritingHl(params byte[] values) => Emit(values, Z80FamilyHlEffect.Writes);

    private void EmitWritingHl(Z80FamilyInstruction instruction) => Emit(instruction.Bytes, Z80FamilyHlEffect.Writes);

    // Emits one instruction of a helper that writes H or L, leaves A and RAM alone.
    private void EmitWritingHlKeepingA(params byte[] values) => Emit(values, Z80FamilyHlEffect.Writes, keepsA: true);

    /// <summary>
    /// Multiplies A by a constant 1..255 with shifts and adds, from its highest bit down, keeping
    /// the low byte. Uses C; changes no other register but the flags.
    /// </summary>
    public void MultiplyAByConstantUsingC(int factor)
    {
        if (factor is < 1 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(factor), factor, "The factor must fit a byte.");
        }

        if (factor == 1)
        {
            return;
        }

        EmitKeepingHl(0x4F); // LD C,A
        for (var bit = 6; bit >= 0; bit--)
        {
            if (factor >> (bit + 1) == 0)
            {
                continue;
            }

            EmitKeepingHl(0x87); // ADD A,A
            if (((factor >> bit) & 1) != 0)
            {
                EmitKeepingHl(0x81); // ADD A,C
            }
        }
    }

    /// <summary>
    /// Copies B bytes (1..255) from DE to HL, advances both pointers, and leaves B zero.
    /// The backward branch and its target must remain in one program bank.
    /// </summary>
    public void CopyBBytesFromDeToHl()
    {
        // One Emit reserves the whole loop before a target inserts any placement bytes.
        Emit(Dialect.CopyBBytesFromDeToHl());
    }

    public void EmitLabelLowByte(string label)
    {
        Emit(0x00);
        labelByteFixups.Add((Bytes.Count - 1, label, HighByte: false));
    }

    public void EmitLabelHighByte(string label)
    {
        Emit(0x00);
        labelByteFixups.Add((Bytes.Count - 1, label, HighByte: true));
    }

    /// <summary>
    /// LD A,n, left out when A already holds n and no label or A-modifying instruction lies between
    /// them (#1285). LD changes no flag, so leaving it out changes nothing but the time and the bytes.
    /// </summary>
    public void LoadAImmediate(int value)
    {
        if (aConstant == (byte)value)
        {
            return;
        }

        EmitKeepingHl(0x3E, (byte)value);
        aConstant = (byte)value;
    }

    public void XorA()
    {
        EmitKeepingHl(0xAF);
        aConstant = 0;
    }

    /// <summary>A = <paramref name="value"/>: XOR A for zero, a byte shorter, which changes the flags; else LD A,n.</summary>
    public void LoadAConstant(int value)
    {
        if (value == 0)
        {
            XorA();
            return;
        }

        LoadAImmediate(value);
    }

    /// <summary>OR A: sets Z when A is zero and clears carry, one byte shorter than CP $00.</summary>
    public void OrAFromA()
    {
        EmitKeepingHlAndA(0xB7);
    }

    /// <summary>SBC A,A: A becomes $FF when carry is set and 0 otherwise.</summary>
    public void SbcAFromA()
    {
        EmitKeepingHl(0x9F);
    }

    public void IncrementA()
    {
        EmitKeepingHl(0x3C);
    }

    /// <summary>
    /// LD A,(nn), left out when A already holds that RAM byte and no label, store that may alias it,
    /// call or A-modifying instruction lies between them (#1285). RAM (<see cref="Z80FamilyDialect.ReadsBackStores"/>)
    /// reads back what was stored, unlike a hardware register, and LD changes no flag, so leaving it
    /// out changes nothing but the time and the byte count.
    /// </summary>
    public void LoadA(ushort address)
    {
        if (aRamAddress == address && Dialect.ReadsBackStores(address))
        {
            return;
        }

        ReadA(address);
        aRamAddress = Dialect.ReadsBackStores(address) ? address : null;
    }

    // An ordered read must reach memory even if A still holds the last byte stored.
    internal void ReadA(ushort address) => EmitKeepingHl(Dialect.LoadAAbsolute(address));

    public void StoreA(ushort address)
    {
        EmitKeepingHlAndA(Dialect.StoreAAbsolute(address));
        ElementAddresses.OnStore(address);
        if (Dialect.ReadsBackStores(address))
        {
            aRamAddress = address;
        }
    }

    /// <summary>Stores A at a label's address, which the build resolves, an external one included.</summary>
    public void StoreA(string label)
    {
        EmitKeepingHlAndA(Dialect.StoreAAbsolute(0));
        aRamAddress = null;
        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 2, label, ChecksTargetBank: false));
        if (TryLabelAddress(label, out var address))
        {
            ElementAddresses.OnStore(address);
        }
        else
        {
            // Placed later, so it could be anywhere, the index included.
            ElementAddresses.OnUnknownStore();
        }
    }

    public void StoreHighRamA(byte offset)
    {
        Emit(Dialect.StoreAHighPage(offset).Bytes, Z80FamilyHlEffect.Unknown, keepsA: true);
        aRamAddress = null;
    }

    public void StoreHighRamCFromA()
    {
        Emit(Dialect.StoreAHighPageC().Bytes, Z80FamilyHlEffect.Unknown, keepsA: true);
        aRamAddress = null;
    }

    public void LoadHighRamA(byte offset) => Emit(Dialect.LoadAHighPage(offset));

    public void LoadAFromHlIncrement()
    {
        EmitKeepingHl(Dialect.LoadAFromHlIncrement());
        ElementAddresses.OnHlMoved(1);
    }

    public void StoreAToHlIncrement()
    {
        EmitKeepingHlAndA(Dialect.StoreAToHlIncrement());
        aRamAddress = null;
        ElementAddresses.OnStoreThroughHl();
        ElementAddresses.OnHlMoved(1);
    }

    public void LoadAFromHlDecrement()
    {
        EmitKeepingHl(Dialect.LoadAFromHlDecrement());
        ElementAddresses.OnHlMoved(-1);
    }

    public void StoreAToHlDecrement()
    {
        EmitKeepingHlAndA(Dialect.StoreAToHlDecrement());
        aRamAddress = null;
        ElementAddresses.OnStoreThroughHl();
        ElementAddresses.OnHlMoved(-1);
    }

    public void ComplementA()
    {
        EmitKeepingHl(0x2F);
    }

    public void AndImmediate(int value)
    {
        EmitKeepingHl(0xE6, (byte)value);
    }

    public void OrImmediate(int value)
    {
        EmitKeepingHl(0xF6, (byte)value);
    }

    public void XorImmediate(int value)
    {
        EmitKeepingHl(0xEE, (byte)value);
    }

    public void SwapA() => Emit(Dialect.SwapA());

    public void ShiftRightLogicalA()
    {
        EmitKeepingHl(0xCB, 0x3F);
    }

    public void LoadBFromA()
    {
        EmitKeepingHlAndA(0x47);
    }

    public void LoadDFromA()
    {
        EmitKeepingHlAndA(0x57);
    }

    public void LoadCFromA()
    {
        EmitKeepingHlAndA(0x4F);
    }

    public void LoadAFromB()
    {
        EmitKeepingHl(0x78);
    }

    public void PushAf()
    {
        EmitKeepingHlAndA(0xF5);
    }

    public void PopAf()
    {
        EmitKeepingHl(0xF1);
    }

    public void PushHl()
    {
        EmitKeepingHlAndA(0xE5);
    }

    public void PopHl()
    {
        EmitWritingHlKeepingA(0xE1);
    }

    public void PushDe()
    {
        EmitKeepingHlAndA(0xD5);
    }

    public void PopDe()
    {
        EmitKeepingHlAndA(0xD1);
    }

    public void PushBc()
    {
        EmitKeepingHlAndA(0xC5);
    }

    public void PopBc()
    {
        EmitKeepingHlAndA(0xC1);
    }

    /// <summary>LD B,D; LD C,E.</summary>
    public void LoadBcFromDe()
    {
        EmitKeepingHlAndA(0x42, 0x4B);
    }

    /// <summary>LD D,H; LD E,L.</summary>
    public void LoadDeFromHl()
    {
        EmitKeepingHlAndA(0x54, 0x5D);
    }

    public void LoadHlFromSpOffset(int offset)
    {
        if (offset is < sbyte.MinValue or > sbyte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        EmitWritingHl(Dialect.LoadHlFromSpOffset((sbyte)offset));
    }

    /// <summary>HL = (address), low byte first. Clobbers A.</summary>
    public void LoadHlAbsolute(ushort address) => EmitWritingHl(Dialect.LoadHlAbsolute(address));

    /// <summary>(address) = HL, low byte first. Clobbers A.</summary>
    public void StoreHlAbsolute(ushort address)
    {
        EmitKeepingHl(Dialect.StoreHlAbsolute(address));
        ElementAddresses.OnStore(address);
        ElementAddresses.OnStore(unchecked((ushort)(address + 1)));
    }

    /// <summary>DE = (address), low byte first. Keeps HL; may clobber A.</summary>
    public void LoadDeAbsolute(ushort address) => EmitKeepingHl(Dialect.LoadDeAbsolute(address));

    /// <summary>(address) = DE, low byte first. Keeps HL; may clobber A.</summary>
    public void StoreDeAbsolute(ushort address)
    {
        EmitKeepingHl(Dialect.StoreDeAbsolute(address));
        ElementAddresses.OnStore(address);
        ElementAddresses.OnStore(unchecked((ushort)(address + 1)));
    }

    /// <summary>BC = (address), low byte first. Keeps HL and DE; may clobber A.</summary>
    public void LoadBcAbsolute(ushort address) => EmitKeepingHl(Dialect.LoadBcAbsolute(address));

    /// <summary>HL = HL - DE. Keeps DE; may clobber A and flags.</summary>
    public void SubtractDeFromHl() => EmitWritingHl(Dialect.SubtractDeFromHl());

    public void LoadAFromC()
    {
        EmitKeepingHl(0x79);
    }

    public void LoadAFromD()
    {
        EmitKeepingHl(0x7A);
    }

    public void LoadAFromE()
    {
        EmitKeepingHl(0x7B);
    }

    public void LoadAFromH()
    {
        EmitKeepingHl(0x7C);
    }

    public void LoadAFromL()
    {
        EmitKeepingHl(0x7D);
    }

    public void AddAFromB()
    {
        EmitKeepingHl(0x80);
    }

    public void AdcAFromB()
    {
        EmitKeepingHl(0x88);
    }

    public void AddAFromE()
    {
        EmitKeepingHl(0x83);
    }

    public void AdcAFromD()
    {
        EmitKeepingHl(0x8A);
    }

    public void SubtractE()
    {
        EmitKeepingHl(0x93);
    }

    public void SbcD()
    {
        EmitKeepingHl(0x9A);
    }

    public void AddAFromC()
    {
        EmitKeepingHl(0x81);
    }

    public void AddAFromA()
    {
        EmitKeepingHl(0x87);
    }

    public void AddAFromHl()
    {
        EmitKeepingHl(0x86);
    }

    public void AdcAFromHl()
    {
        EmitKeepingHl(0x8E);
    }

    public void AndAFromHl()
    {
        EmitKeepingHl(0xA6);
    }

    public void OrAFromHl()
    {
        EmitKeepingHl(0xB6);
    }

    public void XorAFromHl()
    {
        EmitKeepingHl(0xAE);
    }

    public void OrAFromB()
    {
        EmitKeepingHl(0xB0);
    }

    public void AndAFromB()
    {
        EmitKeepingHl(0xA0);
    }

    public void AndAFromC()
    {
        EmitKeepingHl(0xA1);
    }

    public void OrAFromC()
    {
        EmitKeepingHl(0xB1);
    }

    public void XorAFromB()
    {
        EmitKeepingHl(0xA8);
    }

    public void XorAFromC()
    {
        EmitKeepingHl(0xA9);
    }

    public void LoadLFromA()
    {
        EmitWritingHlKeepingA(0x6F);
    }

    public void LoadHFromA()
    {
        EmitWritingHlKeepingA(0x67);
    }

    public void LoadLFromE()
    {
        EmitWritingHlKeepingA(0x6B);
    }

    public void LoadHImmediate(int value)
    {
        EmitWritingHlKeepingA(0x26, (byte)value);
    }

    public void StoreHlA()
    {
        EmitKeepingHlAndA(0x77);
        aRamAddress = null;
        ElementAddresses.OnStoreThroughHl();
    }

    /// <summary>INC (HL). Keeps HL and A; updates RAM at (HL) and flags.</summary>
    public void IncrementAtHl()
    {
        EmitKeepingHlAndA(0x34);
        aRamAddress = null;
        ElementAddresses.OnStoreThroughHl();
    }

    /// <summary>DEC (HL). Keeps HL and A; updates RAM at (HL) and flags.</summary>
    public void DecrementAtHl()
    {
        EmitKeepingHlAndA(0x35);
        aRamAddress = null;
        ElementAddresses.OnStoreThroughHl();
    }

    public void AddAImmediate(int value)
    {
        EmitKeepingHl(0xC6, (byte)value);
    }

    public void AdcAImmediate(int value)
    {
        EmitKeepingHl(0xCE, (byte)value);
    }

    public void DecrementA()
    {
        EmitKeepingHl(0x3D);
    }

    public void SubtractAImmediate(int value)
    {
        EmitKeepingHl(0xD6, (byte)value);
    }

    public void SbcAImmediate(int value)
    {
        EmitKeepingHl(0xDE, (byte)value);
    }

    public void SubtractAFromC()
    {
        EmitKeepingHl(0x91);
    }

    public void SubtractB()
    {
        EmitKeepingHl(0x90);
    }

    public void SbcB()
    {
        EmitKeepingHl(0x98);
    }

    public void CompareImmediate(int value)
    {
        EmitKeepingHlAndA(0xFE, (byte)value);
    }

    public void CompareB()
    {
        EmitKeepingHlAndA(0xB8);
    }

    public void LoadHl(ushort value)
    {
        EmitWritingHlKeepingA(0x21, (byte)(value & 0xFF), (byte)(value >> 8));
    }

    public void IncrementHl()
    {
        EmitKeepingHlAndA(0x23);
        ElementAddresses.OnHlMoved(1);
    }

    public void DecrementHl()
    {
        EmitKeepingHlAndA(0x2B);
        ElementAddresses.OnHlMoved(-1);
    }

    public void IncrementDe() => EmitKeepingHlAndA(0x13);

    public void DecrementDe() => EmitKeepingHlAndA(0x1B);

    public void LoadHl(string label)
    {
        EmitWritingHlKeepingA(0x21, 0x00, 0x00);
        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 2, label, ChecksTargetBank: false));
    }

    public void LoadDImmediate(int value)
    {
        EmitKeepingHlAndA(0x16, (byte)value);
    }

    public void LoadEImmediate(int value)
    {
        EmitKeepingHlAndA(0x1E, (byte)value);
    }

    public void LoadEFromA()
    {
        EmitKeepingHlAndA(0x5F);
    }

    public void AddHlDe()
    {
        EmitWritingHlKeepingA(0x19);
    }

    public void AddHlBc()
    {
        EmitWritingHlKeepingA(0x09);
    }

    public void LoadAFromHl()
    {
        EmitKeepingHl(0x7E);
    }

    /// <summary>LD E,(HL).</summary>
    public void LoadEFromHl()
    {
        EmitKeepingHlAndA(0x5E);
    }

    /// <summary>LD D,(HL).</summary>
    public void LoadDFromHl()
    {
        EmitKeepingHlAndA(0x56);
    }

    public void LoadDe(string label)
    {
        EmitKeepingHlAndA(0x11, 0x00, 0x00);
        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 2, label, ChecksTargetBank: false));
    }

    public void LoadDe(ushort value)
    {
        EmitKeepingHlAndA(0x11, (byte)(value & 0xFF), (byte)(value >> 8));
    }

    public void LoadBc(ushort value)
    {
        EmitKeepingHlAndA(0x01, (byte)(value & 0xFF), (byte)(value >> 8));
    }

    public void JumpRelative(byte opcode, string label)
    {
        EmitRelativeJump(opcode, label, opcode, 0x00);
    }

    /// <summary>
    /// B -= 1, then a relative jump to <paramref name="label"/> while B is not zero: DJNZ on the Z80,
    /// DEC B; JR NZ on the SM83. Flags are undefined afterwards.
    /// </summary>
    public void DecrementBJumpIfNotZero(string label)
    {
        // A conditional relative jump on both CPUs.
        EmitRelativeJump(0x20, label, Dialect.DecrementBJumpIfNotZero(0).Bytes);
    }

    // Emits a relative jump whose displacement is its last byte, fixed up once the label is placed.
    private void EmitRelativeJump(byte jumpKind, string label, params byte[] bytes)
    {
        AlignHlTo(label);
        ElementAddresses.OnJump(jumpKind, label);
        if (jumpKind == 0x18)
        {
            EmitKeepingHl(bytes);
        }
        else
        {
            EmitKeepingHlAndA(bytes);
        }

        RelativeFixups.Add(new Z80FamilyRelativeFixup(Bytes.Count - 1, label, EmitCount - 1, Unit));
    }

    public void JumpAbsolute(string label)
    {
        JumpAbsolute(0xC3, label);
    }

    public void JumpAbsolute(byte opcode, string label)
    {
        PrepareAbsoluteJump(opcode, label);
        Banking.EmitJump(opcode, label);
    }

    /// <summary>
    /// A JP or CALL to a label whose bank the code before it has selected, such as boot's jump into
    /// the bank it maps: the banking model neither takes it through a far transfer nor checks it.
    /// </summary>
    public void JumpAbsoluteIntoSelectedBank(byte opcode, string label)
    {
        PrepareAbsoluteJump(opcode, label);
        Enter(label);
        if (Z80FamilyElementAddresses.IsCall(opcode) || opcode == 0xC3)
        {
            EmitKeepingHl(opcode, 0x00, 0x00);
        }
        else
        {
            EmitKeepingHlAndA(opcode, 0x00, 0x00);
        }

        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 2, label, ChecksTargetBank: false));
    }

    /// <summary>The call of a function's one shared body, in whichever bank it lives (<see cref="Z80FamilyBankingModel.EmitSubroutineCall"/>).</summary>
    public void CallSubroutine(string label) => Banking.EmitSubroutineCall(label);

    /// <summary>Code that lies in one bank and whose jumps never go through a far transfer (<see cref="Z80FamilyBankingModel.EmitInOneBank"/>).</summary>
    public void InOneBank(string what, Action emit) => Banking.EmitInOneBank(what, emit);

    /// <summary>
    /// Fails the build where the code about to be emitted, which <paramref name="what"/> names, may continue in
    /// another bank: its cycle bound counts no bank continuation, so its emitter declares it with
    /// <see cref="InOneBank"/> or emits it in the fixed region.
    /// </summary>
    public void RequireOneBank(string what)
    {
        if (Banking.MayContinueInAnotherBank)
        {
            throw new InternalCompilerError(
                $"{LabelScope}: {what} is emitted where a bank may end, and its cycle bound counts no bank continuation; emit it inside InOneBank or in the fixed region.");
        }
    }

    /// <summary>A runtime routine the banking model may place in a switchable bank (<see cref="Z80FamilyBankingModel.EmitBankedRoutine"/>).</summary>
    public void BankedRoutine(Action emit, string? group = null) => Banking.EmitBankedRoutine(emit, group);

    /// <summary>
    /// A call to a routine the banking model may place in a switchable bank away from its callers
    /// (<see cref="Z80FamilyBankingModel.EmitBankedCall"/>): every call from outside that routine's group.
    /// </summary>
    public void CallBanked(string label) => Banking.EmitBankedCall(label);

    /// <summary>The JP cc <paramref name="opcode"/> that leaves a routine through one <see cref="CallBanked"/> reaches.</summary>
    public void JumpBanked(string label, byte opcode) => Banking.EmitBankedJump(opcode, label);

    /// <summary>
    /// CALL <paramref name="helper"/> followed by the address and bank byte of <paramref name="label"/>, which the
    /// helper reads and enters: one emission, so no bank boundary parts them. Returns the offsets of that address
    /// and bank byte, which the banking model does not check as a jump.
    /// </summary>
    internal (int TargetOffset, int BankOffset) EmitCallWithTarget(string helper, string label)
    {
        Enter(helper);
        Enter(label);
        ElementAddresses.OnJump(0xCD, label);
        Emit(0xCD, 0x00, 0x00, 0x00, 0x00, 0x00);
        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 5, helper, ChecksTargetBank: false));
        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 3, label, ChecksTargetBank: false));
        return (Bytes.Count - 3, Bytes.Count - 1);
    }

    /// <summary>Where each pending low or high byte of a label's address goes, and the label.</summary>
    internal IEnumerable<(int Offset, string Label)> LabelByteFixups => labelByteFixups.Select(fixup => (fixup.Offset, fixup.Label));

    private void PrepareAbsoluteJump(byte opcode, string label)
    {
        if (!Z80FamilyElementAddresses.IsCall(opcode))
        {
            AlignHlTo(label);
        }
        else
        {
            Enter(label);
        }

        ElementAddresses.OnJump(opcode, label);
    }

    // Moves HL, before a jump or a fall into a forward label, to the field of the same element an
    // earlier jump to it left there, so the element address survives where the paths meet (#1284).
    private void AlignHlTo(string label)
    {
        var distance = ElementAddresses.AlignmentTo(label);
        for (var step = 0; step < Math.Abs(distance); step++)
        {
            if (distance > 0)
            {
                IncrementHl();
            }
            else
            {
                DecrementHl();
            }
        }
    }

    /// <summary>
    /// Emits a JP or JP cc. Placement uses JR or JR cc wherever both CPUs support it and it reaches before dead jumps are
    /// removed. Flat SMS/GG code without hardware access keeps those decisions after removal because a taken JR
    /// costs two more T-states. With <paramref name="canUseFarJump"/>, a jump to another bank uses a far transfer.
    /// Calls and JP conditions unique to one CPU keep their original form.
    /// </summary>
    internal void EmitAbsoluteJump(byte opcode, string label, bool canUseFarJump)
    {
        if (Z80FamilyElementAddresses.IsCall(opcode) || opcode == 0xC3)
        {
            EmitKeepingHl(opcode, 0x00, 0x00);
        }
        else
        {
            EmitKeepingHlAndA(opcode, 0x00, 0x00);
        }

        if (RelativeJumpOpcode(opcode) is not null)
        {
            Jumps.Add(new Z80FamilyJump(EmitCount - 1, label, canUseFarJump, Unit));
            return;
        }

        AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(Bytes.Count - 2, label, ChecksTargetBank: true, EmitCount - 1, Unit));
    }

    // JR and JR cc for JP and the JP cc both CPUs share.
    internal static byte? RelativeJumpOpcode(byte opcode) => opcode switch
    {
        0xC3 => 0x18,
        0xC2 => 0x20,
        0xCA => 0x28,
        0xD2 => 0x30,
        0xDA => 0x38,
        _ => null,
    };

    // Replaces the unplaced program with its placed bytes and moves every offset the builder holds.
    internal void Relocate(byte[] placedBytes, Func<int, int> map)
    {
        Bytes.Clear();
        Bytes.AddRange(placedBytes);
        foreach (var name in Labels.Keys.ToList())
        {
            Labels[name] = map(Labels[name]);
        }

        for (var index = 0; index < AbsoluteFixups.Count; index++)
        {
            AbsoluteFixups[index] = AbsoluteFixups[index] with { Offset = map(AbsoluteFixups[index].Offset) };
        }

        for (var index = 0; index < RelativeFixups.Count; index++)
        {
            RelativeFixups[index] = RelativeFixups[index] with { Offset = map(RelativeFixups[index].Offset) };
        }

        for (var index = 0; index < labelByteFixups.Count; index++)
        {
            labelByteFixups[index] = labelByteFixups[index] with { Offset = map(labelByteFixups[index].Offset) };
        }

        for (var index = 0; index < OwnerStarts.Count; index++)
        {
            OwnerStarts[index] = (map(OwnerStarts[index].Offset), OwnerStarts[index].Segment);
        }
    }

    /// <summary>Places the emitted program (<see cref="Z80FamilyBankingModel.Place"/>) and returns its bytes.</summary>
    public byte[] Build()
    {
        Banking.Place();
        Banking.ResolveFixups();
        foreach (var fixup in AbsoluteFixups.Where(fixup => fixup.ChecksTargetBank))
        {
            Banking.ValidateControlFlow(new Z80FamilyControlFlowSource(fixup.Offset - 1, fixup.EmitIndex, fixup.Unit), fixup.Label);
        }

        foreach (var fixup in RelativeFixups)
        {
            Banking.ValidateControlFlow(new Z80FamilyControlFlowSource(fixup.Offset - 1, fixup.EmitIndex, fixup.Unit), fixup.Label);
        }

        foreach (var fixup in AbsoluteFixups)
        {
            WriteAddress(fixup.Offset, AddressOf(fixup.Label));
        }

        foreach (var fixup in labelByteFixups)
        {
            var address = AddressOf(fixup.Label);
            Bytes[fixup.Offset] = fixup.HighByte
                ? (byte)(address >> 8)
                : (byte)(address & 0xFF);
        }

        foreach (var fixup in RelativeFixups)
        {
            var delta = AddressOf(fixup.Label) - Banking.AddressOfOffset(fixup.Offset + 1);
            Bytes[fixup.Offset] = delta is >= -128 and <= 127
                ? unchecked((byte)(sbyte)delta)
                : throw Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.TargetLinkError, $"Relative jump to '{fixup.Label}' is out of range.");
        }

        return Bytes.ToArray();
    }

    internal int AddressOf(string label)
    {
        if (externalLabels.TryGetValue(label, out var externalAddress))
        {
            return externalAddress;
        }

        return Banking.AddressOfOffset(LabelOffset(label));
    }

    internal void WriteAddress(int offset, int address)
    {
        Bytes[offset] = (byte)(address & 0xFF);
        Bytes[offset + 1] = (byte)(address >> 8);
    }
}
