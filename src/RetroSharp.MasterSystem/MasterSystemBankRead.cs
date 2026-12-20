namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

/// <summary>
/// Target-owned hardware work for <c>bank_read(string table, u16 offset) -&gt; u8</c> on the Master System and Game Gear
/// (#3346, #4821): reads one byte at a 16-bit offset from a named read-only ROM data table, mapping its Sega mapper
/// slot 2 bank (<c>$8000..$BFFF</c>) when banked and restoring <c>ProgramBank.Current</c> on return.
/// </summary>
internal static class MasterSystemBankRead
{
    internal const int BankSize = MasterSystemRomBuilder.BankSize;
    internal const string ReadByteLabel = "bank_read_byte";
    internal const string ReadPagedLabel = "bank_read_paged";

    // Derived chunk labels use ':' so they can never collide with generated_rom_table_<identifier> table labels.
    internal static string ChunkLabel(string baseLabel, int chunkIndex) => $"bank_read:chunk:{baseLabel}:{chunkIndex}";

    internal static int ChunkCount(int length) => (length + BankSize - 1) / BankSize;

    internal static IEnumerable<MasterSystemDataBlob> DataBlobs(BankReadWork work)
    {
        foreach (var table in work.ReferencedBankedTables)
        {
            var data = table.Data;
            if (data.Length <= BankSize)
            {
                yield return MasterSystemDataBlob.Of(table.Label, data);
                continue;
            }

            var chunks = ChunkCount(data.Length);
            for (var chunk = 0; chunk < chunks; chunk++)
            {
                var offset = chunk * BankSize;
                var length = Math.Min(BankSize, data.Length - offset);
                var chunkBytes = new byte[length];
                Array.Copy(data, offset, chunkBytes, 0, length);
                yield return MasterSystemDataBlob.Of(ChunkLabel(table.Label, chunk), chunkBytes) with { BankAligned = true };
            }
        }
    }

    internal static bool NeedsReadByteHelper(BankReadWork work, MasterSystemDataPlacement data) =>
        work.BankedByteReads.Any(table =>
            data.BankOf(table.Data.Length > BankSize ? ChunkLabel(table.Label, 0) : table.Label) is not null);

    internal static bool NeedsReadPagedHelper(BankReadWork work) =>
        work.BankedByteReads.Any(table => table.Data.Length > BankSize);

    internal static void EmitCall(
        SmsBuilder builder,
        Z80FamilyLanguageCompiler core,
        Z80FamilyLanguageProgram program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        BankReadWork work,
        MasterSystemDataPlacement data,
        FunctionSyntax function,
        FunctionCall call)
    {
        if (!work.IsUsed)
        {
            throw new InternalCompilerError("A Master System bank_read call was not found before emission.");
        }

        var (table, offset) = BankReadWork.ResolveCall(
            function, call, program.TargetIntrinsics, resourceDeclarations, program.GeneratedRomTables);
        core.EmitWordOperandToDe(offset);
        if (table.IsBanked && table.Data.Length > BankSize)
        {
            var firstBank = data.BankOf(ChunkLabel(table.Label, 0))
                ?? throw new InternalCompilerError(
                    $"Master System multi-bank table '{table.FunctionName}' has no banked placement.");
            builder.LoadAImmediate(firstBank);
            builder.JumpAbsolute(0xCD, ReadPagedLabel); // CALL bank_read_paged
            return;
        }

        if (table.IsBanked && data.BankOf(table.Label) is { } bank)
        {
            builder.LoadHl(table.Label);
            builder.Emit(0x19); // ADD HL,DE
            builder.LoadAImmediate(bank);
            builder.JumpAbsolute(0xCD, ReadByteLabel); // CALL bank_read_byte
            return;
        }

        builder.LoadHl(table.Label);
        builder.Emit(0x19); // ADD HL,DE
        builder.LoadAFromHl();
    }

    internal static void EmitRoutines(SmsBuilder builder, BankReadWork work, MasterSystemDataPlacement data)
    {
        if (!NeedsReadByteHelper(work, data))
        {
            return;
        }

        if (NeedsReadPagedHelper(work))
        {
            // Fixed-region helper: A = first consecutive bank, DE = u16 offset.
            // Computes target bank = firstBank + (offset >> 14) and HL = $8000 | (offset & $3FFF), then falls
            // through to bank_read_byte.
            builder.Label(ReadPagedLabel);
            builder.LoadHl(MasterSystemSegaMapperBanking.WindowAddress);
            EmitWindowAddress(builder);
        }

        // Fixed-region helper: A = target bank, HL = address in $8000..$BFFF; output A = byte.
        // Maps target bank into slot 2, reads (HL), restores ProgramBank.Current via the canonical helper, and returns.
        builder.Label(ReadByteLabel);
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
        builder.LoadAFromHl();
        builder.LoadBFromA();
        MasterSystemDataPlacement.EmitRestoreFlowBank(builder);
        builder.Emit(0x78); // LD A,B
        builder.Emit(0xC9); // RET
    }

    // A = first bank, HL = table base and DE = byte offset. Return A = selected bank,
    // HL = address within slot 2. Multi-bank tables always begin at the window boundary.
    internal static void EmitWindowAddress(SmsBuilder builder)
    {
        builder.LoadBFromA();
        builder.LoadAFromD();
        builder.Emit(0x07, 0x07); // RLCA twice: the offset's top two bits select a chunk
        builder.AndImmediate(3);
        builder.AddAFromB();
        builder.Emit(0xCB, 0xB2, 0xCB, 0xBA); // RES 6,D / RES 7,D
        builder.AddHlDe();
    }

    internal static void EmitInlineIfUnbanked(SmsBuilder builder, BankReadWork work, MasterSystemDataPlacement data)
    {
        foreach (var blob in DataBlobs(work))
        {
            data.EmitIfFixed(builder, blob);
        }
    }
}
