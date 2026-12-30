namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

// What samples/actor-slots-spawn costs of each target's user-local reserve, and the error a pool
// too large for it gives (#1375). The figures are the sample's own declarations and the layout the
// language and the SDK promise, not a measure of generated code: the pool holds N slots of the
// game's Enemy union, a tag byte plus its larger case (a Bat: three i16, two u8 and a bool), and the spawn state of N slots filled from S spawns of L layers is
// N + S + 2L + 2 bytes (actor-spawns.rcs). The pool's own fields beside its slots take one byte, the
// slot its draw starts with (actor-slots.rcs). The sample, its pool's declared sizes and the pool
// size that does not fit are in ActorSlotsStorageSample.cs, which the CLI's tests build too.
internal static partial class ActorSlotsStorageCases
{
    /// <summary>
    /// The sample's breakdown: one pool of four ten-byte slots and its spawn state (in <paramref name="poolRegion"/>),
    /// the game's fields and inlined temporaries, and each region's groups adding up to its used bytes.
    /// </summary>
    internal static void AssertSampleBreakdown(CapacityReading reading)
    {
        var (locals, userStorage) = (reading.Locals, reading.UserStorage);
        var poolRegion = userStorage ?? locals;
        var pool = Assert.Single(poolRegion.Breakdown.Pools);
        Assert.Equal(Pool, pool.Name);
        Assert.Equal(SampleSlots, pool.Slots);
        Assert.Equal(BytesPerSlot, pool.BytesPerSlot);
        Assert.Equal(SampleSlots * BytesPerSlot, pool.Bytes);
        var states = poolRegion.Breakdown.States;
        Assert.Equal(SpawnStateBytes(SampleSlots), Assert.Single(states, state => state.Group == "Tiled spawn state").Bytes);
        Assert.Contains(states, state => state.Group == "SDK state");
        Assert.Equal(PoolFieldBytes, pool.FieldBytes);
        Assert.True(reading.TotalVariableBytes > 0, "The game's own fields are named variables.");
        Assert.True(reading.TotalTemporaryBytes > 0, "The inlined calls' locals are temporaries.");
        AssertAddsUp(locals.Breakdown, locals.UsedBytes, locals.CapacityBytes);
        if (userStorage is not null)
        {
            Assert.Empty(locals.Breakdown.Pools);
            Assert.Empty(locals.Breakdown.States);
            Assert.Equal(0, userStorage.Breakdown.TemporaryBytes);
            AssertAddsUp(userStorage.Breakdown, userStorage.UsedBytes, userStorage.CapacityBytes);
        }
    }

    /// <summary>Every used byte is in exactly one group, and the free bytes are the rest of the capacity.</summary>
    internal static void AssertAddsUp(UserStorageBreakdown breakdown, int usedBytes, int capacityBytes)
    {
        var grouped = breakdown.Pools.Sum(pool => pool.Bytes + pool.FieldBytes)
            + breakdown.States.Sum(state => state.Bytes)
            + breakdown.VariableBytes
            + breakdown.TemporaryBytes
            + breakdown.UnnamedBytes;
        Assert.Equal(usedBytes, grouped);
        Assert.Equal(capacityBytes - usedBytes, breakdown.FreeBytes);
    }

    /// <summary>
    /// A pool of <see cref="OversizeSlots"/> slots exhausts the reserve, and the error names the
    /// target, the pool with its slots and bytes, and what was left when it ran out.
    /// </summary>
    internal static void AssertOversizePoolError(CapacityExceededException exception, string targetName)
    {
        DiagnosticAssert.Program(exception, DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(CapacityResources.UserLocalsName, exception.Resource);
        Assert.True(exception.Requested > exception.Capacity);
        Assert.Contains($"{targetName} user-locals is exhausted", exception.Message, StringComparison.Ordinal);
        var storage = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        var pool = Assert.Single(storage.Pools);
        Assert.Equal(Pool, pool.Name);
        Assert.Equal(OversizeSlots, pool.Slots);
        Assert.Equal(BytesPerSlot, pool.BytesPerSlot);
        Assert.Equal(OversizeSlots * BytesPerSlot, pool.Bytes);
        Assert.Equal(SpawnStateBytes(OversizeSlots), Assert.Single(storage.States, state => state.Group == "Tiled spawn state").Bytes);
        var usedBytes = (int)exception.Capacity - storage.FreeBytes;
        AssertAddsUp(storage, usedBytes, (int)exception.Capacity);
        Assert.Contains(
            $"ActorSlots pool '{Pool}' {OversizeSlots} slots × {BytesPerSlot} bytes = {OversizeSlots * BytesPerSlot} bytes plus " +
            $"{PoolFieldBytes} byte of its own fields",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains($"Tiled spawn state {SpawnStateBytes(OversizeSlots)} bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("did not fit.", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A pool whose slots alone exhaust the reserve fails at its slots, reporting its full need and
    /// naming the pool first.
    /// </summary>
    internal static void AssertPoolSlotsError(CapacityExceededException exception, string targetName)
    {
        DiagnosticAssert.Program(exception, DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(CapacityResources.UserLocalsName, exception.Resource);
        Assert.Contains($"{targetName} user-locals is exhausted", exception.Message, StringComparison.Ordinal);
        var storage = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        Assert.NotEmpty(storage.Pools);
        Assert.Contains(
            $"The first request past the limit, {SlotsPastTheReserve * BytesPerSlot} bytes for the {SlotsPastTheReserve} slots of " +
            $"{BytesPerSlot} bytes of the ActorSlots pool '{Pool}', did not fit.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.True(
            exception.Message.IndexOf($"'{Pool}'", StringComparison.Ordinal) < exception.Message.IndexOf("The first request past the limit", StringComparison.Ordinal),
            "The largest pool must be quoted first in the whole-program summary.");
    }

    // A pool of a class, laid out one field at a time, as a field of another class; and beside it a
    // class whose array field happens to be called slots, which is no pool.
    internal const string ClassPool = "holder.crates";

    // Crate: four i16 and three one-byte fields.
    internal const int ClassBytesPerSlot = 11;

    internal const int ClassSlots = 4;

    // 23 slots take 253 bytes: past user-locals with the program's other locals, within the 255 an indexed array may span.
    internal const int ClassSlotsPastTheReserve = 23;

    internal static string ClassPoolProgram(int slots) => $$"""
        import RetroSharp.Portable2D;

        struct Crate : IActor
        {
            i16 x;
            i16 y;
            i16 vx;
            i16 vy;
            u8 frame;
            u8 timer;
            bool live;

            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
        }

        struct Holder
        {
            ActorSlots<Crate, {{slots}}> crates;
            u8 count;
        }

        struct Item
        {
            u8 a;
            u8 b;
        }

        struct Inventory
        {
            Item slots[3];
            u8 count;
        }

        void Main()
        {
            Holder holder;
            Inventory bag;
            holder.count = 1;
            holder.crates.slots[holder.count].x = 3;
            bag.slots[1].a = 3;
            bag.count = bag.slots[holder.count].a;
            u8 done = 1;
        }
        """;

    /// <summary>
    /// The class pool is found by its type, with its slots and bytes per slot, and the inventory whose
    /// array is called slots is counted with the named variables.
    /// </summary>
    internal static void AssertClassPoolBreakdown(UserLocalsCapacity locals, UserLocalsCapacity? userStorage)
    {
        var poolRegion = userStorage ?? locals;
        var pool = Assert.Single(poolRegion.Breakdown.Pools);
        Assert.Equal(new PoolStorage("ActorSlots pool", ClassPool, ClassSlots, ClassBytesPerSlot, ClassSlots * ClassBytesPerSlot, PoolFieldBytes), pool);
        // holder.count, bag's three two-byte items and its count, and done.
        var variableBytes = locals.Breakdown.VariableBytes + (userStorage?.Breakdown.VariableBytes ?? 0);
        Assert.True(variableBytes >= 1 + 3 * 2 + 1 + 1, "The inventory's items are named variables, not a pool.");
        AssertAddsUp(locals.Breakdown, locals.UsedBytes, locals.CapacityBytes);
        if (userStorage is not null)
        {
            AssertAddsUp(userStorage.Breakdown, userStorage.UsedBytes, userStorage.CapacityBytes);
        }
    }

    /// <summary>
    /// A program with pools that exceed the user-locals reserve (22 + 10 slots of 11 bytes = 352 bytes): writes every
    /// slot and reads every slot back, recording any mismatch and a checksum of every slot's timer (#1434).
    /// </summary>
    internal const int LargePoolExpectedChecksum = 996;

    internal static string LargePoolRuntimeProgram() => """
        import RetroSharp.Portable2D;

        struct Crate : IActor
        {
            i16 x;
            i16 y;
            i16 vx;
            i16 vy;
            u8 frame;
            u8 timer;
            bool live;

            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
        }

        void Main()
        {
            ActorSlots<Crate, 22> crates;
            ActorSlots<Crate, 10> extra;
            u8 marks[8];
            for (u8 i in 0..8)
            {
                marks[i] = i + 1;
            }
            for (u8 i in 0..22)
            {
                crates.slots[i].x = (i16)i * 17 + 3;
                crates.slots[i].y = (i16)i * 29 + 5;
                crates.slots[i].timer = i + 10;
                crates.slots[i].live = true;
            }
            for (u8 i in 0..10)
            {
                extra.slots[i].x = (i16)i * 13 + 7;
                extra.slots[i].timer = i + 50;
                extra.slots[i].live = true;
            }
            u8 mismatches = 0;
            u16 checksum = 0;
            for (u8 i in 0..22)
            {
                if (crates.slots[i].x != (i16)i * 17 + 3 || crates.slots[i].y != (i16)i * 29 + 5 || crates.slots[i].timer != i + 10 || !crates.slots[i].live)
                {
                    mismatches += 1;
                }
                checksum += crates.slots[i].timer;
            }
            for (u8 i in 0..10)
            {
                if (extra.slots[i].x != (i16)i * 13 + 7 || extra.slots[i].timer != i + 50 || !extra.slots[i].live)
                {
                    mismatches += 1;
                }
                checksum += extra.slots[i].timer;
            }
            for (u8 i in 0..8)
            {
                if (marks[i] != i + 1)
                {
                    mismatches += 1;
                }
            }
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// A program declaring <paramref name="poolCount"/> pools of 23 slots of 11 bytes (253 bytes each)
    /// to fill both user RAM regions past capacity on targets with a WRAM user-storage region.
    /// </summary>
    internal static string OverflowingPoolsProgram(int poolCount)
    {
        var declarations = string.Join("\n", Enumerable.Range(0, poolCount).Select(index => $"    ActorSlots<Crate, {ClassSlotsPastTheReserve}> pool{index};"));
        var touches = string.Join("\n", Enumerable.Range(0, poolCount).Select(index => $"    pool{index}.slots[0].x = 1;"));
        return $$"""
            import RetroSharp.Portable2D;

            struct Crate : IActor
            {
                i16 x;
                i16 y;
                i16 vx;
                i16 vy;
                u8 frame;
                u8 timer;
                bool live;

                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }

            void Main()
            {
            {{declarations}}
            {{touches}}
                u8 done = 1;
            }
            """;
    }

    /// <summary>
    /// A class pool past the reserve fails before any of its fields is placed, naming the pool with
    /// its slots and their bytes, rather than inside one of its slots.
    /// </summary>
    internal static void AssertClassPoolError(CapacityExceededException exception, string targetName)
    {
        DiagnosticAssert.Program(exception, DiagnosticCodes.TargetCapacityExceeded);
        Assert.Contains($"{targetName} user-locals is exhausted", exception.Message, StringComparison.Ordinal);
        var storage = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        Assert.NotEmpty(storage.Pools);
        Assert.Contains(
            $"The first request past the limit, {ClassSlotsPastTheReserve * ClassBytesPerSlot} bytes for the {ClassSlotsPastTheReserve} slots of " +
            $"{ClassBytesPerSlot} bytes of the ActorSlots pool '{ClassPool}', did not fit.",
            exception.Message,
            StringComparison.Ordinal);
    }
}
