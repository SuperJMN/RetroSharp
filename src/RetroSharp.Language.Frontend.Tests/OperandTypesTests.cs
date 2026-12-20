namespace RetroSharp.Language.Frontend.Tests;

// An operand a target evaluates in place has the type a let of it would have: the type rule over the leaves the target types.
public sealed class OperandTypesTests
{
    [Theory]
    [InlineData("v == (d ? 300 : 1)", true, false)]
    [InlineData("(d ? 1 : -1) < v", true, true)]
    [InlineData("v + (d ? 1 : -1) < 10", false, false)]
    [InlineData("s + v < 10", false, true)]
    [InlineData("(s & 15) < v", false, false)]
    [InlineData("s < -1", false, true)]
    [InlineData("words[0] < v", true, true)]
    [InlineData("Read() < v", true, false)]
    public void A_comparison_compares_its_operands_as_lets_of_them_would_hold_them(string condition, bool word, bool signed)
    {
        var comparison = Assert.IsType<BinaryExpressionSyntax>(Condition(condition));
        var operands = new OperandTypes(LeafType, _ => { }, []);

        operands.IsWordComparison(comparison).Should().Be(word);
        operands.IsSignedComparison(comparison).Should().Be(signed);
    }

    // The target types its leaves: the array's name is no value, its elements are.
    private static string? LeafType(ExpressionSyntax leaf) => leaf switch
    {
        IdentifierSyntax { Identifier: "v" } => "u8",
        IdentifierSyntax { Identifier: "s" } => "i8",
        IdentifierSyntax { Identifier: "d" } => "bool",
        IndexExpressionSyntax => "i16",
        FunctionCall => "u16",
        _ => null,
    };

    // The condition as a target receives it, its constants folded.
    private static ExpressionSyntax Condition(string condition)
    {
        var parse = new RetroSharpParser().Parse(
            $"u16 Read() => 7; void Main() {{ u8 v = 1; i8 s = 2; bool d = true; i16 words[2]; if ({condition}) {{ v = 2; }} }}");
        parse.Should().Succeed();
        var program = Prepared.FinalizedUnprepared(parse.Value).Program;
        return program.Functions.Single(function => function.Name == "Main").Block.Statements.OfType<IfElseSyntax>().Single().Condition;
    }
}
