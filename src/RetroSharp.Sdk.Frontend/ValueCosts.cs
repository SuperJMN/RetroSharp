namespace RetroSharp.Sdk;

// Relative executions, not a cycle prediction. Give an inner loop four
// times the weight of its parent, with a cap for deeply nested expansions.
internal sealed class ValueCosts
{
    private readonly Dictionary<ScalarValue, int> demand = [];
    private readonly int[] weight;
    private readonly int[] nextEffect;

    private readonly List<(int Start, int End)> loops = [];

    internal int LiveThroughLoop(int first, int last)
    {
        foreach (var loop in loops)
        {
            if (first < loop.Start && last >= loop.Start && last < loop.End)
            {
                last = loop.End;
            }
        }
        return last;
    }

    internal ValueCosts(IReadOnlyList<Instruction> code)
    {
        weight = new int[code.Count];
        nextEffect = new int[code.Count];
        var nested = new Stack<int>();
        for (int i = 0; i < code.Count; ++i)
        {
            if (code[i] is Instruction.Start start)
            {
                if (start.Label.OpensLoop)
                {
                    nested.Push(i);
                }
                if (start.Label.ClosesLoop)
                {
                    loops.Add((nested.Pop(), i));
                }
            }
            weight[i] = 1 << (2 * Math.Min(nested.Count, 4));
            foreach (var input in code[i].Inputs)
            {
                demand[input] = demand.GetValueOrDefault(input) + weight[i];
            }
        }
        int effect = code.Count;
        for (int i = code.Count - 1; i >= 0; --i)
        {
            nextEffect[i] = effect;
            if (code[i] is not Instruction.ValidateNarrowing && (code[i].Effects & ~InstructionEffects.Read) != 0)
            {
                effect = i;
            }
        }
    }

    internal int Weight(int index) => weight[index];

    internal int Traffic(ScalarValue value, int definition) =>
        (value.Word ? 2 : 1) * (weight[definition] + demand.GetValueOrDefault(value));

    internal bool Stable(int definition, int last) => last <= nextEffect[definition];

    // Compare the cost of a byte store and all reloads with repeating the
    // shifts and adds at each use. The first calculation is common to both.
    internal bool SaveOffset(int stride, List<(int Position, ScalarValue Index)> uses, int storeCost, int addCost)
    {
        int adds = int.Log2(stride) + int.PopCount(stride) - 1;
        return uses.Skip(1).Sum(use => (long)weight[use.Position]) * adds * addCost >
            (long)weight[uses[0].Position] * storeCost;
    }

    // First share a slot among disjoint intervals of the same width.
    // Allocate the busiest slots first while fast storage is available.
    internal sealed class Slots(ValueCosts costs)
    {
        private sealed class Slot(bool word)
        {
            public bool Word { get; } = word;
            public int Until { get; set; }
            public long Traffic { get; set; }
            public List<ScalarValue> Values { get; } = [];
        }

        private readonly List<Slot> slots = [];

        public void Add(ScalarValue value, int start, int end)
        {
            var slot = slots.Find(s => s.Word == value.Word && s.Until <= start);
            if (slot is null)
            {
                slot = new Slot(value.Word);
                slots.Add(slot);
            }
            slot.Until = end;
            slot.Traffic += costs.Traffic(value, start);
            slot.Values.Add(value);
        }

        public void Assign(Func<int, bool, int> allocate, Action<ScalarValue, int> assign)
        {
            int number = 0;
            foreach (var slot in slots.OrderByDescending(s => s.Traffic / (s.Word ? 2 : 1)))
            {
                int address = allocate(number++, slot.Word);
                foreach (var value in slot.Values)
                {
                    assign(value, address);
                }
            }
        }
    }
}
