namespace RetroSharp.Sdk;

using static Instruction;

internal static class AddressValues
{
    private sealed record Bound(ScalarLocation Source, int Maximum);

    // Number pure offsets independently of the field and the array. Only
    // ordinary independent storage can establish equality between two reads.
    internal static Instruction[] Number(Instruction[] code)
    {
        var exits = new Dictionary<FunctionBlock, Dictionary<(ScalarLocation, int, bool), ScaledOffset>>();
        var bounds = new Dictionary<FunctionBlock, Dictionary<ScalarLocation, Bound>>();
        var blocks = FunctionBlock.Partition(code);
        // Inspect both forward and back edges before numbering the first
        // access in a loop. A bound applies only on the edge that took it.
        var guards = new Dictionary<(FunctionBlock From, FunctionBlock To), Bound>();
        foreach (var block in blocks)
        {
            if (block.Successors.Count == 2 && block.End - block.Start >= 2 &&
                code[block.End - 1] is Branch { Test: Relation.Less, Left.Type: "u8", Right.Type: "u8", Right.Constant: int end } test &&
                end is > 0 and <= 255 && code[block.End - 2] is Read { Source.Independent: true } read &&
                read.Value == test.Left && block.Successors[0] != block.Successors[1])
            {
                guards[(block, block.Successors[test.When ? 0 : 1])] = new Bound(read.Source, end - 1);
            }
        }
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

            // An unchecked index need not be inside the declared array.
            // Only a known assignment or an actual comparison bounds it.
            var limits = block.Incoming(bounds, Invariant);
            foreach (var predecessor in block.Predecessors)
            {
                if (!guards.TryGetValue((predecessor, block), out var guard))
                {
                    continue;
                }
                var maximum = 0;
                foreach (var from in block.Predecessors)
                {
                    var path = guards.GetValueOrDefault((from, block));
                    var bound = path?.Source == guard.Source ? path : bounds.GetValueOrDefault(from)?.GetValueOrDefault(guard.Source);
                    maximum = Math.Max(maximum, bound?.Maximum ?? 255);
                }
                if (maximum < 255)
                {
                    limits[guard.Source] = new Bound(guard.Source, maximum);
                }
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
                    limits.Clear();
                    reads.Clear();
                }
                if (op is Write write)
                {
                    limits.Remove(write.Destination);
                    if (write is { Destination.Type: "u8", Value.Constant: int value } && value is >= 0 and < 255)
                    {
                        limits[write.Destination] = new Bound(write.Destination, value);
                    }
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
            bounds.Add(block, limits);

            Element NumberElement(Element element)
            {
                if (!reads.TryGetValue(element.Index, out var source))
                {
                    return element;
                }
                var key = (source, element.Offset.Stride, element.Offset.Wide);
                if (!known.TryGetValue(key, out var offset))
                {
                    offset = limits.TryGetValue(source, out var bound)
                        ? element.Offset with
                        {
                            MaximumIndex = bound.Maximum,
                            Wide = element.Offset.Wide && bound.Maximum * element.Offset.Stride > 255
                        }
                        : element.Offset;
                    known.Add(key, offset);
                }
                return new Element(new ElementAddress(element.First, offset), element.Index);
            }
        }
        return code;
    }

    // Fuse single-use definitions before pricing live ranges. Only pure
    // values and ordinary reads may separate the read from the write.
    internal static IReadOnlyList<Instruction> SelectUpdates(IReadOnlyList<Instruction> code)
    {
        var uses = code.SelectMany(op => op.Inputs).CountBy(v => v).ToDictionary();
        var definitions = new Dictionary<ScalarValue, int>();
        var selected = new List<Instruction>(code.Count);
        var removed = new HashSet<int>();
        foreach (var op in code)
        {
            if (op is Instruction.StoreElement store && definitions.TryGetValue(store.Value, out int arithmetic) &&
                selected[arithmetic] is Instruction.Binary binary && uses[store.Value] == 1 &&
                (TryUpdate(binary.Left, binary.Right) || binary.Operator != "-" && TryUpdate(binary.Right, binary.Left)))
            {
                definitions.Clear();
                continue;
            }
            if (op is Instruction.Read or Instruction.LoadElement or Instruction.Convert or Instruction.Binary)
            {
                definitions[op.Result!] = selected.Count;
            }
            else if (op is not Instruction.ValidateNarrowing)
            {
                definitions.Clear();
            }
            selected.Add(op);

            bool TryUpdate(ScalarValue source, ScalarValue operand)
            {
                if (!definitions.TryGetValue(source, out int index) || uses[source] != 1 ||
                    selected[index] is not Instruction.LoadElement load || load.Source.Address != store.Destination.Address ||
                    operand.Word != store.Value.Word || source.Word != store.Value.Word)
                {
                    return false;
                }
                removed.Add(index);
                removed.Add(arithmetic);
                selected.Add(new Instruction.StoreElement(store.Destination, operand, store.Target, binary.Operator));
                return true;
            }
        }
        return selected.Where((_, i) => !removed.Contains(i)).ToArray();
    }

    // A selector may already have the effective address. Charge only
    // uses that would actually need a multiply. A read disappears only
    // if every use can use a held address or a cached offset.
    internal static Dictionary<ScaledOffset, (ushort Address, int InitializeAt)> Allocate(
        IReadOnlyList<Instruction> code, ValueCosts costs, int storeCost, int addCost, Func<int, ushort> allocate,
        IReadOnlySet<int> held, out HashSet<ScalarValue> redundant)
    {
        var counts = code.SelectMany(op => op.Inputs).CountBy(value => value).ToDictionary();
        var groups = new Dictionary<ScaledOffset, List<(int Position, ScalarValue Index)>>(ReferenceEqualityComparer.Instance);
        redundant = [];
        for (int i = 0; i < code.Count; ++i)
        {
            var element = code[i] switch
            {
                LoadElement load => load.Source,
                StoreElement store => store.Destination,
                _ => null
            };
            if (element is null)
            {
                continue;
            }
            if (held.Contains(i))
            {
                if (--counts[element.Index] == 0)
                {
                    redundant.Add(element.Index);
                }
                continue;
            }
            if (element.Offset is not { Stride: > 1, Wide: false } offset)
            {
                continue;
            }
            if (!groups.TryGetValue(offset, out var group))
            {
                groups.Add(offset, group = []);
            }
            group.Add((i, element.Index));
        }
        var result = new Dictionary<ScaledOffset, (ushort, int)>(ReferenceEqualityComparer.Instance);
        var slots = new List<(ushort Address, int Last)>();
        foreach (var (offset, group) in groups)
        {
            // Selection may have consumed the original load in an update.
            // A later use need not dominate both arms of a branch.
            if (group.Count < 2 || group[0].Index != offset.Index || !costs.SaveOffset(offset.Stride, group, storeCost, addCost) ||
                group.All(use => use.Index == group[0].Index) ||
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
            int last = costs.LiveThroughLoop(group[0].Position, group[^1].Position);
            slots[slot] = (slots[slot].Address, last);
            result.Add(offset, (slots[slot].Address, group[0].Position));
            foreach (var use in group)
            {
                if (use.Index != group[0].Index)
                {
                    redundant.Add(use.Index);
                }
            }
        }
        return result;
    }
}
