namespace RetroSharp.Sdk;

using static Instruction;

// Version a unit-stride byte copy after its entry test. The original loop
// handles wrapped indices and possible aliases of either control byte.
internal sealed record CopyLoop(int Cursor, int Limit, int Source, int Destination, bool Backward, int Maximum)
{
    internal bool Guarded => Maximum < byte.MaxValue;

    internal readonly record struct Costs(int Setup, int SavedPerByte, Func<int, int> Remaining);

    internal static CopyLoop? Select(IReadOnlyList<Instruction> code, FunctionBlock block, FunctionStorage storage,
        Costs costs)
    {
        int start = block.Start, end = block.End;
        if (start < 3 || end >= code.Count || end - start < 6 ||
            code[start] is not Start head || code[end] is not Start { Label.ClosesLoop: true } exit ||
            Test(start, false, exit.Label) is not { } entry || Test(end, true, head.Label) != entry)
        {
            return null;
        }

        (ScalarLocation Low, ScalarLocation High)? Test(int at, bool when, BlockLabel target)
        {
            if (code[at - 1] is Branch { Test: Relation.Less } test && test.When == when && test.Target == target &&
                code[at - 3] is Read { Source.Type: "u8" } a && code[at - 2] is Read { Source.Type: "u8" } b)
            {
                if (test.Left == a.Value && test.Right == b.Value) return (a.Source, b.Source);
                if (test.Right == a.Value && test.Left == b.Value) return (b.Source, a.Source);
            }
            return null;
        }

        ScalarLocation? index = null;
        int stride = 0;
        var offsets = new Dictionary<ScalarValue, int>();
        LoadElement? load = null;
        StoreElement? store = null;
        bool stepped = false;
        for (int i = start + 1; i < end - 3; ++i)
        {
            switch (code[i])
            {
                case OpenScope or Leave or ValidateNarrowing:
                    break;
                case Read read when read.Source == entry.Low || read.Source == entry.High:
                    index ??= read.Source;
                    if (index != read.Source) return null;
                    stride = index == entry.High ? -1 : 1;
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
        int cursor = storage.Address(index), limit = storage.Address(backward ? entry.Low : entry.High);
        int sourceBase = storage.Address(load.Source.First), destinationBase = storage.Address(store.Destination.First);
        int source = sourceBase + from, destination = destinationBase + to;
        int maximum = 256 - Math.Max(from, to);
        // Keep both accesses in canonical RAM. Neither may see the deferred
        // cursor store, and the destination must not change the limit.
        maximum = Math.Min(maximum, costs.Remaining(sourceBase) - from);
        maximum = Math.Min(maximum, costs.Remaining(destinationBase) - to);
        if (cursor >= source) maximum = Math.Min(maximum, cursor - source);
        if (cursor >= destination) maximum = Math.Min(maximum, cursor - destination);
        if (limit >= destination) maximum = Math.Min(maximum, limit - destination);
        if (maximum <= costs.Setup / costs.SavedPerByte || cursor == limit) return null;
        return new(cursor, limit, source, destination, backward, maximum);
    }
}
