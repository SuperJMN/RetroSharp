using CSharpFunctionalExtensions;
using RetroSharp.Core;

namespace RetroSharp.Parser.Tests;

// A node a pass rebuilds or clones links to the node it comes from (#2944), so the bind's answers reach it.
public sealed class RebuiltFromTests
{
    [Fact]
    public void A_clone_links_to_its_original()
    {
        var program = new RetroSharpParser().Parse("u8 F() => 1; void Main() { Lamp lamp; lamp.Set<Light>(F()); }").Value;
        var function = program.Functions.First();
        var call = (QualifiedCallSyntax)((ExpressionStatementSyntax)program.Functions.Last().Block.Statements[1]).Expression;

        function.WithName("G").RebuiltFrom.Should().BeSameAs(function);
        function.WithoutSpan().RebuiltFrom.Should().BeSameAs(function);
        call.WithParameters([]).RebuiltFrom.Should().BeSameAs(call);
    }

    // A pass rebuilds a local or a range for with the parts it changes; what the passes know of the node goes with it, and
    // what the parser read of it (its written type, a ref declaration) does not (#3516).
    [Fact]
    public void A_rebuilt_local_or_range_for_keeps_what_the_passes_know_of_it()
    {
        var program = new RetroSharpParser().Parse("void Main() { u8 x = 1; for (u8 i in 0..4) { } ref u8 r = ref x; }").Value;
        var main = program.Functions.Single();
        var parsed = (DeclarationSyntax)main.Block.Statements[0];
        var storage = new CompilerStorageOrigin("x", "evaluated once", parsed.Span);
        var local = new DeclarationSyntax(parsed.Type, parsed.Name, parsed.Initialization) { CompilerStorage = storage, ExpandedFrom = main }.From(parsed);
        var loop = (RangeForSyntax)main.Block.Statements[1];
        var expanded = new RangeForSyntax(loop.Type, loop.Identifier, loop.Start, loop.End, loop.Body) { ExpandedFrom = main }.From(loop);

        var rebuiltLocal = local.With(initialization: Maybe.From<ExpressionSyntax>(new IdentifierSyntax("y")));
        var rebuiltLoop = expanded.With(body: new BlockSyntax([]));

        rebuiltLocal.Should().Match<DeclarationSyntax>(each => each.CompilerStorage == storage && each.ExpandedFrom == main
            && each.Span == parsed.Span && each.RebuiltFrom == local && each.Name == "x");
        rebuiltLoop.Should().Match<RangeForSyntax>(each => each.ExpandedFrom == main && each.Span == loop.Span && each.RebuiltFrom == expanded);
        var expandedBlock = new BlockSyntax([]) { ExpandedFrom = main };
        expandedBlock.WithStatements([]).ExpandedFrom.Should().BeSameAs(main);
        parsed.With(initialization: Maybe<ExpressionSyntax>.None).WrittenType.Should().BeNull();
        loop.With(body: new BlockSyntax([])).WrittenType.Should().BeNull();
        ((DeclarationSyntax)main.Block.Statements[2]).With(name: "s").IsRefDeclaration.Should().BeFalse();
    }

    [Fact]
    public void A_node_is_not_rebuilt_from_itself()
    {
        var call = new FunctionCall("F", []);

        Assert.Throws<InternalCompilerError>(() => call.Rebuilt(call));
    }
}
