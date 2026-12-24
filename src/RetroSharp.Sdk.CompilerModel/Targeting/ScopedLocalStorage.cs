using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Which user RAM region an allocation prefers, under the one placement rule shared by every target (#1434):
/// whole-program arrays, pools and library state prefer the second region (falling back to the first);
/// whole-program scalars prefer the first region (falling back to the second);
/// scoped temporaries and runtime scratch stay in the first region only.
/// </summary>
public enum StoragePlacement
{
    /// <summary>Scoped locals, inlined temporaries and runtime scratch: first region only, with liveness reuse.</summary>
    Temporary,

    /// <summary>Whole-program scalars: first region while they fit, else second region.</summary>
    Scalar,

    /// <summary>Whole-program arrays, pools and library state: second region while they fit, else first region.</summary>
    Extended,
}

/// <summary>Which user RAM region holds an allocation.</summary>
public enum StorageRegion
{
    /// <summary>The first user RAM region (<c>user-locals</c>).</summary>
    Locals,

    /// <summary>The second user RAM region (<c>user-storage</c>).</summary>
    Extended,
}

/// <summary>The first allocation that crossed a user RAM region's capacity.</summary>
public sealed record UserStorageOverflow(
    StorageRegion Region,
    StoragePlacement Placement,
    UserStorageRequest Request);

/// <summary>
/// A compiler's user RAM allocator: a first region (<c>user-locals</c>) handed out by live byte intervals (#1433, #1485)
/// and an optional second region (<c>user-storage</c>) handed out monotonically for whole-program storage (#1434).
/// Each allocation in the first region takes the lowest free contiguous byte span that overlaps no currently live
/// allocation: locals whose lifetimes do not overlap share addresses both across sibling scopes and within the same
/// function body once liveness marks them dead (<see cref="ReleaseOwner"/>, <see cref="SetOwnerLive"/>). A declaration
/// writes its bytes each time it runs, so sharing never changes what a program reads.
/// <para>
/// Some storage is allocated lazily, by the first code that needs it, and then used by code at any depth:
/// <see cref="AllocatePinned"/> reserves bytes permanently without overlapping any live or branch-suspended scoped
/// allocation, while allowing bytes below it to be reused once their owners die. A body emitted apart from the main
/// program's flow and reached by calls, such as a shared body, avoids the union of bytes live at each of its calls
/// (<see cref="CallDetachedBody"/>, <see cref="BeginDetachedBody"/>) and every byte that lives as long as the program:
/// two bodies neither of which calls the other share their bytes, since they never run at once. A body is emitted
/// after every call of it, or the compiler fails rather than let it write bytes a caller holds.
/// </para>
/// <para>
/// A name declared in a scope dies when the scope closes, and <see cref="IsDead"/> lets the compiler refuse a use
/// after that, which would read bytes another local may own. A name declared in the main program outside every scope
/// lives as long as the program (<see cref="LivesForProgram"/>) and shares its bytes with nothing: once allocated it
/// stays occupied for the whole program. It is the only storage that code running outside the program's flow, such as
/// an interrupt handler, could name safely, and what a debugger or a test reads by name after the program ran.
/// </para>
/// <para>
/// A target may give the first region a fast range, RAM the CPU reaches more cheaply, such as the Game Boy's high RAM
/// (#4505). A scoped allocation, which the generated code reuses most, takes the lowest free span of the fast range
/// that fits and the first region's otherwise, under the same liveness rules. The entry point may also reserve
/// fast bytes permanently for expression spills. Program variables and pinned storage stay outside that range.
/// No span straddles the two, and the fast range, of a fixed
/// size, keeps its own high-water mark (<see cref="FastUsedBytes"/>) and never overflows.
/// </para>
/// </summary>
public sealed class ScopedLocalStorage
{
    private readonly record struct ByteRange(int Start, int End);

    private sealed class Scope
    {
        public List<string> Names { get; } = [];
    }

    private sealed class ScopedAllocation(int scopeDepth, int owner, int start, int end)
    {
        public int ScopeDepth { get; } = scopeDepth;

        public int Owner { get; } = owner;

        public int Start { get; } = start;

        public int End { get; } = end;

        public bool Live { get; set; } = true;
    }

    private sealed class PlannedAllocation(string name, int start, int end, int depth, string root, int owner)
    {
        public string Name { get; } = name;

        public int Start { get; } = start;

        public int End { get; } = end;

        public int Depth { get; } = depth;

        public string Root { get; } = root;

        public int Owner { get; } = owner;

        public bool Live { get; set; } = true;
    }

    // Synthetic address bases for allocations that cross a region's capacity: disjoint from real
    // 16-bit hardware addresses and from each other so overflowed variables never collide across
    // regions even when user-locals grows past user-storage's start or past $FFFF.
    internal const int LocalsOverflowBase = 0x1000_0000;
    internal const int ExtendedOverflowBase = 0x2000_0000;

    private readonly List<Scope> scopes = [];
    private readonly List<ByteRange> permanentRanges = [];
    private readonly List<ScopedAllocation> scopedAllocations = [];
    private readonly List<PlannedAllocation> plannedLive = [];
    private readonly Stack<int> ownerStack = [];
    private readonly HashSet<int> releasedOwners = [];
    private readonly HashSet<string> deadNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> programLifetimeNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ByteRange>> detachedBodyCalls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ByteRange>> detachedBodyAllocated = new(StringComparer.Ordinal);
    private readonly List<ByteRange> detachedBaseline = [];
    private string? currentDetachedBody;
    private int highWater;
    private int fastHighWater;
    private int extendedTop;
    private bool detached;
    private bool largerExtendedCouldHelp;
    private UserStorageOverflow? firstOverflow;

    /// <param name="start">The address of the first region's first byte.</param>
    /// <param name="capacity">The byte capacity of the first region.</param>
    /// <param name="extendedStart">The address of the second region's first byte, when present.</param>
    /// <param name="extendedCapacity">The byte capacity of the second region, or 0 when the target has only one region.</param>
    /// <param name="fastStart">The address of the fast range's first byte, when the target has one.</param>
    /// <param name="fastCapacity">The byte capacity of the fast range, or 0 when the target has none.</param>
    public ScopedLocalStorage(
        int start,
        int capacity = int.MaxValue,
        int extendedStart = 0,
        int extendedCapacity = 0,
        int fastStart = 0,
        int fastCapacity = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegative(extendedCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(fastCapacity);
        Start = start;
        Capacity = capacity;
        ExtendedStart = extendedStart;
        ExtendedCapacity = extendedCapacity;
        FastStart = fastStart;
        FastCapacity = fastCapacity;
        highWater = start;
        fastHighWater = fastStart;
        extendedTop = extendedStart;
    }

    internal ScopedLocalStorage(RuntimeRamRange locals, RuntimeRamRange? extended = null, RuntimeRamRange? fast = null)
        : this(locals.Start, locals.Length, extended?.Start ?? 0, extended?.Length ?? 0, fast?.Start ?? 0, fast?.Length ?? 0)
    {
    }

    /// <summary>The address of the fast range's first byte: RAM the CPU reaches more cheaply, which scoped locals take first.</summary>
    public int FastStart { get; }

    /// <summary>The byte capacity of the fast range, or 0 when the target has none.</summary>
    public int FastCapacity { get; }

    /// <summary>The address of the first region's first byte.</summary>
    public int Start { get; }

    /// <summary>The byte capacity of the first region.</summary>
    public int Capacity { get; }

    /// <summary>The address of the second region's first byte, or 0 when the target has none.</summary>
    public int ExtendedStart { get; }

    /// <summary>The byte capacity of the second region, or 0 when the target has none.</summary>
    public int ExtendedCapacity { get; }

    /// <summary>Whether the target provides a second user RAM region.</summary>
    public bool HasExtended => ExtendedCapacity > 0;

    /// <summary>The highest address reached so far in the first region: the end of every byte used there.</summary>
    public int HighWater => highWater;

    /// <summary>The bytes used in the first region, from <see cref="Start"/> to <see cref="HighWater"/>.</summary>
    public int UsedBytes => highWater - Start;

    /// <summary>The bytes used in the fast range, from <see cref="FastStart"/> to the end of the highest byte used there.</summary>
    public int FastUsedBytes => fastHighWater - FastStart;

    /// <summary>The first free byte in the second region.</summary>
    public int ExtendedTop => extendedTop;

    /// <summary>The bytes used in the second region, from <see cref="ExtendedStart"/> to <see cref="ExtendedTop"/>.</summary>
    public int ExtendedUsedBytes => extendedTop - ExtendedStart;

    /// <summary>Whether declarations made now live for the whole program (outside every scope and detached body).</summary>
    public bool IsProgramLifetime => scopes.Count == 0 && !detached;

    /// <summary>Whether the first region (<c>user-locals</c>) crossed its capacity.</summary>
    public bool LocalsOverflowed => UsedBytes > Capacity;

    /// <summary>Whether the second region (<c>user-storage</c>) crossed its capacity.</summary>
    public bool ExtendedOverflowed => HasExtended && ExtendedUsedBytes > ExtendedCapacity;

    /// <summary>Whether any allocation crossed its user RAM region's capacity.</summary>
    public bool HasOverflowed => firstOverflow is not null;

    /// <summary>
    /// Whether a larger second region (<c>user-storage</c>) could let the program fit: true when an
    /// <see cref="StoragePlacement.Extended"/> allocation overflowed or fell back into <c>user-locals</c>, or when a
    /// <see cref="StoragePlacement.Scalar"/> allocation overflowed after <c>user-storage</c> could not take it.
    /// </summary>
    public bool LargerExtendedCouldHelp => largerExtendedCouldHelp;

    /// <summary>The first allocation that crossed a region's capacity, or null when everything fit.</summary>
    public UserStorageOverflow? FirstOverflow => firstOverflow;

    /// <summary>Whether <paramref name="address"/> is a synthetic address handed out past a region's capacity.</summary>
    public static bool IsOverflowAddress(int address) => address >= LocalsOverflowBase;

    /// <summary>
    /// Allocates <paramref name="size"/> bytes according to <paramref name="placement"/>: <see cref="StoragePlacement.Extended"/>
    /// tries the second region then the first; <see cref="StoragePlacement.Scalar"/> tries the first then the second;
    /// <see cref="StoragePlacement.Temporary"/> tries only the first (its fast range first, when it has one). When no eligible region has room, records
    /// <see cref="FirstOverflow"/> (if unset) and keeps allocating past the end of the preferred region so the
    /// compiler can report the program's whole need across every remaining declaration. Once a region has overflowed,
    /// it is treated as unbounded for requests that prefer it or fall back to it, so each request lands in the region
    /// a build with that region enlarged would give it. Overflowed allocations return synthetic addresses based at
    /// <see cref="LocalsOverflowBase"/> or <see cref="ExtendedOverflowBase"/>, disjoint from hardware addresses and
    /// from each other.
    /// </summary>
    public int Allocate(int size, StoragePlacement placement, UserStorageRequest request, bool pinned = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentNullException.ThrowIfNull(request);
        switch (placement)
        {
            case StoragePlacement.Extended:
                if (HasExtended)
                {
                    if (!ExtendedOverflowed && FitsInExtended(size))
                    {
                        return AllocateInExtended(size);
                    }

                    if (!ExtendedOverflowed && TryAllocateInLocals(size, pinned, allowOverflow: false, out var localsAddress))
                    {
                        largerExtendedCouldHelp = true;
                        return localsAddress;
                    }

                    if (!ExtendedOverflowed && LocalsOverflowed)
                    {
                        largerExtendedCouldHelp = true;
                        return AllocateInLocalsOverflow(size, pinned);
                    }

                    largerExtendedCouldHelp = true;
                    firstOverflow ??= new UserStorageOverflow(StorageRegion.Extended, placement, request);
                    return checked(ExtendedOverflowBase + (AllocateInExtended(size) - ExtendedStart));
                }

                if (TryAllocateInLocals(size, pinned, allowOverflow: false, out var extendedFallbackAddress))
                {
                    return extendedFallbackAddress;
                }

                firstOverflow ??= new UserStorageOverflow(StorageRegion.Locals, placement, request);
                return AllocateInLocalsOverflow(size, pinned);

            case StoragePlacement.Scalar:
                // A fixed spill at the entry point has the same access pattern as
                // scoped expression storage. Keep it live across all later calls.
                if (IsProgramLifetime && !pinned && request.Origin is StorageOrigin.CompilerTemporaryOrigin &&
                    FastCapacity - FastUsedBytes >= size)
                {
                    var spill = fastHighWater;
                    fastHighWater += size;
                    permanentRanges.Add(new ByteRange(spill, fastHighWater));
                    MergeInPlace(permanentRanges);
                    return spill;
                }
                if (!LocalsOverflowed && TryAllocateInLocals(size, pinned, allowOverflow: false, out var scalarAddress))
                {
                    return scalarAddress;
                }

                if (!LocalsOverflowed && FitsInExtended(size))
                {
                    return AllocateInExtended(size);
                }

                if (!LocalsOverflowed && ExtendedOverflowed)
                {
                    largerExtendedCouldHelp = true;
                    return checked(ExtendedOverflowBase + (AllocateInExtended(size) - ExtendedStart));
                }

                if (!LocalsOverflowed && HasExtended)
                {
                    largerExtendedCouldHelp = true;
                }

                firstOverflow ??= new UserStorageOverflow(StorageRegion.Locals, placement, request);
                return AllocateInLocalsOverflow(size, pinned);

            case StoragePlacement.Temporary:
                if (TryAllocateInLocals(size, pinned, allowOverflow: false, out var tempAddress))
                {
                    return tempAddress;
                }

                firstOverflow ??= new UserStorageOverflow(StorageRegion.Locals, placement, request);
                return AllocateInLocalsOverflow(size, pinned);

            default:
                throw new InternalCompilerError($"Unsupported storage placement '{placement}'.");
        }
    }

    /// <summary>
    /// Allocates <paramref name="size"/> bytes in the lowest free contiguous span of the first region in the innermost
    /// open scope, or permanently when outside every scope and detached body.
    /// </summary>
    public int Allocate(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        TryAllocateInLocals(size, pinned: false, allowOverflow: true, out var address);
        return address;
    }

    /// <summary>
    /// Allocates <paramref name="size"/> bytes permanently in the first region: storage the compiler allocates once
    /// and code at any depth uses from then on. It avoids every live or branch-suspended scoped allocation and
    /// every byte live at an earlier detached-body call without preventing lower dead bytes from being reused later.
    /// </summary>
    public int AllocatePinned(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        TryAllocateInLocals(size, pinned: true, allowOverflow: true, out var address);
        return address;
    }

    /// <summary>
    /// Counts the bytes of a planned variable at [<paramref name="address"/>, <paramref name="address"/> + <paramref name="size"/>)
    /// as used in whichever region holds it, as a storage plan made by an earlier pass does before the pass that follows it allocates.
    /// </summary>
    public void ReserveThrough(int address, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        var end = checked(address + size);
        if (address >= Start && (long)(end - Start) <= Capacity)
        {
            highWater = Math.Max(highWater, end);
            return;
        }

        if (HasExtended && address >= ExtendedStart && (long)(end - ExtendedStart) <= ExtendedCapacity)
        {
            extendedTop = Math.Max(extendedTop, end);
            return;
        }

        if (IsFast(address) && (long)(end - FastStart) <= FastCapacity)
        {
            fastHighWater = Math.Max(fastHighWater, end);
            return;
        }

        throw new InternalCompilerError(
            $"Planned storage ${address:X4}-${end - 1:X4} lies outside every user RAM region.");
    }

    /// <summary>Opens a scope: what it allocates in the first region comes back when it closes.</summary>
    public void Enter()
    {
        scopes.Add(new Scope());
        ownerStack.Push(0);
    }

    /// <summary>Closes the innermost scope: its bytes in the first region come back and the names declared in it die.</summary>
    public void Leave()
    {
        if (scopes.Count == 0)
        {
            throw new InternalCompilerError("No local storage scope is open.");
        }

        var depth = scopes.Count;
        var scope = scopes[^1];
        scopedAllocations.RemoveAll(allocation => allocation.ScopeDepth == depth);
        plannedLive.RemoveAll(planned => planned.Depth == depth);
        scopes.RemoveAt(depth - 1);
        ownerStack.Pop();
        deadNames.UnionWith(scope.Names);
    }

    /// <summary>Tags subsequent scoped allocations in the current scope with <paramref name="owner"/> until <see cref="EndOwner"/>.</summary>
    public void BeginOwner(int owner)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(owner);
        ownerStack.Push(owner);
    }

    /// <summary>Ends the active allocation owner started by <see cref="BeginOwner"/>.</summary>
    public void EndOwner()
    {
        if (ownerStack.Count == 0)
        {
            throw new InternalCompilerError("No local storage owner is active.");
        }

        ownerStack.Pop();
    }

    /// <summary>
    /// Marks <paramref name="owner"/>'s scoped allocations temporarily live or suspended on the current control-flow path.
    /// Suspended bytes may be reused by temporaries on this branch, while remaining reserved against <see cref="AllocatePinned"/>
    /// until permanently released or closed.
    /// </summary>
    public void SetOwnerLive(int owner, bool live)
    {
        if (live && releasedOwners.Contains(owner))
        {
            throw new InternalCompilerError($"Local storage owner {owner} was restored after permanent release.");
        }

        foreach (var allocation in scopedAllocations)
        {
            if (allocation.Owner == owner)
            {
                allocation.Live = live;
            }
        }

        foreach (var planned in plannedLive)
        {
            if (planned.Owner == owner)
            {
                planned.Live = live;
            }
        }
    }

    /// <summary>
    /// Permanently releases <paramref name="owner"/>'s scoped allocations: its bytes are immediately free for both
    /// subsequent temporaries and lazy pinned allocations.
    /// </summary>
    public void ReleaseOwner(int owner)
    {
        releasedOwners.Add(owner);
        scopedAllocations.RemoveAll(allocation => allocation.Owner == owner);
        plannedLive.RemoveAll(planned => planned.Owner == owner);
    }

    /// <summary>
    /// Records that the innermost open scope declares <paramref name="name"/>, or, outside every
    /// scope of the main program, that the name lives as long as the program.
    /// </summary>
    public void Declare(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (scopes.Count > 0)
        {
            scopes[^1].Names.Add(name);
        }
        else if (!detached)
        {
            programLifetimeNames.Add(name);
        }
    }

    /// <summary>Records that <paramref name="name"/> names pinned storage, which lives as long as the program.</summary>
    public void DeclarePinned(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        programLifetimeNames.Add(name);
    }

    /// <summary>Whether <paramref name="name"/> was declared in a scope that has closed since.</summary>
    public bool IsDead(string name) => deadNames.Contains(name);

    /// <summary>
    /// Whether <paramref name="name"/> lives as long as the program: declared in the main program
    /// outside every scope, or pinned.
    /// </summary>
    public bool LivesForProgram(string name) => programLifetimeNames.Contains(name);

    /// <summary>
    /// Records a call of the detached body <paramref name="name"/> from the code emitted now: the body
    /// runs while every currently occupied byte may be live, so it avoids them all.
    /// </summary>
    public void CallDetachedBody(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var liveNow = CollectOccupied(pinned: false);
        if (detachedBodyAllocated.TryGetValue(name, out var emitted))
        {
            foreach (var held in liveNow)
            {
                foreach (var bodyRange in emitted)
                {
                    if (held.Start < bodyRange.End && bodyRange.Start < held.End)
                    {
                        throw new InternalCompilerError(
                            $"The body '{name}' was emitted before this call of it, with its bytes ${bodyRange.Start:X4}-${bodyRange.End - 1:X4}, overlapping ${held.Start:X4}-${held.End - 1:X4} this call holds.");
                    }
                }
            }
        }

        if (!detachedBodyCalls.TryGetValue(name, out var recorded))
        {
            recorded = [];
            detachedBodyCalls.Add(name, recorded);
        }

        recorded.AddRange(liveNow);
        MergeInPlace(recorded);
    }

    /// <summary>
    /// Starts the detached body <paramref name="name"/>: it avoids the bytes live at each of its calls
    /// (<see cref="CallDetachedBody"/>) and every byte that lives as long as the program, and what it declares
    /// outside its scopes does not live as long as the program.
    /// </summary>
    public void BeginDetachedBody(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (scopes.Count != 0)
        {
            throw new InternalCompilerError("A detached body cannot start inside a local storage scope.");
        }

        detached = true;
        currentDetachedBody = name;
        detachedBaseline.Clear();
        detachedBaseline.AddRange(permanentRanges);
        if (detachedBodyCalls.TryGetValue(name, out var callRanges))
        {
            detachedBaseline.AddRange(callRanges);
        }

        MergeInPlace(detachedBaseline);
        if (!detachedBodyAllocated.ContainsKey(name))
        {
            detachedBodyAllocated.Add(name, []);
        }
    }

    /// <summary>
    /// Ends a detached body: clears its baseline and resets detached state while keeping its allocated ranges in
    /// <c>detachedBodyAllocated</c> so any later detached-body call checks for overlap and any post-body permanent
    /// allocation goes above <see cref="HighWater"/>.
    /// </summary>
    public void EndDetachedBody()
    {
        if (!detached)
        {
            throw new InternalCompilerError("No detached body has started.");
        }

        detached = false;
        currentDetachedBody = null;
        detachedBaseline.Clear();
        scopedAllocations.Clear();
    }

    /// <summary>
    /// Checks the address a storage plan made by an earlier pass gives <paramref name="name"/>:
    /// it must overlap no live variable of another root, as the earlier pass laid them out. A pass
    /// that drifted from the plan fails here, as a compiler error rather than corrupted RAM. The
    /// fields of one aggregate or union share their root and may overlap.
    /// </summary>
    public void RequirePlannedAddressFree(string name, int address, int size, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(name);
        var root = Root(name);
        foreach (var live in plannedLive)
        {
            if (live.Live && live.Start < address + size && address < live.End && !string.Equals(live.Root, root, StringComparison.Ordinal))
            {
                throw new InternalCompilerError(
                    $"The storage plan gives '{name}' bytes ${address:X4}-${address + size - 1:X4}, which the live '{live.Name}' holds.");
            }
        }

        var depth = pinned ? -1 : scopes.Count;
        var owner = pinned || depth == 0 ? 0 : CurrentOwner;
        plannedLive.Add(new PlannedAllocation(name, address, address + size, depth, root, owner));
    }

    private int CurrentOwner => ownerStack.TryPeek(out var owner) ? owner : 0;

    private int AllocateInLocalsOverflow(int size, bool pinned)
    {
        TryAllocateInLocals(size, pinned, allowOverflow: true, out var address);
        return checked(LocalsOverflowBase + (address - Start));
    }

    private bool TryAllocateInLocals(int size, bool pinned, bool allowOverflow, out int address)
    {
        if (size == 0)
        {
            address = Start;
            return true;
        }

        var permanent = pinned || IsProgramLifetime;
        if (IsProgramLifetime || (pinned && (detached || detachedBodyAllocated.Count > 0)))
        {
            if (!allowOverflow && (long)(highWater - Start) + size > Capacity)
            {
                address = 0;
                return false;
            }

            address = highWater;
        }
        else
        {
            var occupied = CollectOccupied(pinned);
            if (!(!permanent && TryFindFirstFit(occupied, fast: true, size, allowOverflow: false, out address))
                && !TryFindFirstFit(occupied, fast: false, size, allowOverflow, out address))
            {
                return false;
            }
        }

        var end = checked(address + size);
        if (IsFast(address))
        {
            fastHighWater = Math.Max(fastHighWater, end);
        }
        else
        {
            highWater = Math.Max(highWater, end);
        }

        var range = new ByteRange(address, end);
        if (permanent)
        {
            permanentRanges.Add(range);
            MergeInPlace(permanentRanges);
            if (detached)
            {
                detachedBaseline.Add(range);
                MergeInPlace(detachedBaseline);
            }
        }
        else
        {
            scopedAllocations.Add(new ScopedAllocation(scopes.Count, CurrentOwner, address, end));
            if (detached && currentDetachedBody is not null)
            {
                detachedBodyAllocated[currentDetachedBody].Add(range);
                MergeInPlace(detachedBodyAllocated[currentDetachedBody]);
            }
        }

        return true;
    }

    private List<ByteRange> CollectOccupied(bool pinned)
    {
        var occupied = new List<ByteRange>(permanentRanges.Count + detachedBaseline.Count + scopedAllocations.Count);
        occupied.AddRange(permanentRanges);
        if (detached)
        {
            occupied.AddRange(detachedBaseline);
        }

        // A detached body emitted later may access any pinned storage (such as lazy arithmetic scratch or a
        // parameter slot), so pinned storage must also avoid every byte live at any detached-body call so far.
        if (pinned)
        {
            foreach (var callRanges in detachedBodyCalls.Values)
            {
                occupied.AddRange(callRanges);
            }
        }

        foreach (var allocation in scopedAllocations)
        {
            if (pinned || allocation.Live)
            {
                occupied.Add(new ByteRange(allocation.Start, allocation.End));
            }
        }

        MergeInPlace(occupied);
        return occupied;
    }

    // The lowest free span of the fast range or of the first region (past its capacity once it overflowed). The other
    // range's spans lie wholly below or above it, so they open no gap inside it.
    private bool TryFindFirstFit(List<ByteRange> mergedOccupied, bool fast, int size, bool allowOverflow, out int address)
    {
        var (start, capacity) = fast ? (FastStart, FastCapacity) : (Start, Capacity);
        var cursor = start;
        foreach (var range in mergedOccupied)
        {
            if (range.Start - cursor >= size && (allowOverflow || (long)(cursor - start) + size <= capacity))
            {
                address = cursor;
                return true;
            }

            if (range.End > cursor)
            {
                cursor = range.End;
            }
        }

        if (allowOverflow || (long)(cursor - start) + size <= capacity)
        {
            address = cursor;
            return true;
        }

        address = 0;
        return false;
    }

    private bool IsFast(int address) => FastCapacity > 0 && address >= FastStart && address < FastStart + FastCapacity;

    private static void MergeInPlace(List<ByteRange> ranges)
    {
        if (ranges.Count <= 1)
        {
            return;
        }

        ranges.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var write = 0;
        for (var read = 1; read < ranges.Count; read++)
        {
            var current = ranges[read];
            var last = ranges[write];
            if (current.Start <= last.End)
            {
                if (current.End > last.End)
                {
                    ranges[write] = new ByteRange(last.Start, current.End);
                }
            }
            else
            {
                ranges[++write] = current;
            }
        }

        ranges.RemoveRange(write + 1, ranges.Count - (write + 1));
    }

    private bool FitsInExtended(int size) =>
        HasExtended && (long)(extendedTop - ExtendedStart) + size <= ExtendedCapacity;

    private int AllocateInExtended(int size)
    {
        var address = extendedTop;
        extendedTop = checked(address + size);
        return address;
    }

    private static string Root(string name)
    {
        var end = name.IndexOfAny(['.', '[']);
        return end < 0 ? name : name[..end];
    }
}
