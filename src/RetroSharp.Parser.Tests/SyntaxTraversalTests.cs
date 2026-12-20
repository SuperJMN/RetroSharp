using System.Runtime.CompilerServices;
using RetroSharp.Parser;

namespace RetroSharp.Parser.Tests;

public class SyntaxTraversalTests
{
    [Fact]
    public void Walker_and_rewriter_dispatch_every_concrete_syntax_form()
    {
        var syntaxTypes = typeof(ISyntax).Assembly
            .GetTypes()
            .Where(type => typeof(ISyntax).IsAssignableFrom(type) && !type.IsAbstract && !type.IsInterface)
            .OrderBy(type => type.FullName)
            .ToList();
        var walker = new IdentityWalker();
        var rewriter = new IdentityRewriter();

        foreach (var syntaxType in syntaxTypes)
        {
            var node = (ISyntax)RuntimeHelpers.GetUninitializedObject(syntaxType);
            AssertDoesNotReject(syntaxType, () => walker.Visit(node));
            AssertDoesNotReject(syntaxType, () => rewriter.Rewrite(node));
        }
    }

    [Fact]
    public void Identity_rewriter_preserves_the_complete_program_by_reference()
    {
        const string source = """
                              interface IValue { pure u8 Value(); }
                              struct Value : IValue { u8 value; }
                              union Slot(Value) : IValue;
                              inline pure u8 Value(this Value value) => value.value;
                              void Main()
                              {
                                  Value value = { value: 1 };
                                  Slot slot = value;
                                  u8 observed = slot switch { Value item => item.Value() };
                              }
                              """;
        var program = new RetroSharpParser().Parse(source).Value;

        var rewritten = new IdentityRewriter().Rewrite(program);

        rewritten.Should().BeSameAs(program);
    }

    [Fact]
    public void A_rewritten_parameter_stays_decided_at_compile_time()
    {
        var program = new RetroSharpParser().Parse("void Draw(i16 tile = Fallback) { }").Value;
        var draw = program.Functions.Single();
        program = program.With(functions: [draw.WithParameters([draw.Parameters.Single().WithCompileTime(true)])]);

        var rewritten = ((ProgramSyntax)new NameMarkingRewriter().Rewrite(program)).Functions.Single().Parameters.Single();

        rewritten.IsCompileTime.Should().BeTrue();
        NameCollector.Of(rewritten.DefaultValue.Value).Should().Equal("Fallback'");
    }

    // Each name sits in a different child of its node: an element's and a countof's array, a call's receiver, a
    // field's array length, a parameter's attribute and default value.
    private const string EveryChild = """
                                      const u8 Size = 4;
                                      struct Grid<const N> { u8 cells[N]; u8 spare[Size]; }
                                      void Draw([tile_name(Marker)] i16 tile = Fallback) { }
                                      void Main()
                                      {
                                          u8 total = values[index] + countof(table);
                                          grid[row] = total;
                                          owner.slots.Reset(total);
                                      }
                                      """;

    [Fact]
    public void Walker_visits_every_child_of_every_node()
    {
        var program = new RetroSharpParser().Parse(EveryChild).Value;

        var names = NameCollector.Of(program);

        names.Should().BeEquivalentTo(
            "N", "Size", "Marker", "Fallback", "values", "index", "table", "grid", "row", "total", "owner", "total");
    }

    [Fact]
    public void Rewriter_rewrites_every_child_the_walker_visits()
    {
        var program = new RetroSharpParser().Parse(EveryChild).Value;

        var rewritten = new NameMarkingRewriter().Rewrite(program);

        NameCollector.Of(rewritten).Should().OnlyContain(name => name.EndsWith('\''));
    }

    [Fact]
    public void Rewriter_can_replace_a_qualified_call_with_another_expression()
    {
        var program = new RetroSharpParser().Parse("void Main() { if (Probe.Hit(1)) { RunBattle(); } }").Value;

        var rewritten = (ProgramSyntax)new QualifiedCallComparingRewriter().Rewrite(program);

        var ifElse = Assert.IsType<IfElseSyntax>(Assert.Single(rewritten.Functions.Single().Block.Statements));
        var comparison = Assert.IsType<BinaryExpressionSyntax>(ifElse.Condition);
        comparison.Operator.Should().Be(RetroSharp.Core.Operator.NotEqual);
        Assert.IsType<QualifiedCallSyntax>(comparison.Left).Method.Should().Be("Hit");
    }

    [Fact]
    public void Rewriter_can_replace_a_unary_expression_with_another_expression()
    {
        var program = new RetroSharpParser().Parse("void Main() { i16 step = 1; step = -step; }").Value;

        var rewritten = (ProgramSyntax)new NegationSubtractingRewriter().Rewrite(program);

        var statement = Assert.IsType<ExpressionStatementSyntax>(rewritten.Functions.Single().Block.Statements.Last());
        var subtraction = Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<AssignmentSyntax>(statement.Expression).Right);
        subtraction.Operator.Should().Be(RetroSharp.Core.Operator.Subtraction);
        Assert.IsType<IdentifierSyntax>(subtraction.Right).Identifier.Should().Be("step");
    }

    [Fact]
    public void Rewriter_keeps_the_attributes_of_a_parameter_whose_default_it_rewrites()
    {
        var program = new RetroSharpParser().Parse("void Draw([tile_name] i16 tile = RunBattle()) { }").Value;

        var rewritten = (ProgramSyntax)new RenamingRewriter().Rewrite(program);

        var parameter = rewritten.Functions.Single().Parameters.Single();
        Assert.IsType<FunctionCall>(parameter.DefaultValue.Value).Name.Should().Be("RunEncounter");
        parameter.Attributes.Select(attribute => attribute.Name).Should().Equal("tile_name");
    }

    private static void AssertDoesNotReject(Type syntaxType, Action action)
    {
        var error = Record.Exception(action);
        if (error is InvalidOperationException { Message: var message }
            && message.StartsWith("Unsupported syntax node", StringComparison.Ordinal))
        {
            Assert.Fail($"{syntaxType.FullName} is missing from the shared syntax traversal.");
        }
    }

    private sealed class IdentityWalker : SyntaxWalker;
    private sealed class IdentityRewriter : SyntaxRewriter;

    private sealed class NameCollector : SyntaxWalker
    {
        private readonly List<string> names = [];

        public static IReadOnlyList<string> Of(ISyntax syntax)
        {
            var collector = new NameCollector();
            collector.Visit(syntax);
            return collector.names;
        }

        protected override void VisitIdentifier(IdentifierSyntax node) => names.Add(node.Identifier);
    }

    private sealed class NameMarkingRewriter : SyntaxRewriter
    {
        protected override IdentifierSyntax RewriteIdentifier(IdentifierSyntax node) => new(node.Identifier + "'");
    }

    private sealed class QualifiedCallComparingRewriter : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteQualifiedCallExpression(QualifiedCallSyntax node) =>
            new BinaryExpressionSyntax(RewriteQualifiedCall(node), new ConstantSyntax("0"), RetroSharp.Core.Operator.NotEqual);
    }

    private sealed class NegationSubtractingRewriter : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteUnaryExpressionValue(UnaryExpressionSyntax node) =>
            new BinaryExpressionSyntax(new ConstantSyntax("0"), RewriteUnaryExpression(node).Operand, RetroSharp.Core.Operator.Subtraction);
    }

    private sealed class RenamingRewriter : SyntaxRewriter
    {
        protected override FunctionCall RewriteFunctionCall(FunctionCall node) =>
            node.Name == "RunBattle"
                ? new FunctionCall("RunEncounter", node.Parameters)
                : base.RewriteFunctionCall(node);
    }
}
