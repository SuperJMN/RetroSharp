namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyBoolValueTests : BoolValueTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // Each statement costs a few instructions: XOR 1 negates a bool, a compare leaves the result in
    // carry for SBC A,A to turn into 0 or 1, two bools combine with the bitwise instruction alone, and
    // OR A or the bitwise result tests for zero. Each budget, in T-cycles and with the store that
    // closes the span, is today's cost plus less than the longer form would add: 8 for a value, where
    // a branch to materialize 0 or 1 adds 20 or more, and 3 for a zero test or a bitwise result,
    // where CP 0 for OR A or a test after it adds 4.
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
