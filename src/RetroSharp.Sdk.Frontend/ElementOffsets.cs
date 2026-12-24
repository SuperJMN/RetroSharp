namespace RetroSharp.Sdk;

internal static class ElementOffsets
{
    private sealed class Group : List<(int Position, ScalarValue Index)>;
    private readonly record struct OffsetKey(ScalarLocation Index, int Declaration, string Array);

    // Track a scaled scalar index along all incoming edges. Back edges, calls and
    // writes to the index end the proof. Only scalar locals have a unique identity.
    public static Dictionary<ScalarValue, (ushort Address, bool First)> Plan(IReadOnlyList<Instruction> code,
        IReadOnlyList<FunctionBlock> blocks, Func<int, ushort> allocate)
    {
        var useCounts = code.SelectMany(op => op.Inputs).CountBy(value => value).ToDictionary();
        var scalars = new HashSet<ScalarLocation>();
        var declarationsByField = new Dictionary<ScalarLocation, int>();
        for (var index = 0; index < code.Count; index++)
        {
            if (code[index] is not Instruction.Declare declaration)
            {
                continue;
            }

            if (declaration.Locations.TryGetValue(declaration.Local.Name, out var scalar))
            {
                scalars.Add(scalar);
            }
            else
            {
                foreach (var field in declaration.Locations.Values)
                {
                    declarationsByField.Add(field, index);
                }
            }
        }
        var exits = new Dictionary<FunctionBlock, Dictionary<OffsetKey, Group>>();
        var groups = new List<Group>();
        foreach (var block in blocks)
        {
            var known = new Dictionary<OffsetKey, Group>();
            if (block.Predecessors.Count > 0 && exits.TryGetValue(block.Predecessors[0], out var first))
            {
                foreach (var (key, uses) in first)
                {
                    if (block.Predecessors.All(p => exits.TryGetValue(p, out var end) && end.GetValueOrDefault(key) == uses))
                    {
                        known.Add(key, uses);
                    }
                }
            }
            // A read identifies the current scalar only until the next effect.
            // Replacing an index must not suppress a read used elsewhere.
            var sources = new Dictionary<ScalarValue, ScalarLocation>();
            for (int i = block.Start; i < block.End; ++i)
            {
                var instruction = code[i];
                if (instruction is Instruction.Read readIndex && useCounts.GetValueOrDefault(readIndex.Value) == 1)
                {
                    sources.Add(readIndex.Value, readIndex.Source);
                }
                if (instruction is Instruction.Call)
                {
                    known.Clear();
                }
                if (instruction is Instruction.Write write)
                {
                    foreach (var key in known.Keys.Where(k => k.Index == write.Destination).ToArray())
                    {
                        known.Remove(key);
                    }
                }
                var element = instruction switch
                {
                    Instruction.LoadElement read => read.Source,
                    Instruction.StoreElement store => store.Destination,
                    _ => null
                };
                var source = element is null ? null : sources.GetValueOrDefault(element.Index);
                if ((instruction.Effects & ~InstructionEffects.Read) != 0)
                {
                    sources.Clear();
                }
                if (element?.Aggregate is not { } array || source is null || !scalars.Contains(source))
                {
                    continue;
                }
                // A declaration can hold several arrays, and a nested declaration
                // can shadow an outer array with a different stride.
                var pair = new OffsetKey(source, declarationsByField.GetValueOrDefault(element.First, -1), array);
                if (!known.TryGetValue(pair, out var group))
                {
                    known.Add(pair, group = []);
                    groups.Add(group);
                }
                group.Add((i, element.Index));
            }
            exits.Add(block, known);
        }
        var result = new Dictionary<ScalarValue, (ushort, bool)>();
        var slots = new List<(ushort Address, int Last)>();
        foreach (var group in groups.Where(group => group.Count > 1))
        {
            var slot = slots.FindIndex(s => s.Last < group[0].Position);
            if (slot < 0)
            {
                slot = slots.Count;
                slots.Add((allocate(slot), group[^1].Position));
            }
            slots[slot] = (slots[slot].Address, group[^1].Position);
            foreach (var use in group)
            {
                result.Add(use.Index, (slots[slot].Address, use == group[0]));
            }
        }
        return result;
    }
}
