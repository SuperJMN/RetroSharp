namespace RetroSharp.TestSupport;

using Xunit;

// Programs over the Portable2D Random source and the values each must leave in RAM. The
// reference generator is the published algorithm, so every target is checked against the same
// sequence rather than against each other.
internal static class RandomCases
{
    internal const int SequenceLength = 8;
    internal const int DistributionDraws = 1024;

    // Seeds, the byte mixed in after seeding (or none), and whether the program seeds at all.
    internal static TheoryData<int, int?, bool> Sequences => new()
    {
        { 1, null, true },
        { 0xBEEF, null, true },
        { 0, null, true },
        { 0, null, false },
        { 0x1234, 0x5A, true },
    };

    // Bounds drawn with Next(bound), as a literal or from a runtime local.
    internal static TheoryData<int, bool> Bounds => new()
    {
        { 1, true },
        { 3, false },
        { 6, true },
        { 10, true },
        { 10, false },
        { 16, false },
    };

    internal static string SequenceSource(int seed, int? mix, bool seeded) => $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Random rng;
            u16 words[{{SequenceLength}}];
            u8 bytes[{{SequenceLength}}];
            {{(seeded ? $"rng.Seed({seed});" : string.Empty)}}
            {{(mix is { } entropy ? $"u8 entropy = {entropy}; rng.Mix(entropy);" : string.Empty)}}
            for (u8 i = 0; i < {{SequenceLength}}; i++)
            {
                u16 word = rng.NextWord();
                words[i] = word;
                u8 value = rng.NextByte();
                bytes[i] = value;
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    internal static string DistributionSource(int bound, bool literal) => $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Random rng;
            u16 counts[{{bound}}];
            u16 outside = 0;
            u8 bound = {{bound}};
            rng.Seed(0x1D2C);
            for (u16 i = 0; i < {{DistributionDraws}}; i++)
            {
                u8 value = rng.Next({{(literal ? bound.ToString() : "bound")}});
                if (value < bound) { u16 count = counts[value]; count = count + 1; counts[value] = count; } else { outside = outside + 1; }
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    // A program drawing `calls` times from each operation. Every draw writes straight into its
    // destination, so more calls reserve no more RAM.
    internal static string RepeatedDrawsSource(int calls) => $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Random rng;
            u8 bound = 7;
            {{string.Concat(Enumerable.Range(0, calls).Select(i => $"u16 word{i} = rng.NextWord(); u8 byte{i} = rng.NextByte(); u8 literal{i} = rng.Next(10); u8 runtime{i} = rng.Next(bound);\n"))}}
            while (true) { }
        }
        """;

    // The RAM the draws themselves reserve: everything but their destinations and the program's
    // own locals.
    internal static int DrawStorage(IEnumerable<(string Name, int Size)> variables) => variables
        .Where(variable => variable.Name is not ("rng.high" or "rng.low" or "bound")
                           && !variable.Name.StartsWith("word", StringComparison.Ordinal)
                           && !variable.Name.StartsWith("byte", StringComparison.Ordinal)
                           && !variable.Name.StartsWith("literal", StringComparison.Ordinal)
                           && !variable.Name.StartsWith("runtime", StringComparison.Ordinal))
        .Sum(variable => variable.Size);

    // Each operation runs between two writes of `phase`, so the cycles between phase k and k + 1
    // are one call plus one byte store. The inputs take the slow paths: the first draw after
    // seeding zero replaces the zero state, and a bound of 255 has every multiplier bit set.
    internal static readonly string[] CostedOperations =
    [
        "Seed",
        "Mix",
        "NextWord",
        "NextByte",
        "Next(literal bound)",
        "Next(runtime bound)",
    ];

    internal const string CostSource = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Random rng;
            u8 entropy = 0xA7;
            u8 bound = 255;
            u8 phase = 0;
            phase = 1;
            rng.Seed(0);
            phase = 2;
            rng.Mix(0);
            phase = 3;
            u16 word = rng.NextWord();
            phase = 4;
            u8 value = rng.NextByte();
            phase = 5;
            u8 literal = rng.Next(255);
            phase = 6;
            u8 runtime = rng.Next(bound);
            phase = 7;
            rng.Mix(entropy);
            while (true) { }
        }
        """;

    // Measured cost plus a margin, per operation in CostedOperations order, in each target's own
    // units. docs/Portable2DInput.md publishes the same upper bounds.
    internal static readonly long[] GameBoyBudget = [90, 120, 880, 560, 900, 1800];
    internal static readonly long[] MasterSystemBudget = [80, 100, 760, 480, 840, 1760];
    internal static readonly long[] NesBudget = [25, 30, 210, 130, 440, 950];

    internal static void AssertWithinBudget(IReadOnlyList<long> costs, IReadOnlyList<long> budget)
    {
        var report = string.Join(", ", CostedOperations.Select((name, i) => $"{name}={costs[i]}/{budget[i]}"));
        for (var i = 0; i < CostedOperations.Length; i++)
        {
            Assert.True(costs[i] <= budget[i], $"{CostedOperations[i]} exceeded its budget: {report}");
        }
    }

    internal static ushort[] ExpectedWords(int seed, int? mix, bool seeded)
    {
        var generator = new Reference(seeded ? (ushort)seed : (ushort)0);
        if (mix is { } entropy)
        {
            generator.Mix((byte)entropy);
        }

        var words = new ushort[SequenceLength];
        for (var i = 0; i < SequenceLength; i++)
        {
            words[i] = generator.NextWord();
            generator.NextByte();
        }

        return words;
    }

    internal static byte[] ExpectedBytes(int seed, int? mix, bool seeded)
    {
        var generator = new Reference(seeded ? (ushort)seed : (ushort)0);
        if (mix is { } entropy)
        {
            generator.Mix((byte)entropy);
        }

        var bytes = new byte[SequenceLength];
        for (var i = 0; i < SequenceLength; i++)
        {
            generator.NextWord();
            bytes[i] = generator.NextByte();
        }

        return bytes;
    }

    internal static int[] ExpectedCounts(int bound)
    {
        var generator = new Reference(0x1D2C);
        var counts = new int[bound];
        for (var i = 0; i < DistributionDraws; i++)
        {
            counts[generator.Next((byte)bound)]++;
        }

        return counts;
    }

    // Every value of the range is drawn, and none strays far from an even share.
    internal static void AssertCoversRange(int bound, IReadOnlyList<int> counts, int outside)
    {
        Assert.Equal(0, outside);
        Assert.Equal(DistributionDraws, counts.Sum());
        var share = (double)DistributionDraws / bound;
        Assert.All(counts, count => Assert.InRange(count, share * 0.75, share * 1.25));
    }

    // The xorshift the SDK source implements, written from its published definition.
    private sealed class Reference(ushort state)
    {
        private ushort state = state;

        public void Mix(byte entropy) => state ^= (ushort)(entropy | (entropy << 8));

        public ushort NextWord()
        {
            int x = state == 0 ? 0x2A5D : state;
            x = (x ^ (x << 7)) & 0xFFFF;
            x ^= x >> 9;
            x = (x ^ (x << 8)) & 0xFFFF;
            state = (ushort)x;
            return state;
        }

        public byte NextByte() => (byte)(NextWord() >> 8);

        public byte Next(byte bound) => (byte)(NextByte() * bound >> 8);
    }
}
