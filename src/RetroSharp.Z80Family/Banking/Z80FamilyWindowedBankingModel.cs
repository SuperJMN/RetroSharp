using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Z80Family;

/// <summary>
/// Program banking with a fixed region followed by switchable banks that all appear in one CPU
/// window (ADR 0004). Once the program is emitted the model places it bank by bank (<see cref="Place"/>): it ends
/// each bank with a continuation stub, takes a main-flow jump whose target lands in another bank through a far
/// transfer its own bank holds once per target (a veneer), keeps spans in one bank, and resolves bank
/// fixups. It also emits the two helper routines its stubs and far transfers enter. A mapper subclass
/// supplies how a bank is selected and where the running bank is recorded. A target with a far-call helper
/// (<see cref="FarCallLabel"/>) also places the runtime routines that need not stay in the fixed region in
/// switchable banks, one bank per named group (<see cref="EmitBankedRoutines"/>), which every call from outside
/// a routine's group enters through that helper.
/// </summary>
internal abstract class Z80FamilyWindowedBankingModel : Z80FamilyBankingModel
{
    /// <summary>PUSH AF, LD A,bank, JP continuation: the stub that ends a bank the flow runs past.</summary>
    internal const int BankContinuationStubLength = 6;
    private readonly int baseAddress;
    private readonly int windowAddress;
    private readonly string continuationLabel;
    private readonly string farJumpLabel;
    private readonly int firstSwitchableBank;
    private readonly List<(int Offset, string Label)> bankFixups = [];
    // Each far call's target address offset mapped to its inline bank byte offset and target label.
    private readonly Dictionary<int, (int BankOffset, string Label)> farCallSites = [];
    // The banked routine groups kept until EmitBankedRoutines, the span emitted for each, and the emissions they are.
    private readonly List<(string Group, List<Action> Emits)> bankedRoutineGroups = [];
    private readonly List<Z80FamilyBankedData> bankedData = [];
    private readonly List<OneBankSpan> emittedBankedGroups = [];
    private int? firstData;
    private (int From, int To)? bankedRoutines;
    private bool bankedRoutinesBegun;
    // The spans declared to lie in one bank (EmitInOneBank), and how many are still being emitted.
    private readonly List<OneBankSpan> oneBankSpans = [];
    private int openOneBankSpans;
    private int? fixedPayloadLimit;
    private int? bankSize;
    private bool emitBankContinuationStubs;
    // The first emission that may move into the first switchable bank, by ending the fixed region with its
    // continuation stub before it; null while none can.
    private int? cutFrom;
    // The emission the first switchable bank starts at when the fixed region ends at a stub emitted in place.
    private int? fixedEnd;
    // The emission from which no bank is cut any more: the data after the code.
    private int? stubsEnd;
    private bool emitProgramMainJumpFixups;
    private int? inlineDataBankSize;
    private int? inlineDataStart;
    // The placement: the layout and the emissions each bank holds.
    private Z80FamilyLayout? layout;
    private readonly List<BankRange> ranges = [];

    /// <param name="targetName">How diagnostics name the target, for example "Game Boy".</param>
    /// <param name="baseAddress">The CPU address of the first emitted byte.</param>
    /// <param name="windowAddress">The CPU address where every switchable bank appears.</param>
    /// <param name="continuationLabel">The helper a continuation stub enters with A = next bank.</param>
    /// <param name="farJumpLabel">The helper a veneer enters with A = bank and HL = target.</param>
    /// <param name="firstSwitchableBank">The mapper bank number of the first switchable bank.</param>
    protected Z80FamilyWindowedBankingModel(
        string targetName,
        int baseAddress,
        int windowAddress,
        string continuationLabel,
        string farJumpLabel,
        int firstSwitchableBank)
    {
        if (firstSwitchableBank < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(firstSwitchableBank), "Bank 0 means the fixed region.");
        }

        this.firstSwitchableBank = firstSwitchableBank;
        TargetName = targetName;
        this.baseAddress = baseAddress;
        this.windowAddress = windowAddress;
        this.continuationLabel = continuationLabel;
        this.farJumpLabel = farJumpLabel;
    }

    /// <summary>How diagnostics name the target, for example "Game Boy".</summary>
    protected string TargetName { get; }

    /// <summary>
    /// The error for a fixed region whose helpers leave no room for the continuation stub, in the
    /// target's own capacity vocabulary.
    /// </summary>
    /// <param name="usedBytes">The bytes the fixed region holds.</param>
    /// <param name="capacityBytes">The bytes the fixed region may hold before the stub.</param>
    /// <param name="placedOffset">Where the placement puts an offset of the program as it was emitted.</param>
    protected abstract CapacityExceededException FixedRegionFull(int usedBytes, int capacityBytes, Func<int, int> placedOffset);

    /// <summary>Emits the mapper write that makes the bank in A visible in the window. Preserves A.</summary>
    protected abstract void EmitSelectBankFromA();

    /// <summary>Emits the store that records A as the bank the program flow now runs in. Preserves A.</summary>
    protected abstract void EmitRecordFlowBankFromA();

    /// <summary>Emits the load of the bank the program flow runs in, as <see cref="EmitRecordFlowBankFromA"/> recorded it, into A.</summary>
    protected abstract void EmitLoadFlowBankToA();

    /// <summary>
    /// The continuation helper. Entry: A = next bank, AF pushed by the stub. Records and selects the
    /// bank, restores AF, and continues at the start of the window.
    /// </summary>
    public void EmitContinuationHelper()
    {
        Builder.Label(continuationLabel);
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
        Builder.Emit(0xF1); // POP AF; a sequential bank continuation must preserve live expression state.
        Builder.Emit(0xC3, (byte)(windowAddress & 0xFF), (byte)(windowAddress >> 8)); // JP window
    }

    /// <summary>
    /// The far-jump helper. Entry: A = target bank, HL = target address, stack [HL][AF][target slot]
    /// from the veneer. Selects the bank, writes the target into its slot, restores HL and AF, and
    /// returns to the target, so no register or flag live across the jump is changed.
    /// </summary>
    public void EmitFarJumpHelper()
    {
        Builder.Label(farJumpLabel);
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
        Builder.PushDe();                 // stack: [DE][HL][AF][slot]
        Builder.LoadDeFromHl();
        Builder.LoadHlFromSpOffset(0x06);
        Builder.Emit(0x73, 0x23, 0x72);   // LD (HL),E; INC HL; LD (HL),D: the target into the slot
        Builder.PopDe();
        Builder.PopHl();
        Builder.Emit(0xF1);               // POP AF
        Builder.Emit(0xC9);               // RET to the target written into the slot
    }

    /// <summary>The helper a call of a shared body enters with A = the body's bank and HL = the body.</summary>
    internal const string SubroutineCallLabel = "program_bank_call_shared";

    /// <summary>
    /// What a call of a shared body and its return cost a banked program, for the decision that shares bodies
    /// (<see cref="RetroSharp.Language.Frontend.LanguageFrontend.SharedBodies"/>), in cycles of a 6502's frame: the
    /// call loads the body's bank and address and goes through the helper, about 100 T-states with the return, 0.17 %
    /// of a frame, where a plain call is 0.04 % (measured on the frozen runner-hud, Master System, #1479).
    /// </summary>
    internal const int SubroutineCallCycles = 50;

    private bool callsSubroutinesThroughHelper;

    /// <summary>
    /// The helper every call of a shared body enters when the bodies live in switchable banks (#3761), one for the
    /// whole program, so the fixed region pays for it once whatever the number of bodies. Entry: A = the body's bank,
    /// HL = the body. It keeps the caller's flow bank on the stack, records and maps the body's, enters the body, and
    /// on its return records and maps the caller's again. A body that runs on into the next bank records that bank,
    /// which the return discards. Once emitted, <see cref="EmitSubroutineCall"/> calls through it.
    /// </summary>
    public void EmitSubroutineCallHelper()
    {
        var enter = Builder.CreateLabel("program_bank_call_shared_enter");
        Builder.Label(SubroutineCallLabel);
        Builder.LoadBFromA();
        EmitLoadFlowBankToA();
        Builder.Emit(0xF5); // PUSH AF: the caller's bank
        Builder.LoadAFromB();
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
        Builder.JumpAbsolute(0xCD, enter); // CALL: the body returns here
        Builder.Emit(0xF1); // POP AF
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
        Builder.Emit(0xC9); // RET
        Builder.Label(enter);
        Builder.Emit(0xE9); // JP (HL)
        callsSubroutinesThroughHelper = true;
    }

    public override bool MaySwitchOnCall => true;

    public override void EmitSubroutineCall(string label)
    {
        if (!callsSubroutinesThroughHelper)
        {
            base.EmitSubroutineCall(label);
            return;
        }

        // The bank and the address travel from the call, which lives where room is plentiful. A bank that ends
        // between these instructions continues through its stub, which keeps A and HL.
        Builder.Enter(label);
        Builder.LoadHl(label);
        LoadAImmediateBankOf(label);
        Builder.JumpAbsolute(0xCD, SubroutineCallLabel);
    }

    /// <summary>
    /// The helper a far call enters, which reads the target's address and bank after the call, maps that bank
    /// and restores the caller's on the way back, keeping every register and flag both ways; null for a target whose
    /// routines are always visible, where <see cref="EmitBankedCall"/> is a plain call.
    /// </summary>
    protected virtual string? FarCallLabel => null;

    private const string DefaultBankedRoutineGroup = "the banked routines";

    /// <summary>Whether the code being emitted belongs to the banked routines, which must map no other bank over themselves.</summary>
    internal bool EmitsBankedRoutines => bankedRoutinesBegun && bankedRoutines is null;

    /// <summary>Whether the program has routines for <see cref="EmitBankedRoutines"/>, and so needs the far-call helper.</summary>
    public bool HasBankedRoutines => bankedRoutineGroups.Count != 0;

    internal bool TryInlineData { get; set; }

    private bool inlinedData;

    // Try the same placement as a last bank with no cuts, including jump shortening and room for the
    // continuation stub. Inline tables after the code may cross the bank boundary without moving the code.
    internal bool NeedsBankedData => inlinedData && stubsEnd is { } end
        && new Z80FamilyLayout(Builder).Place(0, end, 0, _ => true) > fixedPayloadLimit - BankContinuationStubLength;

    internal Z80FamilyBankedData? CreateData(string name, string remedy)
    {
        if (TryInlineData)
        {
            inlinedData = true;
            return null;
        }

        if (bankedRoutinesBegun)
        {
            throw new InternalCompilerError($"{TargetName} banked data must be declared before placing banked groups.");
        }

        var data = new Z80FamilyBankedData(Builder, this, name, remedy);
        bankedData.Add(data);
        return data;
    }

    internal void SelectDataBank() => EmitSelectBankFromA();

    internal void RestoreFlowBank()
    {
        EmitLoadFlowBankToA();
        EmitSelectBankFromA();
    }

    public override void EmitBankedRoutine(Action emit, string? group = null)
    {
        if (FarCallLabel is null)
        {
            emit();
            return;
        }

        if (bankedRoutinesBegun)
        {
            throw new InternalCompilerError($"{TargetName} places its banked routines once, after the code that calls them.");
        }

        var name = group ?? DefaultBankedRoutineGroup;
        foreach (var existing in bankedRoutineGroups)
        {
            if (StringComparer.Ordinal.Equals(existing.Group, name))
            {
                existing.Emits.Add(emit);
                return;
            }
        }

        bankedRoutineGroups.Add((name, [emit]));
    }

    /// <summary>
    /// Emits the routines kept by <see cref="EmitBankedRoutine"/>, each named group in one switchable bank, whichever
    /// the placement gives it: the program reaches each group from outside it only through <see cref="EmitBankedCall"/>
    /// and <see cref="EmitBankedJump"/>, which the build checks, while routines inside the same group call each other
    /// and the fixed region directly.
    /// </summary>
    public void EmitBankedRoutines()
    {
        bankedRoutinesBegun = true;
        var from = Builder.EmitCount;
        foreach (var (group, emits) in bankedRoutineGroups)
        {
            emittedBankedGroups.Add(EmitInOneBankSpan(group, () =>
            {
                foreach (var emit in emits)
                {
                    emit();
                }
            }));
        }

        foreach (var data in bankedData)
        {
            firstData ??= Builder.EmitCount;
            Builder.BeginOwner(data.Name);
            var start = Builder.Bytes.Count;
            var span = EmitInOneBankSpan(data.Name, () =>
            {
                foreach (var emit in data.Blocks)
                {
                    emit();
                }
            });
            var bytes = Builder.Bytes.Count - start;
            if (bytes == 0)
            {
                throw new InternalCompilerError($"{TargetName} banked data group '{data.Name}' is empty.");
            }

            if (bytes > bankSize)
            {
                throw new CapacityExceededException(TargetName, data.Name, CapacityResources.ByteUnit, bytes, bankSize.Value, data.Remedy);
            }

            emittedBankedGroups.Add(span with { Data = data });
        }

        bankedRoutines = (from, Builder.EmitCount);
        if (emittedBankedGroups.Count != 0)
        {
            // What the program emits after them, its data, is not the last routine's.
            Builder.BeginOwner(BuildReportOwners.Runtime);
        }
    }

    public override void EmitBankedCall(string label)
    {
        if (FarCallLabel is not { } helper)
        {
            base.EmitBankedCall(label);
            return;
        }

        var (targetOffset, bankOffset) = Builder.EmitCallWithTarget(helper, label);
        farCallSites[targetOffset] = (bankOffset, label);
    }

    public override void EmitBankedJump(byte opcode, string label)
    {
        if (FarCallLabel is null)
        {
            base.EmitBankedJump(opcode, label);
            return;
        }

        // The far call and a RET stand for the jump, and the opposite jump goes around them when it is not taken.
        var notTaken = Builder.CreateLabel("banked_jump_not_taken");
        Builder.JumpAbsolute(InvertConditionalJump(opcode), notTaken);
        EmitBankedCall(label);
        Builder.Emit(0xC9); // RET
        Builder.Label(notTaken);
    }

    // Only far calls enter routines from outside. Only a pointer declared for a data group can refer to it.
    private void ResolveBankedGroups()
    {
        if (emittedBankedGroups.Count == 0)
        {
            if (farCallSites.Count != 0)
            {
                throw new InternalCompilerError($"{TargetName} far calls need the banked routines they enter.");
            }

            return;
        }

        OneBankSpan? GroupOf(int offset) => emittedBankedGroups.Find(
            span => span.To > span.From && offset >= layout!.Start(span.From) && offset < layout.End(span.To - 1));

        foreach (var span in emittedBankedGroups)
        {
            if (span.Data is not { } data) continue;
            var bank = BankOfOffset(layout!.Start(span.From));
            foreach (var item in data.Selections)
            {
                Builder.Bytes[layout.Start(item) + 1] = checked((byte)bank);
            }
        }

        void Check(int offset, string label, Z80FamilyBankedData? data = null)
        {
            var group = Builder.Labels.TryGetValue(label, out var target) ? GroupOf(target) : null;
            if (group?.Data != data || (data is null && group is not null && GroupOf(offset) != group))
            {
                throw new InternalCompilerError(
                    $"Generated {TargetName} reference to '{label}' in '{group?.What}' requires the matching banked data group or a far call to a banked routine.");
            }
        }

        foreach (var fixup in Builder.AbsoluteFixups)
        {
            if (!farCallSites.ContainsKey(fixup.Offset)) Check(fixup.Offset, fixup.Label, fixup.Data);
        }

        foreach (var fixup in Builder.RelativeFixups) Check(fixup.Offset, fixup.Label);
        foreach (var (offset, label) in Builder.LabelByteFixups) Check(offset, label);

        foreach (var (_, (bankOffset, label)) in farCallSites)
        {
            if (!Builder.Labels.TryGetValue(label, out var target) || GroupOf(target) is not { Data: null })
            {
                throw new InternalCompilerError(
                    $"Generated {TargetName} far call enters '{label}', which is not one of the banked routines whose bank the far-call helper maps.");
            }

            // The fixed region is always visible; routines that ended up there run with the first switchable bank mapped.
            var bank = Math.Max(BankOfOffset(target), firstSwitchableBank);
            Builder.Bytes[bankOffset] = checked((byte)bank);
        }
    }

    // A span declared to lie in one bank: the emissions from From up to To.
    private sealed record OneBankSpan(string What, int From, int To, Z80FamilyBankedData? Data = null);

    public override void EmitInOneBank(string what, Action emit) => EmitInOneBankSpan(what, emit);

    private OneBankSpan EmitInOneBankSpan(string what, Action emit)
    {
        var from = Builder.EmitCount;
        openOneBankSpans++;
        emit();
        openOneBankSpans--;
        var span = new OneBankSpan(what, from, Builder.EmitCount);
        if (span.To > from)
        {
            oneBankSpans.Add(span);
        }

        return span;
    }

    // A bank may end under the next emission once the program said where the fixed region may end or ends, unless
    // the emission is declared in one bank.
    public override bool MayContinueInAnotherBank =>
        emitBankContinuationStubs && openOneBankSpans == 0 && (cutFrom is not null || fixedEnd is not null);

    // A declared span that two banks hold could not be kept in one.
    private void RequireSpansInOneBank()
    {
        foreach (var span in oneBankSpans)
        {
            var (first, last) = (BankOfOffset(layout!.Start(span.From)), BankOfOffset(layout.End(span.To - 1) - 1));
            if (first != last)
            {
                throw Crossing(first, last, span.What, span.What, span.From, span.To - 1);
            }
        }
    }

    /// <summary>LD A,bank of the label, resolved when the program is built.</summary>
    public override void LoadAImmediateBankOf(string label)
    {
        Builder.Emit(0x3E, 0x00);
        bankFixups.Add((Builder.Bytes.Count - 1, label));
    }

    /// <param name="inlineDataBankSize">
    /// Set when <paramref name="bankSize"/> is a test capacity's small bank
    /// (<see cref="Z80FamilyProgramCapacity"/>): the whole bank, in which the data emitted after the
    /// code starts afresh, so a table never continues in another bank at an address that assumes
    /// it goes on.
    /// </param>
    public void EnableBankedAddressing(int fixedPayloadLimit, int bankSize, int? inlineDataBankSize = null)
    {
        this.fixedPayloadLimit = fixedPayloadLimit;
        this.bankSize = bankSize;
        this.inlineDataBankSize = inlineDataBankSize;
        emitBankContinuationStubs = true;
    }

    /// <summary>
    /// Where the data emitted after the code starts, when it starts a whole bank of its own
    /// (<see cref="EnableBankedAddressing"/>); null otherwise.
    /// </summary>
    public int? InlineDataStart => inlineDataStart;

    /// <summary>
    /// Where the fixed region ends and the first switchable bank starts, in emitted bytes; null
    /// until banked addressing is enabled.
    /// </summary>
    public int? FixedPayloadLimit => fixedPayloadLimit;

    /// <summary>
    /// Ends the fixed region here, below its limit: emits the continuation stub into the first
    /// switchable bank, so the flow that reaches this point, and everything
    /// emitted after it, runs from that bank. Labels already at this offset stay on the stub, so
    /// a jump to them takes the stub's continuation. A test capacity uses it to start the main
    /// program in a switchable bank whatever its size (<see cref="Z80FamilyProgramCapacity"/>).
    /// </summary>
    public void EndFixedRegionHere()
    {
        if (!emitBankContinuationStubs || fixedPayloadLimit is null)
        {
            return;
        }

        Builder.Emit(new byte[BankContinuationStubLength]);
        WriteContinuationStub(Builder.Length - BankContinuationStubLength, firstSwitchableBank);
        fixedEnd = Builder.EmitCount;
    }

    public void DisableBankContinuationStubs()
    {
        stubsEnd ??= emitBankContinuationStubs ? Builder.EmitCount : null;
        emitBankContinuationStubs = false;
    }

    /// <summary>From here on the fixed region may end, with its continuation stub, before any emission that does not fit it.</summary>
    public void EnableFixedBankContinuationStub()
    {
        if (emitBankContinuationStubs && fixedPayloadLimit is not null)
        {
            cutFrom = Builder.EmitCount;
        }
    }

    public void EnableProgramMainJumpFixups()
    {
        emitProgramMainJumpFixups = true;
    }

    public void DisableProgramMainJumpFixups()
    {
        emitProgramMainJumpFixups = false;
    }

    // PUSH AF, LD A,nextBank, JP continuation helper: BankContinuationStubLength bytes.
    private void WriteContinuationStub(int offset, int nextBank)
    {
        Builder.Bytes[offset] = 0xF5;
        Builder.Bytes[offset + 1] = 0x3E;
        Builder.Bytes[offset + 2] = checked((byte)nextBank);
        Builder.Bytes[offset + 3] = 0xC3;
        Builder.AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(offset + 4, continuationLabel, ChecksTargetBank: false));
        Builder.Enter(continuationLabel);
    }

    // PUSH AF (the slot the helper writes the target into), PUSH AF, PUSH HL, LD HL,target, LD A,bank, JP helper: a
    // jump may carry a live value in A, HL or the flags (a value expression's result at its merge label), and the
    // transfer preserves them.
    private const int VeneerLength = 11;

    private void WriteVeneer(int offset, string label)
    {
        Builder.Bytes[offset] = 0xF5;
        Builder.Bytes[offset + 1] = 0xF5;
        Builder.Bytes[offset + 2] = 0xE5;
        Builder.Bytes[offset + 3] = 0x21;
        Builder.AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(offset + 4, label, ChecksTargetBank: false));
        Builder.Bytes[offset + 6] = 0x3E;
        bankFixups.Add((offset + 7, label));
        Builder.Bytes[offset + 8] = 0xC3;
        Builder.AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(offset + 9, farJumpLabel, ChecksTargetBank: false));
        Builder.Enter(farJumpLabel);
    }

    // A main-flow jump both CPUs have may go through its bank's far transfer; code declared to lie in one bank pays
    // for none, so its jump to another bank keeps the jump and its target in one.
    public override void EmitJump(byte opcode, string label) =>
        Builder.EmitAbsoluteJump(opcode, label, emitBankContinuationStubs && emitProgramMainJumpFixups && openOneBankSpans == 0);

    // The emissions one bank holds, from From up to To, the bank's number, where its code ends in the placed
    // program, whether a continuation stub follows it there, how many jumps cross its cut (total and backward),
    // and the unused padding bytes left after its stub and veneers. The veneers of its far jumps follow the stub.
    private readonly record struct BankRange(
        int From,
        int To,
        int Bank,
        int End,
        bool Stub,
        int CrossingJumps = 0,
        int CrossingBackwardJumps = 0,
        int PaddingBytes = 0);

    // Emissions a bank cut does not part, those after Lo up to Hi: a span declared in one bank or a jump or call
    // that cannot use the far transfer with its target (Hard), which a target in the fixed region does not need
    // when the jump goes back to it (Backward); and a loop that fits one bank (FitsOneBank), which a cut inside
    // would make pay a crossing on every pass, about 300 cycles on the Game Boy for a far transfer and a
    // continuation (Loop).
    private readonly record struct Together(int Lo, int Hi, bool Hard, bool Backward, bool Loop);

    // A jump of the program from Lo to Hi (either direction), whether it jumps backward (closes a loop), and whether
    // its span fits in a single bank's payload (so moving a cut before Lo keeps it direct instead of far).
    private readonly record struct JumpSpan(int Lo, int Hi, bool Backward, bool Avoidable);

    private (List<Together> Together, List<JumpSpan> Jumps) Spans(int payload)
    {
        var together = oneBankSpans.Select(span => new Together(span.From, span.To - 1, Hard: true, Backward: false, Loop: false)).ToList();
        var jumps = new List<JumpSpan>();
        void Pair(int item, string label, bool hard, bool jump)
        {
            var target = layout!.TargetOf(label);
            if (target < 0)
            {
                return;
            }

            var (lo, hi) = (Math.Min(item, target), Math.Max(item, target));
            var backward = target < item;
            var loop = jump && backward && FitsOneBank(lo, hi, payload);
            if (hard || loop)
            {
                together.Add(new Together(lo, hi, hard, backward, loop));
            }

            if (jump)
            {
                var avoidable = backward
                    ? loop
                    : layout.UnplacedStart(Math.Min(hi + 1, layout.Count)) - layout.UnplacedStart(lo) <= payload;
                jumps.Add(new JumpSpan(lo, hi, backward, avoidable));
            }
        }

        foreach (var fixup in Builder.AbsoluteFixups.Where(fixup => fixup.ChecksTargetBank))
        {
            Pair(fixup.EmitIndex, fixup.Label, hard: true, jump: false);
        }

        foreach (var fixup in Builder.RelativeFixups)
        {
            Pair(fixup.EmitIndex, fixup.Label, hard: true, jump: true);
        }

        foreach (var jump in Builder.Jumps)
        {
            Pair(jump.Item, jump.Label, hard: !jump.CanUseFarJump, jump: true);
        }

        return (together, jumps);
    }

    // Whether the emissions from lo to hi fit one bank's payload when they start it, in the forms their jumps take
    // there, each jump out of them through a veneer. No emission is under two thirds of its unplaced size.
    private bool FitsOneBank(int lo, int hi, int payload)
    {
        bool Inside(int target) => target >= lo && target <= hi;
        return layout!.UnplacedStart(hi + 1) - layout.UnplacedStart(lo) <= payload * 3 / 2
            && layout.Place(lo, hi + 1, 0, Inside) + (layout.FarTargets(lo, hi + 1, Inside).Distinct().Count() * VeneerLength) <= payload;
    }

    // How many spans in `spans` cross a cut before each emission (lo < cut && cut <= hi).
    private int[] Crossings(IEnumerable<(int Lo, int Hi)> spans)
    {
        var depth = new int[layout!.Count + 2];
        foreach (var (lo, hi) in spans)
        {
            depth[lo + 1]++;
            depth[hi + 1]--;
        }

        var crossings = new int[layout.Count + 1];
        for (var (item, open) = (0, 0); item < crossings.Length; item++)
        {
            crossings[item] = open += depth[item];
        }

        return crossings;
    }

    // Whether a cut before each emission would part emissions that go together.
    private bool[] Parts(List<Together> together, Func<Together, bool> applies) =>
        [.. Crossings(together.Where(applies).Select(span => (span.Lo, span.Hi))).Select(count => count > 0)];

    /// <summary>
    /// Places the program bank by bank, in order (#3895). Each bank takes the most emissions that fit it with their
    /// jumps in the forms that range gives them, its continuation stub and one veneer per target its far jumps
    /// reach: which jumps are far depends only on where the bank starts and ends, so each end is tried exactly and
    /// the banks before it never change. A cut that would part a loop is taken only when no other fits, and one
    /// that would part emissions that must share a bank only when none else does, which then fails the build
    /// (<see cref="ValidateControlFlow"/>). Within a bank's last bytes (#4807), the cut prefers a place spanned by
    /// the fewest backward jumps and, among those, the fewest single-bank jumps, keeping the fullest bank on ties.
    /// </summary>
    protected override void Place(Z80FamilyLayout placement)
    {
        layout = placement;
        if (fixedPayloadLimit is not { } limit || bankSize is not { } size)
        {
            base.Place(placement);
            return;
        }

        var end = stubsEnd ?? layout.Count;
        var (together, jumps) = Spans(size - BankContinuationStubLength);
        var allCrossings = Crossings(jumps.Select(jump => (jump.Lo, jump.Hi)));
        var backwardCrossings = Crossings(jumps.Where(jump => jump.Backward).Select(jump => (jump.Lo, jump.Hi)));
        var avoidableCrossings = Crossings(jumps.Where(jump => jump.Avoidable).Select(jump => (jump.Lo, jump.Hi)));
        var windowBytes = size / 4;
        var (from, position, bank) = (0, 0, 0);
        var hard = Parts(together, span => span.Hard && !span.Backward);
        if (fixedEnd is { } forced)
        {
            // The fixed region ends at the stub emitted in it, wherever its code puts that, and at the veneers of its
            // far jumps, which follow the stub.
            bool InFixedRegion(int target) => target < forced;
            var codeEnd = layout.Place(0, forced, 0, InFixedRegion);
            position = codeEnd + (layout.FarTargets(0, forced, InFixedRegion).Distinct().Count() * VeneerLength);
            if (position > limit)
            {
                throw FixedRegionFull(position - BankContinuationStubLength, limit - BankContinuationStubLength, layout.Map);
            }

            ranges.Add(new BankRange(0, forced, 0, codeEnd, Stub: false, allCrossings[forced], backwardCrossings[forced]));
            fixedPayloadLimit = limit = position;
            (from, bank) = (forced, firstSwitchableBank);
            hard = Parts(together, span => span.Hard && (!span.Backward || span.Lo >= forced));
        }

        while (true)
        {
            // The fixed region ends with a stub only where the program said it may end.
            // A bank holding only data has no fall-through and can use the whole window.
            var stub = (firstData is null || from < firstData) && (bank != 0 || cutFrom is not null);
            var room = (bank == 0 ? limit : position + size) - (stub ? BankContinuationStubLength : 0);
            var least = bank != 0 ? Math.Min(from + 1, end) : cutFrom ?? 0;
            var loopsFrom = bank != 0 ? from : cutFrom ?? int.MaxValue;
            var loops = Parts(together, span => span.Loop && span.Lo >= loopsFrom);
            // Count only backward jumps whose head starts in this bank (and fits one bank on bank 0, since a
            // multi-bank loop whose head stays in bank 0 jumps back directly without a far transfer or link error):
            // backward jumps to an earlier bank pay the same crossing either side of a cut in this bank.
            var bankBackwardCrossings = Crossings(
                jumps.Where(jump => jump.Backward && jump.Lo >= loopsFrom && (bank != 0 || jump.Avoidable))
                    .Select(jump => (jump.Lo, jump.Hi)));
            var (to, codeEnd) = (-1, 0);
            for (var level = stub || bank != 0 ? 0 : 2; level < 3 && to < 0; level++)
            {
                var rules = level;
                bool Excluded(int cut) => (rules < 2 && hard[cut]) || (rules < 1 && loops[cut]);
                (to, codeEnd) = LargestEnd(from, least, end, position, room, bank, Excluded);
                if (to >= 0 && to < end && stub && level < 2)
                {
                    (to, codeEnd) = BestEnd(
                        from,
                        least,
                        to,
                        codeEnd,
                        end,
                        position,
                        room,
                        bank,
                        windowBytes,
                        Excluded,
                        bankBackwardCrossings,
                        avoidableCrossings);
                }
            }

            if (to < 0)
            {
                throw bank == 0
                    ? FixedRegionFull(codeEnd, room, layout.Map)
                    : new InternalCompilerError(
                        $"Generated {TargetName} emission of {layout.Size(from)} bytes in {Builder.Unit} does not fit the {size}-byte banks and would be split across banks. Use larger banks.");
            }

            ranges.Add(new BankRange(
                from,
                to,
                bank,
                codeEnd,
                stub && to < end,
                to < end ? allCrossings[to] : 0,
                to < end ? backwardCrossings[to] : 0));
            if (to == end)
            {
                inlineDataStart = DataPad(bank) != 0 ? layout.Start(end) : null;
                return;
            }

            if (bank == 0)
            {
                var fixedItems = to;
                hard = Parts(together, span => span.Hard && (!span.Backward || span.Lo >= fixedItems));
            }

            (from, position, bank) = (to, bank == 0 ? limit : position + size, bank == 0 ? firstSwitchableBank : bank + 1);
        }
    }

    // One byte of padding before a small test bank's data, which starts a bank of its own, keeps the address just
    // past the last instruction, which a relative jump measures from, in the code's bank.
    private int DataPad(int bank) => inlineDataBankSize is not null && bank != 0 ? 1 : 0;

    // Places the bank from `from` up to `to`, leaving the layout placed for `to`, and returns how many bytes
    // code and veneers exceed `room` (<= 0 when it fits).
    private int TryPlace(int from, int to, int end, int position, int room, int bank, out int codeEnd)
    {
        var (last, stop) = (to == end, to == end ? layout!.Count : to);
        bool Direct(int target) => target >= from
            ? target < stop
            : BankOfOffset(layout!.Start(target)) is var targetBank && (targetBank == 0 || targetBank == bank);
        var veneers = layout!.FarTargets(from, to, Direct).Distinct().Count() * VeneerLength;
        var gap = last ? veneers + DataPad(bank) : 0;
        codeEnd = layout.Place(from, stop, position, Direct, end, gap);
        codeEnd = last ? layout.Start(end) - gap : codeEnd;
        return codeEnd + veneers - room;
    }

    // The largest end, from most down to least, that no rule excludes and whose code and veneers end by room, with
    // the layout placed for it and where its code ends; or -1 and where the least end's would. An end at the last
    // emission that cuts cuts nothing: the rest of the program follows the code and the veneers.
    private (int To, int CodeEnd) LargestEnd(int from, int least, int end, int position, int room, int bank, Func<int, bool> excluded)
    {
        var to = from;
        // Even when all the code fits bank 0, banked data begins in the switchable window.
        var last = bank == 0 ? firstData ?? end : end;
        for (var smallest = position; to < last && smallest + layout!.SmallestSize(to) <= room; to++)
        {
            smallest += layout.SmallestSize(to);
        }

        // The least end is tried even when it cannot fit, for its failure to say by how much.
        to = Math.Max(to, least);
        var codeEnd = position;
        while (to >= least)
        {
            if (to < end && excluded(to))
            {
                to--;
                continue;
            }

            var over = TryPlace(from, to, end, position, room, bank, out codeEnd);
            if (over <= 0)
            {
                return (to, codeEnd);
            }

            // An end that frees fewer bytes than those over, counting the veneers of the far jumps it leaves out,
            // cannot fit either.
            var freed = 0;
            do
            {
                to--;
                freed += to >= from ? layout!.Size(to) + (layout.IsFar(to) ? VeneerLength : 0) : 0;
            }
            while (freed < over && to > least);
        }

        return (-1, codeEnd);
    }

    // Among cuts within `windowBytes` before `maxTo` that `excluded` permits and that fit `room`, picks the largest
    // cut minimizing (backwardCrossings, avoidableCrossings) and leaves `layout` placed for the winner.
    private (int To, int CodeEnd) BestEnd(
        int from,
        int least,
        int maxTo,
        int maxCodeEnd,
        int end,
        int position,
        int room,
        int bank,
        int windowBytes,
        Func<int, bool> excluded,
        int[] backwardCrossings,
        int[] avoidableCrossings)
    {
        var bestTo = maxTo;
        var bestCodeEnd = maxCodeEnd;
        var lastPlaced = maxTo;
        var bestBackward = backwardCrossings[maxTo];
        var bestAvoidable = avoidableCrossings[maxTo];
        if (bestBackward == 0 && bestAvoidable == 0)
        {
            return (bestTo, bestCodeEnd);
        }

        var floor = layout!.UnplacedStart(maxTo) - windowBytes;
        for (var cut = maxTo - 1; cut >= least && layout.UnplacedStart(cut) >= floor; cut--)
        {
            if (excluded(cut))
            {
                continue;
            }

            var backward = backwardCrossings[cut];
            var avoidable = avoidableCrossings[cut];
            if (backward > bestBackward || (backward == bestBackward && avoidable >= bestAvoidable))
            {
                continue;
            }

            lastPlaced = cut;
            if (TryPlace(from, cut, end, position, room, bank, out var cutCodeEnd) <= 0)
            {
                bestTo = cut;
                bestCodeEnd = cutCodeEnd;
                bestBackward = backward;
                bestAvoidable = avoidable;
                if (bestBackward == 0 && bestAvoidable == 0)
                {
                    break;
                }
            }
        }

        if (lastPlaced != bestTo)
        {
            TryPlace(from, bestTo, end, position, room, bank, out bestCodeEnd);
        }

        return (bestTo, bestCodeEnd);
    }

    public override IReadOnlyList<BuildReportBankCut> BankCuts()
    {
        if (layout is null || ranges.Count == 0)
        {
            return [];
        }

        var end = stubsEnd ?? layout.Count;
        var segments = Builder.CodeSegments();
        var cuts = new List<BuildReportBankCut>();
        foreach (var range in ranges)
        {
            if (range.To >= end || (!range.Stub && range.To != fixedEnd))
            {
                continue;
            }

            var cutOffset = range.Stub ? range.End : range.End - BankContinuationStubLength;
            var beforeOffset = Math.Max(0, cutOffset - 1);
            var afterOffset = layout.Start(range.To);
            var toBank = range.Bank == 0 ? firstSwitchableBank : range.Bank + 1;
            cuts.Add(new BuildReportBankCut(
                range.Bank,
                toBank,
                checked((ushort)AddressOfOffset(cutOffset)),
                segments.FunctionAtCut(beforeOffset, afterOffset),
                range.CrossingJumps,
                range.CrossingBackwardJumps,
                range.PaddingBytes));
        }

        return cuts;
    }

    protected override void Placed(Z80FamilyLayout placement)
    {
        for (var index = 0; index < bankFixups.Count; index++)
        {
            bankFixups[index] = (placement.Map(bankFixups[index].Offset), bankFixups[index].Label);
        }

        var sites = farCallSites.ToList();
        farCallSites.Clear();
        foreach (var (targetOffset, (bankOffset, label)) in sites)
        {
            farCallSites[placement.Map(targetOffset)] = (placement.Map(bankOffset), label);
        }

        for (var index = 0; index < ranges.Count; index++)
        {
            var range = ranges[index];
            var at = range.End;
            if (range.Stub)
            {
                WriteContinuationStub(at, range.Bank == 0 ? firstSwitchableBank : range.Bank + 1);
                at += BankContinuationStubLength;
            }

            var veneers = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (offset, label) in placement.FarJumps(range.From, range.To))
            {
                if (!veneers.TryGetValue(label, out var veneer))
                {
                    veneers[label] = veneer = at;
                    WriteVeneer(veneer, label);
                    at += VeneerLength;
                }

                Builder.WriteAddress(offset + 1, AddressOfOffset(veneer));
            }

            if (range.To < (stubsEnd ?? placement.Count))
            {
                ranges[index] = range with { PaddingBytes = Math.Max(0, placement.Start(range.To) - at) };
            }

            // The room that ends a bank before, inside or right after the banked routines, with its stub and
            // veneers, is not the routine's emitted before it.
            if (bankedRoutines is var (first, past) && past > first && range.To >= first && range.To <= past)
            {
                Builder.AttributeRangeToRuntime(range.End, placement.Start(range.To));
            }
        }
    }

    public override void ResolveFixups()
    {
        RequireSpansInOneBank();
        ResolveBankedGroups();
        foreach (var fixup in bankFixups)
        {
            Builder.Bytes[fixup.Offset] = (byte)BankOf(fixup.Label);
        }
    }

    private byte InvertConditionalJump(byte opcode) => opcode switch
    {
        0xC2 => 0xCA, // JP NZ -> JP Z
        0xCA => 0xC2, // JP Z -> JP NZ
        0xD2 => 0xDA, // JP NC -> JP C
        0xDA => 0xD2, // JP C -> JP NC
        _ => throw new InternalCompilerError($"Unsupported {TargetName} conditional jump opcode 0x{opcode:X2} for a jump into the banked routines."),
    };

    public override void ValidateControlFlow(Z80FamilyControlFlowSource source, string targetLabel)
    {
        if (!Builder.Labels.TryGetValue(targetLabel, out var targetOffset))
        {
            return;
        }

        // The fixed region is always visible, but code in it runs with whichever bank the flow
        // came from mapped, so a jump from it into a switchable bank is checked like any other.
        var sourceBank = BankOfOffset(source.Offset);
        var targetBank = BankOfOffset(targetOffset);
        if (sourceBank != targetBank && targetBank != 0)
        {
            var target = layout!.ItemAt(targetOffset);
            throw Crossing(sourceBank, targetBank, targetLabel, source.Unit, Math.Min(source.EmitIndex, target), Math.Max(source.EmitIndex, target));
        }
    }

    // The failure of emissions two banks hold that must lie in one, those from lo to hi, and why the placement could
    // not keep them there. Emissions of the fixed region move into the first switchable bank by ending the fixed
    // region before them, which only those after the program start can do.
    private Z80FamilyCrossBankControlFlowException Crossing(int sourceBank, int targetBank, string targetLabel, string unit, int lo, int hi)
    {
        var payload = bankSize!.Value - BankContinuationStubLength;
        var span = layout!.Bytes(lo, hi);
        return new Z80FamilyCrossBankControlFlowException(
            TargetName,
            sourceBank,
            targetBank,
            targetLabel,
            unit,
            span > payload ? $"its {span}-byte span is larger than the {payload}-byte bank payload"
                : BankOfOffset(layout.Start(lo)) == 0 && !(lo >= cutFrom) ? "it lies in the fixed region before the program start, which never moves into a switchable bank"
                : "it shares a bank with spans that do not fit one together");
    }

    public override int AddressOfOffset(int offset)
    {
        if (fixedPayloadLimit is null || bankSize is null || offset < fixedPayloadLimit.Value)
        {
            return baseAddress + offset;
        }

        if (inlineDataStart is { } dataStart && offset >= dataStart)
        {
            return windowAddress + ((offset - dataStart) % inlineDataBankSize!.Value);
        }

        var bankedOffset = offset - fixedPayloadLimit.Value;
        return windowAddress + (bankedOffset % bankSize.Value);
    }

    private int BankOf(string label) => BankOfOffset(Builder.LabelOffset(label));

    private int BankOfOffset(int offset)
    {
        if (fixedPayloadLimit is null || bankSize is null || offset < fixedPayloadLimit.Value)
        {
            return 0;
        }

        if (inlineDataStart is { } dataStart && offset >= dataStart)
        {
            return BankOfOffset(dataStart - 1) + 1 + ((offset - dataStart) / inlineDataBankSize!.Value);
        }

        return firstSwitchableBank + ((offset - fixedPayloadLimit.Value) / bankSize.Value);
    }
}

internal sealed class Z80FamilyCrossBankControlFlowException(
    string targetName,
    int sourceBank,
    int targetBank,
    string targetLabel,
    string unit,
    string reason)
    : CompilerDiagnosticException(RetroSharp.Core.Diagnostics.At(
        SourceSpan.Program,
        DiagnosticCodes.TargetLinkError,
        $"Direct {targetName} control flow in {unit} from {(sourceBank == 0 ? "the fixed bank" : $"switchable program bank {sourceBank}")} to bank {targetBank} for label '{targetLabel}' is not supported: {reason}" +
        (sourceBank == 0 ? "; select the target's bank before the jump." : "; route it through a fixed-bank helper.")))
;
