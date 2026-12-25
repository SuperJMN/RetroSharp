namespace RetroSharp.Sdk;

using static Instruction;

internal static class AddressValues
{
    // Number pure offsets independently of the field and the array. Only
    // ordinary independent storage can establish equality between two reads.
    internal static Instruction[] Number(Instruction[] code)
    {
        var exits = new Dictionary<FunctionBlock, Dictionary<(ScalarLocation, int, bool), ScaledOffset>>();
        var blocks = FunctionBlock.Partition(code);
        foreach (var block in blocks)
        {
            // The first forward predecessor supplies a candidate. Every
            // other entry must agree. Disregard a back edge only for a
            // single-entry loop that cannot change the underlying scalar.
            var known = block.Incoming(exits, key => Invariant(key.Item1));

            bool Invariant(ScalarLocation location)
            {
                if (code[block.Start] is not Start { Label.OpensLoop: true })
                {
                    return false;
                }
                int end = block.Predecessors.Max(p => p.End);
                foreach (var inner in blocks.Where(b => b.Start > block.Start && b.Start < end))
                {
                    if (inner.Predecessors.Any(p => p.Start < block.Start || p.Start >= end))
                    {
                        return false;
                    }
                }
                for (int j = block.Start; j < end; j++)
                {
                    if (code[j].InvalidatesMemory || code[j] is TextSink or EndText ||
                        code[j] is Write write && write.Destination == location)
                    {
                        return false;
                    }
                }
                return true;
            }

            var reads = new Dictionary<ScalarValue, ScalarLocation>();
            for (int i = block.Start; i < block.End; i++)
            {
                var op = code[i];
                if (op is Read { Source.Independent: true } read)
                {
                    reads.Add(read.Value, read.Source);
                }
                if (op.InvalidatesMemory || op is TextSink or EndText)
                {
                    known.Clear();
                    reads.Clear();
                }
                if (op is Write write)
                {
                    foreach (var key in known.Keys.Where(k => k.Item1 == write.Destination).ToArray())
                    {
                        known.Remove(key);
                    }
                    reads.Clear();
                }
                code[i] = op switch
                {
                    LoadElement load => new LoadElement(NumberElement(load.Source), load.Value),
                    StoreElement store => new StoreElement(NumberElement(store.Destination), store.Value, store.Target),
                    _ => op
                };
            }
            exits.Add(block, known);

            Element NumberElement(Element element)
            {
                if (!reads.TryGetValue(element.Index, out var source))
                {
                    return element;
                }
                var key = (source, element.Offset.Stride, element.Offset.Wide);
                if (known.TryAdd(key, element.Offset))
                {
                    return element;
                }
                return new Element(new ElementAddress(element.First, known[key]), element.Index);
            }
        }
        return code;
    }

    // Only cache an offset when all uses of each replaced read use that
    // offset. In particular a captured index may also survive an effect.
    internal static Dictionary<ScalarValue, (ushort Address, int? InitializeAt)> Allocate(
        IReadOnlyList<Instruction> code, ValueCosts costs, int storeCost, int addCost, Func<int, ushort> allocate)
    {
        var counts = code.SelectMany(op => op.Inputs).CountBy(value => value).ToDictionary();
        var groups = new Dictionary<ScaledOffset, List<(int Position, ScalarValue Index)>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < code.Count; ++i)
        {
            var element = code[i] switch
            {
                LoadElement load => load.Source,
                StoreElement store => store.Destination,
                _ => null
            };
            if (element?.Offset is not { Stride: > 1, Wide: false } offset)
            {
                continue;
            }
            if (!groups.TryGetValue(offset, out var group))
            {
                groups.Add(offset, group = []);
            }
            group.Add((i, element.Index));
        }
        var result = new Dictionary<ScalarValue, (ushort, int?)>();
        var slots = new List<(ushort Address, int Last)>();
        foreach (var (offset, group) in groups)
        {
            if (group.Count < 2 || !costs.SaveOffset(offset.Stride, group, storeCost, addCost) || group.Select(u => u.Index).Distinct().Count() == 1 ||
                group.CountBy(u => u.Index).Any(pair => pair.Value != counts[pair.Key]))
            {
                continue;
            }
            int slot = slots.FindIndex(s => s.Last < group[0].Position);
            if (slot < 0)
            {
                slot = slots.Count;
                slots.Add((allocate(slot), 0));
            }
            // An offset defined before a loop is live through the last
            // back edge, including iterations that skip its last use.
            int last = costs.LiveThroughLoop(group[0].Position, group[^1].Position);
            slots[slot] = (slots[slot].Address, last);
            foreach (var use in group)
            {
                result.TryAdd(use.Index, (slots[slot].Address, use == group[0] ? use.Position : null));
            }
        }
        return result;
    }
}
