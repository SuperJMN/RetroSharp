using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

public class ConstantBranchPruningTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("!true", false)]
    [InlineData("1 == 1", true)]
    [InlineData("(u8)0", false)]
    [InlineData("!(2 > 3)", true)]
    [InlineData("1 == 1 || Probe() == 1", true)]
    [InlineData("1 == 2 && Probe() == 1", false)]
    [InlineData("1 == 2 || (1 == 2 && Probe() == 1)", false)]
    [InlineData("1 == 1 && (1 == 1 || Probe() == 1)", true)]
    public void Call_free_constant_conditions_select_an_arm(string condition, bool expected)
    {
        LanguageFrontend.ConstantCondition(Condition(condition)).Should().Be(expected);
    }

    [Theory]
    [InlineData("value == 0")]
    [InlineData("Probe() == 1")]
    [InlineData("!value")]
    [InlineData("1 == 2 || Probe() == 1")]
    [InlineData("1 == 1 && Probe() == 1")]
    public void Runtime_and_call_conditions_are_not_constant(string condition)
    {
        LanguageFrontend.ConstantCondition(Condition(condition)).Should().BeNull();
    }

    // A broken compiler invariant while folding is not an answer to "is this a constant".
    [Fact]
    public void An_internal_error_while_folding_a_condition_propagates()
    {
        var comparison = (BinaryExpressionSyntax)Condition("1 == 2");
        var unreadable = new BinaryExpressionSyntax(new ConstantSyntax("1") { Value = new UnreadableValue() }, comparison.Right, comparison.Operator, comparison.Compound);

        var act = () => LanguageFrontend.ConstantCondition(unreadable);

        act.Should().Throw<InternalCompilerError>();
    }

    private sealed class UnreadableValue
    {
        public override string? ToString() => null;
    }

    [Fact]
    public void Folding_keeps_each_statement_where_the_author_wrote_it()
    {
        var finalized = Prepared.Finalized(Parse("""
                                                                              const u8 Step = 2;
                                                                              void Main()
                                                                              {
                                                                                  u8 value = Step + 1;
                                                                                  while (value < 9)
                                                                                  {
                                                                                      value += Step;
                                                                                  }
                                                                              }
                                                                              """));

        var main = finalized.Program.Functions
            .Single(function => function.Name == "Main");

        main.Block.Statements.Select(statement => statement.SourceText()).Should().Equal(
            "u8 value = Step + 1;",
            "while (value < 9)\n    {\n        value += Step;\n    }");
        main.Block.Statements.OfType<WhileSyntax>().Single().Body.Statements.Single().SourceText().Should().Be("value += Step;");
    }

    // A chain of ?: over a variable, as a helper that selects by a parameter writes it, folds in the time its length
    // asks: evaluating an arm twice at each link doubles the work with each link, and this chain then never ends (#3786).
    // No assertion tells that apart without a clock, so the regression shows as this test hung, which the suite names.
    [Fact]
    public void A_long_chain_of_selections_over_a_variable_folds()
    {
        const int links = 48;
        var chain = string.Concat(Enumerable.Range(0, links).Select(link => $"value == {link} ? {link + 1} : ")) + "0";

        var pick = Prepared.Finalized(Parse($$"""
                                              u8 Pick(u8 value) { return {{chain}}; }
                                              void Main() { u8 picked = Pick(3); }
                                              """)).Program.Functions
            .Single(function => function.Name == "Pick");

        var selections = 0;
        for (var value = pick.Block.Statements.OfType<ReturnSyntax>().Single().Expression.Value;
             value is ConditionalExpressionSyntax selection;
             value = selection.WhenFalse)
        {
            selections++;
        }

        selections.Should().Be(links);
    }

    [Fact]
    public void Finalization_keeps_both_arms_for_validation_and_analysis()
    {
        var main = Prepared.FinalizedUnprepared(Parse("""
                                                                           const bool Enabled = true;
                                                                           void Main() { u8 value = 0; if (Enabled) { value = 1; } else { value = 2; } }
                                                                           """)).Program.Functions
            .Single(function => function.Name == "Main");

        main.Block.Statements.OfType<IfElseSyntax>().Should().ContainSingle()
            .Which.ElseBlock.HasValue.Should().BeTrue();
    }

    [Fact]
    public void Comparisons_select_a_constant_value_per_configuration()
    {
        var main = Prepared.FinalizedUnprepared(Parse("""
                                                                           const i16 Height = 144;
                                                                           const i16 Lead = Height == 144 && Height > 100 ? 12 : 36;
                                                                           void Main() { i16 value = Lead; }
                                                                           """)).Program.Functions
            .Single(function => function.Name == "Main");

        var declaration = main.Block.Statements.OfType<DeclarationSyntax>().Single();
        LanguageFrontend.ConstantValue(declaration.Initialization.Value).Should().Be(12);
    }

    [Theory]
    [InlineData("__rs_fact == 0 || Probe() == 1", false)]
    [InlineData("__rs_fact != 0 && Probe() == 1", false)]
    [InlineData("Probe() == 1", true)]
    [InlineData("false", true)]
    public void Named_facts_decide_a_branch_by_the_same_rule_as_literals(string condition, bool stays)
    {
        var program = Parse($"u8 Probe() {{ return 1; }} void Main() {{ u8 value = 0; if ({condition}) {{ value = 1; }} }}");

        var main = LanguageFrontend.RemoveBranchesDecidedBy(program, new Dictionary<string, int> { ["__rs_fact"] = 0 })
            .Functions.Single(function => function.Name == "Main");

        main.Block.Statements.OfType<IfElseSyntax>().Any().Should().Be(stays);
    }

    private static ExpressionSyntax Condition(string condition)
    {
        var main = Parse($"u8 Probe() {{ return 1; }} void Main() {{ u8 value = 0; if ({condition}) {{ value = 1; }} }}")
            .Functions.Single(function => function.Name == "Main");
        return main.Block.Statements.OfType<IfElseSyntax>().Single().Condition;
    }

    private static ProgramSyntax Parse(string source)
    {
        var result = new RetroSharpParser().Parse(source);
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        return result.Value;
    }
}
