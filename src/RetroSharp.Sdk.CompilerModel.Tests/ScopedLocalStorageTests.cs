namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// The user-local reserve is handed out with stack discipline (#1433): sibling scopes share bytes,
/// a live local is never handed out again, and storage that code at any depth uses keeps its bytes.
/// The compilers' tests run programs that rely on each rule.
/// </summary>
public sealed class ScopedLocalStorageTests
{
    private const int Start = 0x80;

    [Fact]
    public void Sibling_scopes_reuse_the_bytes_and_a_live_local_keeps_its_own()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        var live = storage.Allocate(1);
        storage.Enter();
        var first = storage.Allocate(2);
        storage.Leave();
        storage.Enter();
        var second = storage.Allocate(1);
        storage.Enter();
        var nested = storage.Allocate(2);
        storage.Leave();
        storage.Leave();
        storage.Leave();

        Assert.Equal(Start, live);
        Assert.Equal(first, second);
        Assert.NotEqual(live, first);
        Assert.Equal(second + 1, nested);
        Assert.Equal(4, storage.UsedBytes);
    }

    [Fact]
    public void Main_outside_every_scope_allocates_above_every_byte_used_so_far()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.Allocate(3);
        storage.Leave();

        Assert.Equal(Start + 3, storage.Allocate(1));
        storage.Enter();
        Assert.Equal(Start, storage.Allocate(1));
        storage.Leave();
    }

    [Fact]
    public void Pinned_storage_keeps_its_bytes_without_stranding_closed_lower_bytes()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.Allocate(2);
        storage.Enter();
        var pinned = storage.AllocatePinned(1);
        storage.Leave();
        storage.Enter();
        var after = storage.Allocate(1);
        storage.Leave();
        storage.Leave();
        storage.Enter();
        var later = storage.Allocate(1);
        storage.Leave();

        Assert.NotEqual(pinned, after);
        Assert.NotEqual(pinned, later);
        Assert.Equal(Start + 2, pinned);
        Assert.Equal(Start + 3, after);
        Assert.Equal(Start, later);
    }

    // A body runs while its callers' locals are live and no others: it starts above the highest of its calls.
    [Fact]
    public void A_detached_body_starts_above_the_bytes_live_at_each_of_its_calls()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.Allocate(3);
        storage.CallDetachedBody("body");
        storage.Allocate(4);
        storage.Leave();
        storage.Enter();
        storage.Allocate(2);
        storage.CallDetachedBody("body");
        storage.Leave();

        storage.BeginDetachedBody("body");

        Assert.Equal(Start + 3, storage.Allocate(1));
    }

    [Fact]
    public void Two_detached_bodies_that_do_not_call_each_other_share_their_bytes()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Allocate(1);
        storage.CallDetachedBody("first");
        storage.CallDetachedBody("second");

        storage.BeginDetachedBody("first");
        var first = storage.Allocate(4);
        storage.EndDetachedBody();
        storage.BeginDetachedBody("second");
        var second = storage.Allocate(2);

        Assert.Equal(Start + 1, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void A_detached_body_called_from_another_starts_above_the_bytes_its_caller_holds_then()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.CallDetachedBody("caller");
        storage.CallDetachedBody("callee");

        storage.BeginDetachedBody("caller");
        storage.Enter();
        var held = storage.Allocate(3);
        storage.CallDetachedBody("callee");
        storage.Leave();
        storage.EndDetachedBody();
        storage.BeginDetachedBody("callee");

        Assert.Equal(held + 3, storage.Allocate(1));
    }

    // The body's bytes are already chosen, below what this call holds: it would write them.
    [Fact]
    public void A_call_of_a_detached_body_emitted_before_it_from_above_its_bytes_is_a_compiler_error()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.BeginDetachedBody("callee");
        storage.Allocate(1);
        storage.EndDetachedBody();
        storage.BeginDetachedBody("caller");
        storage.Enter();
        storage.Allocate(2);

        Assert.Throws<InternalCompilerError>(() => storage.CallDetachedBody("callee"));
    }

    // A variable of the main program outside every scope lives as long as the program, also when it is declared
    // after the body's last call.
    [Fact]
    public void No_detached_body_shares_a_byte_that_lives_as_long_as_the_program()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.CallDetachedBody("body");
        var late = storage.Allocate(2);

        storage.BeginDetachedBody("body");

        Assert.Equal(late + 2, storage.Allocate(1));
    }

    // Pinned bytes live as long as the program, whichever body runs.
    [Fact]
    public void No_detached_body_shares_a_pinned_byte()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.CallDetachedBody("first");
        storage.CallDetachedBody("second");
        var slot = storage.AllocatePinned(1);

        storage.BeginDetachedBody("first");
        var first = storage.Allocate(4);
        storage.EndDetachedBody();
        storage.BeginDetachedBody("second");
        var pinnedInSecond = storage.AllocatePinned(1);
        var second = storage.Allocate(1);

        Assert.Equal(slot + 1, first);
        Assert.Equal(first + 4, pinnedInSecond);
        Assert.Equal(first, second);
        Assert.NotEqual(pinnedInSecond, second);
    }

    [Fact]
    public void What_follows_a_detached_body_goes_above_it()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.BeginDetachedBody("body");
        storage.Enter();
        var body = storage.Allocate(2);
        storage.Leave();
        storage.EndDetachedBody();

        Assert.Equal(body + 2, storage.Allocate(1));
    }

    [Fact]
    public void A_planned_address_may_not_overlap_a_live_variable_of_another_root()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.RequirePlannedAddressFree("game.x", Start, 2, pinned: false);
        storage.Enter();
        storage.RequirePlannedAddressFree("pos.case_0_x", Start + 2, 2, pinned: false);
        storage.RequirePlannedAddressFree("pos.case_1_y", Start + 2, 1, pinned: false);

        var exception = Assert.Throws<InternalCompilerError>(() => storage.RequirePlannedAddressFree("t", Start + 1, 1, pinned: false));
        Assert.Contains("'game.x'", exception.Message, StringComparison.Ordinal);
        storage.Leave();
        storage.Enter();
        storage.RequirePlannedAddressFree("u", Start + 2, 1, pinned: false);
        storage.Leave();
    }

    [Fact]
    public void A_name_dies_with_its_scope_and_lives_again_only_while_revived()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Declare("game");
        storage.Enter();
        storage.Declare("x");
        storage.DeclarePinned("$slot");
        Assert.False(storage.IsDead("x"));
        storage.Leave();

        Assert.True(storage.IsDead("x"));
        Assert.False(storage.IsDead("game"));
        Assert.False(storage.IsDead("$slot"));
        Assert.True(storage.LivesForProgram("game"));
        Assert.True(storage.LivesForProgram("$slot"));
        Assert.False(storage.LivesForProgram("x"));
    }

    [Fact]
    public void What_a_detached_body_declares_outside_its_scopes_does_not_live_for_the_program()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.BeginDetachedBody("body");
        storage.Declare("local");

        Assert.False(storage.LivesForProgram("local"));
        Assert.False(storage.IsProgramLifetime);
    }

    [Fact]
    public void Extended_storage_prefers_the_second_region_and_falls_back_to_the_first()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 8, extendedStart: 0xD000, extendedCapacity: 10);

        var first = storage.Allocate(6, StoragePlacement.Extended, UserStorageRequest.Scratch(6));
        Assert.Equal(0xD000, first);
        Assert.Equal(6, storage.ExtendedUsedBytes);
        Assert.Equal(0, storage.UsedBytes);
        Assert.False(storage.HasOverflowed);

        // 5 bytes do not fit the 4 left in the second region, so they fall back to the first region.
        var fallback = storage.Allocate(5, StoragePlacement.Extended, UserStorageRequest.Scratch(5));
        Assert.Equal(0xC000, fallback);
        Assert.Equal(5, storage.UsedBytes);
        Assert.Equal(6, storage.ExtendedUsedBytes);
        Assert.False(storage.HasOverflowed);

        // 4 bytes still fit the remaining tail of the second region.
        var tail = storage.Allocate(4, StoragePlacement.Extended, UserStorageRequest.Scratch(4));
        Assert.Equal(0xD006, tail);
        Assert.Equal(10, storage.ExtendedUsedBytes);
        Assert.False(storage.HasOverflowed);

        // 4 bytes fit neither 0 left in extended nor 3 left in locals: records the overflow and continues in extended.
        var overflow1 = UserStorageRequest.Scratch(4);
        var overflowAddr1 = storage.Allocate(4, StoragePlacement.Extended, overflow1);
        Assert.True(storage.HasOverflowed);
        Assert.True(storage.ExtendedOverflowed);
        Assert.False(storage.LocalsOverflowed);
        Assert.Equal(new UserStorageOverflow(StorageRegion.Extended, StoragePlacement.Extended, overflow1), storage.FirstOverflow);
        Assert.Equal(ScopedLocalStorage.ExtendedOverflowBase + 10, overflowAddr1);
        Assert.Equal(14, storage.ExtendedUsedBytes);

        // Once extended has overflowed, a small later Extended request stays in extended rather than stealing locals.
        var overflowAddr2 = storage.Allocate(2, StoragePlacement.Extended, UserStorageRequest.Scratch(2));
        Assert.Equal(ScopedLocalStorage.ExtendedOverflowBase + 14, overflowAddr2);
        Assert.Equal(16, storage.ExtendedUsedBytes);
        Assert.Equal(5, storage.UsedBytes);
        Assert.Equal(overflow1, storage.FirstOverflow!.Request);
    }

    [Fact]
    public void Scalars_prefer_the_first_region_and_spill_to_the_second_while_temporaries_stay_in_the_first()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 4, extendedStart: 0xD000, extendedCapacity: 16);

        var scalarInLocals = storage.Allocate(3, StoragePlacement.Scalar, UserStorageRequest.Scratch(3));
        Assert.Equal(0xC000, scalarInLocals);

        // A 2-byte scalar does not fit the 1 byte left in locals, so it spills to extended.
        var spilledScalar = storage.Allocate(2, StoragePlacement.Scalar, UserStorageRequest.Scratch(2));
        Assert.Equal(0xD000, spilledScalar);
        Assert.Equal(3, storage.UsedBytes);
        Assert.Equal(2, storage.ExtendedUsedBytes);
        Assert.False(storage.HasOverflowed);

        // Inside a scope, a 1-byte temporary fits in locals and releases when the scope closes.
        storage.Enter();
        var temp = storage.Allocate(1, StoragePlacement.Temporary, UserStorageRequest.Scratch(1));
        Assert.Equal(0xC003, temp);
        storage.Leave();

        Assert.Equal(2, storage.ExtendedUsedBytes);
        storage.Enter();
        var reused = storage.Allocate(1, StoragePlacement.Temporary, UserStorageRequest.Scratch(1));
        Assert.Equal(0xC003, reused);
        storage.Leave();
        Assert.False(storage.HasOverflowed);

        // A 2-byte temporary cannot spill to extended even though extended has 14 bytes free: overflows locals.
        storage.Enter();
        var tempOverflow = UserStorageRequest.Scratch(2);
        var overflowAddr = storage.Allocate(2, StoragePlacement.Temporary, tempOverflow);
        storage.Leave();
        Assert.True(storage.LocalsOverflowed);
        Assert.False(storage.ExtendedOverflowed);
        Assert.Equal(new UserStorageOverflow(StorageRegion.Locals, StoragePlacement.Temporary, tempOverflow), storage.FirstOverflow);
        Assert.Equal(ScopedLocalStorage.LocalsOverflowBase + 3, overflowAddr);
        Assert.Equal(5, storage.UsedBytes);

        // Once locals has overflowed, a later Scalar stays in locals instead of spilling to extended.
        var laterScalar = storage.Allocate(2, StoragePlacement.Scalar, UserStorageRequest.Scratch(2));
        Assert.Equal(ScopedLocalStorage.LocalsOverflowBase + 5, laterScalar);
        Assert.Equal(7, storage.UsedBytes);
        Assert.Equal(2, storage.ExtendedUsedBytes);
    }

    [Fact]
    public void After_one_region_overflows_fallback_from_the_other_region_continues_into_the_overflowed_region()
    {
        // When user-storage has already overflowed and user-locals is full, a Scalar falls back into
        // user-storage overflow instead of overflowing user-locals (matching a build with user-storage enlarged).
        var extendedOverflowed = new ScopedLocalStorage(start: 0xC000, capacity: 4, extendedStart: 0xD000, extendedCapacity: 8);
        extendedOverflowed.Allocate(10, StoragePlacement.Extended, UserStorageRequest.Scratch(10));
        extendedOverflowed.Enter();
        extendedOverflowed.Allocate(4, StoragePlacement.Temporary, UserStorageRequest.Scratch(4));
        extendedOverflowed.Leave();
        var spilledScalar = extendedOverflowed.Allocate(2, StoragePlacement.Scalar, UserStorageRequest.Scratch(2));

        Assert.True(extendedOverflowed.ExtendedOverflowed);
        Assert.False(extendedOverflowed.LocalsOverflowed);
        Assert.Equal(ScopedLocalStorage.ExtendedOverflowBase + 10, spilledScalar);
        Assert.Equal(12, extendedOverflowed.ExtendedUsedBytes);
        Assert.Equal(4, extendedOverflowed.UsedBytes);
        Assert.True(ScopedLocalStorage.IsOverflowAddress(spilledScalar));
        Assert.False(ScopedLocalStorage.IsOverflowAddress(0xFFFF));

        // Symmetrically, when user-locals has already overflowed and user-storage cannot fit an Extended
        // allocation, it falls back into user-locals overflow instead of falsely exhausting user-storage.
        var localsOverflowed = new ScopedLocalStorage(start: 0xC000, capacity: 4, extendedStart: 0xD000, extendedCapacity: 8);
        localsOverflowed.Enter();
        localsOverflowed.Allocate(6, StoragePlacement.Temporary, UserStorageRequest.Scratch(6));
        localsOverflowed.Leave();
        var spilledArray = localsOverflowed.Allocate(10, StoragePlacement.Extended, UserStorageRequest.Scratch(10));

        Assert.True(localsOverflowed.LocalsOverflowed);
        Assert.False(localsOverflowed.ExtendedOverflowed);
        Assert.Equal(ScopedLocalStorage.LocalsOverflowBase + 6, spilledArray);
        Assert.Equal(16, localsOverflowed.UsedBytes);
        Assert.Equal(0, localsOverflowed.ExtendedUsedBytes);
    }

    [Fact]
    public void Reserve_through_advances_the_region_containing_each_planned_variable()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, extendedStart: 0xD000, extendedCapacity: 32);

        storage.ReserveThrough(0xC000, 4);
        storage.ReserveThrough(0xD000, 12);

        Assert.Equal(4, storage.UsedBytes);
        Assert.Equal(12, storage.ExtendedUsedBytes);
        Assert.Throws<InternalCompilerError>(() => storage.ReserveThrough(0xC100, 2));
    }

    [Fact]
    public void Releasing_an_owner_mid_scope_frees_its_bytes_for_temporaries_and_pinned_storage()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();

        storage.BeginOwner(1);
        var dead = storage.Allocate(4);
        storage.EndOwner();

        storage.BeginOwner(2);
        var kept = storage.Allocate(2);
        storage.EndOwner();

        storage.ReleaseOwner(1);

        // A pinned allocation reuses the permanently released hole without stranding bytes or touching kept.
        var pinned = storage.AllocatePinned(2);
        var nextTemp = storage.Allocate(2);
        storage.Leave();

        Assert.Equal(Start, dead);
        Assert.Equal(Start + 4, kept);
        Assert.Equal(Start, pinned);
        Assert.Equal(Start + 2, nextTemp);
        Assert.Equal(6, storage.UsedBytes);
    }

    [Fact]
    public void Suspending_an_owner_shares_its_bytes_with_temporaries_while_protecting_them_from_pinned_allocations()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();

        storage.BeginOwner(1);
        var suspended = storage.Allocate(2);
        storage.EndOwner();

        storage.SetOwnerLive(1, live: false);
        // Pin while suspended bytes are otherwise unoccupied: must still avoid suspended owner 1.
        var pinnedWhileSuspended = storage.AllocatePinned(1);
        storage.Enter();
        var branchTemp = storage.Allocate(2);
        storage.Leave();

        storage.SetOwnerLive(1, live: true);
        var afterRestore = storage.Allocate(1);
        storage.Leave();

        Assert.Equal(Start + 2, pinnedWhileSuspended);
        Assert.Equal(suspended, branchTemp);
        Assert.Equal(Start + 3, afterRestore);
    }

    [Fact]
    public void Pinned_storage_avoids_bytes_live_at_earlier_detached_body_calls()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.BeginOwner(1);
        var heldAtCall = storage.Allocate(2);
        storage.EndOwner();
        storage.CallDetachedBody("shared");
        storage.ReleaseOwner(1);

        // Even after owner 1 is permanently released, lazy pinned storage must avoid bytes live at the earlier
        // detached-body call because the body emitted later may use that pinned storage while owner 1 is live.
        var pinned = storage.AllocatePinned(2);
        storage.Leave();

        Assert.Equal(Start, heldAtCall);
        Assert.Equal(Start + 2, pinned);
    }

    [Fact]
    public void Restoring_a_permanently_released_owner_is_a_compiler_error()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.BeginOwner(1);
        storage.Allocate(1);
        storage.EndOwner();
        storage.ReleaseOwner(1);

        Assert.Throws<InternalCompilerError>(() => storage.SetOwnerLive(1, live: true));
    }

    [Fact]
    public void A_detached_body_reuses_holes_left_by_dead_caller_locals_while_avoiding_live_ones()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.BeginOwner(1);
        var deadBeforeCall = storage.Allocate(2);
        storage.EndOwner();
        storage.BeginOwner(2);
        var liveAtCall = storage.Allocate(2);
        storage.EndOwner();
        storage.ReleaseOwner(1);

        storage.CallDetachedBody("body");
        storage.Leave();

        storage.BeginDetachedBody("body");
        var bodySlot = storage.Allocate(2);
        storage.EndDetachedBody();

        Assert.Equal(deadBeforeCall, bodySlot);
        Assert.NotEqual(liveAtCall, bodySlot);
    }

    [Fact]
    public void Planned_address_validation_tracks_suspended_and_released_owners()
    {
        var storage = new ScopedLocalStorage(Start);
        storage.Enter();
        storage.BeginOwner(1);
        storage.RequirePlannedAddressFree("a", Start, 2, pinned: false);
        storage.EndOwner();

        // While owner 1 is suspended on a branch, another root may occupy its bytes.
        storage.SetOwnerLive(1, live: false);
        storage.Enter();
        storage.RequirePlannedAddressFree("branch", Start, 2, pinned: false);
        storage.Leave();

        // Once owner 1 is restored, overlapping it fails again.
        storage.SetOwnerLive(1, live: true);
        Assert.Throws<InternalCompilerError>(() => storage.RequirePlannedAddressFree("clash", Start, 1, pinned: false));

        // After permanent release, another root in the same scope may reuse its bytes.
        storage.ReleaseOwner(1);
        storage.RequirePlannedAddressFree("reused", Start, 2, pinned: false);
        storage.Leave();
    }

    [Fact]
    public void A_hole_straddling_capacity_below_an_overflowed_range_still_returns_an_overflow_address()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 8);
        storage.Enter();
        storage.BeginOwner(1);
        storage.Allocate(6, StoragePlacement.Temporary, UserStorageRequest.Scratch(6));
        storage.EndOwner();
        storage.BeginOwner(2);
        var deadMiddle = storage.Allocate(4, StoragePlacement.Temporary, UserStorageRequest.Scratch(4));
        storage.EndOwner();
        storage.BeginOwner(3);
        storage.Allocate(2, StoragePlacement.Temporary, UserStorageRequest.Scratch(2));
        storage.EndOwner();

        Assert.Equal(ScopedLocalStorage.LocalsOverflowBase + 6, deadMiddle);
        Assert.True(storage.LocalsOverflowed);

        // Releasing owner 2 leaves a 4-byte hole [0xC006, 0xC00A) below live owner 3 at [0xC00A, 0xC00C):
        // it straddles capacity (0xC008), so a 4-byte temporary must return an overflow address, not 0xC006.
        storage.ReleaseOwner(2);
        var straddling = storage.Allocate(4, StoragePlacement.Temporary, UserStorageRequest.Scratch(4));
        storage.Leave();

        Assert.Equal(ScopedLocalStorage.LocalsOverflowBase + 6, straddling);
        Assert.True(ScopedLocalStorage.IsOverflowAddress(straddling));
    }

    // The Game Boy's high RAM (#4505): scoped locals, which the generated code reuses most, take the fast bytes first;
    // a span that finds no room there takes the first region, and no span straddles the two.
    [Fact]
    public void Scoped_locals_take_the_fast_range_first_and_the_first_region_when_it_has_no_room()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, fastStart: 0xFFF0, fastCapacity: 3);
        storage.Enter();
        var first = storage.Allocate(2);
        var straddling = storage.Allocate(2);
        var last = storage.Allocate(1);
        var full = storage.Allocate(1);
        storage.Leave();
        storage.Enter();
        var reused = storage.Allocate(3);
        storage.Leave();

        Assert.Equal(0xFFF0, first);
        Assert.Equal(0xC000, straddling);
        Assert.Equal(0xFFF2, last);
        Assert.Equal(0xC002, full);
        Assert.Equal(0xFFF0, reused);
        Assert.Equal(3, storage.UsedBytes);
        Assert.Equal(3, storage.FastUsedBytes);
    }

    // What lives as long as the program, which a debugger and the AI host read by name, stays in the first region.
    [Fact]
    public void Program_variables_and_pinned_storage_stay_outside_the_fast_range()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, fastStart: 0xFFF0, fastCapacity: 4);
        var program = storage.Allocate(1);
        storage.Enter();
        var pinned = storage.AllocatePinned(1);
        var scoped = storage.Allocate(1);
        storage.Leave();

        Assert.Equal(0xC000, program);
        Assert.Equal(0xC001, pinned);
        Assert.Equal(0xFFF0, scoped);
    }

    [Fact]
    public void A_fixed_expression_slot_protects_its_fast_bytes_across_scopes()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, fastStart: 0xFFF0, fastCapacity: 3);
        var word = UserStorageRequest.Variable("value", 2, StorageOrigin.CompilerTemporary);
        var spill = storage.Allocate(2, StoragePlacement.Scalar, word);
        var second = storage.Allocate(2, StoragePlacement.Scalar, word);
        storage.Enter();
        var local = storage.Allocate(1);
        storage.Leave();

        Assert.Equal(0xFFF0, spill);
        Assert.Equal(0xC000, second);
        Assert.Equal(0xFFF2, local);
    }

    // A detached body avoids the fast bytes live at each of its calls, like the first region's.
    [Fact]
    public void A_detached_body_takes_the_fast_bytes_above_those_live_at_its_calls()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, fastStart: 0xFFF0, fastCapacity: 4);
        storage.Enter();
        storage.Allocate(1);
        storage.CallDetachedBody("body");
        storage.Leave();

        storage.BeginDetachedBody("body");

        Assert.Equal(0xFFF1, storage.Allocate(2));
        Assert.Equal(0xC000, storage.Allocate(2));
    }

    [Fact]
    public void A_planned_variable_in_the_fast_range_counts_in_the_fast_range()
    {
        var storage = new ScopedLocalStorage(start: 0xC000, capacity: 16, fastStart: 0xFFF0, fastCapacity: 4);

        storage.ReserveThrough(0xFFF1, 2);

        Assert.Equal(0, storage.UsedBytes);
        Assert.Equal(3, storage.FastUsedBytes);
        Assert.Throws<InternalCompilerError>(() => storage.ReserveThrough(0xFFF2, 3));
    }
}
