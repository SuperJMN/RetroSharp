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

        Assert.InRange(RandomCases.DrawStorage(variables.Select(variable => (variable.Name, variable.Size))), 0, Target.Id == "nes" ? 6 : 0);
    }
}
