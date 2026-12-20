namespace RetroSharp.Language.Frontend.Tests;

// A target may run a for loop's body before its first test only when the condition is known to
// hold on entry (#1277).
public class LoopEntryTests
{
    [Theory]
    [InlineData("for (i8 slot in 0..2) { value = 1; }")]
    [InlineData("for (u8 i = 250; i < 255; i++) { value = 1; }")]
    [InlineData("for (i8 i = 3; i > -2; i--) { value = 1; }")]
    [InlineData("for (u8 i in 1..(2 + 2)) { value = 1; }")]
    [InlineData("for (i8 i = -3; i + 1 < 0; i++) { value = 1; }")]
    [InlineData("for (u16 i = 255; i * 256 != 0; i++) { value = 1; }")]
    public void A_constant_first_value_the_condition_accepts_holds_on_entry(string loop)
    {
        LanguageFrontend.ForConditionHoldsOnEntry(Loop(loop)).Should().BeTrue();
    }

    [Theory]
    [InlineData("for (u8 i in 0..limit) { value = 1; }")]
    [InlineData("for (u8 i = 5; i < 3; i++) { value = 1; }")]
    [InlineData("for (u8 i in 0..0) { value = 1; }")]
    [InlineData("for (u8 i = value; i < 3; i++) { value = 1; }")]
    [InlineData("for (value = 0; value < 3; value++) { }")]
    [InlineData("for (u8 i = 300; i > 200; i++) { value = 1; }")]
    [InlineData("for (u8 i = 0; i < Probe(); i++) { value = 1; }")]
    [InlineData("for (u16 i = 50000; i * i != 0; i++) { value = 1; }")]
    [InlineData("for (u16 i = 256; i * i != 0; i = i + 1) { value = 1; }")]
    [InlineData("for (i8 i = -128; -i > 0; i++) { value = 1; }")]
    public void Anything_else_is_tested_on_entry(string loop)
    {
        LanguageFrontend.ForConditionHoldsOnEntry(Loop(loop)).Should().BeFalse();
    }

    private static ForSyntax Loop(string loop)
    {
        var result = new RetroSharpParser().Parse($$"""
                                                    u8 Probe() { return 1; }
                                                    void Main() { u8 value = 0; u8 limit = 2; {{loop}} }
                                                    """);
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        var statement = result.Value.Functions.Single(function => function.Name == "Main").Block.Statements.Last();
        return statement switch
        {
            ForSyntax loopSyntax => loopSyntax,
            RangeForSyntax range => LanguageFrontend.NormalizeRangeFor(range),
            _ => throw new InvalidOperationException($"Not a loop: {statement.GetType().Name}"),
        };
    }
}
