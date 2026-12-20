namespace RetroSharp.GameBoy;

using Queue = GameBoyRuntimeMemoryLayout.TileUploads;

/// <summary>
/// A queue of pattern transfers. Each slot holds a length, the first destination and up to six
/// source tile numbers. A new request for a slot replaces the waiting row. The remainder of a
/// transfer that has started lives outside the slots, so a newer request can never change it.
/// </summary>
internal sealed class GameBoyTileUploads(GbBuilder builder, bool signed)
{
    internal const string Enqueue = "tile_upload_enqueue";
    internal const string Banked = "tile_upload_banked";
    private const string Drain = "tile_upload_drain";
    // T-cycles after the LY table: first admission 48, take 196, start 104. QueueRoomAt
    // already allows 100 for the take. The signed path of one tile costs 420 including
    // its loop. A further group adds up to 452 (156 between groups + take + start,
    // less the loop exit). Charge it one extra tile: two charges cover 452 + 420.
    private const int SetupTCycles = 280;
    internal const int TileTCycles = 436;

    internal static int RoomAt(int line) => GameBoyVBlankBudget.QueueRoomAt(line, SetupTCycles, TileTCycles, byte.MaxValue);

    // Empty links are zero. Nonempty links are low bytes in the links page ($A0 + slot).
    private const int LinkBase = Queue.Links & 0xFF;

    internal void EmitClear()
    {
        var clear = builder.CreateLabel("tile_upload_clear");
        builder.XorA();
        builder.StoreA(Queue.Head);
        builder.StoreA(Queue.Length);
        builder.StoreA(Queue.Held);
        builder.StoreA(Queue.Resume);
        builder.LoadHl(Queue.Rows);
        builder.Label(clear);
        builder.StoreHlA();
        builder.Emit(0x7D, 0xC6, 8, 0x6F); // LD A,L; ADD A,8; LD L,A
        builder.Emit(0x3E, 0); // LD A,0 preserves Z
        builder.JumpRelative(0x20, clear);
    }

    internal void EmitDrainCall() => builder.JumpAbsolute(0xCD, Drain);

    internal void EmitRoutines()
    {
        builder.Label(Banked);
        builder.LoadBFromA();
        builder.LoadA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.Emit(0xF5); // PUSH AF
        builder.LoadAFromB();
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.JumpAbsolute(0xCD, Enqueue);
        builder.Emit(0xF1); // POP AF
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.Emit(0xC9);

        EmitEnqueue();
        EmitDrain();
    }

    // HL = ROM row. Stage it in WRAM before the frame wait, so the vertical blank never switches
    // banks. Order the waiting slots from the point the last full blank left off, wrapping at 32.
    private void EmitEnqueue()
    {
        var find = builder.CreateLabel("tile_upload_find");
        var insert = builder.CreateLabel("tile_upload_insert");
        var copy = builder.CreateLabel("tile_upload_stage");
        builder.Label(Enqueue);
        builder.LoadAFromHlIncrement();
        builder.LoadCFromA();
        builder.AndImmediate(7);
        builder.Emit(0xC8); // RET Z
        builder.CompareImmediate(7);
        builder.Emit(0xD0); // RET NC
        builder.LoadBFromA(); // count
        // Discard a malformed row rather than crossing the end of the pattern region.
        builder.LoadAFromHl();
        if (signed)
        {
            builder.AndImmediate(0x7F);
        }

        builder.Emit(0x80); // ADD A,B
        if (signed)
        {
            builder.CompareImmediate(129);
            builder.Emit(0xD0); // RET NC
        }
        else
        {
            var valid = builder.CreateLabel("tile_upload_valid");
            builder.JumpRelative(0x30, valid);
            builder.Emit(0xC0); // RET NZ: end past tile 256
            builder.Label(valid);
        }

        builder.LoadAFromC();
        builder.AndImmediate(0xF8);
        builder.LoadEFromA();
        builder.LoadDImmediate(Queue.Rows >> 8);
        builder.Emit(0x1A); // LD A,(DE)
        builder.OrAFromA();
        builder.JumpRelative(0x20, copy); // already waiting
        builder.Emit(0xE5, 0xD5, 0xC5); // PUSH HL, DE, BC
        builder.LoadAFromE();
        builder.Emit(0x0F, 0x0F, 0x0F); // RRCA x3
        builder.AddAImmediate(LinkBase);
        builder.LoadEFromA(); // new link
        builder.LoadA(Queue.Resume);
        builder.LoadDFromA();
        builder.LoadAFromE();
        builder.Emit(0x92); // SUB D
        builder.AndImmediate(31);
        builder.LoadCFromA(); // distance to new slot
        builder.LoadHl(Queue.Head);
        builder.Label(find);
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x28, insert);
        builder.LoadBFromA();
        builder.Emit(0x92); // SUB D
        builder.AndImmediate(31);
        builder.Emit(0xB9); // CP C
        builder.JumpRelative(0x30, insert);
        builder.Emit(0x68); // LD L,B
        builder.JumpRelative(0x18, find);
        builder.Label(insert);
        builder.LoadAFromHl();
        builder.Emit(0x73, 0x6B); // LD (HL),E; LD L,E
        builder.StoreHlA();
        builder.Emit(0xC1, 0xD1, 0xE1); // POP BC, DE, HL
        builder.Label(copy);
        builder.LoadAFromB();
        builder.Emit(0x12); // LD (DE),A
        for (var i = 0; i < 7; i++)
        {
            builder.Emit(0x1C); // INC E
            builder.LoadAFromHlIncrement();
            builder.Emit(0x12); // LD (DE),A
        }
        builder.Emit(0xC9);
    }

    // A group starts if it fits, or if it is the first job. A further group pays a tile for its
    // setup. BC walks the source numbers and HL the destination patterns. The last copy leaves
    // the cursor past the tiles it wrote, which can be saved after the last VRAM access.
    private void EmitDrain()
    {
        var take = builder.CreateLabel("tile_upload_take");
        var start = builder.CreateLabel("tile_upload_start");
        var fits = builder.CreateLabel("tile_upload_fits");
        var write = builder.CreateLabel("tile_upload_write");
        var park = builder.CreateLabel("tile_upload_park");
        var save = builder.CreateLabel("tile_upload_save");
        builder.Label(Drain);
        builder.LoadA(Queue.Held);
        builder.OrAFromA();
        builder.Emit(0xC0); // RET NZ
        builder.LoadA(Queue.Head);
        builder.LoadBFromA();
        builder.LoadA(Queue.Length);
        builder.OrAFromB();
        builder.Emit(0xC8); // RET Z
        GameBoyVBlankBudget.EmitWritesWithRoomToA(builder, SetupTCycles, TileTCycles, byte.MaxValue);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z
        builder.LoadEFromA();
        builder.LoadA(Queue.Length);
        builder.OrAFromA();
        builder.JumpRelative(0x28, take);
        builder.LoadDFromA();
        builder.LoadHlAbsolute(Queue.Destination);
        builder.LoadBc(Queue.Cursor);
        builder.JumpRelative(0x18, start);

        builder.Label(take);
        builder.LoadA(Queue.Head);
        builder.LoadLFromA();
        builder.LoadHImmediate(Queue.Links >> 8);
        builder.LoadAFromHl();
        builder.StoreA(Queue.Head);
        builder.LoadAFromL();
        builder.IncrementA();
        builder.StoreA(Queue.After);
        builder.LoadAFromL();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromA(); // slot * 8
        builder.LoadLFromA();
        builder.LoadHImmediate(Queue.Rows >> 8);
        builder.LoadDFromHl(); // D = count
        builder.XorA();
        builder.StoreAToHlIncrement();
        builder.LoadAFromHlIncrement();
        builder.Emit(0x44, 0x4D); // LD B,H; LD C,L
        builder.SwapA();
        builder.LoadHFromA();
        builder.AndImmediate(0xF0);
        builder.LoadLFromA();
        builder.LoadAFromH();
        EmitHighByte();
        builder.LoadHFromA();
        builder.Label(start);
        builder.LoadAFromD();
        builder.Emit(0x93); // SUB E
        builder.JumpRelative(0x30, fits); // count >= room: save any remainder
        builder.XorA();
        builder.StoreA(Queue.Length);
        builder.LoadAFromE();
        builder.Emit(0x92); // SUB D: room left
        var ready = builder.CreateLabel("tile_upload_ready");
        builder.JumpRelative(0x18, ready);
        builder.Label(fits);
        builder.StoreA(Queue.Length);
        builder.Emit(0x53); // LD D,E: write the room
        builder.XorA();
        builder.Label(ready);
        builder.StoreA(Queue.Room);
        builder.LoadAFromD();
        builder.SwapA();
        builder.Emit(0x85); // ADD A,L
        builder.StoreA(Queue.Stop);
        builder.Label(write);
        builder.Emit(0x0A, 0x03); // LD A,(BC); INC BC
        builder.SwapA();
        builder.LoadDFromA();
        builder.AndImmediate(0xF0);
        builder.LoadEFromA();
        builder.LoadAFromD();
        EmitHighByte();
        builder.LoadDFromA();
        EmitCopyUnrolledTile(builder, alignedSource: true);
        builder.LoadA(Queue.Stop);
        builder.Emit(0xBD); // CP L
        builder.JumpRelative(0x20, write);
        builder.LoadA(Queue.Length);
        builder.OrAFromA();
        builder.JumpRelative(0x20, save);
        builder.LoadA(Queue.Head);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z
        builder.LoadLFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadCFromA();
        builder.Emit(0x06, Queue.Rows >> 8); // LD B,rows
        builder.Emit(0x0A, 0x57); // LD A,(BC); LD D,A
        builder.LoadA(Queue.Room);
        builder.Emit(0xBA); // CP D
        builder.JumpRelative(0x38, park); // JR C
        builder.JumpRelative(0x28, park); // JR Z
        builder.Emit(0x3D, 0x5F); // DEC A; LD E,A
        builder.JumpAbsolute(take);
        builder.Label(park);
        builder.LoadAFromL();
        builder.StoreA(Queue.Resume);
        builder.Emit(0xC9);

        builder.Label(save);
        builder.LoadDFromA();
        builder.StoreHlAbsolute(Queue.Destination);
        builder.LoadHl(Queue.Cursor);
        var remaining = builder.CreateLabel("tile_upload_remainder");
        builder.Label(remaining);
        builder.Emit(0x0A, 0x03); // LD A,(BC); INC BC
        builder.StoreAToHlIncrement();
        builder.Emit(0x15); // DEC D
        builder.JumpRelative(0x20, remaining);
        builder.LoadA(Queue.After);
        builder.StoreA(Queue.Resume);
        builder.Emit(0xC9);
    }

    // A holds the tile with nibbles swapped. Signed numbering maps 0..127 to $9000 and 128..255 to $8800.
    private void EmitHighByte()
    {
        builder.AndImmediate(0x0F);
        if (signed)
        {
            builder.XorImmediate(8);
        }

        builder.AddAImmediate(signed ? 0x88 : 0x80);
    }

    /// <summary>
    /// Unrolled 16-byte 2bpp pattern tile copy from <c>(DE)</c> into <c>(HL+)</c>, shared by Tiled background
    /// animation (<paramref name="alignedSource"/> = <see langword="true"/>, 16-byte aligned VRAM source using
    /// <c>INC E</c>) and VBlank paged sprite uploads (<paramref name="alignedSource"/> = <see langword="false"/>,
    /// arbitrary ROM source using <c>INC DE</c> so DE advances past the tile safely across 256-byte page boundaries).
    /// </summary>
    internal static void EmitCopyUnrolledTile(GbBuilder builder, bool alignedSource)
    {
        for (var byteIndex = 0; byteIndex < 16; byteIndex++)
        {
            builder.Emit(0x1A); // LD A,(DE)
            builder.StoreAToHlIncrement(); // LD (HL+),A
            if (alignedSource)
            {
                if (byteIndex < 15)
                {
                    builder.Emit(0x1C); // INC E: a pattern never crosses a 16-byte boundary
                }
            }
            else
            {
                builder.Emit(0x13); // INC DE: ROM source may cross a 256-byte page boundary
            }
        }
    }
}
