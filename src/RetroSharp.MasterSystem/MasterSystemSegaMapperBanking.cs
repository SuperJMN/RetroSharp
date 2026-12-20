namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using Layout = MasterSystemRuntimeMemoryLayout;

// Sega mapper program banking: slots 0 and 1 keep banks 0 and 1 as the fixed region ($0000-$7FEF,
// the TMR SEGA header after it), and every switchable bank from 2 appears in slot 2 at $8000. Data
// banks come first; the program's code continues from firstCodeBank. Writing a bank number to
// $FFFF selects it; the RAM mirror at $DFFF reads it back, and ProgramBank.Current records the bank
// the program flow runs in.
internal sealed class MasterSystemSegaMapperBanking(int firstCodeBank, string targetName)
    : Z80FamilyWindowedBankingModel(
        targetName,
        BaseAddress,
        WindowAddress,
        ContinuationLabel,
        FarJumpLabel,
        firstSwitchableBank: firstCodeBank)
{
    internal const int BaseAddress = 0x0000;
    internal const int WindowAddress = 0x8000;
    internal const int FirstSwitchableBank = 2;
    internal const ushort ControlRegister = 0xFFFC;
    internal const ushort Slot0Register = 0xFFFD;
    internal const ushort Slot1Register = 0xFFFE;
    internal const ushort Slot2Register = 0xFFFF;
    internal const string ContinuationLabel = "program_bank_continue";
    internal const string FarJumpLabel = "program_bank_jump";

    /// <summary>The switchable bank the program's code starts in.</summary>
    internal int FirstCodeBank { get; } = firstCodeBank;

    /// <summary>
    /// Maps banks 0 and 1 and the first code bank into the three slots with cartridge RAM off.
    /// </summary>
    internal void EmitInitialization()
    {
        Builder.XorA();
        Builder.StoreA(ControlRegister);
        Builder.StoreA(Slot0Register);
        Builder.LoadAImmediate(1);
        Builder.StoreA(Slot1Register);
        Builder.LoadAImmediate(FirstCodeBank);
        Builder.StoreA(Slot2Register);
    }

    /// <summary>
    /// Records the first code bank as the program flow's bank and maps it into slot 2 again, once
    /// RAM is cleared. Boot code before it may have restored the flow bank while RAM still recorded
    /// bank 0 (a startup world activation does), so this is the last bank effect before the boot
    /// jumps to the program start, which may lie in that bank.
    /// </summary>
    internal void EmitSelectInitialFlowBank()
    {
        Builder.LoadAImmediate(FirstCodeBank);
        EmitRecordFlowBankFromA();
        EmitSelectBankFromA();
    }

    protected override void EmitSelectBankFromA() => Builder.StoreA(Slot2Register);

    protected override void EmitRecordFlowBankFromA() => Builder.StoreA(Layout.ProgramBank.Current);

    protected override void EmitLoadFlowBankToA() => Builder.LoadA(Layout.ProgramBank.Current);

    protected override CapacityExceededException FixedRegionFull(int usedBytes, int capacityBytes, Func<int, int> placedOffset) =>
        MasterSystemCapacityReportProjection.FixedBankExceeded(TargetName, usedBytes, capacityBytes);
}
