namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// The Portable2D <c>Random</c> source draws the reference sequence for a seed on every target,
/// keeps <c>Next(bound)</c> inside its range while covering all of it, and reserves no RAM of its
/// own. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>
/// and checks the per-call cost the SDK reference documents for its CPU.
/// </summary>
public abstract class RandomTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<int, int?, bool> Sequences => RandomCases.Sequences;

    [Theory]
    [MemberData(nameof(Sequences))]
    public void Draws_the_reference_sequence_for_a_seed(int seed, int? mix, bool seeded)
    {
        var run = Target.RunToDone(RandomCases.SequenceSource(seed, mix, seeded));

        var words = Enumerable.Range(0, RandomCases.SequenceLength).Select(i => (ushort)run.Word($"words[{i}]")).ToArray();
        var bytes = Enumerable.Range(0, RandomCases.SequenceLength).Select(i => (byte)run.Byte($"bytes[{i}]")).ToArray();
        Assert.Equal(RandomCases.ExpectedWords(seed, mix, seeded), words);
        Assert.Equal(RandomCases.ExpectedBytes(seed, mix, seeded), bytes);
    }

    [Fact]
    public void Range_subject_runs_once() => CheckRangeSubject(Target);

    internal static void CheckRangeSubject(ITargetUnderTest target)
    {
        var run = target.RunToDone("""
            struct Counter {
                u8 n;
                u8 Next() { n++; return n; }
            }
            void Main() {
                Counter counter;
                counter.n = 0;
                bool inside = counter.Next() in 1..2;
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(1, run.Byte("counter.n"));
        Assert.Equal(1, run.Byte("inside"));
    }

    [Fact]
    public void Bounds_see_the_original_subject_and_short_circuit()
    {
        var run = Target.RunToDone("""
            struct Counter {
                i8 n;
                i8 Start() { n = 3; return -2; }
            }
            void Main() {
                Counter counter;
                counter.n = -1;
                bool inside = counter.n in counter.Start()..0;
                i8 after = counter.n;
                counter.n = -3;
                bool outside = counter.n in -2..counter.Start();
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("inside=1 after=3 outside=0 counter.n=-3");
    }

    [Fact]
    public void A_computed_subject_has_one_value_at_the_width_of_both_bounds()
    {
        var run = Target.RunToDone("""
            struct Counter {
                u8 n;
                u8 Next() { n++; return n; }
            }
            void Main() {
                Counter counter;
                counter.n = 199;
                u8 selector = 1;
                u8 amount = 101;
                bool chosen = (selector switch { 1 => counter.Next(), _ => 0 }) in 200..201;
                bool inside = (counter.n + amount) in 100..310;
                bool outside = (counter.n + amount) in 300..90;
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("counter.n=200 chosen=1 inside=1 outside=0");
    }

    [Fact]
    public void A_range_in_an_omitted_argument_runs_once_at_the_call()
    {
        var run = Target.RunToDone("""
            struct Counter { u8 n; u8 Next() => n = n + 1; }
            void Mark(ref Counter c, bool hit = (c.n = 1) in 1..2) { if (hit) { c.n = 5; } }
            bool Shared(u8 v, u8 next, bool hit = v in 1..2) => v == 1 && hit && next == 2;
            bool Selected(Counter c, bool hit = c.n in 5..6) => hit && c.n == 5;
            bool Chance(ref Counter c, bool hit = (c.n = c.n + 1) in 1..2) => hit;
            void Main() {
                Counter counter;
                counter.n = 0;
                bool inside = Chance(ref counter);
                bool supplied = Chance(ref counter, false);
                u8 calls = counter.n;
                counter.n = 0;
                bool shared = Shared(counter.Next(), 2);
                bool before = Shared(counter.n, counter.Next());
                Counter counters[3];
                counters[1].n = 0;
                Counter index;
                index.n = 0;
                Mark(ref counters[index.Next()]);
                u8 marked = counters[1].n;
                Counter pick;
                pick.n = 0;
                bool selected = Selected(counters[pick.Next()]);
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("calls=1 inside=1 supplied=0 counter.n=2 shared=1 before=1 index.n=1 marked=5 pick.n=1 selected=1");
    }

    [Theory]
    [InlineData(32, 1)]
    [InlineData(96, 2)]
    [InlineData(1, 4)]
    [InlineData(33, 5)]
    public void Loot_decisions_use_one_draw(int seed, int expectedRoll)
    {
        var run = Target.RunToDone($$"""
            import RetroSharp.Portable2D;

            void Main() {
                Random rng;
                rng.Seed({{seed}});
                rng.Mix(0x5A);
                bool inside = rng.Next(8) in 2..5;
                u8 next = rng.NextByte();

                rng.Seed({{seed}});
                rng.Mix(0x5A);
                u8 roll = rng.Next(8);
                bool common = roll in 0..2;
                bool rare = roll in 2..5;
                u8 following = rng.NextByte();
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(expectedRoll, run.Byte("roll"));
        Assert.Equal(expectedRoll < 2 ? 1 : 0, run.Byte("common"));
        Assert.Equal(expectedRoll is >= 2 and < 5 ? 1 : 0, run.Byte("rare"));
        Assert.Equal(run.Byte("rare"), run.Byte("inside"));
        Assert.Equal(run.Byte("following"), run.Byte("next"));
    }

    public static TheoryData<int, bool> Bounds => RandomCases.Bounds;

    [Theory]
    [MemberData(nameof(Bounds))]
    public void Bounded_draws_cover_the_whole_range(int bound, bool literal)
    {
        var run = Target.RunToDone(RandomCases.DistributionSource(bound, literal));

        var counts = Enumerable.Range(0, bound).Select(i => run.Word($"counts[{i}]")).ToArray();
        RandomCases.AssertCoversRange(bound, counts, run.Word("outside"));
        Assert.Equal(RandomCases.ExpectedCounts(bound), counts);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Draws_stay_within_the_same_storage_bound_regardless_of_call_count(int calls)
    {
        var variables = Target.Build(RandomCases.RepeatedDrawsSource(calls)).Variables;

        Assert.Equal(0, RandomCases.DrawStorage(variables.Select(variable => (variable.Name, variable.Size))));
    }
}
