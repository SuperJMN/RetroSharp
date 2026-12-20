namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

public sealed class NesBoolValueTests : BoolValueTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // Each statement costs a few instructions: EOR #1 negates a bool, CMP leaves the result in carry
    // for ROL A to move into A, two bools combine with EOR, AND or ORA alone, and LDA or the bitwise
    // instruction already sets Z for a zero test. Each budget, in CPU cycles and with the store that
    // closes the span, is today's cost plus less than the longer form would add: 2 for a value, where
    // a branch to materialize 0 or 1 adds 3 or more, and 1 for a zero test or a bitwise result, where
    // a CMP #0 after it adds 2. A branch adds only 1 to `x < 3`, so its budget is today's cost.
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
