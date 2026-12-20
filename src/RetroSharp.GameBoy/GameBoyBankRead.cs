namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Z80Family;

/// <summary>
/// Target-owned hardware work for <c>bank_read(string table, u16 offset) -&gt; u8</c> on the Game Boy (#3346, #4821):
/// reads one byte at a 16-bit offset from a named read-only ROM data table, switching MBC1 banks when the table is
/// placed in a switchable bank and restoring the caller's visible/flow bank on return.
/// </summary>
internal static class GameBoyBankRead
{
    internal const int BankSize = 16 * 1024;
    internal const string ReadByteLabel = "bank_read_byte";

    // Derived labels use ':' so they can never collide with generated_rom_table_<identifier> table labels.
    internal static string ChunkLabel(string baseLabel, int chunkIndex) => $"bank_read:chunk:{baseLabel}:{chunkIndex}";

    internal static string DescriptorTableLabel(string baseLabel) => $"bank_read:chunks:{baseLabel}";

    internal static int ChunkCount(int length) => (length + BankSize - 1) / BankSize;

    internal static bool NeedsReadByteHelper(BankReadWork work, GameBoyRomLayout layout) =>
        work.IsUsed
        && layout.UsesBankedReadOnlyData
        && work.ReferencedTables.Any(table =>
            table.IsBanked && table.Data.Length > BankSize
                ? layout.TryReadOnlyDataPlacement(ChunkLabel(table.Label, 0), out _)
                : layout.TryReadOnlyDataPlacement(table.Label, out _));

    internal static bool NeedsReadPagedHelper(BankReadWork work) =>
        work.HasMultiBankTable(BankSize);

    internal static void EmitCall(
        GbBuilder builder,
        Z80FamilyLanguageCompiler core,
        GameBoyVideoProgram program,
        GameBoyRomLayout romLayout,
        FunctionSyntax function,
        FunctionCall call,
        bool upload = false)
    {
        if (!program.BankReadWork.IsUsed)
        {
            throw new InternalCompilerError("A Game Boy bank_read call was not found before emission.");
        }

        var (table, offset) = BankReadWork.ResolveCall(
            function, call, program.TargetIntrinsics, program.ResourceDeclarations, program.GeneratedRomTables);
        core.EmitWordOperandToDe(offset);
        string? done = null;
        if (upload)
        {
            // Complete, aligned rows only. A row outside the table must not index the bank directory.
            done = builder.CreateLabel("tile_upload_done");
            builder.LoadAFromE();
            builder.AndImmediate(7);
            builder.JumpRelative(0x20, done);
            var limit = table.Data.Length & ~7;
            if (limit <= ushort.MaxValue)
            {
                builder.LoadAFromE();
                builder.SubtractAImmediate((byte)limit);
                builder.LoadAFromD();
                builder.Emit(0xDE, (byte)(limit >> 8)); // SBC A,high
                builder.JumpRelative(0x30, done); // JR NC: offset >= limit
            }
        }

        if (table.IsBanked && table.Data.Length > BankSize)
        {
            if (!romLayout.UsesBankedReadOnlyData)
            {
                throw new InternalCompilerError(
                    $"Game Boy multi-bank table '{table.FunctionName}' requires banked read-only data layout.");
            }

            builder.LoadHl(DescriptorTableLabel(table.Label));
            builder.JumpAbsolute(0xCD, ResolvePage);
            builder.JumpAbsolute(0xCD, upload ? GameBoyTileUploads.Banked : ReadByteLabel);
        }
        else if (romLayout.TryReadOnlyDataPlacement(table.Label, out var placement))
        {
            builder.LoadHl(placement.Address);
            builder.Emit(0x19); // ADD HL,DE
            builder.LoadAImmediate(placement.Bank);
            builder.JumpAbsolute(0xCD, upload ? GameBoyTileUploads.Banked : ReadByteLabel);
        }
        else
        {
            builder.LoadHl(table.Label);
            builder.Emit(0x19); // ADD HL,DE
            if (upload)
            {
                builder.JumpAbsolute(0xCD, GameBoyTileUploads.Enqueue);
            }
            else
            {
                builder.LoadAFromHl();
            }
        }

        if (done is not null) builder.Label(done);
    }

    private const string ResolvePage = "bank_read_page_address";

    internal static void EmitRoutines(GbBuilder builder, BankReadWork work, GameBoyRomLayout romLayout)
    {
        if (!NeedsReadByteHelper(work, romLayout))
        {
            return;
        }

        if (NeedsReadPagedHelper(work))
        {
            foreach (var table in work.ReferencedBankedTables.Where(table => table.Data.Length > BankSize))
            {
                builder.Label(DescriptorTableLabel(table.Label));
                var chunks = ChunkCount(table.Data.Length);
                for (var chunk = 0; chunk < chunks; chunk++)
                {
                    if (!romLayout.TryReadOnlyDataPlacement(ChunkLabel(table.Label, chunk), out var placement))
                    {
                        throw new InternalCompilerError(
                            $"Game Boy multi-bank table '{table.FunctionName}' chunk {chunk} has no banked placement.");
                    }

                    builder.Emit(placement.Bank, (byte)(placement.Address & 0xFF), (byte)(placement.Address >> 8));
                }
            }

            // Bank 0 helper: HL = chunk descriptor table (bank, addrLo, addrHi per 16 KiB chunk), DE = u16 offset.
            // Resolves the chunk's bank and address for either a byte or a pattern transfer.
            builder.Label(ResolvePage);
            builder.Emit(0x7A); // LD A,D
            builder.Emit(0x07, 0x07); // RLCA; RLCA
            builder.AndImmediate(0x03); // A = chunk index (0..3)
            builder.LoadBFromA();
            builder.AddAFromA(); // A = chunk * 2
            builder.Emit(0x80); // ADD A,B -> A = chunk * 3
            builder.LoadCFromA();
            builder.Emit(0x06, 0x00); // LD B,0
            builder.Emit(0x09); // ADD HL,BC
            builder.LoadAFromHlIncrement(); // bank
            builder.LoadBFromA();
            builder.LoadAFromHlIncrement(); // addrLo
            builder.LoadCFromA();
            builder.Emit(0x66); // LD H,(HL): addrHi
            builder.Emit(0x69); // LD L,C: HL = chunkAddr
            builder.Emit(0x7A); // LD A,D
            builder.AndImmediate(0x3F);
            builder.Emit(0x57); // LD D,A: DE = offset & 0x3FFF
            builder.Emit(0x19); // ADD HL,DE
            builder.Emit(0x78, 0xC9); // LD A,B: target bank; RET
        }

        // Bank 0 helper: input A = target bank, HL = address in $4000..$7FFF; output A = byte.
        // Saves ActualVisibleBank in C and restores it before returning so callers in bank 0 and in switchable
        // code banks alike resume in their active flow bank with zero stack usage. Existing per-table
        // read_data_<label> helpers in GameBoyRuntimeCompiler remain untouched in D.3b.1 (#4821) to keep zero ROM
        // byte changes on existing games/samples; consolidation with them belongs to #4853.
        builder.Label(ReadByteLabel);
        builder.LoadBFromA();
        builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.LoadCFromA();
        builder.Emit(0x78); // LD A,B
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.LoadAFromHl();
        builder.LoadBFromA();
        builder.Emit(0x79); // LD A,C
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.Emit(0x78); // LD A,B
        builder.Emit(0xC9); // RET
    }
}
