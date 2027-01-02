namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

// This is the single ownership boundary for compiler-reserved NES CPU RAM.
// Emitters consume the domain groups below; hardware registers are not runtime allocations.
internal static class NesRuntimeMemoryLayout
{
    internal static readonly RuntimeRamRange Ram = new("CPU RAM canonical address space", 0x0000, 0x0800);

    /// <summary>What an error calls the bytes the libraries' blocks share (<see cref="FreeWorkRam"/>).</summary>
    internal const string WorkRamName = "library work RAM (past the target's state to $07FF)";

    // Optional 8 KiB cartridge PRG-RAM on MMC3 boards ($6000-$7FFF): not part of internal CPU RAM ReservedRanges,
    // projected into build reports, runtime ABI regions, and plugin Regions only when a build selects PRG-RAM (#4234).
    internal static readonly RuntimeRamRange PrgRam = new("cartridge PRG-RAM", 0x6000, 0x2000);

    // The target's own zero page is packed against $FF so that the program's locals take back every byte it does not use;
    // the libraries' zero-page blocks come out of the top of the locals (INesRamAllocator, #4896).
    internal static readonly RuntimeRamRange UserLocals = new("user zero-page locals", 0x0000, 0x00F8);
    internal static readonly RuntimeRamRange RuntimeZeroPage = new("runtime zero-page scratch", Runtime.ByteScratch, 0x0005);
    // pad_read's snapshots.
    internal static readonly RuntimeRamRange PadZeroPage = new("pad read zero-page scratch", Pad.Read, 0x0002);
    internal static readonly RuntimeRamRange RenderingHoldState = new("rendering hold", RenderingHold.Held, 0x0001);
    // The scroll split (#1226) takes the bottom of the stack page; the stack keeps its top 64 bytes ($01C0-$01FF) behind
    // a build-time depth bound (#3754), and the 185 bytes between them ($0107-$01BF) form the game's second user RAM
    // region (user-storage).
    internal const ushort StackStart = 0x01C0;
    internal const int StackBytes = 0x0200 - StackStart;
    internal static readonly RuntimeRamRange ScrollSplitState = new("scroll split state", ScrollSplit.Phase, ScrollSplit.Bytes);
    internal static readonly RuntimeRamRange UserStorage = new("user stack-page storage", ScrollSplit.Phase + ScrollSplit.Bytes, StackStart - (ScrollSplit.Phase + ScrollSplit.Bytes));
    internal static readonly RuntimeRamRange Stack = new("CPU stack", StackStart, StackBytes);
    internal static readonly RuntimeRamRange OamShadow = new("OAM shadow", 0x0200, 0x0100);
    // The target's own state packs against $0300, each range after the last, so that the libraries' blocks take one run
    // of work RAM, from the end of the Tiled animation's selected tiles to $07FF (FreeWorkRam).
    // The scroll the next frame boundary writes (#1566): PPUCTRL and the two scrolls.
    internal static readonly RuntimeRamRange VBlankScrollState = new("vblank scroll", VBlankScroll.Control, 0x0003);
    internal static readonly RuntimeRamRange MapperBankShadows = new("mapper bank shadows", Banking.Mmc3R6Shadow, 0x0002);
    internal static readonly RuntimeRamRange FrameSignalState = new("frame signal", Interrupts.FramePending, 0x0001);
    internal static readonly RuntimeRamRange ObjectBankState = new("object CHR bank shadow", Banking.Mmc3R0Shadow, 0x0001);
    internal static readonly RuntimeRamRange RuntimeFrameState = new("runtime frame step counter", Runtime.GameplayTickCount, 0x0001);
    internal static readonly RuntimeRamRange TransferScratchState = new(
        "Tile transfer state",
        TransferScratch.Base,
        TransferScratch.Bytes);
    internal static readonly RuntimeRamRange CpuRamMirror1 = new("CPU RAM mirror 1", 0x0800, 0x0800);
    internal static readonly RuntimeRamRange CpuRamMirror2 = new("CPU RAM mirror 2", 0x1000, 0x0800);
    internal static readonly RuntimeRamRange CpuRamMirror3 = new("CPU RAM mirror 3", 0x1800, 0x0800);

    internal static IReadOnlyList<RuntimeRamRange> ReservedRanges { get; } =
    [
        UserLocals,
        RuntimeZeroPage,
        PadZeroPage,
        RenderingHoldState,
        ScrollSplitState,
        UserStorage,
        Stack,
        OamShadow,
        VBlankScrollState,
        MapperBankShadows,
        FrameSignalState,
        ObjectBankState,
        RuntimeFrameState,
        TransferScratchState,
        CpuRamMirror1,
        CpuRamMirror2,
        CpuRamMirror3,
    ];

    internal static IReadOnlyList<RuntimeMemoryRangeAlias> IntentionalRangeAliases { get; } =
    [
        new("CPU RAM mirror 1", Ram, CpuRamMirror1),
        new("CPU RAM mirror 2", Ram, CpuRamMirror2),
        new("CPU RAM mirror 3", Ram, CpuRamMirror3),
    ];

    internal static IReadOnlyList<RuntimeMemoryAddressAlias> IntentionalAddressAliases { get; } =
    [
        // The column prepare's frame pointer, on the main thread outside any collision query.
        new(
            "transfer scratch / column prepare frame pointer low",
            Runtime.TransferLow,
            ["battery RAM.FromLow", "runtime.TransferLow"]),
        new(
            "transfer scratch / column prepare frame pointer high",
            Runtime.TransferHigh,
            ["battery RAM.FromHigh", "runtime.TransferHigh"]),
        new(
            "runtime and library pointer low scratch",
            Runtime.IndexScratch,
            ["battery RAM.PlaceLow", "runtime.IndexScratch"]),
        new(
            "runtime and library pointer high scratch",
            Runtime.ExpressionScratch,
            ["battery RAM.PlaceHigh", "runtime.ExpressionScratch"]),
    ];

    internal static RuntimeMemoryMap Map { get; } = new(
        "NES",
        typeof(NesRuntimeMemoryLayout),
        ReservedRanges,
        UserLocals,
        "zero-page",
        [
            ("banking", typeof(Banking)),
            ("battery RAM", typeof(BatteryRam)),
            ("pad", typeof(Pad)),
            ("interrupts", typeof(Interrupts)),
            ("rendering hold", typeof(RenderingHold)),
            ("runtime", typeof(Runtime)),
            ("scroll split", typeof(ScrollSplit)),
            ("sprite", typeof(Sprite)),
            ("tile transfer", typeof(TransferScratch)),
            ("tilemap writes", typeof(TilemapWrites)),
            ("vblank scroll", typeof(VBlankScroll)),
        ],
        // A byte constant is a zero-page address.
        [typeof(byte), typeof(ushort)],
        IntentionalRangeAliases,
        IntentionalAddressAliases,
        userStorage: UserStorage);

    static NesRuntimeMemoryLayout() => Map.Validate();

    // The scroll split's (#1226, NesScrollSchedule), at the bottom of the stack page.
    internal static class ScrollSplit
    {
        // 0 from the NMI's arming until the split's interrupt points the picture at the split's rows; 1 after it, so the
        // NMI writes the frame's scroll back (#3990).
        internal const ushort Phase = 0x0100;
        // The PPUCTRL and the two PPUSCROLL values the frame's scroll write wrote, which the NMI writes back.
        internal const ushort Control = Phase + 1;
        internal const ushort ScrollX = Control + 1;
        internal const ushort ScrollY = ScrollX + 1;
        // The last of the lines the kept scroll shows above row 0, which the picture hides, or 0 (#4096); and nonzero from
        // the arming until the interrupt above row 0's first line, which then arms the split's.
        internal const ushort LastHiddenLine = ScrollY + 1;
        internal const ushort Hides = LastHiddenLine + 1;
        // Nonzero from the NMI that follows a picture which rendered, so the frame's scroll write may set PPUMASK for the
        // scroll it keeps; 0 from one that follows a picture which did not, or from the activation's blanking.
        internal const ushort Rendered = Hides + 1;
        internal const int Bytes = 7;
    }

    internal static class Banking
    {
        internal const ushort Mmc3R6Shadow = VBlankScroll.Y + 1;
        internal const ushort Mmc3R7Shadow = Mmc3R6Shadow + 1;
        // Pending MMC3 R0 CHR page a draw selects, latched right after OAM DMA (#4571).
        internal const ushort Mmc3R0Shadow = Interrupts.FramePending + 1;
    }

    // Whether a frame wait that wrote the name tables with rendering off left it off for the next frame boundary's
    // vertical blank, which turns it on (INesHardwarePrimitives.EmitHoldRenderingOff), in a program whose frame boundary
    // publishes a held screen.
    internal static class RenderingHold
    {
        internal const byte Held = 0xFF;
    }

    // tilemap_set with run-time arguments (#1806), touched only by a program that makes one: the queue of name-table
    // writes the next frame boundary makes, each the address (high, low) and the tile, and the count of its bytes, in
    // the selected tiles, past the few its animation keeps (TransferScratch.SelectedTilesCapacityBesideTilemapWrites).
    internal static class TilemapWrites
    {
        internal const int Capacity = 8;
        internal const int EntryBytes = 3;
        internal const int Bytes = Capacity * EntryBytes + 1;
        internal const ushort Entries = TransferScratch.SelectedTilesBase + TransferScratch.SelectedTilesCapacityBesideTilemapWrites;
        internal const ushort Count = Entries + Capacity * EntryBytes;
    }

    // The PPUCTRL and PPUSCROLL values the next frame boundary writes: the scroll as the last camera application
    // captured it, which the sprites that boundary publishes were drawn with (#1566).
    internal static class VBlankScroll
    {
        internal const ushort Control = 0x0300;
        internal const ushort X = Control + 1;
        internal const ushort Y = X + 1;
    }

    internal static class Pad
    {
        // pad_read's snapshot of the controller, and a second one it compares it with when a DMC fetch may corrupt a read.
        internal const byte Read = 0xFD;
        internal const byte Check = 0xFE;
    }

    // The cartridge RAM's routines' pointers (#3743), in the main thread's transient scratch, which the NMI handler leaves
    // alone: the place in the RAM, or a copy's destination, in the word scratch, and a copy's source in the pair the
    // column prepare's frame pointer also takes.
    internal static class BatteryRam
    {
        internal const byte PlaceLow = Runtime.IndexScratch;
        internal const byte PlaceHigh = Runtime.ExpressionScratch;
        internal const byte FromLow = Runtime.TransferLow;
        internal const byte FromHigh = Runtime.TransferHigh;
    }

    internal static class Runtime
    {
        // A byte of scratch any routine may take while it calls none that takes it too: the audio's APU write keeps Y in it, and
        // the libraries' routines a count, a frame or a high byte.
        internal const byte ByteScratch = 0xF8;
        internal const byte TransferLow = 0xF9;
        internal const byte TransferHigh = 0xFA;
        internal const byte IndexScratch = 0xFB;
        internal const byte ExpressionScratch = 0xFC;
        // The frame steps the gameplay took, which tests and benchmarks count.
        internal const ushort GameplayTickCount = Banking.Mmc3R0Shadow + 1;
    }

    internal static class Sprite
    {
        internal const ushort OamShadow = 0x0200;
    }

    internal static class TransferScratch
    {
        // Placement anchors are not projected as named addresses.
        internal const int Base = Runtime.GameplayTickCount + 1;
        internal const int SelectedTilesCapacity = 256;
        // A program that sets tile-map cells at run time keeps their queue past its animation's selected tiles, which
        // are at most this many: the frame scratch, the current tiles and the visibility flags.
        internal const int SelectedTilesCapacityBesideTilemapWrites = 5;
        internal const int Bytes = SelectedTilesBase + SelectedTilesCapacity - Base;

        internal const ushort PendingCommit = Base;
        // The last, so that the bytes past those a program's animation writes go to the libraries' blocks (FreeWorkRam).
        internal const ushort SelectedTilesBase = PendingCommit + 1;
    }

    // The NMI's frame flag: the frame boundary sets it, and a wait for the next frame clears it and polls it.
    internal static class Interrupts
    {
        internal const ushort FramePending = Banking.Mmc3R7Shadow + 1;
    }

    internal static RuntimeRamRange ValidateUserLocalBytes(int localBytes) => Map.ValidateUserLocalBytes(localBytes);

    /// <summary>
    /// The bytes of <c>$0300-$07FF</c> no state of the target's uses, for the libraries' blocks: one run from the end of
    /// the selected tiles a program's animation writes (<paramref name="selectedTiles"/>), or of the queue of cell writes
    /// past them when it queues cell writes, to the end of CPU RAM.
    /// </summary>
    internal static RuntimeRamRange FreeWorkRam(int selectedTiles, bool queuesCellWrites)
    {
        var start = Math.Max(
            TransferScratch.SelectedTilesBase + selectedTiles,
            queuesCellWrites ? TilemapWrites.Entries + TilemapWrites.Bytes : 0);
        return new RuntimeRamRange(WorkRamName, checked((ushort)start), Ram.EndExclusive - start);
    }
}
