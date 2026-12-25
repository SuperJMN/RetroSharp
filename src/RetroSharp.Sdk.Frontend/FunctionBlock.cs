namespace RetroSharp.Sdk;

// Offsets index the instruction list, including lexical markers. A marker by itself
// does not transfer control. Falling through an expanded call returns to its caller.
internal sealed class FunctionBlock(int start, int end)
{
    internal int Start { get; } = start;
    internal int End { get; } = end;
    internal List<FunctionBlock> Successors { get; } = [];
    internal List<FunctionBlock> Predecessors { get; } = [];

    // A missing exit (including a back edge) or disagreement invalidates
    // the fact. No value can be assumed on just one arm of a diamond.
    internal Dictionary<TKey, TValue> Incoming<TKey, TValue>(
        Dictionary<FunctionBlock, Dictionary<TKey, TValue>> exits, Func<TKey, bool>? invariant = null) where TKey : notnull where TValue : class
    {
        var known = new Dictionary<TKey, TValue>();
        if (Predecessors.Count > 0 && exits.TryGetValue(Predecessors[0], out var first))
        {
            foreach (var (key, value) in first)
            {
                if (Predecessors.All(p => exits.TryGetValue(p, out var end)
                    ? end.GetValueOrDefault(key) == value : invariant?.Invoke(key) == true))
                {
                    known.Add(key, value);
                }
            }
        }
        return known;
    }

    internal static IReadOnlyList<FunctionBlock> Partition(IReadOnlyList<Instruction> code)
    {
        var blocks = new List<FunctionBlock>();
        var labels = new Dictionary<BlockLabel, FunctionBlock>();
        for (var start = 0; start < code.Count;)
        {
            var end = start + 1;
            while (end < code.Count && code[end] is not Instruction.Start &&
                   code[end - 1] is not (Instruction.Branch or Instruction.Jump))
            {
                ++end;
            }
            var block = new FunctionBlock(start, end);
            blocks.Add(block);
            if (code[start] is Instruction.Start label)
            {
                labels.Add(label.Label, block);
            }
            start = end;
        }

        for (var i = 0; i < blocks.Count; ++i)
        {
            var block = blocks[i];
            var last = code[block.End - 1];
            if (last is Instruction.Jump jump)
            {
                Connect(labels[jump.Target]);
                continue;
            }
            if (last is Instruction.Branch branch)
            {
                Connect(labels[branch.Target]);
            }
            if (i + 1 < blocks.Count)
            {
                Connect(blocks[i + 1]);
            }

            void Connect(FunctionBlock successor)
            {
                block.Successors.Add(successor);
                successor.Predecessors.Add(block);
            }
        }
        // Lexical markers after an unconditional transfer may form an
        // unreachable fall-through. They supply no values at a join.
        if (blocks.Count != 0)
        {
            var reached = new HashSet<FunctionBlock>();
            var pending = new Stack<FunctionBlock>();
            pending.Push(blocks[0]);
            while (pending.TryPop(out var current))
            {
                if (reached.Add(current))
                {
                    foreach (var successor in current.Successors)
                    {
                        pending.Push(successor);
                    }
                }
            }
            foreach (var block in reached)
            {
                block.Predecessors.RemoveAll(p => !reached.Contains(p));
            }
        }
        return blocks;
    }
}
