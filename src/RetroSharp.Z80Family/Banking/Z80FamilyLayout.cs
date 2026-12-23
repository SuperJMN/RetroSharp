using RetroSharp.Core;

namespace RetroSharp.Z80Family;

/// <summary>
/// The placement of an emitted program (#3895): where each emission of the builder's unplaced bytes goes and which
/// form each of its jumps takes, decided once the whole program is emitted. The banking model places ranges of
/// emissions in order (<see cref="Place"/>), leaving between them the room it fills itself, and
/// <see cref="Materialize"/> then writes the placed program into the builder.
/// </summary>
internal sealed class Z80FamilyLayout
{
    private readonly Z80FamilyBuilder builder;
    // The unplaced and the placed offset of each emission, and of the program's end after the last.
    private readonly int[] starts;
    private readonly int[] placed;
    // The jump each emission is, as an index into the builder's jumps, or -1.
    private readonly int[] jumpAt;
    // Each jump's target: the emission its label lies in and how far into it, or -1 for a label placed elsewhere.
    private readonly (int Item, int Delta)[] targets;
    private readonly bool[] relative;
    private readonly bool[] far;
    private readonly Dictionary<int, int> pads;
    private HashSet<int>? omitted;

    public Z80FamilyLayout(Z80FamilyBuilder builder)
    {
        this.builder = builder;
        starts = [.. builder.ItemStarts, builder.Bytes.Count];
        placed = new int[starts.Length];
        jumpAt = new int[Count];
        Array.Fill(jumpAt, -1);
        targets = new (int, int)[builder.Jumps.Count];
        relative = new bool[targets.Length];
        far = new bool[targets.Length];
        pads = builder.Pads.ToDictionary(pad => pad.Item, pad => pad.Address);
        for (var jump = 0; jump < targets.Length; jump++)
        {
            jumpAt[builder.Jumps[jump].Item] = jump;
            targets[jump] = builder.Labels.TryGetValue(builder.Jumps[jump].Label, out var offset) ? Locate(starts, offset) : (-1, 0);
        }
    }

    /// <summary>The number of emissions.</summary>
    public int Count => starts.Length - 1;

    /// <summary>The emission an unplaced offset lies in, <see cref="Count"/> for the program's end.</summary>
    public int ItemOf(int offset) => Locate(starts, offset).Item;

    /// <summary>The emission a placed offset lies in or, in the room before one, that one.</summary>
    public int ItemAt(int placedOffset)
    {
        var item = Locate(placed, placedOffset).Item;
        return item < Count && placedOffset >= placed[item] + Size(item) ? item + 1 : item;
    }

    /// <summary>The emission a jump or call to <paramref name="label"/> enters, or -1 for a label placed elsewhere.</summary>
    public int TargetOf(string label) => builder.Labels.TryGetValue(label, out var offset) ? ItemOf(offset) : -1;

    public int UnplacedStart(int item) => starts[item];

    /// <summary>Where an emission starts in the placed program; where it ends, for <see cref="Count"/>.</summary>
    public int Start(int item) => placed[item];

    public int End(int item) => placed[item] + Size(item);

    /// <summary>The placed bytes of the emissions from <paramref name="from"/> to <paramref name="to"/>, both included, without the room between them.</summary>
    public int Bytes(int from, int to) => Enumerable.Range(from, Math.Min(to, Count - 1) - from + 1).Sum(Size);

    /// <summary>The smallest an emission can be: a jump in its relative form.</summary>
    public int SmallestSize(int item) => jumpAt[item] >= 0 ? 2 : starts[item + 1] - starts[item];

    public int Size(int item) => omitted?.Contains(item) == true ? 0
        : jumpAt[item] is >= 0 and var jump ? (relative[jump] ? 2 : 3) : starts[item + 1] - starts[item];

    /// <summary>Whether the emission is, as last placed, a jump through its bank's far transfer.</summary>
    public bool IsFar(int item) => jumpAt[item] is >= 0 and var jump && far[jump];

    /// <summary>The placed offset of an unplaced one: a label where an emission starts follows the room left before it.</summary>
    public int Map(int offset)
    {
        var (item, delta) = Locate(starts, offset);
        return placed[item] + delta;
    }

    private static (int Item, int Delta) Locate(int[] offsets, int offset)
    {
        var index = Array.BinarySearch(offsets, offset);
        index = index >= 0 ? index : ~index - 1;
        return (index, offset - offsets[index]);
    }

    /// <summary>
    /// The targets the jumps of the emissions from <paramref name="from"/> up to <paramref name="to"/> would reach
    /// through the far transfer: those that may use it and whose target <paramref name="direct"/> does not reach.
    /// </summary>
    public IEnumerable<string> FarTargets(int from, int to, Func<int, bool> direct)
    {
        for (var item = from; item < to; item++)
        {
            if (jumpAt[item] is >= 0 and var jump && builder.Jumps[jump].CanUseFarJump && targets[jump].Item >= 0 && !direct(targets[jump].Item))
            {
                yield return builder.Jumps[jump].Label;
            }
        }
    }

    /// <summary>
    /// Places the emissions from <paramref name="from"/> up to <paramref name="to"/> from <paramref name="position"/>
    /// on, with <paramref name="gap"/> bytes of room before the emission <paramref name="gapAt"/>, and returns where
    /// they end. Every jump among them starts in its relative form and takes three bytes when its target is out of
    /// reach or is not one <paramref name="direct"/> reaches without changing bank; inside the range distances only
    /// grow with sizes, so a jump that grew stays out of reach and none is absolute where the relative form reaches.
    /// </summary>
    public int Place(int from, int to, int position, Func<int, bool> direct, int gapAt = -1, int gap = 0)
    {
        for (var item = from; item < to; item++)
        {
            if (jumpAt[item] is >= 0 and var jump)
            {
                var reached = targets[jump].Item < 0 || direct(targets[jump].Item);
                relative[jump] = reached;
                far[jump] = !reached && builder.Jumps[jump].CanUseFarJump;
            }
        }

        while (true)
        {
            var at = position;
            for (var item = from; item <= to; item++)
            {
                at += item == gapAt ? gap : 0;
                if (pads.TryGetValue(item, out var address) && (item < to || item == Count))
                {
                    var pad = address - builder.Banking.AddressOfOffset(at);
                    at += pad >= 0 ? pad : throw new InternalCompilerError($"The code before ${address:X4} overruns it by {-pad} bytes.");
                }

                placed[item] = at;
                at += item < to ? Size(item) : 0;
            }

            var grew = false;
            for (var item = from; item < to; item++)
            {
                if (jumpAt[item] is >= 0 and var jump && relative[jump] && !Reaches(item, jump, from))
                {
                    relative[jump] = false;
                    grew = true;
                }
            }

            // Only after the original fits. Keep each jump's form: relaxing a JP to JR
            // can cost two T-states. Past the last pad all internal distances only shrink.
            if (!grew && omitted is null && placed[to] <= builder.FlatLimit && builder.UnreachableJumps.Count != 0
                && builder.UnreachableJumps.Min() >= pads.Keys.DefaultIfEmpty().Max()
                && targets.All(t => t.Item >= 0) && builder.RelativeFixups.All(f => builder.Labels.ContainsKey(f.Label)))
            {
                omitted = builder.UnreachableJumps;
                continue;
            }

            if (!grew)
            {
                return placed[to];
            }
        }
    }

    // Whether the relative form of a jump reaches its target: by placed offsets inside the range being placed, which
    // one bank holds, and by addresses for a target placed before it or elsewhere.
    private bool Reaches(int item, int jump, int from)
    {
        var after = placed[item] + 2;
        var (target, delta) = targets[jump];
        int distance;
        if (target >= from)
        {
            distance = placed[target] + delta - after;
        }
        else if (target >= 0)
        {
            distance = builder.Banking.AddressOfOffset(placed[target] + delta) - builder.Banking.AddressOfOffset(after);
        }
        else if (builder.TryExternalAddress(builder.Jumps[jump].Label, out var address))
        {
            distance = address - builder.Banking.AddressOfOffset(after);
        }
        else
        {
            return false;
        }

        return distance is >= -128 and <= 127;
    }

    /// <summary>
    /// Writes the placed program into the builder, with every offset the builder holds moved to it, and each jump
    /// in its form with the fixup that form needs. A far jump gets none: its banking model writes its veneer.
    /// </summary>
    public void Materialize()
    {
        var image = new byte[placed[Count]];
        for (var item = 0; item < Count; item++)
        {
            if (omitted?.Contains(item) == true) continue;
            if (jumpAt[item] is >= 0 and var jump && relative[jump])
            {
                image[placed[item]] = Z80FamilyBuilder.RelativeJumpOpcode(builder.Bytes[starts[item]])!.Value;
            }
            else
            {
                builder.Bytes.CopyTo(starts[item], image, placed[item], starts[item + 1] - starts[item]);
            }
        }

        foreach (var (offset, build) in builder.AddressedItems)
        {
            var bytes = build(builder.Banking.AddressOfOffset(Map(offset)));
            bytes.CopyTo(image, Map(offset));
        }

        builder.Relocate(image, Map);
        for (var jump = 0; jump < targets.Length; jump++)
        {
            var (item, label, _, unit) = builder.Jumps[jump];
            if (omitted?.Contains(item) == true) continue;
            if (relative[jump])
            {
                builder.RelativeFixups.Add(new Z80FamilyRelativeFixup(placed[item] + 1, label, item, unit));
            }
            else if (!far[jump])
            {
                builder.AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(placed[item] + 1, label, ChecksTargetBank: true, item, unit));
            }
        }
    }

    /// <summary>Each far jump among the emissions from <paramref name="from"/> up to <paramref name="to"/>: where it is placed and its target.</summary>
    public IEnumerable<(int Offset, string Label)> FarJumps(int from, int to)
    {
        for (var item = from; item < to; item++)
        {
            if (IsFar(item))
            {
                yield return (placed[item], builder.Jumps[jumpAt[item]].Label);
            }
        }
    }
}
