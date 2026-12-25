namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyBoolValueTests : BoolValueTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // Include the store closing each span. The integration budgets raised for #211
    // are measured costs without headroom. The original limits are tracked for #213.
    [Theory]
    [InlineData("r = !a;", "r=0", 72)]
    [InlineData("v = x < y;", "v=1", 100)]
    [InlineData("v = x >= 3;", "v=1", 80)]
    [InlineData("v = x > 3;", "v=0", 80)]
    [InlineData("v = x == 3;", "v=1", 88)]
    [InlineData("r = a & b;", "r=0", 83)]
    [InlineData("r = a | b;", "r=1", 83)]
    [InlineData("r = a ^ b;", "r=1", 83)]
    [InlineData("if (a) { v = 1; }", "v=1", 83)]
    [InlineData("if (a & b) { v = 1; }", "v=0", 83)]
    [InlineData("if ((x & 4) != 0) { v = 1; }", "v=0", 67)]
    public void Boolean_values_and_zero_tests_take_a_few_instructions(string statement, string expected, int budget)
    {
        var run = GameBoyCodegenRun.Run(BoolValueCodegenProgram.Source(statement));

        run.AssertValues(expected);
        run.AssertSpanWithin(budget, statement);
    }
}
