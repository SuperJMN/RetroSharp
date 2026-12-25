namespace RetroSharp.Sdk;

using static Instruction;

// Version a unit-stride byte copy after its entry test. The original loop
// handles wrapped indices and possible aliases of either control byte.
internal sealed record CopyLoop(int Cursor, int Limit, bool Immediate, int Source, int Destination,
    bool Backward, int Maximum, BlockLabel? GuardedExit)
{
    internal readonly record struct Costs(int Setup, int SavedPerByte, Func<int, int> Remaining);

    internal static CopyLoop? Select(IReadOnlyList<Instruction> code, FunctionBlock block, FunctionStorage storage,
        Costs costs)
    {
        int start = block.Start, end = block.End;
        if (start < 1 || end >= code.Count || end - start < 6 ||
            code[start] is not Start head || code[end] is not Start { Label.ClosesLoop: true } exit ||
            Test(end, true, head.Label) is not { } bounds)
        {
            return null;
        }

        (ScalarLocation? Low, ScalarLocation? High, int? Constant)? Test(int at, bool when, BlockLabel target)
        {
            if (at < 2 || code[at - 1] is not Branch { Test: Relation.Less, Left.Type: "u8", Right.Type: "u8" } test ||
                test.Target != target || code[at - 2] is not Read { Source.Type: "u8" } b) return null;
            // Comparison canonicalizes k < i to !(i < k + 1).
            if (test.Left == b.Value && test.Right.Constant is > 0 and <= 255)
                return test.When == when ? (b.Source, null, test.Right.Constant) : (null, b.Source, test.Right.Constant - 1);
            if (test.When != when || at < 3 || code[at - 3] is not Read { Source.Type: "u8" } a) return null;
            if (test.Left == a.Value && test.Right == b.Value) return (a.Source, b.Source, null);
            if (test.Right == a.Value && test.Left == b.Value) return (b.Source, a.Source, null);
            return null;
        }

        // A proven nonempty loop may already have lost its entry branch.
        int? initial = null;
        if (Test(start, false, exit.Label) != bounds)
        {
            if (bounds.Constant is not int limitValue || code[start - 1] is not Write { Value.Constant: int value } init ||
                init.Destination != (bounds.Low ?? bounds.High) || (bounds.Low is null ? value <= limitValue : value >= limitValue))
                return null;
            initial = value;
        }

        ScalarLocation? index = null;
        int stride = 0;
        var offsets = new Dictionary<ScalarValue, int>();
        LoadElement? load = null;
        StoreElement? store = null;
        bool stepped = false;
        for (int i = start + 1; i < end - (bounds.Constant.HasValue ? 2 : 3); ++i)
        {
            switch (code[i])
            {
                case OpenScope or Leave or ValidateNarrowing:
                    break;
                case Read read when read.Source == bounds.Low || read.Source == bounds.High:
                    index ??= read.Source;
                    if (index != read.Source) return null;
                    stride = index == bounds.High ? -1 : 1;
                    offsets.Add(read.Value, stepped ? stride : 0);
                    break;
                case Binary { Operator: "+" or "-", Right.Constant: int delta, To.Type: "u8" } sum
                    when offsets.TryGetValue(sum.Left, out int offset):
                    offsets.Add(sum.To, offset + (sum.Operator == "+" ? delta : -delta));
                    break;
                case Write write when !stepped && write.Destination == index &&
                    offsets.TryGetValue(write.Value, out int step) && step == stride:
                    stepped = true;
                    break;
                case LoadElement { Source.Offset.Stride: 1, Value.Type: "u8" } read when load is null:
                    load = read;
                    break;
                case StoreElement { Destination.Offset.Stride: 1, Update: null } write
                    when store is null && write.Value == load?.Value:
                    store = write;
                    break;
                default:
                    return null;
            }
        }
        if (!stepped || index is null || load is null || store is null ||
            !offsets.TryGetValue(load.Source.Index, out int from) ||
            !offsets.TryGetValue(store.Destination.Index, out int to)) return null;

        // Both directions visit [low, high). Normalize to that interval.
        bool backward = stride < 0;
        if (backward)
        {
            ++from;
            ++to;
        }
        if (from < 0 || to < 0) return null;
        int cursor = storage.Address(index);
        int limit = bounds.Constant ?? storage.Address((backward ? bounds.Low : bounds.High)!);
        int sourceBase = storage.Address(load.Source.First), destinationBase = storage.Address(store.Destination.First);
        int source = sourceBase + from, destination = destinationBase + to;
        int maximum = 256 - Math.Max(from, to);
        // Keep both accesses in canonical RAM. Neither may see the deferred
        // cursor store, and the destination must not change the limit.
        maximum = Math.Min(maximum, costs.Remaining(sourceBase) - from);
        maximum = Math.Min(maximum, costs.Remaining(destinationBase) - to);
        if (cursor >= source) maximum = Math.Min(maximum, cursor - source);
        if (cursor >= destination) maximum = Math.Min(maximum, cursor - destination);
        if (bounds.Constant is null)
        {
            if (cursor == limit) return null;
            if (limit >= destination) maximum = Math.Min(maximum, limit - destination);
        }
        int? high = backward ? initial : bounds.Constant;
        if (high > maximum || (high ?? maximum) <= costs.Setup / costs.SavedPerByte) return null;
        return new(cursor, limit, bounds.Constant.HasValue, source, destination, backward, maximum,
            high is null && maximum < byte.MaxValue ? exit.Label : null);
    }
}
