namespace RetroSharp.Sdk;

// A declaration owns its fields together, including aliases. Writes still need their
// destination until dead stores have been removed. Calls use the storage they borrow.
internal sealed class LocationLifetimes
{
    private sealed class Usage
    {
        public HashSet<int> Declared { get; } = [];
        public Dictionary<int, int> LastUse { get; } = [];
        public HashSet<int> LiveIn { get; } = [];
    }

    private readonly Dictionary<int, HashSet<int>> entries = [];
    private readonly ILookup<int, int> ends;
    private readonly Dictionary<int, int> last = [];

    public LocationLifetimes(IReadOnlyList<Instruction> code, IReadOnlyList<FunctionBlock> blocks)
    {
        var binding = new Dictionary<ScalarLocation, int>();
        var uses = blocks.ToDictionary(block => block, _ => new Usage());
        foreach (var block in blocks)
        {
            var usage = uses[block];
            entries.Add(block.Start, usage.LiveIn);
            for (var i = block.Start; i < block.End; ++i)
            {
                switch (code[i])
                {
                    case Instruction.Declare declaration:
                        usage.Declared.Add(i);
                        usage.LastUse.Add(i, i);
                        foreach (var location in declaration.Locations.Values)
                        {
                            binding.Add(location, i);
                        }
                        break;
                    case Instruction.Read read:
                        Use(read.Source, i);
                        break;
                    case Instruction.Write write:
                        Use(write.Destination, i);
                        break;
                    case Instruction.LoadElement load:
                        Use(load.Source.First, i);
                        break;
                    case Instruction.StoreElement store:
                        Use(store.Destination.First, i);
                        break;
                    case Instruction.Call call:
                        foreach (var reference in call.References)
                        {
                            Use(reference, i);
                        }
                        break;
                }
            }

            void Use(ScalarLocation location, int at)
            {
                if (binding.TryGetValue(location, out var owner))
                {
                    usage.LastUse[owner] = at;
                    if (!usage.Declared.Contains(owner))
                    {
                        usage.LiveIn.Add(owner);
                    }
                }
            }
        }

        // Propagate back through all predecessors until even loop entries agree.
        var pending = new Queue<FunctionBlock>(blocks.Reverse());
        while (pending.TryDequeue(out var block))
        {
            foreach (var predecessor in block.Predecessors)
            {
                var before = uses[predecessor];
                var count = before.LiveIn.Count;
                foreach (var owner in uses[block].LiveIn)
                {
                    if (!before.Declared.Contains(owner))
                    {
                        before.LiveIn.Add(owner);
                    }
                }
                if (before.LiveIn.Count != count)
                {
                    pending.Enqueue(predecessor);
                }
            }
        }

        var boundaries = new List<(int At, int Owner)>();
        var liveOut = new HashSet<int>();
        foreach (var block in blocks)
        {
            var usage = uses[block];
            liveOut.Clear();
            foreach (var next in block.Successors)
            {
                liveOut.UnionWith(uses[next].LiveIn);
            }
            foreach (var owner in liveOut)
            {
                last[owner] = block.End - 1;
            }
            foreach (var (owner, at) in usage.LastUse)
            {
                if (!liveOut.Contains(owner))
                {
                    boundaries.Add((at, owner));
                    last[owner] = at;
                }
            }
        }
        ends = boundaries.ToLookup(item => item.At, item => item.Owner);
    }

    public IReadOnlySet<int>? LiveAtEntry(int index) => entries.GetValueOrDefault(index);
    public IEnumerable<int> EndingAt(int index) => ends[index];
    public bool CanRelease(int owner, int index) => last[owner] == index;
}
