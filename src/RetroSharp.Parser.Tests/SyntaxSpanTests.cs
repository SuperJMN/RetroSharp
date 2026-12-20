using RetroSharp.Core;

namespace RetroSharp.Parser.Tests;

public sealed class SyntaxSpanTests
{
    // The emoji is two UTF-16 code units: the spans after it count code units, as SourceFile does.
    private static readonly string Program = string.Join(
        "\n",
        "// 😀 comment",
        "u8 Add(u8 a, u8 b) { return (a * 1) + b; }",
        "void Main()",
        "{",
        "    u8 total = Add(1,",
        "                   2 +",
        "                   3);",
        "}");

    private static string TextOf(SourceFile file, SourceSpan span) => file.Text.Substring(span.Start, span.Length);

    private static (SourceFile File, ProgramSyntax Program) Parse(string text)
    {
        var file = new SourceFile("game.rcs", text);
        var result = new RetroSharpParser().Parse(file);
        result.IsSuccess.Should().BeTrue();
        return (file, result.Value);
    }

    // Files read apart make the program their texts written one after another make, each node placed in its own file.
    [Fact]
    public void Several_files_parse_to_the_program_of_their_texts_in_order_with_each_node_in_its_file()
    {
        const string first = "import A;\nconst u8 FirstTable[] = [1];\nu8 firstValue;\nu8 First() { return 1; }\nextern void first_hook();\n";
        const string second = "import B;\nconst u8 SecondTable[] = [2];\nu8 secondValue;\nextern void second_hook();\nu8 Second() { return 2; }\n";
        var parser = new RetroSharpParser();
        var firstFile = new SourceFile("first.rcs", first);
        var secondFile = new SourceFile("second.rcs", second);

        var program = parser.Parse([parser.Read(firstFile), parser.Read(secondFile)]).Value;

        var joined = parser.Parse(new SourceFile("joined.rcs", "import A;\nimport B;\n" + first.Replace("import A;\n", "") + second.Replace("import B;\n", ""))).Value;
        program.Functions.Select(function => function.Name).Should().Equal(joined.Functions.Select(function => function.Name));
        program.TopLevelDeclarations.Select(declaration => declaration.Name).Should().Equal(joined.TopLevelDeclarations.Select(declaration => declaration.Name));
        program.Imports.Select(import => import.Path).Should().Equal("A", "B");
        program.Functions.Select(function => (function.Name, function.Span.Document, TextOf(function.Span.Document!, function.Span)[..12]))
            .Should().Equal(
                ("first_hook", firstFile, "extern void "),
                ("second_hook", secondFile, "extern void "),
                ("First", firstFile, "u8 First() {"),
                ("Second", secondFile, "u8 Second() "));
    }

    [Fact]
    public void A_type_pattern_carries_the_range_it_is_written_in()
    {
        var (file, program) = Parse("void F(U value) { switch (value) { case A a, B b { } } }");
        var switchStatement = (SwitchSyntax)program.Functions.Single().Block.Statements.Single();
        var patterns = switchStatement.Cases.Single().Patterns;

        TextOf(file, patterns[0].Start.Span).Should().Be("A a");
        TextOf(file, patterns[1].Start.Span).Should().Be("B b");
    }

    [Fact]
    public void Nodes_carry_the_exact_range_they_are_written_in()
    {
        var (file, program) = Parse(Program);
        var add = program.Functions.Single(function => function.Name == "Add");
        var returnStatement = add.Block.Statements.Single();
        var sum = (BinaryExpressionSyntax)((ReturnSyntax)returnStatement).Expression.Value;
        var declaration = (DeclarationSyntax)program.Functions.Single(function => function.Name == "Main").Block.Statements.Single();
        var call = (FunctionCall)declaration.Initialization.Value;
        var multiLine = call.Parameters.Last();

        TextOf(file, add.Span).Should().Be("u8 Add(u8 a, u8 b) { return (a * 1) + b; }");
        TextOf(file, returnStatement.Span).Should().Be("return (a * 1) + b;");
        TextOf(file, sum.Left.Span).Should().Be("a * 1");
        TextOf(file, sum.Right.Span).Should().Be("b");
        TextOf(file, declaration.Span).Should().Be("u8 total = Add(1,\n                   2 +\n                   3);");
        TextOf(file, call.Span).Should().Be("Add(1,\n                   2 +\n                   3)");
        TextOf(file, multiLine.Span).Should().Be("2 +\n                   3");
        file.PositionOf(add.Span.Start).Should().Be(new TextPosition(1, 0));
        file.PositionOf(multiLine.Span.Start).Should().Be(new TextPosition(5, 19));
        add.Span.Document.Should().BeSameAs(file);
    }

    // A character no token starts with is the lexer's error; it is a syntax error at that character all the same.
    [Theory]
    [InlineData("    u8 x = ;", 11, "mismatched input ';' expecting ")]
    [InlineData("    u8 x = 1;`", 13, "token recognition error at: '`'")]
    public void A_syntax_error_is_a_diagnostic_at_the_offending_text(string line, int column, string message)
    {
        var result = new RetroSharpParser().Parse(new SourceFile("game.rcs", $"void Main()\n{{\n{line}\n}}"));

        var diagnostic = result.Error.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.SyntaxError);
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.Location.Document!.PositionOf(diagnostic.Location.Start).Should().Be(new TextPosition(2, column));
        diagnostic.Location.Length.Should().Be(1);
        result.Error.Message.Should().StartWith(message);
    }

    [Fact]
    public void An_unsupported_managed_object_form_is_a_diagnostic_at_its_token()
    {
        var file = new SourceFile("game.rcs", "void Main() { Actor actor = new Actor(); }");

        var diagnostic = new RetroSharpParser().Parse(file).Error.Diagnostics.Single();

        diagnostic.Code.Should().Be(DiagnosticCodes.UnsupportedManagedObjectForm);
        TextOf(file, diagnostic.Location).Should().Be("new");
    }

    private static ReturnSyntax ReturnOf(ProgramSyntax program) =>
        (ReturnSyntax)program.Functions.Single().Block.Statements.Single();

    [Fact]
    public void A_node_a_rewrite_builds_in_place_of_another_is_written_where_that_one_was()
    {
        var statement = ReturnOf(Parse("u8 F() { return a; }").Program);

        var rewritten = (ReturnSyntax)new Renamer().Rewrite(statement);

        var replacement = (IdentifierSyntax)rewritten.Expression.Value;
        replacement.Identifier.Should().Be("b");
        replacement.Span.Should().Be(statement.Expression.Value.Span).And.NotBe(default(SourceSpan));
        rewritten.Span.Should().Be(statement.Span).And.NotBe(default(SourceSpan));
    }

    [Fact]
    public void Fill_gives_a_node_without_a_span_that_of_its_nearest_ancestor_and_keeps_the_others()
    {
        var program = Parse("u8 F() { return a; }").Program;
        var block = program.Functions.Single().Block;
        var kept = block.Statements.Single();
        var keptSpan = kept.Span;
        var identifier = new IdentifierSyntax("x");
        var added = new ExpressionStatementSyntax(identifier);
        block.Statements.Add(added);

        SpanInheritance.FillMissing(program);

        kept.Span.Should().Be(keptSpan);
        added.Span.Should().Be(block.Span).And.NotBe(default(SourceSpan));
        identifier.Span.Should().Be(block.Span);
    }

    [Fact]
    public void Fill_does_not_give_a_node_with_no_located_ancestor_the_span_of_the_whole_program()
    {
        var program = Parse("u8 F() { return a; }").Program;
        var orphan = new FunctionSyntax("void", "G", [], new BlockSyntax([new ExpressionStatementSyntax(new IdentifierSyntax("x"))]));
        var withOrphan = program.With(functions: [.. program.Functions, orphan]);

        SpanInheritance.FillMissing(withOrphan);

        orphan.Span.Should().Be(default(SourceSpan));
        orphan.Block.Span.Should().Be(default(SourceSpan));
    }

    private sealed class Renamer : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node) => new IdentifierSyntax("b");
    }
}
