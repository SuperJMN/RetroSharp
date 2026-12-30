namespace RetroSharp.Sdk.CompilerModel;

using System.Globalization;
using RetroSharp.Core;

/// <summary>One variable of a target's user-local reserve, as the storage plan names it.</summary>
public sealed record UserStorageVariable(string Name, int Address, int Size);

/// <summary>
/// A group of the storage report, as a library declares it for a type of its source: <see cref="Name"/> is what the report
/// and a build error call a variable of the type. With <see cref="SlotsField"/> the type is a pool, whose slots, the
/// elements of that array field, the report counts one by one, its other fields being the pool's own; without it the
/// report shows each variable whole.
/// </summary>
public sealed record UserStorageGroup(string Name, string? SlotsField);

/// <summary>
/// A pool's share of the user-local reserve: <see cref="Slots"/> slots of <see cref="BytesPerSlot"/> bytes each, in the
/// group named <see cref="Group"/>. <see cref="Bytes"/> is less than <see cref="Slots"/> × <see cref="BytesPerSlot"/> only
/// when the reserve ran out inside a slot. <see cref="FieldBytes"/> are the pool's own fields beside its slots, once per
/// pool, such as the slot its draw starts with.
/// </summary>
public sealed record PoolStorage(string Group, string Name, int Slots, int BytesPerSlot, int Bytes, int FieldBytes = 0);

/// <summary>
/// A variable of a group with no slots, the group named <see cref="Group"/>. <see cref="Name"/> is the storage plan's name
/// for the variable, which may be a library's internal name.
/// </summary>
public sealed record StateStorage(string Group, string Name, int Bytes);

/// <summary>
/// One allocation from the user-local reserve, as a build error names it when it does not fit: a
/// variable (<see cref="Length"/> 0), a whole array of <see cref="Length"/> elements, or unnamed
/// scratch (<see cref="Name"/> and <see cref="Origin"/> null), with what it is for.
/// </summary>
public sealed record UserStorageRequest(string? Name, int Length, int Bytes, StorageOrigin? Origin)
{
    /// <summary>A variable named as the storage plan names it.</summary>
    public static UserStorageRequest Variable(string name, int bytes, StorageOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(origin);
        return new UserStorageRequest(name, 0, bytes, origin);
    }

    /// <summary>A whole array of <paramref name="length"/> elements of <paramref name="elementBytes"/> bytes.</summary>
    public static UserStorageRequest Array(string name, int length, int elementBytes, StorageOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return new UserStorageRequest(name, length, checked(length * elementBytes), origin);
    }

    /// <summary>Bytes the compiler reserves without a name.</summary>
    public static UserStorageRequest Scratch(int bytes) => new(null, 0, bytes, null);
}

/// <summary>
/// One contiguous user RAM region slice covered by a <see cref="UserStorageBreakdown"/>. When
/// <paramref name="OverflowBase"/> is set, variables that overflowed this region live at
/// <c>OverflowBase + offset</c>, disjoint from 16-bit hardware addresses and from other regions,
/// while in-bounds bytes stay at <c>Start + offset</c> up to <paramref name="CapacityBytes"/>.
/// </summary>
public readonly record struct UserStorageSlice(int Start, int UsedBytes, int CapacityBytes, int? OverflowBase = null);

/// <summary>
/// What one or more user RAM regions hold, grouped by what each byte is for. The groups add up to the
/// slices' used bytes, and <see cref="FreeBytes"/> is what is left of their capacity.
/// </summary>
/// <param name="Pools">Each pool of a group a library declares with slots.</param>
/// <param name="States">
/// Library static fields and variables of groups declared without slots, named as the storage plan names them.
/// </param>
/// <param name="VariableBytes">
/// The program's own named variables: the game's fields, globals and Main's locals.
/// </param>
/// <param name="TemporaryBytes">
/// Locals of inlined calls and the compiler's named temporaries, which sibling scopes share.
/// </param>
/// <param name="UnnamedBytes">Bytes reserved without a name, such as arithmetic scratch.</param>
/// <param name="FreeBytes">The capacity left after the used bytes.</param>
public sealed record UserStorageBreakdown(
    IReadOnlyList<PoolStorage> Pools,
    IReadOnlyList<StateStorage> States,
    int VariableBytes,
    int TemporaryBytes,
    int UnnamedBytes,
    int FreeBytes)
{
    /// <summary>
    /// Groups the bytes from <paramref name="reserveStart"/> to <paramref name="reserveStart"/> +
    /// <paramref name="usedBytes"/> by what the variable that covers each is for, as <paramref name="origins"/> says
    /// by the variable's name. A byte that no variable covers is unnamed. Variables outside the reserve are ignored.
    /// Locals whose lifetimes do not overlap share bytes (#1433), and each byte counts once: a shared byte goes to a
    /// pool or state first, then to a variable, and to a temporary last.
    /// </summary>
    public static UserStorageBreakdown Create(
        int usedBytes,
        int capacityBytes,
        int reserveStart,
        IEnumerable<UserStorageVariable> variables,
        IReadOnlyDictionary<string, StorageOrigin> origins) =>
        Create([new UserStorageSlice(reserveStart, usedBytes, capacityBytes)], variables, origins);

    /// <summary>
    /// Groups the bytes across one or more disjoint user RAM slices by what the variable that covers each is for.
    /// </summary>
    public static UserStorageBreakdown Create(
        IReadOnlyList<UserStorageSlice> slices,
        IEnumerable<UserStorageVariable> variables,
        IReadOnlyDictionary<string, StorageOrigin> origins)
    {
        ArgumentNullException.ThrowIfNull(slices);
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(origins);
        var claimed = new HashSet<(int Slice, int Offset)>();
        var poolSlots = new Dictionary<StorageOrigin.Pool, SortedDictionary<int, int>>();
        var states = new Dictionary<StorageOrigin.State, int>();
        var poolFields = new Dictionary<StorageOrigin.Pool, int>();
        var variableBytes = 0;
        var temporaryBytes = 0;
        var ordered = variables
            .Select(variable => (Variable: variable, Origin: origins.TryGetValue(variable.Name, out var origin)
                ? origin
                : throw new InternalCompilerError($"The variable '{variable.Name}' has no storage origin.")))
            .OrderBy(entry => SharedByteRank(entry.Origin))
            .ThenBy(entry => entry.Variable.Address)
            .ThenBy(entry => entry.Variable.Name, StringComparer.Ordinal);
        foreach (var (variable, origin) in ordered)
        {
            var bytes = 0;
            for (var offset = 0; offset < variable.Size; offset++)
            {
                var address = variable.Address + offset;
                if (LocateInSlices(slices, address) is { } key && claimed.Add(key))
                {
                    bytes++;
                }
            }

            if (bytes == 0)
            {
                continue;
            }

            switch (origin)
            {
                case StorageOrigin.PoolSlot slot:
                    var slots = poolSlots.TryGetValue(slot.Owner, out var existing)
                        ? existing
                        : poolSlots[slot.Owner] = new SortedDictionary<int, int>();
                    slots[slot.Slot] = slots.GetValueOrDefault(slot.Slot) + bytes;
                    break;
                case StorageOrigin.State state:
                    states[state] = states.GetValueOrDefault(state) + bytes;
                    break;
                case StorageOrigin.PoolField or StorageOrigin.Pool or StorageOrigin.PoolSlots:
                    var pool = PoolOf(origin)!;
                    poolFields[pool] = poolFields.GetValueOrDefault(pool) + bytes;
                    break;
                case StorageOrigin.InlinedLocal or StorageOrigin.CompilerTemporaryOrigin:
                    temporaryBytes += bytes;
                    break;
                default:
                    variableBytes += bytes;
                    break;
            }
        }

        // Fields whose pool holds no slot of the reserve yet, as when the reserve ran out first, still
        // belong to that pool.
        var pools = poolSlots.Keys
            .Union(poolFields.Keys)
            .Select(pool => poolSlots.TryGetValue(pool, out var slots)
                ? new PoolStorage(pool.Group.Name, pool.Name, slots.Count, slots.Values.Max(), slots.Values.Sum(), poolFields.GetValueOrDefault(pool))
                : new PoolStorage(pool.Group.Name, pool.Name, 0, 0, 0, poolFields.GetValueOrDefault(pool)));

        var totalUsed = slices.Sum(slice => slice.UsedBytes);
        var totalCapacity = slices.Sum(slice => slice.CapacityBytes);
        return new UserStorageBreakdown(
            pools.OrderBy(pool => pool.Name, StringComparer.Ordinal).ToArray(),
            states
                .Select(state => new StateStorage(state.Key.Group.Name, state.Key.Path, state.Value))
                .OrderBy(state => state.Name, StringComparer.Ordinal)
                .ToArray(),
            variableBytes,
            temporaryBytes,
            totalUsed - claimed.Count,
            Math.Max(0, totalCapacity - totalUsed));
    }

    private static (int Slice, int Offset)? LocateInSlices(IReadOnlyList<UserStorageSlice> slices, int address)
    {
        for (var index = 0; index < slices.Count; index++)
        {
            var slice = slices[index];
            if (slice.OverflowBase is { } overflowBase)
            {
                var overflowOffset = address - overflowBase;
                if (overflowOffset >= 0 && overflowOffset < slice.UsedBytes)
                {
                    return (index, overflowOffset);
                }
            }

            var limit = slice.OverflowBase is null ? slice.UsedBytes : Math.Min(slice.UsedBytes, slice.CapacityBytes);
            var relative = address - slice.Start;
            if (relative >= 0 && relative < limit)
            {
                return (index, relative);
            }
        }

        return null;
    }

    private static int SharedByteRank(StorageOrigin origin) => origin switch
    {
        StorageOrigin.VariableOrigin => 1,
        StorageOrigin.InlinedLocal or StorageOrigin.CompilerTemporaryOrigin => 2,
        _ => 0,
    };

    // The pool an origin belongs to, or null.
    private static StorageOrigin.Pool? PoolOf(StorageOrigin origin) => origin switch
    {
        StorageOrigin.Pool pool => pool,
        StorageOrigin.PoolSlots slots => slots.Owner,
        StorageOrigin.PoolSlot slot => slot.Owner,
        StorageOrigin.PoolField field => field.Owner,
        _ => null,
    };

    /// <summary>What <paramref name="request"/> is for, in the words of a build error, and the pool it belongs to, or null.</summary>
    public static (string Description, StorageOrigin.Pool? Pool) Describe(UserStorageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request is not { Name: { } name, Origin: { } origin })
        {
            return ("unnamed scratch", null);
        }

        if (request.Length == 0)
        {
            return (Label(origin, name), PoolOf(origin));
        }

        var elementBytes = request.Bytes / request.Length;
        return (origin switch
        {
            StorageOrigin.PoolSlots slots => $"the {Count(request.Length, "slot")} of {Count(elementBytes, "byte")} of {Label(slots.Owner, name)}",
            StorageOrigin.VariableOrigin => $"the array '{name}' of {Count(request.Length, "element")} of {Count(elementBytes, "byte")}",
            StorageOrigin.InlinedLocal or StorageOrigin.CompilerTemporaryOrigin => Label(origin, name),
            _ => $"{Count(request.Length, "element")} of {Count(elementBytes, "byte")} of {Label(origin, name)}",
        }, PoolOf(origin));
    }

    /// <summary>The pools ordered from the largest total bytes down, tie-broken by name.</summary>
    internal IEnumerable<PoolStorage> PoolsLargestFirst() =>
        Pools
            .OrderByDescending(pool => pool.Bytes + pool.FieldBytes)
            .ThenBy(pool => pool.Name, StringComparer.Ordinal);

    /// <summary>
    /// The groups in a sentence, largest pools first, then largest library states, and then the other
    /// non-empty groups from the largest: what a build error lists when user RAM runs out. It names each
    /// pool and state by its group, the states of a group together, and temporaries as an author knows
    /// them, not by internal names.
    /// </summary>
    public string Summary()
    {
        var pools = PoolsLargestFirst()
            .Select(pool =>
            {
                var fields = pool.FieldBytes == 0 ? string.Empty : $" plus {Count(pool.FieldBytes, "byte")} of its own fields";
                return $"{pool.Group} '{pool.Name}' {Slots(pool)}{fields}";
            });
        var states = States
            .GroupBy(state => state.Group, state => state.Bytes, StringComparer.Ordinal)
            .Select(group => (Group: group.Key, Bytes: group.Sum()))
            .Where(group => group.Bytes > 0)
            .OrderByDescending(group => group.Bytes)
            .ThenBy(group => group.Group, StringComparer.Ordinal)
            .Select(group => $"{group.Group} {Count(group.Bytes, "byte")}");
        var others = new (string Text, int Bytes)[]
            {
                ($"named variables {Count(VariableBytes, "byte")}", VariableBytes),
                ($"temporaries of inlined calls {Count(TemporaryBytes, "byte")}", TemporaryBytes),
                ($"unnamed scratch {Count(UnnamedBytes, "byte")}", UnnamedBytes),
            }
            .Where(group => group.Bytes > 0)
            .OrderByDescending(group => group.Bytes)
            .Select(group => group.Text);
        return string.Join("; ", pools.Concat(states).Concat(others));
    }

    internal static string Count(int value, string unit) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:N0} {unit}{(value == 1 ? string.Empty : "s")}");

    // "12 slots × 10 bytes = 120 bytes", or, when the reserve ran out inside a slot, "12 full slots
    // of 14 bytes and 2 bytes of slot 12 = 170 bytes".
    private static string Slots(PoolStorage pool)
    {
        if (pool.Slots == 0)
        {
            return "no slot yet";
        }

        var whole = pool.Bytes == pool.Slots * pool.BytesPerSlot;
        if (whole)
        {
            return $"{Count(pool.Slots, "slot")} × {Count(pool.BytesPerSlot, "byte")} = {Count(pool.Bytes, "byte")}";
        }

        var fullSlots = pool.Slots - 1;
        var partial = pool.Bytes - fullSlots * pool.BytesPerSlot;
        return $"{Count(fullSlots, "full slot")} of {Count(pool.BytesPerSlot, "byte")} and {Count(partial, "byte")} " +
               $"of slot {fullSlots} = {Count(pool.Bytes, "byte")}";
    }

    private static string Label(StorageOrigin origin, string name) => origin switch
    {
        StorageOrigin.PoolSlot slot => $"slot {slot.Slot} of {Label(slot.Owner, name)}",
        StorageOrigin.PoolField field => $"the field '{field.Field}' of {Label(field.Owner, name)}",
        StorageOrigin.Pool pool => $"the {pool.Group.Name} '{pool.Name}'",
        StorageOrigin.State state => $"the {state.Group.Name}",
        StorageOrigin.InlinedLocal { Function: { } function } => $"a temporary of inlined '{function}'",
        StorageOrigin.InlinedLocal => "a temporary of an inlined SDK call",
        StorageOrigin.CompilerTemporaryOrigin => "a compiler temporary",
        _ => $"the variable '{name}'",
    };
}
