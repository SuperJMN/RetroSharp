namespace RetroSharp.Sdk;

// Offsets index the instruction list, including lexical markers. A marker by itself
// does not transfer control. Falling through an expanded call returns to its caller.
internal sealed class FunctionBlock(int start, int end)
{
    internal int Start { get; } = start;
    internal int End { get; } = end;
    internal List<FunctionBlock> Successors { get; } = [];
    internal List<FunctionBlock> Predecessors { get; } = [];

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
        return blocks;
    }
}
