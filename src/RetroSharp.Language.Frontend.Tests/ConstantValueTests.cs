using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The value of a compile-time constant expression (<see cref="LanguageFrontend.ConstantValue"/>, #3564), which every
/// reader of a compile-time operand asks: any constant expression of the language, read through the bind's names in
/// the program the preparation lowers, as an SDK reader before the fold reads it.
/// </summary>
public sealed class ConstantValueTests
{
    [Theory]
    [InlineData(-32768)]
    [InlineData(-128)]
    [InlineData(255)]
    [InlineData(65535)]
    public void Evaluated_operands_keep_their_integer_value(int value) =>
        Assert.Equal(value, LanguageFrontend.ConstantValue(new ConstantSyntax(value)));

    private const string Declarations = """
        const u8 Top = 7;
        const string Sky = "sky";
        static class Size { const u8 W = 16; const string Open = "open-door"; const u8 Rows[] = [4, 5]; static void Go() { Take(W); } }
        enum Kind { A, B }
        type Word = u16;
        struct P { u8 x; }
        struct Q { u8 y; }
        union U(P, Q);
        const u8 Table[] = [1, 2, 3];
        void Take(i16 value) { }
        void Name(string value) { }
        """;

    [Theory]
    [InlineData("Take(5)", 5)]
    [InlineData("Take(1 + 2)", 3)]
    [InlineData("Take(Top)", 7)]
    [InlineData("Take(Top - 2)", 5)]
    [InlineData("Take(Size.W)", 16)]
    [InlineData("Take(Kind.B)", 1)]
    [InlineData("Take((i16)Kind.B)", 1)]
    [InlineData("Take(sizeof(u16))", 2)]
    [InlineData("Take(sizeof(Word))", 2)]
    [InlineData("Take(countof(Table))", 3)]
    [InlineData("Take(countof(Size.Rows))", 2)]
    [InlineData("Take(Size.Rows[1])", 5)]
    [InlineData("Take(Table[1])", 2)]
    [InlineData("Take(true)", 1)]
    [InlineData("Name(\"sky\")", "sky")]
    [InlineData("Name(Sky)", "sky")]
    [InlineData("Name(Size.Open)", "open-door")]
    public void An_operand_takes_its_value_through_the_bind_in_the_prepared_program(string call, object value) =>
        Assert.Equal(value, LanguageFrontend.ConstantValue(Argument(call, out var binding), binding));

    [Theory]
    [InlineData("i16 x = 1; Take(x);")]
    [InlineData("Take(Pick());")]
    public void An_operand_known_only_at_run_time_has_no_value(string statements) =>
        Assert.Null(LanguageFrontend.ConstantValue(Argument(statements, out var binding), binding));

    [Fact]
    public void A_class_constant_its_own_method_names_takes_its_value() =>
        Assert.Equal(16, LanguageFrontend.ConstantValue(Argument("Size.Go();", out var binding, function => function.Block.Statements.LastOrDefault() is ExpressionStatementSyntax { Expression: FunctionCall { Name: "Take" } }), binding));

    // The argument of the call the last statement of Main, or of the function chosen, makes, in the program the
    // preparation lowers.
    private static ExpressionSyntax Argument(string statements, out NameBinding binding, Func<FunctionSyntax, bool>? function = null)
    {
        var source = $"{Declarations}\nu8 Pick() => 1;\nvoid Main() {{ {statements.TrimEnd(';')}; }}";
        binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(new SourceFile("game.rcs", source)).Value);
        var chosen = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program.Functions.Single(function ?? (each => each.Name == "Main"));
        var call = (FunctionCall)((ExpressionStatementSyntax)chosen.Block.Statements[^1]).Expression;
        return call.Parameters.Single();
    }
}
