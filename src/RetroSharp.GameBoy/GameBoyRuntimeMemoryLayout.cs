namespace RetroSharp.GameBoy;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

// This is the single ownership boundary for target-owned Game Boy RAM (hardware state, compiler locals/storage,
// and shared runtime state). Libraries reserve their own WRAM and HRAM blocks dynamically through
// IZ80FamilyRamAllocator rather than declaring named ranges here.
// Hardware registers, ROM banking ports, and source-program local offsets are not runtime allocations.
internal static class GameBoyRuntimeMemoryLayout
{
    internal static readonly RuntimeRamRange Wram = new("WRAM", 0xC000, 0x2000);

    internal static readonly RuntimeRamRange UserLocals = new("user locals", 0xC000, 0x00E0);
    internal static readonly RuntimeRamRange VBlankScrollState = new("vblank scroll shadow", VBlankScroll.X, 0x0002);
    internal static readonly RuntimeRamRange BackgroundSplitState = new("background split scroll", BackgroundSplit.Scroll, BackgroundSplit.StateBytes);
    internal static readonly RuntimeRamRange PaletteWriteState = new("palette write shadow", PaletteWrites.Shadow, PaletteWrites.StateBytes);
    internal static readonly RuntimeRamRange RuntimeFrameState = new("runtime frame step counter", Runtime.GameplayTickCount, 0x0001);
    internal static readonly RuntimeRamRange TileUploadState = new("tile upload queue", TileUploads.Held, TileUploads.Rows + 256 - TileUploads.Held);
    internal static readonly RuntimeRamRange SpriteOamShadow = new("sprite OAM shadow", Sprites.OamShadowStart, 0x00A0);
    internal static readonly RuntimeRamRange TileUploadLinks = new("tile upload links", TileUploads.Links, 33);
    internal static readonly RuntimeRamRange TilemapWriteState = new("tilemap write state", TilemapWrites.Entries, TilemapWrites.StateBytes);

    internal static readonly RuntimeRamRange Stack = new("stack", 0xDF00, 0x0100);
    // Dynamic WRAM pool right after the fixed ranges, from $C337: library WRAM blocks reserve from the start, and the rest
    // serves user storage (arrays, pools, source-declared library state).
    internal static readonly RuntimeRamRange UserStorage = new("user storage", (ushort)TilemapWriteState.EndExclusive, Stack.Start - TilemapWriteState.EndExclusive);
    internal static readonly RuntimeRamRange WramEcho = new("WRAM echo", 0xE000, 0x1E00);

    // High RAM ($FF80-$FFFE): target hardware and banking scratch live at the bottom; UserFastLocals holds the
    // remaining contiguous HRAM pool for library HRAM blocks (reserved first) and scoped user fast locals (#1478, #4505).
    internal static readonly RuntimeRamRange OamDmaRoutine = new("OAM DMA HRAM routine", 0xFF80, 0x000A);
    internal static readonly RuntimeRamRange RuntimeScratchState = new("runtime scratch state", 0xFF8A, 0x0002);
    internal static readonly RuntimeRamRange BankingState = new("bank shadow state", Banking.ActualVisibleBank, 0x0002);
    internal static readonly RuntimeRamRange FarCallScratch = new("far call scratch", Banking.FarCallA, 0x0006);
    internal static readonly RuntimeRamRange UserFastLocals = new("user fast locals", (ushort)FarCallScratch.EndExclusive, 0xFFFF - FarCallScratch.EndExclusive);

    // SP starts at the end of the stack range; the first push writes its last byte.
    internal static ushort StackLimit => Stack.Start;

    internal static ushort InitialStackPointer => checked((ushort)Stack.EndExclusive);

    internal static IReadOnlyList<RuntimeRamRange> ReservedRanges { get; } =
    [
        UserLocals,
        VBlankScrollState,
        BackgroundSplitState,
        PaletteWriteState,
        RuntimeFrameState,
        TileUploadState,
        SpriteOamShadow,
        TileUploadLinks,
        TilemapWriteState,
        UserStorage,
        Stack,
        WramEcho,
        OamDmaRoutine,
        RuntimeScratchState,
        BankingState,
        FarCallScratch,
        UserFastLocals,
    ];

    // The end of the fixed work RAM state the map reserves below the stack: boot zeroes it (#3265) together with
    // every library WRAM block and whatever pages of UserStorage the program actually uses (ClearedWramEnd), so boot
    // finishes within its first vertical blank wait when UserStorage is empty or lightly used.
    internal static int StateEnd =>
        ReservedRanges.Where(range => range.Start < Stack.Start && range != UserStorage).Max(range => range.EndExclusive);

    internal static int ClearedWramEnd(IReadOnlyList<GameBoyRuntimeUserVariable> variables, int reservedWramEnd = 0)
    {
        var end = Math.Max(StateEnd, reservedWramEnd);
        foreach (var variable in variables)
        {
            if (UserStorage.Contains(variable.Address))
            {
                end = Math.Max(end, variable.Address + variable.Size);
            }
        }

        return end;
    }

    internal static IReadOnlyList<RuntimeMemoryRangeAlias> IntentionalAliases { get; } =
    [
        new(
            "WRAM echo",
            new RuntimeRamRange("WRAM bank 0 canonical address space", 0xC000, 0x1E00),
            WramEcho),
    ];

    internal static RuntimeMemoryMap Map { get; } = new(
        "Game Boy",
        typeof(GameBoyRuntimeMemoryLayout),
        ReservedRanges,
        UserLocals,
        "WRAM",
        [
            ("background split", typeof(BackgroundSplit)),
            ("palette writes", typeof(PaletteWrites)),
            ("banking", typeof(Banking)),
            ("runtime", typeof(Runtime)),
            ("sprites", typeof(Sprites)),
            ("tilemap writes", typeof(TilemapWrites)),
            ("tile uploads", typeof(TileUploads)),
            ("vblank scroll", typeof(VBlankScroll)),
        ],
        [typeof(ushort)],
        IntentionalAliases,
        userStorage: UserStorage,
        userFastLocals: UserFastLocals);

    static GameBoyRuntimeMemoryLayout() => Map.Validate();

    internal static class Banking
    {
        internal const ushort ActualVisibleBank = 0xFF8C;
        internal const ushort ProgramCurrentBank = 0xFF8D;

        // What the far-call helper holds while it builds or takes down its frame, never across the routine it
        // enters: the caller's A, L and H, and the target's address and bank.
        internal const ushort FarCallA = 0xFF8E;
        internal const ushort FarCallL = 0xFF8F;
        internal const ushort FarCallH = 0xFF90;
        internal const ushort FarCallTargetLow = 0xFF91;
        internal const ushort FarCallTargetHigh = 0xFF92;
        internal const ushort FarCallTargetBank = 0xFF93;
    }

    internal static class Runtime
    {
        internal const ushort WordScratchLow = 0xFF8A;
        internal const ushort WordScratchHigh = 0xFF8B;
        // Tools read this counter when an extension observes completed steps.
        internal const ushort GameplayTickCount = 0xC0E8;
    }

    // The SCX and SCY values of the last vblank_scroll_set or camera application, which every frame wait writes after the sprites (#1183, #4818).
    internal static class VBlankScroll
    {
        internal const ushort X = 0xC0E0;
        internal const ushort Y = 0xC0E1;
    }

    // The palette registers the last vblank_palette_write calls and scene activations left, BGP, OBP0 and OBP1, and
    // whether a call changed them since the last frame wait wrote them (#4825).
    internal static class PaletteWrites
    {
        internal const ushort Shadow = 0xC0E4;
        internal const int Registers = 3;
        internal const ushort Dirty = Shadow + Registers;
        internal const int StateBytes = Registers + 1;
    }

    // The background split at a scanline (GameBoyPageBand, #3704): the scroll (X then Y) the last frame wait published
    // above the split, which the vertical blank's interrupt writes again.
    internal static class BackgroundSplit
    {
        internal const ushort Scroll = 0xC0E2;
        internal const int StateBytes = 2;
    }

    // The OAM shadow each frame wait's DMA publishes; the sprites' table and draws are Portable2D's RAM (#4908).
    internal static class Sprites
    {
        internal const ushort OamShadowStart = 0xC200;
        internal const int HardwareSpriteCount = 40;
        internal const ushort DmaRoutineAddress = 0xFF80;
        internal const byte OamShadowPage = 0xC2;
    }

    // The run-time tilemap_set writes the next frame boundary writes (#1806): each the cell's place, low byte first,
    // and the tile, from the start of their page, then their count.
    internal static class TilemapWrites
    {
        internal const ushort Entries = 0xC300;
        internal const ushort Count = 0xC336;
        internal const int Capacity = 18;
        internal const int StateBytes = Count + 1 - Entries;
    }

    // One 8-byte transfer row per queue slot, linked by slot index. A cursor holds the
    // current request while it spans vertical blanks, leaving its slot free for updates.
    internal static class TileUploads
    {
        internal const ushort Held = 0xC0F0;
        internal const ushort Resume = Held + 1;
        internal const ushort Room = Held + 2;
        internal const ushort Stop = Held + 3;
        internal const ushort Length = Held + 4;
        internal const ushort Destination = Held + 5;
        internal const ushort Cursor = Held + 7;
        internal const ushort After = Held + 13;
        internal const ushort Rows = 0xC100;
        internal const ushort Links = 0xC2A0;
        internal const ushort Head = Links + 32;
    }

    // The language core's storage: user locals, user storage and its word scratch.
    internal static readonly Z80FamilyStorageLayout CoreStorage =
        Z80FamilyStorageLayout.FromMap(Map, Runtime.WordScratchLow);
}
