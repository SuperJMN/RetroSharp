namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A pure accessor that returns a word field or a word constant costs what reading the field or the
/// constant at the call site costs, through a class, an element of a closed generic's array and a
/// generic helper constrained to the accessors' interface, and still computes with its word width,
/// on every target. Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class TrivialAccessorCostTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Word_accessors_compute_like_csharp_with_their_word_width()
    {
        Target.Run(TrivialAccessorProgram.ChecksProgram()).AssertChecksPassed();
    }

    public static TheoryData<string, string> SizeComparisons => TrivialAccessorProgram.SizeComparisons;

    [Theory]
    [MemberData(nameof(SizeComparisons))]
    public void A_word_accessor_costs_what_its_field_or_constant_costs(string throughAccessors, string written)
    {
        Assert.Equal(
            Target.Build(TrivialAccessorProgram.SizeProgram(written)).CodeBytes,
            Target.Build(TrivialAccessorProgram.SizeProgram(throughAccessors)).CodeBytes);
    }
}
