using RetroSharp.Core;

namespace RetroSharp.Z80Family;

/// <summary>
/// Where a target places emitted code in its address space and how control flow crosses its banks
/// (ADR 0004). A builder owns exactly one model; the model reaches the builder's bytes, labels, and
/// fixups through <see cref="Builder"/>.
/// </summary>
internal abstract class Z80FamilyBankingModel
{
    private Z80FamilyBuilder? builder;
    private bool placed;

    protected Z80FamilyBuilder Builder =>
        builder ?? throw new InternalCompilerError("The banking model is not attached to a builder.");

    internal void Attach(Z80FamilyBuilder target)
    {
        if (builder is not null)
        {
            throw new InternalCompilerError("A banking model serves one builder.");
        }

        builder = target;
    }

    /// <summary>
    /// Places the emitted program, once: decides the form of each jump and, in a model with banks, where each bank
    /// ends, and writes the placed bytes into the builder.
    /// </summary>
    internal void Place()
    {
        if (placed)
        {
            return;
        }

        placed = true;
        var layout = new Z80FamilyLayout(Builder);
        Place(layout);
        layout.Materialize();
        Placed(layout);
    }

    /// <summary>Places every emission; without banks, one after another from the first.</summary>
    protected virtual void Place(Z80FamilyLayout layout) => layout.Place(0, layout.Count, 0, _ => true);

    /// <summary>Runs once the builder holds the placed program, for what the model itself keeps or writes in it.</summary>
    protected virtual void Placed(Z80FamilyLayout layout)
    {
    }

    /// <summary>Emits a JP or CALL to a label; a banking model may take it across banks.</summary>
    public virtual void EmitJump(byte opcode, string label) => Builder.EmitAbsoluteJump(opcode, label, canUseFarJump: false);

    /// <summary>
    /// Emits code that costs what its instructions cost wherever the placement puts it, such as code bounded to a
    /// vertical blank: it lies in one bank, so no bank continuation runs inside it, and its jumps never go through
    /// a far transfer. <paramref name="what"/> names it in a diagnostic. Without banks all code is such code.
    /// </summary>
    public virtual void EmitInOneBank(string what, Action emit) => emit();

    /// <summary>
    /// Whether the code emitted here may continue in another bank, through a continuation its cycle count does not
    /// show: never without banks.
    /// </summary>
    public virtual bool MayContinueInAnotherBank => false;

    public virtual bool MaySwitchOnCall => false;

    /// <summary>
    /// Emits a runtime routine that need not stay visible to all its callers: one that starts at a label, never falls
    /// into or out of the code around it, maps no bank and runs on an event, not every frame nor inside a bounded
    /// vertical blank. Here it is emitted in place; a banking model with a far-call helper keeps it in its
    /// <paramref name="group"/> for <see cref="Z80FamilyWindowedBankingModel.EmitBankedRoutines"/>.
    /// </summary>
    public virtual void EmitBankedRoutine(Action emit, string? group = null) => emit();

    /// <summary>
    /// Emits a call to a routine emitted through <see cref="EmitBankedRoutine"/>, from outside those routines: a
    /// plain CALL where the routine is always visible. Every register and flag reaches the routine and comes back
    /// as with a plain call.
    /// </summary>
    public virtual void EmitBankedCall(string label) => Builder.JumpAbsolute(0xCD, label);

    /// <summary>
    /// Leaves the current routine through a routine <see cref="EmitBankedCall"/> reaches, with the JP cc
    /// <paramref name="opcode"/>: that jump where the routine is always visible.
    /// </summary>
    public virtual void EmitBankedJump(byte opcode, string label) => Builder.JumpAbsolute(opcode, label);

    /// <summary>
    /// Emits the call of a body the program emits once after its main program (a function with one shared body):
    /// a plain CALL where the body is always visible. The call may change every register.
    /// </summary>
    public virtual void EmitSubroutineCall(string label) => Builder.JumpAbsolute(0xCD, label);

    /// <summary>LD A with the bank a label lives in; without banks every label is in bank 0.</summary>
    public virtual void LoadAImmediateBankOf(string label) => Builder.Emit(0x3E, 0x00);

    /// <summary>Resolves bank-dependent fixups before label addresses are written.</summary>
    public virtual void ResolveFixups()
    {
    }

    /// <summary>Rejects control flow the placement cannot reach.</summary>
    public virtual void ValidateControlFlow(Z80FamilyControlFlowSource source, string targetLabel)
    {
    }

    /// <summary>The CPU address of a byte offset in the emitted program.</summary>
    public abstract int AddressOfOffset(int offset);

    /// <summary>The code-bank cuts placed by this model, for the build report (#4807); empty without banks.</summary>
    public virtual IReadOnlyList<RetroSharp.Sdk.CompilerModel.BuildReportBankCut> BankCuts() => [];
}
