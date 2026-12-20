namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class NesRamAllocatorTests
{
    private static readonly RuntimeRamRange ZeroPage = new("user zero-page locals", 0x0000, 0x00DE);
    private static readonly RuntimeRamRange StackPage = new("user stack-page storage", 0x0107, 0x00B9);
    private static readonly RuntimeRamRange PrgRam = new("cartridge PRG-RAM", 0x6000, 0x2000);

    private static NesRamAllocator WithFree(ushort start = 0x0300, int length = 0) =>
        new(ZeroPage, StackPage, new RuntimeRamRange("free", start, length));

    [Fact]
    public void Work_ram_blocks_take_the_first_free_bytes_that_hold_them_aligned_and_leave_the_gaps_free()
    {
        var ram = WithFree(0x06EC, 0x40).ForLibrary("Test.Library");

        var big = ram.Allocate("big", 8);
        var aligned = ram.Allocate("aligned", 16, alignment: 16);
        var small = ram.Allocate("small", 3);
        var after = ram.Allocate("after", 12);

        Assert.Equal((0x06EC, 0x0700, 0x06F4, 0x0710), (big.Start, aligned.Start, small.Start, after.Start));
    }

    [Fact]
    public void A_work_ram_block_without_room_fails_naming_its_library_and_the_block()
    {
        var ram = WithFree(0x06F1, 20).ForLibrary("Test.Library");

        var failure = Assert.Throws<CapacityExceededException>(() => ram.Allocate("edge_list", 17, alignment: 16));

        Assert.Equal((17L, 5L), (failure.Requested, failure.Capacity));
        Assert.Contains("Library 'Test.Library' needs these contiguous bytes for its block 'edge_list'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Zero_page_blocks_come_off_the_top_of_the_locals()
    {
        var allocator = WithFree();
        var ram = allocator.ForLibrary("Test.Library");

        var first = ram.Allocate("pointer", 2, space: NesRamSpace.ZeroPage);
        var second = ram.Allocate("aligned", 3, alignment: 4, space: NesRamSpace.ZeroPage);
        var (locals, storage) = allocator.TakeUserStorage();

        Assert.Equal((0x00DC, 0x00D8), (first.Start, second.Start));
        Assert.Equal((0x0000, 0x00D8), (locals.Start, locals.Length));
        Assert.Equal(StackPage, storage);
    }

    [Fact]
    public void Prg_ram_blocks_come_off_the_start_of_the_user_storage_kept_there()
    {
        var allocator = new NesRamAllocator(ZeroPage, PrgRam, new RuntimeRamRange("free", 0x0300, 0), userStorageIsPrgRam: true);
        var ram = allocator.ForLibrary("Test.Library");

        ram.Allocate("odd", 3, space: NesRamSpace.PrgRam);
        var aligned = ram.Allocate("table", 32, alignment: 32, space: NesRamSpace.PrgRam);
        var (_, storage) = allocator.TakeUserStorage();

        Assert.Equal(0x6020, aligned.Start);
        Assert.Equal((0x6040, 0x1FC0), (storage.Start, storage.Length));
        Assert.Throws<CapacityExceededException>(() => WithFree().ForLibrary("Test.Library").Allocate("none", 1, space: NesRamSpace.PrgRam));
    }

    // The locals take what the libraries leave, so a later block there would share its bytes with a variable.
    [Fact]
    public void Once_the_locals_took_their_storage_only_work_ram_can_be_reserved()
    {
        var allocator = WithFree(0x06EC, 8);
        var ram = allocator.ForLibrary("Test.Library");
        allocator.TakeUserStorage();

        Assert.Throws<InternalCompilerError>(() => ram.Allocate("late", 1, space: NesRamSpace.ZeroPage));
        Assert.Throws<InternalCompilerError>(() => ram.Allocate("late", 1, space: NesRamSpace.PrgRam));
        Assert.Equal(0x06EC, ram.Allocate("late", 1).Start);
    }

    [Fact]
    public void Each_library_names_its_own_blocks_and_publishes_them_with_their_symbols()
    {
        var allocator = WithFree(0x06EC, 8);
        var ram = allocator.ForLibrary("Test.Library");
        ram.Allocate("state", 2, symbols: [new("state.Head", 0), new("state.Tail", 1)]);
        ram.Allocate("pointer", 2, alignment: 2, space: NesRamSpace.ZeroPage);
        allocator.ForLibrary("Other.Library").Allocate("state", 1);

        Assert.Throws<ArgumentException>(() => ram.Allocate("state", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ram.Allocate("odd", 1, alignment: 3));
        Assert.Equal(
            [
                new ReservedRamBlock("Test.Library", "state", "RAM", 0x06EC, 2, 1),
                new ReservedRamBlock("Test.Library", "pointer", "ZP", 0x00DC, 2, 2),
                new ReservedRamBlock("Other.Library", "state", "RAM", 0x06EE, 1, 1),
            ],
            allocator.ToReservedBlocks());
        Assert.Equal(
            [("Test.Library.state", (ushort)0x06EC), ("state.Head", (ushort)0x06EC), ("state.Tail", (ushort)0x06ED), ("Test.Library.pointer", (ushort)0x00DC), ("Other.Library.state", (ushort)0x06EE)],
            allocator.Symbols());
    }
}
