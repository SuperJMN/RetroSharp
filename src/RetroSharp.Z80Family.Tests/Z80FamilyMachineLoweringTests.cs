namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;
using Xunit;

public sealed class Z80FamilyMachineLoweringTests
{
    [Fact]
    public void Ram_allocator_carves_hram_and_aligned_wram_without_overlap_and_shrinks_storage_layout()
    {
        var storage = new RuntimeRamRange("user storage", 0xD001, 0x0040);
        var fast = new RuntimeRamRange("user fast locals", 0xFFBE, 0x0010);
        var allocator = new Z80FamilyRamAllocator("TestZ80", storage, fast);
        var lib = allocator.ForLibrary("Test.Library");

        var fastSlot = lib.Allocate("fast_flag", 4, alignment: 2, memoryClass: Z80FamilyRamClass.HighRam,
            symbols: [new("fast.lo", 0), new("fast.hi", 1)]);
        var regularSlot = lib.Allocate("state_buf", 10, alignment: 16, memoryClass: Z80FamilyRamClass.WorkRam,
            symbols: [new("state.head", 0), new("state.tail", 9)]);

        Assert.Equal("Test.Library", fastSlot.Library);
        Assert.Equal(Z80FamilyRamClass.HighRam, fastSlot.MemoryClass);
        Assert.Equal((ushort)0xFFBE, fastSlot.Start);
        Assert.Equal(4, fastSlot.Length);
        Assert.Equal(2, fastSlot.Alignment);

        Assert.Equal("Test.Library", regularSlot.Library);
        Assert.Equal(Z80FamilyRamClass.WorkRam, regularSlot.MemoryClass);
        Assert.Equal((ushort)0xD010, regularSlot.Start);
        Assert.Equal(10, regularSlot.Length);
        Assert.Equal(16, regularSlot.Alignment);
        Assert.Equal(0xD01A, allocator.StorageEndExclusive);

        var blocks = allocator.ToReservedBlocks(c => c == Z80FamilyRamClass.HighRam ? "HRAM" : "WRAM");
        Assert.Equal(
            [
                new ReservedRamBlock("Test.Library", "fast_flag", "HRAM", 0xFFBE, 4, 2),
                new ReservedRamBlock("Test.Library", "state_buf", "WRAM", 0xD010, 10, 16),
            ],
            blocks);
        Assert.Equal(
            [("Test.Library.fast_flag", (ushort)0xFFBE), ("fast.lo", (ushort)0xFFBE), ("fast.hi", (ushort)0xFFBF), ("Test.Library.state_buf", (ushort)0xD010), ("state.head", (ushort)0xD010), ("state.tail", (ushort)0xD019)],
            allocator.Symbols());

        var baseLayout = new Z80FamilyStorageLayout(
            new RuntimeRamRange("user locals", 0xC000, 0x0020),
            storage,
            0xFF8A,
            "TestZ80",
            "WRAM",
            fast);
        var updated = allocator.ApplyTo(baseLayout);

        Assert.Equal((ushort)0xD01A, updated.UserStorage!.Value.Start);
        Assert.Equal(0xD041 - 0xD01A, updated.UserStorage!.Value.Length);
        Assert.Equal((ushort)0xFFC2, updated.UserFastLocals!.Value.Start);
        Assert.Equal(0x000C, updated.UserFastLocals!.Value.Length);
    }

    [Fact]
    public void Ram_allocator_apply_to_shrinks_fast_locals_when_no_work_ram_was_reserved()
    {
        var storage = new RuntimeRamRange("user storage", 0xD000, 0x0040);
        var fast = new RuntimeRamRange("user fast locals", 0xFFBE, 0x0010);
        var baseLayout = new Z80FamilyStorageLayout(
            new RuntimeRamRange("user locals", 0xC000, 0x0020),
            storage,
            0xFF8A,
            "TestZ80",
            "WRAM",
            fast);
        var allocator = Z80FamilyRamAllocator.ForLayout(baseLayout);
        allocator.ForLibrary("Test.Library").Allocate("fast_only", 6, memoryClass: Z80FamilyRamClass.HighRam);

        var updated = allocator.ApplyTo(baseLayout);

        Assert.Equal(storage, updated.UserStorage);
        Assert.Equal((ushort)0xFFC4, updated.UserFastLocals!.Value.Start);
        Assert.Equal(0x000A, updated.UserFastLocals!.Value.Length);
    }

    [Fact]
    public void Ram_allocator_enforces_strict_hram_capacity_unsupported_hram_alignment_and_replay_seal()
    {
        var noHram = new Z80FamilyRamAllocator("TestSms", new RuntimeRamRange("user storage", 0xD000, 0x0040)).ForLibrary("Test.Library");
        Assert.Throws<NotSupportedException>(() => noHram.Allocate("hram_only", 1, memoryClass: Z80FamilyRamClass.HighRam));
        Assert.Throws<ArgumentOutOfRangeException>(() => noHram.Allocate("bad_align", 4, alignment: 3));

        var allocator = new Z80FamilyRamAllocator("TestGb", new RuntimeRamRange("user storage", 0xD000, 0x0040), new RuntimeRamRange("user fast locals", 0xFFBE, 6));
        var lib = allocator.ForLibrary("Test.Library");
        var first = lib.Allocate("hot", 4, memoryClass: Z80FamilyRamClass.HighRam);
        Assert.Throws<CapacityExceededException>(() => lib.Allocate("too_big", 3, memoryClass: Z80FamilyRamClass.HighRam));
        Assert.Throws<ArgumentException>(() => lib.Allocate("hot", 1));

        allocator.Seal();
        var replayed = lib.Allocate("hot", 4, memoryClass: Z80FamilyRamClass.HighRam);
        Assert.Equal(first, replayed);
        Assert.Throws<ArgumentException>(() => lib.Allocate("hot", 4, memoryClass: Z80FamilyRamClass.HighRam));
        Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => lib.Allocate("unexpected", 1));

        var drift = new Z80FamilyRamAllocator("TestGb", new RuntimeRamRange("user storage", 0xD000, 0x0040));
        drift.ForLibrary("L").Allocate("buf", 8, alignment: 4);
        drift.Seal();
        Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => drift.ForLibrary("L").Allocate("buf", 10, alignment: 4));
    }

    [Fact]
    public void Ram_allocator_from_capacity_adjusted_layout_preserves_reduced_user_storage_budget()
    {
        var baseLayout = new Z80FamilyStorageLayout(
            new RuntimeRamRange("user locals", 0xC000, 0x0020),
            new RuntimeRamRange("user storage", 0xD000, 0x0100),
            0xFF8A,
            "TestZ80",
            "WRAM");
        var capped = baseLayout.WithCapacity(new Z80FamilyProgramCapacity { UserStorageBytes = 12 });
        var allocator = Z80FamilyRamAllocator.ForLayout(capped);

        var slot = allocator.ForLibrary("Test.Library").Allocate("ext_state", 8);
        Assert.Equal((ushort)0xD000, slot.Start);
        Assert.Throws<CapacityExceededException>(() => allocator.ForLibrary("Test.Library").Allocate("overflow", 5));

        var updated = allocator.ApplyTo(capped);
        Assert.Equal((ushort)0xD008, updated.UserStorage!.Value.Start);
        Assert.Equal(4, updated.UserStorage!.Value.Length);
    }

    [Fact]
    public void Ram_allocator_rejects_overflow_with_capacity_exceeded()
    {
        var allocator = new Z80FamilyRamAllocator("TestZ80", new RuntimeRamRange("user storage", 0xD000, 8));
        allocator.ForLibrary("Test.Library").Allocate("first", 6);

        Assert.Throws<CapacityExceededException>(() => allocator.ForLibrary("Test.Library").Allocate("second", 4));
    }

    [Fact]
    public void A_declared_block_is_reserved_under_its_name_with_its_size_alignment_and_symbols_in_the_class_asked_for()
    {
        var allocator = new Z80FamilyRamAllocator("TestGb", new RuntimeRamRange("user storage", 0xD001, 0x0040), new RuntimeRamRange("user fast locals", 0xFFB1, 0x0040));
        var lib = allocator.ForLibrary("Test.Library");

        var work = lib.Reserve(fields => new DeclaredBlock(fields));
        allocator.ForLibrary("Other.Library").Reserve(fields => new DeclaredBlock(fields), Z80FamilyRamClass.HighRam);

        Assert.Equal((ushort)0xD012, work.Tail);
        Assert.Equal(
            [
                new ReservedRamBlock("Test.Library", "declared", "WorkRam", 0xD010, 3, 16),
                new ReservedRamBlock("Other.Library", "declared", "HighRam", 0xFFC0, 3, 16),
            ],
            allocator.ToReservedBlocks(memoryClass => memoryClass.ToString()));
        Assert.Equal(
            [("Test.Library.declared", (ushort)0xD010), ("probe.Tail", (ushort)0xD012), ("Other.Library.declared", (ushort)0xFFC0), ("probe.Tail", (ushort)0xFFC2)],
            allocator.Symbols());
    }

    [Fact]
    public void Rom_data_allocator_rejects_duplicate_labels_and_resolves_bound_placements()
    {
        var allocator = new Z80FamilyRomDataAllocator();
        allocator.Add(new Z80FamilyRomDataBlob("ext_table", [0x11, 0x22]));

        Assert.Throws<ArgumentException>(() => allocator.Add(new Z80FamilyRomDataBlob("ext_table", [0x33])));
        Assert.False(allocator.TryGetPlacement("ext_table", out _, out _));

        allocator.BindPlacementResolver(label => label == "ext_table" ? (2, 0x4100) : null);

        Assert.True(allocator.TryGetPlacement("ext_table", out var bank, out var address));
        Assert.Equal(2, bank);
        Assert.Equal((ushort)0x4100, address);
        Assert.False(allocator.TryGetPlacement("missing", out _, out _));
    }

    private sealed class DeclaredBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "declared";

        public static int Alignment => 16;

        internal RamField Head { get; } = ram.Field(2);

        internal RamField Tail { get; } = ram.Field(1, "probe");
    }
}
