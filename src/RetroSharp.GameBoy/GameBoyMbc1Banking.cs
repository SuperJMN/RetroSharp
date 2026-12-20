using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

namespace RetroSharp.GameBoy;

// MBC1 program banking: the fixed bank 0 starts at $0150 after the header, every switchable bank
// appears at $4000, and writing a bank number to $2000 selects it. ActualVisibleBank shadows the
// write so code can restore the visible bank, and ProgramCurrentBank records the bank the program
// flow runs in. Runtime routines that need not stay in bank 0 go to switchable banks, one bank per
// named group (the banked routines), which the rest of the program enters through the far-call helper.
internal sealed class GameBoyMbc1Banking()
    : Z80FamilyWindowedBankingModel(
        "Game Boy",
        FixedBaseAddress,
        WindowAddress,
        ContinuationLabel,
        FarJumpLabel,
        firstSwitchableBank: 1)
{
    /// <summary>The routine groups bank 0 holds, each from one offset of the emitted program up to another, which an overflow of it names.</summary>
    internal List<(string Name, int Start, int End)> FixedBankRoutines { get; } = [];

    internal const ushort RomBankSelectAddress = 0x2000;
    internal const int FixedBaseAddress = 0x0150;
    internal const int WindowAddress = 0x4000;
    internal const string ContinuationLabel = "program_bank_continue";
    internal const string FarJumpLabel = "program_bank_jump";
    internal const string FarCallHelperLabel = "program_bank_call";
    private const string FarReturnLabel = "program_bank_return";

    protected override string? FarCallLabel => FarCallHelperLabel;

    /// <summary>Selects the ROM bank in A for the $4000 window, for code and data alike. Preserves A.</summary>
    internal static void EmitSelectBankFromA(Z80FamilyBuilder builder)
    {
        if (builder.Banking is Z80FamilyWindowedBankingModel { EmitsBankedRoutines: true })
        {
            throw new InternalCompilerError(
                "A Game Boy banked routine selects a ROM bank, which would map another bank over itself; read banked data through a bank 0 helper.");
        }

        builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.StoreA(RomBankSelectAddress);
    }

    protected override void EmitSelectBankFromA() => EmitSelectBankFromA(Builder);

    protected override void EmitRecordFlowBankFromA() => Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);

    protected override void EmitLoadFlowBankToA() => Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);

    /// <summary>
    /// The far-call helper and the routine its callee returns into. Entry: the stack holds the address of the three
    /// bytes after the CALL, which hold the target's address and bank. It pushes the address past those bytes, the
    /// visible and flow banks, the return routine and the target, makes the target's bank both the visible and the
    /// flow bank, so that a bank 0 helper the callee calls restores it by either record, and returns into the target.
    /// The return routine restores both banks and returns to the caller. Both use only loads, pushes and pops, which
    /// change no flag, and keep A and HL in high RAM meanwhile, so every register and flag crosses both ways; nothing
    /// they keep there outlives them, so a banked routine's own far calls through bank 0 nest.
    /// </summary>
    public void EmitFarCallHelper()
    {
        Builder.Label(FarCallHelperLabel);
        EmitKeepAAndHl();
        Builder.PopHl();                                               // the address of the target's address and bank
        Builder.LoadAFromHlIncrement();
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetLow);
        Builder.LoadAFromHlIncrement();
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetHigh);
        Builder.LoadAFromHlIncrement();
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetBank);
        Builder.PushHl();                                              // the caller's return address
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        Builder.LoadHFromA();
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        Builder.LoadLFromA();
        Builder.PushHl();                                              // H = the flow bank, L = the visible bank
        Builder.LoadHl(FarReturnLabel);
        Builder.PushHl();
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetLow);
        Builder.LoadLFromA();
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetHigh);
        Builder.LoadHFromA();
        Builder.PushHl();                                              // the target, which the RET below enters
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallTargetBank);
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
        EmitRestoreAAndHl();
        Builder.Emit(0xC9);                                            // RET into the target

        Builder.Label(FarReturnLabel);
        EmitKeepAAndHl();
        Builder.PopHl();                                               // H = the flow bank, L = the visible bank
        Builder.LoadAFromH();
        EmitRecordFlowBankFromA();
        Builder.LoadAFromL();
        EmitSelectBankFromA();
        EmitRestoreAAndHl();
        Builder.Emit(0xC9);                                            // RET to the caller
    }

    private void EmitKeepAAndHl()
    {
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallA);
        Builder.LoadAFromL();
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallL);
        Builder.LoadAFromH();
        Builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.FarCallH);
    }

    private void EmitRestoreAAndHl()
    {
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallL);
        Builder.LoadLFromA();
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallH);
        Builder.LoadHFromA();
        Builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.FarCallA);
    }

    protected override CapacityExceededException FixedRegionFull(int usedBytes, int capacityBytes, Func<int, int> placedOffset) =>
        GameBoyCapacityReportProjection.FixedBankHelpersExceeded(
            usedBytes,
            capacityBytes,
            [.. FixedBankRoutines.Select(routines => new GameBoyFixedBankRoutines(routines.Name, placedOffset(routines.End) - placedOffset(routines.Start)))]);
}
