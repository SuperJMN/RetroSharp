using RetroSharp.Core;

namespace RetroSharp.Parser.Tests;

public sealed class RecoveryTests
{
    private static (SourceFile File, RecoveredProgram Recovered) Recover(string text)
    {
        var file = new SourceFile("game.rcs", text);
        return (file, new RetroSharpParser().ParseRecovering(file));
    }

    private static string TextOf(SourceFile file, SourceSpan span) => file.Text.Substring(span.Start, span.Length);

    [Fact]
    public void A_rejected_class_contributes_no_type_or_function_to_the_recovered_program()
    {
        var (_, recovered) = Recover("class Old { void Tick() { } } static class Tools { static void Tick() { } }");

        Assert.Single(recovered.SyntaxErrors);
        Assert.Equal("Tools", Assert.Single(recovered.Program.Aggregates).Name);
        Assert.Empty(recovered.Program.Functions);
    }

    [Fact]
    public void An_unreadable_statement_keeps_the_statements_around_it()
    {
        var (file, recovered) = Recover("void f()\n{\n    x = 1;\n    a = ) ;\n    y = 2;\n}");

        var statements = recovered.Program.Functions.Single().Block.Statements;
        statements.Select(statement => statement.GetType()).Should()
            .Equal(typeof(ExpressionStatementSyntax), typeof(SkippedSyntax), typeof(ExpressionStatementSyntax));
        TextOf(file, statements[1].Span).Should().Be("a = ) ;");
        recovered.SyntaxErrors.Should().Equal(new RetroSharpParser().Read(file).SyntaxErrors);
    }

    [Fact]
    public void An_unreadable_statement_inside_an_if_leaves_the_if()
    {
        var (_, recovered) = Recover("void f() { if (c) { a = ) ; b = 1; } }");

        var ifElse = Assert.IsType<IfElseSyntax>(Assert.Single(recovered.Program.Functions.Single().Block.Statements));
        ifElse.ThenBlock.Statements.Select(statement => statement.GetType()).Should()
            .Equal(typeof(SkippedSyntax), typeof(ExpressionStatementSyntax));
    }

    [Fact]
    public void An_unreadable_top_level_declaration_keeps_the_functions_around_it()
    {
        var (_, recovered) = Recover("void a() { }\nfoo ) baz;\nvoid b() { }");

        recovered.Program.Functions.Select(function => function.Name).Should().Equal("a", "b");
        recovered.Program.Skipped.Should().ContainSingle();
        recovered.SyntaxErrors.Should().NotBeEmpty();
    }

    [Fact]
    public void After_an_unreadable_top_level_declaration_the_errors_of_the_next_ones_are_reported_too()
    {
        var (file, recovered) = Recover("void a() { }\nfoo bar baz;\nvoid b() { x = ) ; }");

        recovered.Program.Functions.Select(function => function.Name).Should().Equal("a", "b");
        recovered.SyntaxErrors.Should().Contain(error => error.Location.Start == file.Text.IndexOf("x = ) ;", StringComparison.Ordinal) + 4);
    }

    [Fact]
    public void A_class_with_an_unreadable_field_keeps_its_other_fields()
    {
        var (_, recovered) = Recover("struct C { u8 a ); u8 b; u8 c ]; u8 d; }");

        recovered.Program.Aggregates.Single().Fields.Select(field => field.Name).Should().Equal("b", "d");
        recovered.Program.Skipped.Should().HaveCount(2);
    }

    [Fact]
    public void An_unreadable_class_member_keeps_the_other_members()
    {
        var (_, recovered) = Recover("struct C { u8 a; u8 = ; u8 b; }");

        var type = Assert.Single(recovered.Program.Aggregates);
        type.Fields.Select(field => field.Name).Should().Equal("a", "b");
        recovered.Program.Skipped.Should().ContainSingle();
    }

    [Fact]
    public void A_stray_token_among_the_members_of_a_type_does_not_spoil_the_type()
    {
        var (_, recovered) = Recover("struct S { u8 a; ) u8 b; }\nvoid f() { x = 1; ) y = 2; }");

        recovered.Program.Aggregates.Single().Fields.Select(field => field.Name).Should().Equal("a", "b");
        recovered.Program.Functions.Single().Block.Statements.OfType<ExpressionStatementSyntax>().Should().HaveCount(2);
        recovered.Program.Skipped.Should().ContainSingle();
    }

    [Fact]
    public void A_block_left_open_at_the_end_of_the_file_keeps_its_statements()
    {
        var (file, recovered) = Recover("void f() { x = 1;");

        var block = recovered.Program.Functions.Single().Block;
        block.Statements.Should().HaveCount(2);
        block.Statements[0].Should().BeOfType<ExpressionStatementSyntax>();
        var skipped = block.Statements[1].Should().BeOfType<SkippedSyntax>().Subject;
        skipped.Span.Length.Should().Be(0);
        skipped.Span.Start.Should().Be(file.Text.Length);
    }

    // The last statement of a block, after one that keeps its node. A statement after it would continue it, as
    // `x.` and `b = 2;` read as `x.b = 2;`.
    // The syntax errors stay those of the text.
    private static (SourceFile File, StatementSyntax Statement) RecoverStatement(string statement)
    {
        var (file, recovered) = Recover("void f()\n{\n    a = 1;\n    " + statement + "\n}");
        recovered.SyntaxErrors.Should().NotBeEmpty().And.Equal(new RetroSharpParser().Read(file).SyntaxErrors);
        var statements = recovered.Program.Functions.Single().Block.Statements;
        statements.Should().HaveCount(2);
        statements[0].Should().BeOfType<ExpressionStatementSyntax>();
        return (file, statements[1]);
    }

    private static T ExpressionOf<T>(StatementSyntax statement) where T : ExpressionSyntax =>
        statement.Should().BeOfType<ExpressionStatementSyntax>().Which.Expression.Should().BeOfType<T>().Subject;

    // The forms the language server completes and helps with as they are typed: where the text stops, the parser puts
    // back what the expression lacks, as Roslyn conjures missing tokens.
    [Fact]
    public void An_operator_with_no_operand_has_its_operand_missing_where_the_text_stops()
    {
        var (file, statement) = RecoverStatement("q +");

        var binary = ExpressionOf<BinaryExpressionSyntax>(statement);
        binary.Left.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("q");
        binary.Right.Should().BeOfType<MissingExpressionSyntax>().Which.Span
            .Should().Be(new SourceSpan(file, file.Text.IndexOf('+') + 1, 0));
    }

    [Fact]
    public void A_member_access_cut_at_its_dot_has_the_empty_name()
    {
        var (file, statement) = RecoverStatement("x.");

        var access = ExpressionOf<MemberAccessSyntax>(statement);
        access.Target.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("x");
        access.Member.Should().BeEmpty();
        TextOf(file, access.Span).Should().Be("x.");
    }

    [Fact]
    public void A_member_access_with_neither_target_nor_name_has_its_target_missing()
    {
        var (_, statement) = RecoverStatement("x = .;");

        var access = ExpressionOf<AssignmentSyntax>(statement).Right.Should().BeOfType<MemberAccessSyntax>().Subject;
        access.Target.Should().BeOfType<MissingExpressionSyntax>();
        access.Member.Should().BeEmpty();
    }

    [Fact]
    public void A_call_cut_after_its_parenthesis_is_unclosed_with_no_arguments()
    {
        var (file, statement) = RecoverStatement("x.M(");

        var call = ExpressionOf<QualifiedCallSyntax>(statement);
        call.Method.Should().Be("M");
        call.Parameters.Should().BeEmpty();
        call.IsUnclosed.Should().BeTrue();
        TextOf(file, call.Span).Should().Be("x.M(");
    }

    [Fact]
    public void A_call_cut_after_a_comma_has_its_next_argument_missing()
    {
        var (file, statement) = RecoverStatement("x.M(a,");

        var call = ExpressionOf<QualifiedCallSyntax>(statement);
        call.IsUnclosed.Should().BeTrue();
        call.Parameters.Should().HaveCount(2);
        call.Parameters.First().Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("a");
        call.Parameters.Last().Should().BeOfType<MissingExpressionSyntax>().Which.Span
            .Should().Be(new SourceSpan(file, file.Text.IndexOf(',') + 1, 0));
    }

    [Fact]
    public void A_closed_call_inside_an_unclosed_one_is_closed()
    {
        var (_, statement) = RecoverStatement("f(x.M()");

        var outer = ExpressionOf<FunctionCall>(statement);
        outer.IsUnclosed.Should().BeTrue();
        outer.Parameters.Single().Should().BeOfType<QualifiedCallSyntax>().Which.IsUnclosed.Should().BeFalse();
    }

    // Inside a larger statement the parse fails before the text stops, as on the right of an assignment: what is
    // missing is put back where the text stops.
    [Theory]
    [InlineData("x = p.M(")]
    [InlineData("x = q +")]
    [InlineData("x = -")]
    [InlineData("u8 v = x.;")]
    [InlineData("u8 v = q + ;")]
    [InlineData("x.M(ref ")]
    [InlineData("x = P { a: q + ")]
    [InlineData("return q +")]
    public void A_statement_cut_short_inside_a_larger_one_keeps_that_statement_with_what_is_missing_marked(string text)
    {
        var (_, statement) = RecoverStatement(text);

        statement.Should().NotBeOfType<SkippedSyntax>();
        MissingMarks.In(statement).Should().NotBeEmpty();
    }

    // A rewrite that rebuilds a call keeps what the source left out of it.
    [Theory]
    [InlineData("f(a, ")]
    [InlineData("x.M(a, ")]
    public void A_rewrite_keeps_what_is_missing_marked(string text)
    {
        var (_, statement) = RecoverStatement(text);

        var rewritten = new ArgumentRenaming().Rewrite(statement);

        rewritten.Should().NotBeSameAs(statement);
        MissingMarks.In(statement).Should().NotBeEmpty();
        MissingMarks.In(rewritten).Select(mark => mark.GetType()).Should().Equal(MissingMarks.In(statement).Select(mark => mark.GetType()));
    }

    private sealed class ArgumentRenaming : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node) =>
            node.Identifier == "a" ? new IdentifierSyntax("b") : node;
    }

    [Fact]
    public void A_statement_cut_short_at_the_end_of_the_file_keeps_its_expression()
    {
        var (_, recovered) = Recover("void f() { x.M(a,");

        var statement = recovered.Program.Functions.Single().Block.Statements.Single();
        ExpressionOf<QualifiedCallSyntax>(statement).IsUnclosed.Should().BeTrue();
    }

    // A `[` inside a statement is an index: the statement keeps it, and what is missing after it is marked.
    [Theory]
    [InlineData("players[1].")]
    [InlineData("u8 v = a[x.];")]
    [InlineData("a[i +] = 1;")]
    [InlineData("f(a[x.]);")]
    [InlineData("x = a[")]
    [InlineData("u8 v = p[1] +")]
    public void A_statement_cut_short_after_an_index_keeps_its_index(string text)
    {
        var (_, statement) = RecoverStatement(text);

        statement.Should().NotBeOfType<SkippedSyntax>();
        MissingMarks.In(statement).Should().NotBeEmpty();
    }

    [Fact]
    public void A_member_of_an_element_cut_at_its_dot_has_the_empty_name()
    {
        var (file, statement) = RecoverStatement("players[1].");

        var access = ExpressionOf<MemberAccessSyntax>(statement);
        access.Member.Should().BeEmpty();
        access.Target.Should().BeOfType<IndexExpressionSyntax>().Which.Base.Should().BeOfType<IdentifierSyntax>()
            .Which.Identifier.Should().Be("players");
        TextOf(file, access.Span).Should().Be("players[1].");
    }

    [Fact]
    public void An_index_cut_short_inside_an_initializer_has_the_empty_name()
    {
        var (_, statement) = RecoverStatement("u8 v = a[x.];");

        var index = statement.Should().BeOfType<DeclarationSyntax>().Which.Initialization.Value
            .Should().BeOfType<IndexExpressionSyntax>().Subject;
        index.Index.Should().BeOfType<MemberAccessSyntax>().Which.Member.Should().BeEmpty();
    }

    [Theory]
    [InlineData("pool.slots[i].Step(")]
    [InlineData("pool.slots[i + 1.Step(")]
    public void A_call_on_an_element_cut_after_its_parenthesis_is_unclosed(string text)
    {
        var (_, statement) = RecoverStatement(text);

        var call = ExpressionOf<FunctionCall>(statement);
        call.Name.Should().Be("Step");
        call.IsUnclosed.Should().BeTrue();
    }

    // A condition cut short gets the block its statement needs, empty where the text stops.
    [Fact]
    public void An_if_whose_condition_is_cut_short_has_its_condition_and_an_empty_block()
    {
        var (_, statement) = RecoverStatement("if (x.");

        var ifElse = statement.Should().BeOfType<IfElseSyntax>().Subject;
        ifElse.Condition.Should().BeOfType<MemberAccessSyntax>().Which.Member.Should().BeEmpty();
        ifElse.ThenBlock.Statements.Should().BeEmpty();
    }

    [Fact]
    public void A_while_whose_condition_is_cut_short_has_its_condition_and_an_empty_body()
    {
        var (_, statement) = RecoverStatement("while (p.");

        var loop = statement.Should().BeOfType<WhileSyntax>().Subject;
        loop.Condition.Should().BeOfType<MemberAccessSyntax>().Which.Member.Should().BeEmpty();
        loop.Body.Statements.Should().BeEmpty();
    }

    // The text keeps the one syntax error it has: the recovery that reads it further reports nothing.
    [Theory]
    [InlineData("void f()\n{\n    u8 v = players[1].\n}", "'players[1].}'")]
    [InlineData("void f()\n{\n    u8 v = a[x.];\n}", "'a[x.]'")]
    [InlineData("void f()\n{\n    if (x.\n}", "'x.}'")]
    [InlineData("u8 F() => x.;\nvoid g() { }", "'x.;'")]
    public void A_text_cut_short_once_has_one_syntax_error(string text, string input)
    {
        var (_, recovered) = Recover(text);

        recovered.SyntaxErrors.Should().ContainSingle().Which.Message.Should().Contain($"no viable alternative at input {input}");
        MissingMarks.In(recovered.Program).Should().NotBeEmpty();
    }

    // Declarations and members are read as statements are: what the text cuts short is marked missing.
    [Fact]
    public void A_function_whose_expression_body_is_cut_short_keeps_its_body()
    {
        var (_, recovered) = Recover("u8 F() => x.;\nvoid g() { }");

        recovered.Program.Functions.Select(function => function.Name).Should().Equal("F", "g");
        MissingMarks.In(recovered.Program.Functions[0]).Should().ContainSingle().Which
            .Should().BeOfType<MemberAccessSyntax>().Which.Member.Should().BeEmpty();
        recovered.Program.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void A_constant_cut_short_has_its_operand_missing()
    {
        var (_, recovered) = Recover("const u8 K = a +;\nvoid g() { }");

        var constant = recovered.Program.Constants.Single();
        constant.Name.Should().Be("K");
        constant.Value.Should().BeOfType<BinaryExpressionSyntax>().Which.Right.Should().BeOfType<MissingExpressionSyntax>();
        recovered.Program.Functions.Single().Name.Should().Be("g");
    }

    [Fact]
    public void The_members_of_a_class_cut_short_keep_their_nodes()
    {
        var (_, recovered) = Recover("struct C { u8 a[1 + ]; u8 F() => x.; u8 b; }");

        var type = recovered.Program.Aggregates.Single();
        type.Fields.Select(field => field.Name).Should().Equal("a", "b");
        type.InstanceMethods.Single().Name.Should().Be("F");
        recovered.Program.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void The_fields_of_a_struct_cut_short_keep_their_nodes()
    {
        var (_, recovered) = Recover("struct S { u8 a[1 + ]; u8 b; }");

        recovered.Program.Aggregates.Single().Fields.Select(field => field.Name).Should().Equal("a", "b");
        recovered.Program.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void The_methods_of_an_interface_cut_short_keep_their_nodes()
    {
        var (_, recovered) = Recover("interface I { u8 M(u8 v; u8 N(); }");

        recovered.Program.Interfaces.Single().Methods.Select(method => method.Name).Should().Equal("M", "N");
        recovered.Program.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void A_using_cut_short_is_read_with_the_declarations_after_it()
    {
        var (_, recovered) = Recover("using Game.\nvoid Main() { }");

        recovered.Program.Functions.Single().Name.Should().Be("Main");
        recovered.Program.Namespaces.Single().Usings.Single().Path.Should().Equal("Game", "");
    }

    // A `[` the error is found at starts the attributes of the next declaration, after a body left open.
    [Theory]
    [InlineData("void f() { x.\n[target(\"gb\")] void g() { }")]
    [InlineData("void f() { x = 1;\n[target(\"gb\")] void g() { }")]
    public void An_attributed_declaration_after_a_body_left_open_keeps_its_node(string text)
    {
        var (_, recovered) = Recover(text);

        recovered.Program.Functions.Select(function => function.Name).Should().Equal("f", "g");
    }

    // The recovery ends a block at a `[` the error is found at, as at the attributes of a declaration, so the enclosing
    // block holds the rest of the text after the block it cut: reading that rest as a whole statement would give one the
    // source does not have, a member of `<missing>[1]`.
    [Fact]
    public void A_statement_whose_text_no_block_holds_whole_stays_skipped()
    {
        var (_, recovered) = Recover("void f() { if (c) { if (d) { y = 1; } [1].");

        MissingMarks.In(recovered.Program).Should().BeEmpty();
    }

    [Fact]
    public void A_missing_semicolon_between_two_statements_gives_both()
    {
        var (_, recovered) = Recover("void f() { x = 1 y = 2; }");

        recovered.Program.Functions.Single().Block.Statements.Should().HaveCount(2).And.AllBeOfType<ExpressionStatementSyntax>();
    }

    // The text reads `x = a + y = 2;`, unreadable at the second `=`: what is missing goes back before `y`, an earlier
    // point, and the statement after it takes the `2;` the recovery read apart.
    [Fact]
    public void An_operator_cut_short_before_an_assignment_on_the_next_line_ends_its_statement()
    {
        var (file, recovered) = Recover("void f()\n{\n    x = a +\n    y = 2;\n}");

        var statements = recovered.Program.Functions.Single().Block.Statements;
        statements.Should().HaveCount(2);
        var first = ExpressionOf<AssignmentSyntax>(statements[0]);
        first.Left.Should().BeOfType<IdentifierLValue>().Which.Identifier.Should().Be("x");
        var sum = first.Right.Should().BeOfType<BinaryExpressionSyntax>().Subject;
        sum.Left.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("a");
        sum.Right.Should().BeOfType<MissingExpressionSyntax>().Which.Span
            .Should().Be(new SourceSpan(file, file.Text.IndexOf('+') + 1, 0));
        var second = ExpressionOf<AssignmentSyntax>(statements[1]);
        second.Left.Should().BeOfType<IdentifierLValue>().Which.Identifier.Should().Be("y");
        second.Right.Should().BeOfType<ConstantSyntax>().Which.Value.Should().Be("2");
        recovered.SyntaxErrors.Should().ContainSingle().Which.Message.Should().Contain("mismatched input '=' expecting ';'");
    }

    // The statement below keeps its whole text, whatever its target, and what is put back for the one above stays in it.
    [Theory]
    [InlineData("x = a +", "player.x = 2;")]
    [InlineData("x = a +", "slots[i].x = 2;")]
    [InlineData("Draw(1,", "y = 2;")]
    [InlineData("while (i < 3", "y = 2;")]
    public void A_statement_cut_short_above_another_keeps_both(string cut, string next)
    {
        var (file, recovered) = Recover("void f()\n{\n    " + cut + "\n    " + next + "\n}");

        var statements = recovered.Program.Functions.Single().Block.Statements;
        statements.Select(statement => TextOf(file, statement.Span)).Should().Equal(cut, next);
        statements.Should().NotContain(statement => statement is SkippedSyntax);
    }

    // A block put back for the condition does not take in the statement written after it, and `y =` is not given an
    // operand before the `2` written after it.
    [Fact]
    public void A_condition_cut_short_above_a_statement_neither_takes_it_in_nor_cuts_it()
    {
        var (file, recovered) = Recover("void f()\n{\n    if (x ==\n    y = 2;\n}");

        recovered.Program.Functions.Single().Block.Statements.OfType<IfElseSyntax>().Should().NotContain(ifElse => ifElse.ThenBlock.Statements.Any());
        MissingMarks.In(recovered.Program).OfType<MissingExpressionSyntax>().Should().NotContain(mark => mark.Span.Start == file.Text.IndexOf("y =", StringComparison.Ordinal) + 3);
    }

    // A declaration the source opens may hold what follows it: the closer put back at the end of the text closes it.
    [Fact]
    public void A_declaration_cut_short_above_a_class_leaves_the_class_whole()
    {
        var (_, recovered) = Recover("interface I {\nstruct C { u8 a; static u8 s; }");

        recovered.Program.Interfaces.Single().Name.Should().Be("I");
        recovered.Program.Aggregates.Single().Name.Should().Be("C");
        recovered.Program.TopLevelDeclarations.Should().BeEmpty();
    }

    [Fact]
    public void A_condition_cut_short_keeps_the_body_written_after_it()
    {
        var (_, recovered) = Recover("void f()\n{\n    while (i < ) { i++; }\n}");

        var loop = recovered.Program.Functions.Single().Block.Statements.Single().Should().BeOfType<WhileSyntax>().Subject;
        loop.Condition.Should().BeOfType<BinaryExpressionSyntax>().Which.Right.Should().BeOfType<MissingExpressionSyntax>();
        loop.Body.Statements.Should().ContainSingle();
    }

    // The missing operands, the empty names and the calls left unclosed below a node.
    private sealed class MissingMarks : SyntaxWalker
    {
        private readonly List<ISyntax> marks = [];

        public static IReadOnlyList<ISyntax> In(ISyntax root)
        {
            var walker = new MissingMarks();
            walker.Visit(root);
            return walker.marks;
        }

        protected override void Enter(ISyntax syntax)
        {
            if (syntax is MissingExpressionSyntax or MemberAccessSyntax { Member: "" } or FunctionCall { IsUnclosed: true }
                or QualifiedCallSyntax { IsUnclosed: true })
            {
                marks.Add(syntax);
            }
        }
    }

    [Fact]
    public void Every_cut_prefix_and_every_program_with_a_token_deleted_gives_a_program()
    {
        const string text = """
                            import a.b;
                            using c;
                            type T = u8;
                            const u8 K = 1;
                            enum E { A, B = 2 }
                            struct S { u8 x; u8 y; }
                            interface I { u8 M(u8 v); }
                            struct C { u8 a; u8 b[K + 1]; static u8 s; u8 Get(u8 v) { return v; } }
                            extern void ext(u8 v);
                            u8 g;
                            void Main()
                            {
                                u8 i = 0;
                                while (i < 3) { i++; }
                                if (i == 3) { g = 1; } else { g = 2; }
                                for (u8 j = 0; j < 2; j++) { g += j; }
                                switch (g) { case 1 { g = 0; } default { g = 3; } }
                            }
                            """;
        var parser = new RetroSharpParser();

        foreach (var token in parser.Read(new SourceFile("game.rcs", text)).Tokens)
        {
            parser.ParseRecovering(new SourceFile("game.rcs", text[..token.StartIndex])).Program.Should().NotBeNull();
            var without = text.Remove(token.StartIndex, token.StopIndex - token.StartIndex + 1);
            parser.ParseRecovering(new SourceFile("game.rcs", without)).Program.Should().NotBeNull();
        }
    }

    // A form the language forbids but the grammar reads is a node like any other: the bind reports its error, so a
    // text that has one beside a syntax error still gives its program.
    [Theory]
    [InlineData("interface IValue { } struct Plain where T : IValue { u8 value; }")]
    [InlineData("static class Bag { u8 count; }")]
    [InlineData("struct Box { const u8 count = 1; static u8 count; }")]
    [InlineData("struct Box<T> { static u8 count; }")]
    [InlineData("void Main() { u8 a; ref u8 b = a; }")]
    [InlineData("void Main() { ref u8 b = ref f(); }")]
    [InlineData("u8 F(u8 a) => a switch { 1 => 2, _ => 3, _ => 4 };")]
    [InlineData("void Main() { u8 a[4]; for (u8 i = 0; i < 4; a[f()] *= 2) { } }")]
    public void A_form_the_language_forbids_beside_a_syntax_error_gives_its_program(string form)
    {
        var (_, recovered) = Recover(form + "\nvoid Broken() { u8 x = ; }");

        recovered.Program.Functions.Select(function => function.Name).Should().Contain("Broken");
        recovered.SyntaxErrors.Should().ContainSingle();
    }
}
