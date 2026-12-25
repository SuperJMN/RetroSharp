namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

public sealed class NesBoolValueTests : BoolValueTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // Includes the store that closes the span. Restore the original limits in #213.
    [Theory]
    [InlineData("r = !a;", "r=0", 15)]
    [InlineData("v = x >= 3;", "v=1", 19)]
    [InlineData("v = x > 3;", "v=0", 19)]
    [InlineData("v = x < 3;", "v=0", 17)]
    [InlineData("v = x <= 3;", "v=1", 19)]
    [InlineData("r = a & b;", "r=0", 15)]
    [InlineData("r = a | b;", "r=1", 15)]
    [InlineData("r = a == b;", "r=0", 18)]
    [InlineData("if (a) { v = 1; }", "v=1", 19)]
    [InlineData("if (a & b) { v = 1; }", "v=0", 18)]
    [InlineData("if ((x & 4) != 0) { v = 1; }", "v=0", 17)]
    public void Boolean_values_and_zero_tests_take_a_few_instructions(string statement, string expected, int budget)
    {
        var run = NesCodegenRun.Run(BoolValueCodegenProgram.Source(statement));

        run.AssertValues(expected);
        run.AssertSpanWithin(budget, statement);
    }
}
