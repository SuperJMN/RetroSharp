namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Whole background pattern transfers from a ROM table. Each aligned row is a destination tile,
/// a count, a little-endian byte offset in the same table and four reserved bytes. The patterns
/// of one transfer must fit one mapper window. Requests for the same tile keep their FIFO place.
/// </summary>
public sealed class MasterSystemTileUploads
{
    public const int BankSize = MasterSystemRomBuilder.BankSize;
    public const int RowBytes = 8;
    public const int TilesPerVBlank = 128 / MasterSystemVram.TileBytes;

    private const int Capacity = 32;
    private const int EntryBytes = 8; // head and search offsets wrap at 256
    private const string Request = "tile_upload_request";
    private const string Address = "tile_upload_address";
    private const string Drain = "tile_upload_drain";

    private readonly SmsBuilder builder;
    private readonly MasterSystemDataPlacement data;
    private readonly ushort? pending;
    private readonly bool budgeted;
    private readonly ushort state;

    internal MasterSystemTileUploads(SmsBuilder builder, MasterSystemDataPlacement data, ushort? pending,
        bool budgeted, bool used, IZ80FamilyRamAllocator ram)
    {
        this.builder = builder;
        this.data = data;
        this.pending = pending;
        this.budgeted = budgeted;
        IsUsed = used;
        if (used) state = ram.Allocate("tile uploads", 15 + Capacity * EntryBytes).Start;
    }

    internal bool IsUsed { get; }
    private ushort Held => state;
    private ushort Head => (ushort)(state + 1);
    private ushort Count => (ushort)(state + 2);
    private ushort Table => (ushort)(state + 3);
    private ushort Bank => (ushort)(state + 5);
    private ushort Last => (ushort)(state + 6);
    // Staging record and FIFO entries: tile, bytes, VDP control word, source bank and address.
    private ushort Row => (ushort)(state + 8);
    private ushort Entries => (ushort)(state + 15);

    internal void EmitDiscard()
    {
        if (!IsUsed) return;
        builder.XorA();
        builder.StoreA(Held);
        builder.StoreA(Head);
        builder.StoreA(Count);
    }

    internal void EmitHold()
    {
        if (IsUsed) builder.StoreA(Held);
    }

    // DE is the requested offset. The fixed routine can map data even from switchable code.
    internal void EmitRequest(CompilerGeneratedRomTable table)
    {
        var label = table.IsBanked && table.Data.Length > BankSize ? MasterSystemBankRead.ChunkLabel(table.Label, 0) : table.Label;
        builder.LoadHl(label);
        builder.LoadBc((ushort)(table.Data.Length - 1));
        builder.LoadAImmediate(data.BankOf(label) ?? 0);
        builder.JumpAbsolute(0xCD, Request);
    }

    internal void EmitFrameWork()
    {
        if (IsUsed) builder.JumpAbsolute(0xCD, Drain);
    }

    internal void EmitRoutines()
    {
        if (!IsUsed) return;
        EmitReadRow();
        EmitEnqueue();
        EmitDrain();
    }

    private void EmitReadRow()
    {
        // DE = byte offset. Return HL = ROM address and A = bank (zero in fixed ROM).
        builder.Label(Address);
        builder.LoadHlAbsolute(Table);
        builder.LoadA(Bank);
        if (builder.SegaMapper is not null)
        {
            MasterSystemBankRead.EmitWindowAddress(builder);
        }
        else
        {
            builder.AddHlDe();
        }

        builder.Emit(0xC9);

        builder.Label(Request);
        builder.StoreHlAbsolute(Table);
        builder.StoreA(Bank);
        builder.Emit(0x60, 0x69); // LD H,B / LD L,C
        builder.StoreHlAbsolute(Last);
        builder.LoadAFromE();
        builder.AndImmediate(RowBytes - 1);
        builder.Emit(0xC0); // RET NZ: misaligned
        builder.LoadAFromE();
        builder.OrImmediate(RowBytes - 1);
        builder.LoadEFromA();
        builder.Emit(0xED, 0x52, 0xD8); // SBC HL,DE / RET C: incomplete row
        builder.LoadAFromE();
        builder.AndImmediate(0xF8);
        builder.LoadEFromA();
        builder.JumpAbsolute(0xCD, Address);
        if (builder.SegaMapper is not null) builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
        builder.Emit(0x4E, 0x23, 0x46, 0x23, 0x5E, 0x23, 0x56); // C=tile, B=count, DE=patterns offset
        if (builder.SegaMapper is not null) MasterSystemDataPlacement.EmitRestoreFlowBank(builder);

        builder.LoadAFromB();
        builder.Emit(0x3D); // DEC A
        builder.CompareImmediate(TilesPerVBlank);
        builder.Emit(0xD0); // RET NC: zero or too large
        builder.AddAFromC();
        builder.Emit(0xD8); // RET C: beyond the background area
        builder.LoadAFromC();
        builder.StoreA(Row);
        builder.Emit(0x0F, 0x0F, 0x0F); // RRCA three times: tile * 32
        builder.LoadCFromA();
        builder.AndImmediate(0xE0);
        builder.StoreA((ushort)(Row + 2));
        builder.LoadAFromC();
        builder.AndImmediate(0x1F);
        builder.OrImmediate(0x40); // VRAM write
        builder.StoreA((ushort)(Row + 3));
        builder.LoadAFromB();
        builder.Emit(0x0F, 0x0F, 0x0F);
        builder.StoreA((ushort)(Row + 1));

        // The last source byte must be in the table and in the same chunk as the first.
        builder.Emit(0x3D, 0x6F, 0x26, 0); // DEC A / LD L,A / LD H,0
        builder.AddHlDe();
        builder.Emit(0xD8, 0x7C, 0xAA); // RET C / LD A,H / XOR D
        builder.AndImmediate(0xC0);
        builder.Emit(0xC0); // RET NZ: crosses a window
        builder.LoadBcAbsolute(Last);
        builder.Emit(0x37, 0xED, 0x42, 0xD0); // SCF / SBC HL,BC / RET NC
        builder.JumpAbsolute(0xCD, Address);
        builder.StoreA((ushort)(Row + 4));
        builder.StoreHlAbsolute((ushort)(Row + 5));
    }

    private void EmitEnqueue()
    {
        var search = builder.CreateLabel("tile_upload_search");
        var append = builder.CreateLabel("tile_upload_append");
        var store = builder.CreateLabel("tile_upload_store");
        builder.LoadA(Row);
        builder.LoadCFromA();
        builder.LoadA(Head);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadA(Count);
        builder.Emit(0xB7);
        builder.JumpRelative(0x28, append);
        builder.LoadBFromA();
        builder.Label(search);
        builder.LoadHl(Entries);
        builder.AddHlDe();
        builder.LoadAFromC();
        builder.Emit(0xBE); // CP (HL)
        builder.JumpRelative(0x28, store);
        builder.LoadAFromE();
        builder.AddAImmediate(EntryBytes);
        builder.LoadEFromA();
        builder.JumpRelative(0x10, search); // DJNZ

        builder.Label(append);
        builder.LoadHl(Count);
        builder.LoadAFromHl();
        builder.CompareImmediate(Capacity);
        builder.Emit(0xD0, 0x34); // RET NC / INC (HL)
        builder.LoadHl(Entries);
        builder.AddHlDe();
        builder.Label(store);
        builder.Emit(0xEB); // EX DE,HL
        builder.LoadHl(Row);
        builder.LoadBc(7);
        builder.Emit(0xED, 0xB0, 0xC9); // LDIR / RET
    }

    private void EmitDrain()
    {
        var next = builder.CreateLabel("tile_upload_next");
        var done = builder.CreateLabel("tile_upload_done");
        builder.Label(Drain);
        builder.LoadA(Held);
        builder.Emit(0xB7, 0xC0); // OR A / RET NZ
        if (pending is { } copying)
        {
            builder.LoadA(copying);
            builder.Emit(0xB7, 0xC0);
        }
        builder.LoadA(Count);
        builder.Emit(0xB7, 0xC8); // OR A / RET Z
        if (budgeted) MasterSystemVBlankBudget.EmitTakeOrReturn(builder);
        builder.Emit(0xF3); // DI: no interrupt may split a VDP control word
        builder.LoadAImmediate(TilesPerVBlank * MasterSystemVram.TileBytes);

        builder.Label(next);
        builder.LoadCFromA();
        builder.LoadA(Head);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl((ushort)(Entries + 1));
        builder.AddHlDe();
        builder.LoadAFromC();
        builder.Emit(0x96); // SUB (HL)
        builder.JumpRelative(0x38, done); // JR C: leave the whole entry for next time
        builder.Emit(0xF5, 0x46, 0x23); // PUSH AF / LD B,(HL) / INC HL
        builder.LoadAFromE();
        builder.AddAImmediate(EntryBytes);
        builder.StoreA(Head);
        builder.Emit(0x7E, 0xD3, 0xBF, 0x23, 0x7E, 0xD3, 0xBF, 0x23);
        if (builder.SegaMapper is not null)
        {
            builder.LoadAFromHl();
            builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
        }
        builder.Emit(0x23, 0x7E, 0x23, 0x66, 0x6F); // HL = patterns
        builder.Emit(0x0E, MasterSystemRomBuilder.VdpData, 0xED, 0xB3); // LD C,$BE / OTIR
        builder.LoadHl(Count);
        builder.Emit(0xF1, 0x35); // POP AF / DEC (HL)
        builder.JumpRelative(0x20, next);
        builder.Label(done);
        if (builder.SegaMapper is not null) MasterSystemDataPlacement.EmitRestoreFlowBank(builder);
        builder.Emit(0xFB, 0xC9); // EI / RET
    }
}
