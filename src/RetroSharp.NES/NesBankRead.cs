namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;

/// <summary>
/// Target-owned hardware work for <c>bank_read(string table, u16 offset) -&gt; u8</c> on the NES (#3346, #4821):
/// reads one byte at a 16-bit offset from a named read-only ROM data table, switching MMC3 R6 (<c>$8000..$9FFF</c>)
/// when the table is placed in switchable R6 banks and restoring <c>Mmc3R6Shadow</c> on return.
/// </summary>
internal static class NesBankRead
{
    internal const int BankSize = 8 * 1024;
    internal const string ReadByteLabel = "nes_bank_read_byte";

    private static byte PtrLow => NesRuntimeMemoryLayout.Runtime.IndexScratch;
    private static byte PtrHigh => NesRuntimeMemoryLayout.Runtime.ExpressionScratch;

    // Derived labels use ':' so they can never collide with generated_rom_table_<identifier> table labels.
    internal static string BankTableLabel(string baseLabel) => $"bank_read:r6_banks:{baseLabel}";

    internal static string PagedEntryLabel(string baseLabel) => $"bank_read:r6_read:{baseLabel}";

    internal static bool NeedsMmc3Helper(BankReadWork work, NesRomLayoutPlan plan) =>
        plan.IsMmc3
        && work.ReferencedBankedTables.Any(table =>
            plan.MultiBankReadPlacements.ContainsKey(table.Label)
            || plan.RomDataAllocator.TryGetPlacement(table.Label, out _, out _));

    internal static void EmitCall(
        PrgBuilder builder,
        NesVideoProgram program,
        NesRomDataAllocator? romDataAllocator,
        IReadOnlyDictionary<string, NesR6PagedPlacement>? multiBankReadPlacements,
        bool isMmc3,
        Action<ExpressionSyntax, byte, string> emitWordToZeroPage,
        FunctionSyntax function,
        FunctionCall call)
    {
        if (!program.BankReadWork.IsUsed)
        {
            throw new InternalCompilerError("A NES bank_read call was not found before emission.");
        }

        var (table, offset) = BankReadWork.ResolveCall(
            function, call, program.TargetIntrinsics, program.ResourceDeclarations, program.GeneratedRomTables);
        emitWordToZeroPage(offset, PtrLow, "u16");

        if (isMmc3 && multiBankReadPlacements is not null && multiBankReadPlacements.ContainsKey(table.Label))
        {
            builder.CallSubroutine(PagedEntryLabel(table.Label));
            return;
        }

        if (isMmc3 && romDataAllocator is not null && romDataAllocator.TryGetPlacement(table.Label, out var bank, out var address))
        {
            builder.ClearCarry();
            builder.LoadAZeroPage(PtrLow);
            builder.AddImmediate((byte)(address & 0xFF));
            builder.StoreAZeroPage(PtrLow);
            builder.LoadAZeroPage(PtrHigh);
            builder.AddImmediate((byte)(address >> 8));
            builder.StoreAZeroPage(PtrHigh);
            builder.LoadAImmediate(checked((byte)bank));
            builder.CallSubroutine(ReadByteLabel);
            return;
        }

        builder.ClearCarry();
        builder.LoadAImmediateLabelLowByte(table.Label);
        builder.AddZeroPage(PtrLow);
        builder.StoreAZeroPage(PtrLow);
        builder.LoadAImmediateLabelHighByte(table.Label);
        builder.AddZeroPage(PtrHigh);
        builder.StoreAZeroPage(PtrHigh);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(PtrLow);
    }

    internal static void EmitFixedRoutines(PrgBuilder builder, BankReadWork work, NesRomLayoutPlan plan)
    {
        if (!NeedsMmc3Helper(work, plan))
        {
            return;
        }

        // Fixed-PRG helper ($C000..$FFFF): input A = target R6 bank, ($E8/$E9) = address in $8000..$9FFF.
        // Saves Mmc3R6Shadow on the CPU stack, maps the target R6 bank, reads ($E8),Y, restores the caller's
        // R6 bank so callers in fixed PRG and in switchable R6 code banks resume safely, and returns byte in A.
        builder.Label(ReadByteLabel);
        builder.TransferAToX();
        builder.LoadAAbsolute(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
        builder.PushA();
        builder.TransferXToA();
        builder.CallSubroutine(NesFixedRuntimeEmitter.Mmc3SelectR6Label);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(PtrLow);
        builder.TransferAToX();
        builder.PullA();
        builder.CallSubroutine(NesFixedRuntimeEmitter.Mmc3SelectR6Label);
        builder.TransferXToA();
        builder.Return();

        foreach (var (label, placement) in plan.MultiBankReadPlacements.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var bankTable = BankTableLabel(label);
            builder.Label(bankTable);
            builder.Emit(placement.Segments.Select(segment => checked((byte)segment.PhysicalBank)).ToArray());

            // Multi-bank fixed-PRG entry: ($E8/$E9) = 16-bit offset. Extracts chunk = PtrHigh >> 5 (0..7),
            // masks PtrHigh to $80..$9F, loads the chunk's physical R6 bank, and tail-jumps to nes_bank_read_byte.
            builder.Label(PagedEntryLabel(label));
            builder.LoadAZeroPage(PtrHigh);
            for (var shift = 0; shift < 5; shift++)
            {
                builder.ShiftRightA();
            }

            builder.TransferAToX();
            builder.LoadAZeroPage(PtrHigh);
            builder.AndImmediate(0x1F);
            builder.OrImmediate(0x80);
            builder.StoreAZeroPage(PtrHigh);
            builder.LdaAbsoluteX(bankTable);
            builder.JumpAbsolute(ReadByteLabel);
        }
    }
}
