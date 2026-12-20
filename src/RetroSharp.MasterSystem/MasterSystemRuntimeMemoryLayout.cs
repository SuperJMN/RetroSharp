namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

// This is the single ownership boundary for compiler-reserved Master System RAM: 8 KiB at
// $C000-$DFFF, mirrored at $E000-$FFFF. Emitters consume the domain groups below; they must not
// introduce private RAM maps. VDP and PSG ports and the write-only mapper registers are hardware,
// not runtime allocations. Target slices add their own ranges here as their runtime lands.
internal static class MasterSystemRuntimeMemoryLayout
{
    internal static readonly RuntimeRamRange Ram = new("system RAM", 0xC000, 0x2000);

    // Page $C0 is the user locals'; the fixed state packs after the sprite attribute shadow, on its page (#4919).
    internal static readonly RuntimeRamRange UserLocals = new("user locals", 0xC000, 0x0100);
    internal static readonly RuntimeRamRange SpriteAttributeShadow = new("sprite attribute shadow", 0xC100, 0x00C0);
    internal static readonly RuntimeRamRange InterruptState = new("interrupt state", Interrupts.FramePending, 0x0002);
    internal static readonly RuntimeRamRange PauseSeenState = new("pause seen", Interrupts.PauseSeen, 0x0001);
    internal static readonly RuntimeRamRange RuntimeScratchState = new("runtime scratch state", Runtime.WordScratchLow, 0x0002);
    internal static readonly RuntimeRamRange ProgramBankState = new("program bank state", ProgramBank.Current, 0x0001);
    internal static readonly RuntimeRamRange VBlankScrollState = new("vblank scroll shadow", VBlankScroll.Register8, 0x0002);
    // The jobs the frame wait's vertical blank ran after its fixed work (#1514).
    internal static readonly RuntimeRamRange VBlankState = new("vblank state", VBlank.Jobs, 0x0001);
    // Tilemap.Set writes with runtime arguments waiting for VBlank, and how many.
    internal static readonly RuntimeRamRange TilemapWriteState = new(
        "tilemap write state", TilemapWrites.QueueStart, (TilemapWrites.Capacity * TilemapWrites.EntryBytes) + 1);
    internal static readonly RuntimeRamRange Stack = new("stack", 0xDF00, 0x00FC);
    internal static readonly RuntimeRamRange UserStorage = new("user storage", (ushort)TilemapWriteState.EndExclusive, Stack.Start - TilemapWriteState.EndExclusive);
    internal static readonly RuntimeRamRange MapperRegisterMirror = new("mapper register mirror", 0xDFFC, 0x0004);
    internal static readonly RuntimeRamRange RamMirror = new("RAM mirror", 0xE000, 0x2000);

    internal static IReadOnlyList<RuntimeRamRange> ReservedRanges { get; } =
    [
        UserLocals,
        SpriteAttributeShadow,
        InterruptState,
        PauseSeenState,
        RuntimeScratchState,
        ProgramBankState,
        VBlankScrollState,
        VBlankState,
        TilemapWriteState,
        UserStorage,
        Stack,
        MapperRegisterMirror,
        RamMirror,
    ];

    internal static IReadOnlyList<RuntimeMemoryRangeAlias> IntentionalAliases { get; } =
    [
        new("RAM mirror", Ram, RamMirror),
    ];

    internal static RuntimeMemoryMap Map { get; } = new(
        "Master System",
        typeof(MasterSystemRuntimeMemoryLayout),
        ReservedRanges,
        UserLocals,
        "RAM",
        [
            ("banking", typeof(Banking)),
            ("interrupts", typeof(Interrupts)),
            ("runtime", typeof(Runtime)),
            ("program-bank", typeof(ProgramBank)),
            ("vblank-scroll", typeof(VBlankScroll)),
            ("sprites", typeof(Sprites)),
            ("vblank", typeof(VBlank)),
            ("tilemap-writes", typeof(TilemapWrites)),
        ],
        [typeof(ushort)],
        IntentionalAliases,
        validateTarget: ValidatePlacement,
        userStorage: UserStorage);

    // The stack grows down from just below the mapper register mirror.
    internal static ushort InitialStackPointer => checked((ushort)Stack.EndExclusive);

    static MasterSystemRuntimeMemoryLayout() => Map.Validate();

    internal static class Interrupts
    {
        // Set by the IM 1 handler at $0038 when the VDP raises its frame interrupt. After the sprite attribute shadow.
        internal const ushort FramePending = 0xC1C0;
        // Incremented by the NMI handler at $0066 on every Pause press; after the boot clear only
        // the NMI writes it.
        internal const ushort PauseCount = FramePending + 1;

        // The PauseCount value the last poll consumed; a different count means a new Pause press.
        internal const ushort PauseSeen = PauseCount + 1;
    }

    internal static class Runtime
    {
        internal const ushort WordScratchLow = Interrupts.PauseSeen + 1;
        internal const ushort WordScratchHigh = WordScratchLow + 1;
    }

    internal static class VBlankScroll
    {
        // The register 8 and 9 values of the last vblank_scroll_set or extension write, which every frame wait writes in its
        // VBlank, with the sprites the loop drew (#1183, #4818).
        internal const ushort Register8 = ProgramBank.Current + 1;
        internal const ushort Register9 = Register8 + 1;
    }

    internal static class Sprites
    {
        internal const int HardwareSpriteCount = 64;
        // Page-aligned, compacted form of the VDP sprite attribute table: 64 Y bytes, then 64
        // X/pattern pairs. The VDP table leaves a 64-byte gap before its pairs at +$80, so the
        // upload writes the two parts with separate VRAM addresses. In 192-line mode a Y of $D0
        // ends the sprite list.
        internal const ushort YTableStart = 0xC100;
        internal const ushort XPatternTableStart = 0xC140;
        internal const byte ShadowPage = 0xC1;
    }

    internal static class VBlank
    {
        // VDP transfer slots consumed in this blank, after the scroll shadow.
        internal const ushort Jobs = VBlankScroll.Register9 + 1;
    }

    internal static class TilemapWrites
    {
        // Page-aligned queue of writes: the VDP command word for the cell, then the tile. The count
        // follows the queue.
        internal const ushort QueueStart = 0xC200;
        internal const byte QueuePage = 0xC2;
        internal const int Capacity = 18;
        internal const int EntryBytes = 3;
        internal const ushort Count = 0xC236;
    }

    internal static class Banking
    {
        // Writes to the mapper registers at $FFFC-$FFFF also land in RAM, so these mirrored bytes
        // read back the last value written to each register.
        internal const ushort RamControl = 0xDFFC;
        internal const ushort Slot0Bank = 0xDFFD;
        internal const ushort Slot1Bank = 0xDFFE;
        internal const ushort Slot2Bank = 0xDFFF;
    }

    internal static class ProgramBank
    {
        // The switchable bank the program flow runs in, recorded when a bank continuation or far
        // jump selects it.
        internal const ushort Current = Runtime.WordScratchHigh + 1;
    }

    private static void ValidatePlacement()
    {
        foreach (var range in ReservedRanges.Where(range => range != RamMirror))
        {
            if (!Ram.Contains(range.Start) || range.EndExclusive > Ram.EndExclusive)
            {
                throw new InternalCompilerError(
                    $"Master System runtime range {range.Name} {range.Start:X4}-{range.EndInclusive:X4} lies outside system RAM {Ram.Start:X4}-{Ram.EndInclusive:X4}.");
            }
        }

        if (UserLocals.Start != Ram.Start)
        {
            throw new InternalCompilerError("Master System user locals must start RAM.");
        }

        if (Sprites.YTableStart != SpriteAttributeShadow.Start
            || Sprites.XPatternTableStart != Sprites.YTableStart + Sprites.HardwareSpriteCount
            || SpriteAttributeShadow.Length != Sprites.HardwareSpriteCount * 3
            || Sprites.ShadowPage != SpriteAttributeShadow.Start >> 8
            || (SpriteAttributeShadow.Start & 0xFF) != 0)
        {
            throw new InternalCompilerError("Master System sprite attribute shadow must be one page-aligned table of 64 Y bytes and 64 X/pattern pairs.");
        }

        // The fixed bytes pack on the tail of the shadow's page, and user storage ends right below the stack (#4919).
        if (InterruptState.Start != SpriteAttributeShadow.EndExclusive
            || VBlankState.EndExclusive > (Sprites.ShadowPage + 1) << 8
            || UserStorage.Start != TilemapWriteState.EndExclusive
            || UserStorage.EndExclusive != Stack.Start)
        {
            throw new InternalCompilerError("Master System fixed state must pack after the sprite attribute shadow on its page, and user storage must end right below the stack.");
        }

        if (TilemapWrites.QueueStart != TilemapWriteState.Start
            || TilemapWrites.QueueStart != TilemapWrites.QueuePage << 8
            || TilemapWrites.Count != TilemapWrites.QueueStart + (TilemapWrites.Capacity * TilemapWrites.EntryBytes))
        {
            throw new InternalCompilerError("Master System tilemap write queue must be page-aligned with its count after it.");
        }

        if (MapperRegisterMirror.EndExclusive != Ram.EndExclusive || Stack.EndExclusive != MapperRegisterMirror.Start)
        {
            throw new InternalCompilerError("Master System stack must end at the mapper register mirror, which ends system RAM.");
        }

        if (RamMirror.Start != Ram.EndExclusive || RamMirror.EndExclusive != 0x10000)
        {
            throw new InternalCompilerError("Master System RAM mirror must follow system RAM and end the address space.");
        }
    }

    internal static void ValidateUserVariable(string name, ushort address, int size)
    {
        if (!Map.IsUserRange(address, size))
        {
            throw new InternalCompilerError(
                $"Master System user variable '{name}' at {address:X4} ({size} bytes) lies outside {UserLocals.Name} {UserLocals.Start:X4}-{UserLocals.EndInclusive:X4} and {UserStorage.Name} {UserStorage.Start:X4}-{UserStorage.EndInclusive:X4}.");
        }
    }
}
