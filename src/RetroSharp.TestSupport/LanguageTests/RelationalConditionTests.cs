namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A comparison branches on true like C# at the boundaries of each type, and branching on true costs
/// no more than branching on false, on every target. Each target project derives a sealed class that
/// names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class RelationalConditionTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string> Types => new(RelationalConditionProgram.Types);

    [Theory]
    [MemberData(nameof(Types))]
    public void Comparisons_branch_on_true_like_csharp_at_the_boundaries(string type)
    {
        var source = $$"""
            void Main() {
                {{RelationalConditionProgram.Locals}}
                {{RelationalConditionProgram.Checks(type)}}
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).AssertChecksPassed();
    }

    public static TheoryData<string, string> SizeComparisons => RelationalConditionProgram.SizeComparisons;

    [Theory]
    [MemberData(nameof(SizeComparisons))]
    public void A_comparison_that_branches_on_true_costs_no_more_than_one_that_branches_on_false(string comparison, string inverse)
    {
        // Taking the branch on true must not materialize the comparison as 0/1 and test it again.
        AssertWithinSlack(CodeBytes($"{comparison} || stop"), CodeBytes($"stop || {comparison}"));
        AssertWithinSlack(CodeBytes($"!({comparison})"), CodeBytes(inverse));
    }

    private static void AssertWithinSlack(int branchOnTrue, int branchOnFalse) =>
        Assert.True(
            branchOnTrue <= branchOnFalse + RelationalConditionProgram.SizeSlackBytes,
            $"Branching on true took {branchOnTrue} bytes; branching on false took {branchOnFalse}.");

    private int CodeBytes(string condition) => Target.Build(RelationalConditionProgram.SizeProgram(condition)).CodeBytes;
}
