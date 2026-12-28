namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

// Calibrates the worst-case cost of each runtime arithmetic loop (RetroSharp.Language.md §5) on a
// target's test CPU. Each probe program brackets statements between writes to `mark` with
// increasing values: a baseline `z = x;` and then the probed `z = x op y;` over the same
// variables. The probe minus its baseline is the loop plus moving the second operand into place,
// which is what the price covers. Every probe runs in two rounds and keeps the cheaper one, which
// discards a round an interrupt lengthened. The operands drive the longest path of each loop:
// every multiplier bit set or clear (a Z80 skips an add more slowly than it makes one), a
// subtraction on every division step, negative operands and zero divisors for the sign fix-ups,
// and shift counts at and past the width.
internal static class RuntimeArithmeticCostCases
{
    private const int Rounds = 2;

    internal sealed record Probe(string LeftType, string RightType, string Operator, int Left, int Right)
    {
        public override string ToString() => $"{LeftType} {Left} {Operator} {RightType} {Right}";
    }

    internal static TheoryData<RuntimeArithmeticOperation> Operations
    {
        get
        {
            var data = new TheoryData<RuntimeArithmeticOperation>();
            foreach (var operation in RuntimeArithmeticOperations.All)
            {
                data.Add(operation);
            }

            return data;
        }
    }

    internal static IReadOnlyList<Probe> Probes(RuntimeArithmeticOperation operation) => operation switch
    {
        RuntimeArithmeticOperation.Multiply8 =>
        [
            new("u8", "u8", "*", 255, 255),
            new("u8", "u8", "*", 1, 255),
            new("u8", "u8", "*", 170, 85),
            new("u8", "u8", "*", 255, 0),
        ],
        RuntimeArithmeticOperation.UnsignedDivide8 =>
        [
            new("u8", "u8", "/", 255, 1),
            new("u8", "u8", "%", 255, 1),
            new("u8", "u8", "/", 255, 0),
            new("u8", "u8", "/", 200, 7),
            new("u8", "u8", "/", 255, 255),
        ],
        RuntimeArithmeticOperation.SignedDivide8 =>
        [
            new("i8", "i8", "/", -127, -1),
            new("i8", "i8", "/", -127, 1),
            new("i8", "i8", "/", 127, -1),
            new("i8", "i8", "%", -127, -1),
            new("i8", "i8", "%", -127, 1),
            new("i8", "i8", "%", 127, -1),
            new("i8", "i8", "/", -127, 0),
            new("i8", "i8", "/", -128, -1),
            new("i8", "i8", "%", -128, -1),
            new("i8", "i8", "%", -127, 0),
        ],
        RuntimeArithmeticOperation.Multiply16 =>
        [
            new("u16", "u16", "*", 65535, 65535),
            new("u16", "u16", "*", 1, 65535),
            new("u16", "u16", "*", 43690, 21845),
            new("u16", "u16", "*", 65535, 0),
        ],
        RuntimeArithmeticOperation.UnsignedDivide16 =>
        [
            new("u16", "u16", "/", 65535, 1),
            new("u16", "u16", "%", 65535, 1),
            new("u16", "u16", "/", 65535, 0),
            new("u16", "u16", "/", 54321, 7),
            new("u16", "u16", "/", 65535, 65535),
        ],
        RuntimeArithmeticOperation.SignedDivide16 =>
        [
            new("i16", "i16", "/", -32767, -1),
            new("i16", "i16", "/", -32767, 1),
            new("i16", "i16", "/", 32767, -1),
            new("i16", "i16", "%", -32767, -1),
            new("i16", "i16", "%", -32767, 1),
            new("i16", "i16", "%", 32767, -1),
            new("i16", "i16", "/", -32767, 0),
            new("i16", "i16", "/", -32768, -1),
            new("i16", "i16", "%", -32768, -1),
            new("i16", "i16", "%", -32767, 0),
        ],
        RuntimeArithmeticOperation.Shift8 =>
        [
            new("u8", "u8", "<<", 255, 7),
            new("u8", "u8", "<<", 255, 8),
            new("u8", "u8", "<<", 255, 255),
            new("u8", "u8", ">>", 255, 8),
            new("u8", "u8", ">>", 255, 255),
            new("i8", "u8", ">>", -1, 8),
            new("i8", "u8", ">>", -1, 255),
        ],
        RuntimeArithmeticOperation.Shift16 =>
        [
            new("u16", "u8", "<<", 65535, 15),
            new("u16", "u8", "<<", 65535, 16),
            new("u16", "u8", "<<", 65535, 255),
            new("u16", "u8", ">>", 65535, 16),
            new("u16", "u16", ">>", 65535, 256),
            new("u16", "u16", "<<", 65535, 256),
            new("i16", "u8", ">>", -1, 16),
            new("i16", "u8", ">>", -1, 255),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    // A program whose build report lists runtime arithmetic in five functions: `Average` is a helper
    // expanded at two call sites, `Mean` a method two classes declare, `Geometry_Pool.Share` a static method
    // of a class whose name has an underscore (all named as written), and `score * 10` and `score / 2`
    // lower to direct code.
    internal const string ReportSource = """
        inline u16 Average(u16 total, u8 count) => total / count;
        struct Hero { u16 total; u16 Mean(u8 count) { return total / count; } }
        struct Foe { u16 total; u16 Mean(u8 count) { return total / count; } }
        static class Geometry_Pool { static u16 Share(u16 total, u8 count) { return total / count; } }

        void Main()
        {
            u16 score = 1234;
            u8 lives = 3;
            i16 speed = -300;
            u16 digit = score % 10;
            u16 mean = Average(score, lives);
            u16 other = Average(digit, lives);
            i16 slow = speed / 3;
            u8 bits = lives << lives;
            u8 product = lives * lives;
            u16 area = score * mean;
            u16 scaled = score * 10;
            u16 half = score / 2;
            Hero hero;
            Foe foe;
            u16 heroMean = hero.Mean(lives);
            u16 foeMean = foe.Mean(lives);
            u16 share = Geometry_Pool.Share(score, lives);
            while (true) { }
        }
        """;

    // What the report of ReportSource lists, function by function: operation id, operator, count.
    internal static IReadOnlyList<(string Function, IReadOnlyList<(string Operation, string Operator, int Count)> Operations)> ReportedOperations { get; } =
    [
        ("Average", [("divide-16", "/", 2)]),
        ("Foe.Mean", [("divide-16", "/", 1)]),
        ("Geometry_Pool.Share", [("divide-16", "/", 1)]),
        ("Hero.Mean", [("divide-16", "/", 1)]),
        ("Main",
        [
            ("multiply-8", "*", 1),
            ("multiply-16", "*", 1),
            ("divide-16", "%", 1),
            ("signed-divide-16", "/", 1),
            ("shift-8", "<<", 1),
        ]),
    ];

    internal static RuntimeArithmeticOperation Operation(string id) =>
        RuntimeArithmeticOperations.All.Single(operation => operation.Id() == id);

    /// <summary>
    /// The probe program of <paramref name="operation"/>. <paramref name="padding"/> two-instruction
    /// statements before the probes move every loop to another address, so a sweep over it places
    /// the loops' branches across page boundaries.
    /// </summary>
    internal static string Source(RuntimeArithmeticOperation operation, int padding = 0)
    {
        var probes = Probes(operation);
        var types = probes.SelectMany(probe => new[] { probe.LeftType, probe.RightType }).Distinct(StringComparer.Ordinal).ToArray();
        var source = new StringBuilder();
        source.AppendLine("void Main()");
        source.AppendLine("{");
        source.AppendLine("    u8 mark = 0;");
        source.AppendLine("    u8 pad = 255;");
        for (var statement = 0; statement < padding; statement++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"    pad = {1 + statement % 2};");
        }

        foreach (var type in types)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"    {type} x_{type} = 0;");
            source.AppendLine(CultureInfo.InvariantCulture, $"    {type} y_{type} = 0;");
            source.AppendLine(CultureInfo.InvariantCulture, $"    {type} z_{type} = 0;");
        }

        var mark = 0;
        for (var round = 0; round < Rounds; round++)
        {
            foreach (var probe in probes)
            {
                var x = $"x_{probe.LeftType}";
                var y = $"y_{probe.RightType}";
                var z = $"z_{probe.LeftType}";
                source.AppendLine(CultureInfo.InvariantCulture, $"    {x} = {probe.Left};");
                source.AppendLine(CultureInfo.InvariantCulture, $"    {y} = {probe.Right};");
                source.AppendLine(CultureInfo.InvariantCulture, $"    mark = {++mark}; {z} = {x}; mark = {++mark};");
                source.AppendLine(CultureInfo.InvariantCulture, $"    mark = {++mark}; {z} = {x} {probe.Operator} {y}; mark = {++mark};");
            }
        }

        source.AppendLine("    u8 done = 1;");
        source.AppendLine("    while (true) { }");
        source.AppendLine("}");
        return source.ToString();
    }

    /// <summary>
    /// The cost of each probe from the cycle of every write to <c>mark</c>, as (value, cycle) pairs in
    /// the order the program made them.
    /// </summary>
    internal static IReadOnlyList<(Probe Probe, long Cycles)> Measure(
        RuntimeArithmeticOperation operation,
        IReadOnlyList<(int Value, long Cycle)> markWrites,
        bool slowestRound = false)
    {
        var probes = Probes(operation);
        var runs = ProbeMarks(operation, markWrites);
        return probes
            .Select((probe, index) => (probe, Enumerable.Range(0, Rounds)
                .Select(round => runs[round * probes.Count + index])
                .Select(run => (run.ProbedTo - run.ProbedFrom) - (run.BaselineTo - run.BaselineFrom))
                .Aggregate(slowestRound ? Math.Max : Math.Min)))
            .ToArray();
    }

    /// <summary>
    /// The cycles each probed statement ran in, as (from, to) in the order <see cref="Measure"/> counts
    /// them, from the same writes to <c>mark</c>.
    /// </summary>
    internal static IReadOnlyList<(long From, long To)> ProbedWindows(
        RuntimeArithmeticOperation operation,
        IReadOnlyList<(int Value, long Cycle)> markWrites) =>
        ProbeMarks(operation, markWrites).Select(run => (run.ProbedFrom, run.ProbedTo)).ToArray();

    /// <summary>
    /// The cycle of the first write of each mark, checked against the number the program makes, as the
    /// four marks of every probe run in program order. This is the one place that knows their layout.
    /// </summary>
    private static ProbeRun[] ProbeMarks(RuntimeArithmeticOperation operation, IReadOnlyList<(int Value, long Cycle)> markWrites)
    {
        var cycles = markWrites
            .Where(write => write.Value != 0)
            .GroupBy(write => write.Value)
            .ToDictionary(group => group.Key, group => group.First().Cycle);
        var runCount = Rounds * Probes(operation).Count;
        Assert.True(cycles.Count == runCount * 4, $"Expected {runCount * 4} distinct mark writes, saw {cycles.Count}.");
        return Enumerable.Range(0, runCount)
            .Select(run => new ProbeRun(
                cycles[1 + run * 4], cycles[2 + run * 4],
                cycles[3 + run * 4], cycles[4 + run * 4]))
            .ToArray();
    }

    private readonly record struct ProbeRun(long BaselineFrom, long BaselineTo, long ProbedFrom, long ProbedTo);

    /// <summary>
    /// Checks the measured worst case against the target's table: the table must bound every probe
    /// and stay within a few percent of the slowest one, so the price is neither low nor padded.
    /// </summary>
    /// <remarks>
    /// <paramref name="placementAllowance"/> is what the loop can cost on top at a placement the probes
    /// did not hit, such as one more cycle for each taken 6502 branch that crosses a page; the price
    /// must cover the measurement plus that allowance.
    /// </remarks>
    internal static void AssertPrices(
        RuntimeArithmeticOperation operation,
        IReadOnlyList<(Probe Probe, long Cycles)> measured,
        long price,
        long placementAllowance = 0)
    {
        var worst = measured.MaxBy(probe => probe.Cycles);
        var bound = worst.Cycles + placementAllowance;
        var details = string.Join(", ", measured.Select(probe => $"{probe.Probe}: {probe.Cycles}"));
        Assert.True(bound <= price, $"{operation.Id()} costs up to {worst.Cycles} ({worst.Probe}) plus {placementAllowance} for its placement, above its price {price}. Measured {details}.");
        Assert.True(price <= bound + Math.Max(10, bound / 20), $"{operation.Id()} costs at most {worst.Cycles} ({worst.Probe}) plus {placementAllowance} for its placement, well below its price {price}. Measured {details}.");
    }
}
