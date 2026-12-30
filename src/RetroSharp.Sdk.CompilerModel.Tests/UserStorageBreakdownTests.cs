namespace RetroSharp.Sdk.CompilerModel.Tests;

using Xunit;

/// <summary>
/// How the user-local reserve is grouped by what each byte is for, as the declarations say of each variable
/// (<see cref="StorageOrigin"/>), and the error that lists those groups when the reserve runs out.
/// </summary>
public sealed class UserStorageBreakdownTests
{
    private const int Start = 0x100;
    private const int Capacity = 32;

    // game.pool is a pool of the group Portable2D declares for ActorSlots, and level.spawns, standing for the SDK's static
    // field of Tiled spawn state whatever its name, a variable of the group it declares for ActorSpawns, which has no slots.
    private const string Pool = "game.pool";
    private const string SpawnState = "level.spawns";

    private static readonly UserStorageGroup ActorSlots = new("ActorSlots pool", "slots");
    private static readonly UserStorageGroup Spawns = new("Tiled spawn state", null);
    private static readonly StorageOrigin.Pool PoolOrigin = new(ActorSlots, Pool);
    private static readonly StorageOrigin SpawnOrigin = new StorageOrigin.State(Spawns, SpawnState);

    // Bytes 0..16 of the reserve: a two-slot pool of a three-byte union whose cases overlap, Tiled spawn state, an
    // inventory whose array is called slots, a variable, three temporaries and two unnamed bytes. One variable lies
    // below the reserve and one past what it used.
    private static readonly (UserStorageVariable Variable, StorageOrigin Origin)[] Allocated =
    [
        (new("game.pool.slots[0].__rs_union_tag", Start, 1), Slot(0)),
        (new("game.pool.slots[0].__rs_union_case_0_x", Start + 1, 2), Slot(0)),
        (new("game.pool.slots[0].__rs_union_case_1_x", Start + 1, 2), Slot(0)),
        (new("game.pool.slots[1].__rs_union_tag", Start + 3, 1), Slot(1)),
        (new("game.pool.slots[1].__rs_union_case_0_x", Start + 4, 2), Slot(1)),
        (new(SpawnState + ".origin[0]", Start + 6, 1), SpawnOrigin),
        (new(SpawnState + ".origin[1]", Start + 7, 1), SpawnOrigin),
        (new(SpawnState + ".claimed", Start + 8, 1), SpawnOrigin),
        (new("game.bag.slots[0].a", Start + 9, 1), StorageOrigin.Variable),
        (new("game.x", Start + 10, 2), StorageOrigin.Variable),
        (new("$substitution_Update_0_slot", Start + 12, 1), new StorageOrigin.InlinedLocal("Update")),
        (new("$inline_3_$substitution___rs_sdk_Place_0_low", Start + 13, 1), new StorageOrigin.InlinedLocal(null)),
        (new("$element_offset_0", Start + 14, 1), StorageOrigin.CompilerTemporary),
        (new("fixed", Start - 1, 1), StorageOrigin.Variable),
        (new("beyond", Start + 17, 1), StorageOrigin.Variable),
    ];

    private const int UsedBytes = 17;

    private static StorageOrigin Slot(int slot) => PoolOrigin.OfField("slots", isArray: true).OfElement(slot);

    private static UserStorageVariable[] Variables((UserStorageVariable Variable, StorageOrigin Origin)[] allocated) =>
        allocated.Select(entry => entry.Variable).ToArray();

    private static Dictionary<string, StorageOrigin> Origins((UserStorageVariable Variable, StorageOrigin Origin)[] allocated) =>
        allocated.ToDictionary(entry => entry.Variable.Name, entry => entry.Origin, StringComparer.Ordinal);

    private static UserStorageBreakdown Create(int usedBytes, int capacity, (UserStorageVariable Variable, StorageOrigin Origin)[] allocated) =>
        UserStorageBreakdown.Create(usedBytes, capacity, Start, Variables(allocated), Origins(allocated));

    [Fact]
    public void Each_used_byte_belongs_to_one_group()
    {
        var breakdown = Create(UsedBytes, Capacity, Allocated);

        Assert.Equal(new PoolStorage(ActorSlots.Name, Pool, Slots: 2, BytesPerSlot: 3, Bytes: 6), Assert.Single(breakdown.Pools));
        Assert.Equal([new StateStorage(Spawns.Name, SpawnState, 3)], breakdown.States);
        Assert.Equal(3, breakdown.VariableBytes);
        Assert.Equal(3, breakdown.TemporaryBytes);
        Assert.Equal(2, breakdown.UnnamedBytes);
        Assert.Equal(Capacity - UsedBytes, breakdown.FreeBytes);
    }

    [Fact]
    public void A_variable_the_declarations_gave_no_origin_is_an_internal_error()
    {
        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            UserStorageBreakdown.Create(1, Capacity, Start, [new UserStorageVariable("x", Start, 1)], new Dictionary<string, StorageOrigin>()));

        Assert.Contains("'x'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_byte_locals_share_counts_once_for_a_pool_then_a_variable_then_a_temporary()
    {
        // Locals whose lifetimes do not overlap share bytes (#1433): a temporary of an inlined call
        // that ended before the pool and the variable were declared lies under both of them, and
        // two temporaries of sibling calls share a byte of their own.
        (UserStorageVariable, StorageOrigin)[] allocated =
        [
            (new("$substitution_Init_0_scratch", Start, 3), new StorageOrigin.InlinedLocal("Init")),
            (new("game.pool.slots[0].x", Start, 2), Slot(0)),
            (new("game.x", Start + 2, 1), StorageOrigin.Variable),
            (new("first", Start + 3, 1), StorageOrigin.CompilerTemporary),
            (new("second", Start + 3, 1), new StorageOrigin.InlinedLocal(null)),
        ];

        var breakdown = Create(4, Capacity, allocated);

        Assert.Equal(new PoolStorage(ActorSlots.Name, Pool, Slots: 1, BytesPerSlot: 2, Bytes: 2), Assert.Single(breakdown.Pools));
        Assert.Equal(1, breakdown.VariableBytes);
        Assert.Equal(1, breakdown.TemporaryBytes);
        Assert.Equal(0, breakdown.UnnamedBytes);
        Assert.Equal(4, breakdown.Pools.Sum(pool => pool.Bytes) + breakdown.VariableBytes + breakdown.TemporaryBytes);
    }

    [Fact]
    public void A_pool_s_own_fields_beside_its_slots_count_once_with_the_pool()
    {
        // Two two-byte slots, the pool's own byte (the slot its draw starts with, #1373), and a
        // field of the game's own generic, which is no pool.
        var start = PoolOrigin.OfField("start", isArray: false);
        (UserStorageVariable, StorageOrigin)[] allocated =
        [
            (new("game.pool.slots[0].x", Start, 2), Slot(0)),
            (new("game.pool.slots[1].x", Start + 2, 2), Slot(1)),
            (new("game.pool.start", Start + 4, 1), start),
            (new("game.bag.count", Start + 5, 1), StorageOrigin.Variable),
        ];

        var breakdown = Create(6, Capacity, allocated);

        Assert.Equal(new PoolStorage(ActorSlots.Name, Pool, Slots: 2, BytesPerSlot: 2, Bytes: 4, FieldBytes: 1), Assert.Single(breakdown.Pools));
        Assert.Equal(1, breakdown.VariableBytes);
        Assert.Contains("ActorSlots pool 'game.pool' 2 slots × 2 bytes = 4 bytes plus 1 byte of its own fields", breakdown.Summary(), StringComparison.Ordinal);
        Assert.Equal(
            ("the field 'start' of the ActorSlots pool 'game.pool'", PoolOrigin),
            UserStorageBreakdown.Describe(UserStorageRequest.Variable("game.pool.start", 1, start)));
    }

    [Fact]
    public void A_member_is_in_the_pool_or_spawn_state_its_outermost_aggregate_is_in()
    {
        Assert.Equal(new StorageOrigin.PoolSlot(PoolOrigin, 1), Slot(1).OfField("body", isArray: false).OfField("x", isArray: false));
        Assert.Equal(new StorageOrigin.PoolField(PoolOrigin, "a.b"), PoolOrigin.OfField("a", isArray: false).OfField("b", isArray: false));
        Assert.Equal(new StorageOrigin.PoolField(PoolOrigin, "slots"), PoolOrigin.OfField("slots", isArray: false));
        Assert.Equal(StorageOrigin.Variable, StorageOrigin.Variable.OfField("slots", isArray: true).OfElement(0));
        Assert.Equal(Slot(0), Slot(0).OfAggregate("game.pool.slots[0].inner", ActorSlots));
        Assert.Equal(SpawnOrigin, SpawnOrigin.OfField("origin", isArray: true).OfElement(3));
        Assert.Equal(SpawnOrigin, StorageOrigin.Variable.OfAggregate(SpawnState, Spawns));
        var libraryField = new StorageOrigin.State("owner");
        Assert.Equal(libraryField, libraryField.OfAggregate("owner.contents", null));
        Assert.Equal(PoolOrigin, libraryField.OfAggregate(Pool, ActorSlots));
        Assert.Equal(SpawnOrigin, libraryField.OfAggregate(SpawnState, Spawns));
        Assert.Equal(SpawnOrigin, SpawnOrigin.OfAggregate(Pool, ActorSlots));
        Assert.Equal(
            new StorageOrigin.Pool(ActorSlots, "pool"),
            new StorageOrigin.InlinedLocal("Walk").OfAggregate("pool", ActorSlots));
        Assert.Equal(StorageOrigin.CompilerTemporary, StorageOrigin.CompilerTemporary.OfAggregate("copy", null));
    }

    [Fact]
    public void A_group_is_named_and_its_slots_found_as_its_library_declares_them()
    {
        // Another library's two pool groups, a bullet pool whose slots are its array items, with an array called slots of
        // its own, and a drone bay, and two caches of a group it shows whole.
        var bullets = new StorageOrigin.Pool(new UserStorageGroup("bullet pool", "items"), "game.shots");
        var drones = new StorageOrigin.Pool(new UserStorageGroup("drone bay", "units"), "game.drones");
        var caches = new UserStorageGroup("path cache", null);
        var paths = new StorageOrigin.State(caches, "level.paths");
        var items = bullets.OfField("items", isArray: true);
        (UserStorageVariable, StorageOrigin)[] allocated =
        [
            (new("game.shots.items[0].x", Start, 2), items.OfElement(0)),
            (new("game.shots.items[1].x", Start + 2, 2), items.OfElement(1)),
            (new("game.shots.slots", Start + 4, 1), bullets.OfField("slots", isArray: true)),
            (new("level.paths.next", Start + 5, 3), paths.OfField("next", isArray: false)),
            (new("level.roads.next", Start + 8, 2), new StorageOrigin.State(caches, "level.roads")),
            (new("game.drones.units[0]", Start + 10, 1), drones.OfField("units", isArray: true).OfElement(0)),
        ];

        var breakdown = Create(11, Capacity, allocated);

        Assert.Equal(
            [
                new PoolStorage("drone bay", "game.drones", Slots: 1, BytesPerSlot: 1, Bytes: 1),
                new PoolStorage("bullet pool", "game.shots", Slots: 2, BytesPerSlot: 2, Bytes: 4, FieldBytes: 1),
            ],
            breakdown.Pools);
        Assert.Equal([new StateStorage("path cache", "level.paths", 3), new StateStorage("path cache", "level.roads", 2)], breakdown.States);
        // Summary lists largest pools first (bullet pool 5 bytes before drone bay 1 byte), then largest library states.
        Assert.Equal(
            "bullet pool 'game.shots' 2 slots × 2 bytes = 4 bytes plus 1 byte of its own fields; " +
            "drone bay 'game.drones' 1 slot × 1 byte = 1 byte; path cache 5 bytes",
            breakdown.Summary());
        Assert.Equal(
            ("slot 1 of the bullet pool 'game.shots'", bullets),
            UserStorageBreakdown.Describe(UserStorageRequest.Variable("game.shots.items[1].x", 2, items.OfElement(1))));
        Assert.Equal(("the path cache", (StorageOrigin.Pool?)null), UserStorageBreakdown.Describe(UserStorageRequest.Variable("level.paths.next", 3, paths)));

        // When the bullet pool overflows a single-region reserve, the whole breakdown puts it first and uses its group in the remedy.
        var storage = new ScopedLocalStorage(Start, capacity: 12);
        var allocatedList = new List<UserStorageVariable>();
        var originsMap = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);
        foreach (var (variable, origin) in allocated)
        {
            var addr = storage.Allocate(variable.Size, StoragePlacement.Extended, UserStorageRequest.Variable(variable.Name, variable.Size, origin));
            allocatedList.Add(new UserStorageVariable(variable.Name, addr, variable.Size));
            originsMap[variable.Name] = origin;
        }

        var extraReq = UserStorageRequest.Variable("game.shots.items[2].x", 2, items.OfElement(2));
        var extraAddr = storage.Allocate(2, StoragePlacement.Extended, extraReq);
        allocatedList.Add(new UserStorageVariable("game.shots.items[2].x", extraAddr, 2));
        originsMap["game.shots.items[2].x"] = items.OfElement(2);

        var message = CapacityExceededException.UserRamExhausted("Test", "RAM", storage, allocatedList, originsMap).Message;
        Assert.StartsWith(
            "Test user-locals is exhausted: the program needs 13 bytes, but its capacity is 12 bytes (1 byte to free). " +
            "In all, 13 bytes are needed: bullet pool 'game.shots' 3 slots × 2 bytes = 6 bytes plus 1 byte of its own fields; " +
            "drone bay 'game.drones' 1 slot × 1 byte = 1 byte; path cache 5 bytes. " +
            "The first request past the limit, 2 bytes for slot 2 of the bullet pool 'game.shots', did not fit.",
            message,
            StringComparison.Ordinal);
        Assert.EndsWith(
            "Each bullet pool costs its slot bytes once per slot: fewer slots, or a smaller slot type, frees them.",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_request_says_what_it_is_for_without_the_sdk_s_internal_names()
    {
        Assert.Equal(
            ("the 4 slots of 10 bytes of the ActorSlots pool 'game.pool'", PoolOrigin),
            UserStorageBreakdown.Describe(UserStorageRequest.Array("game.pool.slots", 4, 10, PoolOrigin.OfField("slots", isArray: true))));
        Assert.Equal(
            ("the array 'game.bag.slots' of 3 elements of 1 byte", (StorageOrigin.Pool?)null),
            UserStorageBreakdown.Describe(UserStorageRequest.Array("game.bag.slots", 3, 1, StorageOrigin.Variable)));
        Assert.Equal(
            ("2 elements of 1 byte of slot 1 of the ActorSlots pool 'game.pool'", PoolOrigin),
            UserStorageBreakdown.Describe(UserStorageRequest.Array("game.pool.slots[1].a", 2, 1, Slot(1))));
        Assert.Equal(
            ("2 elements of 10 bytes of the ActorSlots pool 'game.pool'", PoolOrigin),
            UserStorageBreakdown.Describe(UserStorageRequest.Array(Pool, 2, 10, PoolOrigin)));
        Assert.Equal(
            ("a temporary of inlined 'Walk_2_x'", (StorageOrigin.Pool?)null),
            UserStorageBreakdown.Describe(UserStorageRequest.Array("$substitution_Walk_2_x_4_footY", 8, 1, new StorageOrigin.InlinedLocal("Walk_2_x"))));
        Assert.Equal(
            ("a compiler temporary", (StorageOrigin.Pool?)null),
            UserStorageBreakdown.Describe(UserStorageRequest.Array("$temp_arr", 4, 2, StorageOrigin.CompilerTemporary)));
        Assert.Equal(("slot 1 of the ActorSlots pool 'game.pool'", PoolOrigin), Describe("game.pool.slots[1].x", Slot(1)));
        Assert.Equal(("the Tiled spawn state", (StorageOrigin.Pool?)null), Describe(SpawnState + ".claimed", SpawnOrigin));
        Assert.Equal(("a temporary of inlined 'Walk_2_x'", (StorageOrigin.Pool?)null), Describe("$substitution_Walk_2_x_4_footY", new StorageOrigin.InlinedLocal("Walk_2_x")));
        Assert.Equal(("a temporary of an inlined SDK call", (StorageOrigin.Pool?)null), Describe("$substitution___rs_sdk_Place_11_actor0.originX", new StorageOrigin.InlinedLocal(null)));
        Assert.Equal(("a compiler temporary", (StorageOrigin.Pool?)null), Describe("$element_offset_0", StorageOrigin.CompilerTemporary));
        Assert.Equal(("the variable 'game.bag.slots[0].a'", (StorageOrigin.Pool?)null), Describe("game.bag.slots[0].a", StorageOrigin.Variable));
        Assert.Equal(("unnamed scratch", (StorageOrigin.Pool?)null), UserStorageBreakdown.Describe(UserStorageRequest.Scratch(7)));

        static (string, StorageOrigin.Pool?) Describe(string name, StorageOrigin origin) => UserStorageBreakdown.Describe(UserStorageRequest.Variable(name, 1, origin));
    }

    [Fact]
    public void A_pool_the_reserve_ran_out_inside_states_its_full_slots_and_the_part_of_the_last()
    {
        // Twelve full slots of 14 bytes and 2 bytes of slot 12.
        var allocated = Enumerable.Range(0, 13)
            .SelectMany(slot => Enumerable.Range(0, slot < 12 ? 7 : 1)
                .Select(field => (new UserStorageVariable($"game.pool.slots[{slot}].f{field}", Start + slot * 14 + field * 2, 2), Slot(slot))))
            .ToArray();

        var breakdown = Create(170, 224, allocated);

        Assert.Equal(new PoolStorage(ActorSlots.Name, Pool, 13, 14, 170), Assert.Single(breakdown.Pools));
        Assert.Equal(
            "ActorSlots pool 'game.pool' 12 full slots of 14 bytes and 2 bytes of slot 12 = 170 bytes",
            breakdown.Summary());
    }

    [Fact]
    public void Single_region_overflow_lists_the_whole_need_largest_pools_and_states_first_before_the_remedy()
    {
        // A single-region reserve of 22 bytes that overflows across two requests (2 bytes then 4 more = 27 bytes total).
        // Includes two library state groups (larger alphabetically later) smaller than named variables so the test
        // proves largest library states come first and precede named variables.
        var sceneMemory = new UserStorageGroup("scene memory", null);
        var sceneOrigin = new StorageOrigin.State(sceneMemory, "level.scene");
        var storage = new ScopedLocalStorage(Start, capacity: 22);
        var items = new List<UserStorageVariable>();
        var origins = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);
        void Add(string name, int size, StorageOrigin origin, StoragePlacement placement = StoragePlacement.Scalar)
        {
            var addr = storage.Allocate(size, placement, UserStorageRequest.Variable(name, size, origin));
            items.Add(new UserStorageVariable(name, addr, size));
            origins[name] = origin;
        }

        Add("game.pool.slots[0].x", 3, Slot(0), StoragePlacement.Extended);
        Add("game.pool.slots[1].x", 3, Slot(1), StoragePlacement.Extended);
        Add(SpawnState + ".claimed", 2, SpawnOrigin, StoragePlacement.Extended);
        Add("level.scene.cells", 4, sceneOrigin, StoragePlacement.Extended);
        Add("game.x", 4, StorageOrigin.Variable);
        Add("$substitution_Update_0_slot", 3, new StorageOrigin.InlinedLocal("Update"), StoragePlacement.Temporary);
        storage.Allocate(2, StoragePlacement.Temporary, UserStorageRequest.Scratch(2)); // 2 unnamed bytes -> 21 used
        // Crossing request: 2 bytes -> 23 > 22
        Add("game.counter", 2, StorageOrigin.Variable);
        // Second request past capacity: 4 more bytes -> 27 total
        Add("game.extra", 4, StorageOrigin.Variable);

        var exception = CapacityExceededException.UserRamExhausted("Test", "RAM", storage, items, origins);

        Assert.Equal(CapacityResources.UserLocalsName, exception.Resource);
        Assert.Equal(27, exception.Requested);
        Assert.Equal(22, exception.Capacity);
        var breakdown = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        Assert.Equal(Pool, Assert.Single(breakdown.Pools).Name);
        Assert.Equal(0, breakdown.FreeBytes);
        Assert.Equal(10, breakdown.VariableBytes);
        Assert.StartsWith(
            "Test user-locals is exhausted: the program needs 27 bytes, but its capacity is 22 bytes (5 bytes to free). " +
            "In all, 27 bytes are needed: ActorSlots pool 'game.pool' 2 slots × 3 bytes = 6 bytes; " +
            "scene memory 4 bytes; Tiled spawn state 2 bytes; named variables 10 bytes; temporaries of inlined calls 3 bytes; " +
            "unnamed scratch 2 bytes. " +
            "The first request past the limit, 2 bytes for the variable 'game.counter', did not fit. " +
            "user-locals, the RAM reserve",
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("__rs_", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("needs at least", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "Each ActorSlots pool costs its slot bytes once per slot: fewer slots, or a smaller slot type, frees them.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_array_called_slots_that_is_no_pool_gets_no_pool_remedy()
    {
        var storage = new ScopedLocalStorage(Start, capacity: Capacity);
        var request = UserStorageRequest.Array("bag.slots", 20, 2, StorageOrigin.Variable);
        var baseAddress = storage.Allocate(40, StoragePlacement.Extended, request);
        var variables = Enumerable.Range(0, 20)
            .Select(i => new UserStorageVariable($"bag.slots[{i}]", baseAddress + i * 2, 2))
            .ToArray();
        var origins = variables.ToDictionary(v => v.Name, _ => (StorageOrigin)StorageOrigin.Variable, StringComparer.Ordinal);

        var exception = CapacityExceededException.UserRamExhausted("Test", "RAM", storage, variables, origins);

        Assert.Equal(40, exception.Requested);
        Assert.Contains("for the array 'bag.slots' of 20 elements of 2 bytes", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ActorSlots", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_region_extended_overflow_reports_whole_need_across_multiple_pools_largest_first()
    {
        // Extended overflow past two pools: total user-storage = 20 + 20 + 30 = 70 bytes (46 over 24), user-locals = 4 of 16.
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, extendedStart: 0xD000, extendedCapacity: 24);
        var scalarAddr = storage.Allocate(4, StoragePlacement.Scalar, UserStorageRequest.Variable("game.x", 4, StorageOrigin.Variable));
        var poolAddr = storage.Allocate(20, StoragePlacement.Extended, UserStorageRequest.Array("game.pool.slots", 2, 10, PoolOrigin.OfField("slots", isArray: true)));
        var moreOrigin = new StorageOrigin.Pool(ActorSlots, "game.more");
        var moreAddr = storage.Allocate(20, StoragePlacement.Extended, UserStorageRequest.Array("game.more.slots", 2, 10, moreOrigin.OfField("slots", isArray: true)));
        var biggestOrigin = new StorageOrigin.Pool(ActorSlots, "game.zbiggest");
        var biggestAddr = storage.Allocate(30, StoragePlacement.Extended, UserStorageRequest.Array("game.zbiggest.slots", 3, 10, biggestOrigin.OfField("slots", isArray: true)));
        UserStorageVariable[] allocated =
        [
            new("game.x", scalarAddr, 4),
            new("game.pool.slots[0].x", poolAddr, 10),
            new("game.pool.slots[1].x", poolAddr + 10, 10),
            new("game.more.slots[0].x", moreAddr, 10),
            new("game.more.slots[1].x", moreAddr + 10, 10),
            new("game.zbiggest.slots[0].x", biggestAddr, 10),
            new("game.zbiggest.slots[1].x", biggestAddr + 10, 10),
            new("game.zbiggest.slots[2].x", biggestAddr + 20, 10),
        ];
        var origins = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal)
        {
            ["game.x"] = StorageOrigin.Variable,
            ["game.pool.slots[0].x"] = Slot(0),
            ["game.pool.slots[1].x"] = Slot(1),
            ["game.more.slots[0].x"] = moreOrigin.OfField("slots", isArray: true).OfElement(0),
            ["game.more.slots[1].x"] = moreOrigin.OfField("slots", isArray: true).OfElement(1),
            ["game.zbiggest.slots[0].x"] = biggestOrigin.OfField("slots", isArray: true).OfElement(0),
            ["game.zbiggest.slots[1].x"] = biggestOrigin.OfField("slots", isArray: true).OfElement(1),
            ["game.zbiggest.slots[2].x"] = biggestOrigin.OfField("slots", isArray: true).OfElement(2),
        };

        var overflow = CapacityExceededException.UserRamExhausted("Test", "WRAM", storage, allocated, origins);

        Assert.Equal(CapacityResources.UserStorageName, overflow.Resource);
        Assert.Equal(70, overflow.Requested);
        Assert.Equal(24, overflow.Capacity);
        Assert.Contains(
            "Test user-storage is exhausted: the program needs 70 bytes, but its capacity is 24 bytes (46 bytes to free; user-locals holds 4 bytes of 16 bytes, 12 bytes left; 74 bytes across both regions).",
            overflow.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "In all, 74 bytes are needed: ActorSlots pool 'game.zbiggest' 3 slots × 10 bytes = 30 bytes; ActorSlots pool 'game.more' 2 slots × 10 bytes = 20 bytes; ActorSlots pool 'game.pool' 2 slots × 10 bytes = 20 bytes; named variables 4 bytes.",
            overflow.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "The first request past the limit, 20 bytes for the 2 slots of 10 bytes of the ActorSlots pool 'game.more', did not fit.",
            overflow.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Two_region_temporary_overflow_deduplicates_sibling_scopes_across_capacity_and_keeps_regions_disjoint()
    {
        var storage = new ScopedLocalStorage(start: 0x0000, capacity: 16, extendedStart: 0x0014, extendedCapacity: 24);
        var xAddr = storage.Allocate(4, StoragePlacement.Scalar, UserStorageRequest.Variable("game.x", 4, StorageOrigin.Variable));
        var poolAddr = storage.Allocate(20, StoragePlacement.Extended, UserStorageRequest.Array("game.pool.slots", 2, 10, PoolOrigin.OfField("slots", isArray: true)));
        storage.Enter();
        var bigTmp = storage.Allocate(16, StoragePlacement.Temporary, UserStorageRequest.Variable("tmp", 16, new StorageOrigin.InlinedLocal("Walk")));
        var moreTmp = storage.Allocate(6, StoragePlacement.Temporary, UserStorageRequest.Variable("tmp2", 6, new StorageOrigin.InlinedLocal("Walk")));
        storage.Leave();
        // Sibling scope fits inside capacity and reuses offsets 4..7 already counted by bigTmp.
        storage.Enter();
        var siblingTmp = storage.Allocate(4, StoragePlacement.Temporary, UserStorageRequest.Variable("sib", 4, new StorageOrigin.InlinedLocal("Run")));
        storage.Leave();
        UserStorageVariable[] allocated =
        [
            new("game.x", xAddr, 4),
            new("game.pool.slots[0].x", poolAddr, 10),
            new("game.pool.slots[1].x", poolAddr + 10, 10),
            new("tmp", bigTmp, 16),
            new("tmp2", moreTmp, 6),
            new("sib", siblingTmp, 4),
        ];
        var origins = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal)
        {
            ["game.x"] = StorageOrigin.Variable,
            ["game.pool.slots[0].x"] = Slot(0),
            ["game.pool.slots[1].x"] = Slot(1),
            ["tmp"] = new StorageOrigin.InlinedLocal("Walk"),
            ["tmp2"] = new StorageOrigin.InlinedLocal("Walk"),
            ["sib"] = new StorageOrigin.InlinedLocal("Run"),
        };

        var overflow = CapacityExceededException.UserRamExhausted("Test", "RAM", storage, allocated, origins);

        Assert.Equal(CapacityResources.UserLocalsName, overflow.Resource);
        Assert.Equal(26, overflow.Requested);
        Assert.Equal(16, overflow.Capacity);
        // Even though locals (0..25) runs past extendedStart (0x0014 = 20), synthetic overflow bases keep them disjoint.
        Assert.Equal(22, overflow.UserStorage!.TemporaryBytes);
        Assert.Equal(20, Assert.Single(overflow.UserStorage.Pools).Bytes);
        Assert.Contains(
            "Test user-locals is exhausted: the program needs 26 bytes, but its capacity is 16 bytes (10 bytes to free; user-storage holds 20 bytes of 24 bytes, 4 bytes left; temporaries stay in user-locals; 46 bytes across both regions).",
            overflow.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Two_region_overflow_of_both_regions_reports_whole_need_and_bytes_to_free_for_each()
    {
        // Extended overflows user-storage, and a scoped Temporary (which cannot spill to user-storage) overflows user-locals.
        var storage = new ScopedLocalStorage(start: 0x0000, capacity: 16, extendedStart: 0x0154, extendedCapacity: 24);
        var s1 = storage.Allocate(4, StoragePlacement.Scalar, UserStorageRequest.Variable("a", 4, StorageOrigin.Variable));
        var e1 = storage.Allocate(30, StoragePlacement.Extended, UserStorageRequest.Array("arr", 30, 1, StorageOrigin.Variable));
        storage.Enter();
        var t1 = storage.Allocate(16, StoragePlacement.Temporary, UserStorageRequest.Variable("tmp", 16, new StorageOrigin.InlinedLocal("Work")));
        storage.Leave();
        UserStorageVariable[] allocated =
        [
            new("a", s1, 4),
            new("arr[0]", e1, 30),
            new("tmp", t1, 16),
        ];
        var origins = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal)
        {
            ["a"] = StorageOrigin.Variable,
            ["arr[0]"] = StorageOrigin.Variable,
            ["tmp"] = new StorageOrigin.InlinedLocal("Work"),
        };

        var overflow = CapacityExceededException.UserRamExhausted("Test", "RAM", storage, allocated, origins);

        Assert.Equal(CapacityResources.UserStorageName, overflow.Resource);
        Assert.Equal(30, overflow.Requested);
        Assert.Equal(24, overflow.Capacity);
        Assert.Contains(
            "Test user-storage is exhausted: the program needs 30 bytes, but its capacity is 24 bytes (6 bytes to free); user-locals is also exhausted: it needs 20 bytes, but its capacity is 16 bytes (4 bytes to free; 50 bytes across both regions).",
            overflow.Message,
            StringComparison.Ordinal);
    }
}
