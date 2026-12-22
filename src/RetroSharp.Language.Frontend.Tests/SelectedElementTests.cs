namespace RetroSharp.Language.Frontend.Tests;

// #1272: a statement helper called on an array element selected at run time selects the element
// once, and targets ask the frontend which elements an expansion selects, how it accesses them,
// and whether a capture can read its index in place.
public sealed class SelectedElementTests
{
    private const string Types = """
                                 struct Walker { u8 y; u8 z; }
                                 struct Motion { u8 x; u8 speed; }
                                 struct Body { Motion motion; }
                                 """;

    [Fact]
    public void A_receiver_element_with_a_runtime_index_is_selected_once_at_the_call()
    {
        var expansion = Expand("void Touch(this Walker walker) { walker.y = walker.z; }", "Touch", Element("walkers", "i"));

        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        capture.Initialization.Value.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("i");
        var selected = LanguageFrontend.SelectedElements(expansion.Statements.Skip(1).ToList()).Should().ContainSingle().Subject;
        (NamePath.Text(selected.ArrayBase), selected.IndexCapture, selected.Accesses, selected.AccessedOnEveryPath).Should().Be(("walkers", capture.Name, 2, true));
    }

    // A by-value scalar parameter written by a helper binds its own local copy so writing it leaves the argument untouched (#3949).
    [Fact]
    public void A_byte_parameter_written_by_a_helper_binds_a_local_copy()
    {
        var expansion = Expand(
            "void Bump(u8 v, u8 w) { v = 7; w = 7; }",
            "Bump",
            new IndexExpressionSyntax(new IdentifierSyntax("values"), new ConstantSyntax("2")),
            new IndexExpressionSyntax(new IdentifierSyntax("values"), new ConstantSyntax("3")));

        expansion.Statements.OfType<DeclarationSyntax>().Select(d => d.Name).Should().Equal("$bound_0", "$bound_1");
        expansion.Statements.OfType<ExpressionStatementSyntax>()
            .Select(s => ((AssignmentSyntax)s.Expression).Left)
            .Should().AllBeOfType<IdentifierLValue>();
    }

    [Theory]
    [InlineData("void Read(Walker walker, u8 v) { u8 copy = walker.y + v; }")]
    [InlineData("void Read(Walker walker, u8 v) { Show(walker); u8 copy = v; }")]
    [InlineData("void Read(Mode walker, u8 v) { u8 copy = v; }")]
    public void A_parameter_that_takes_the_element_whole_selects_it_once_and_a_byte_does_not(string function)
    {
        var expansion = Expand(function, "Read", Element("walkers", "i"), Element("values", "i"));

        expansion.Statements.Count(statement => LanguageFrontend.IsElementIndexCapture(statement, out _)).Should().Be(1);
        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        capture.Initialization.Value.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("i");
    }

    // #1311: a field of the element, as the receiver, a ref target or a whole argument, selects the
    // element once too, and the body reaches that field of the element the call selected.
    [Theory]
    [InlineData("void Step(this Motion motion) { motion.x = motion.speed; }", false)]
    [InlineData("void Step(ref Motion motion) { motion.x = motion.speed; }", true)]
    [InlineData("void Step(Motion motion) { copy = motion.x + motion.speed; }", false)]
    public void A_field_of_an_element_with_a_runtime_index_is_selected_once_at_the_call(string function, bool byRef)
    {
        ExpressionSyntax field = new MemberAccessSyntax(new MemberAccessSyntax(Element("shots", "i"), "body"), "motion");

        var expansion = Expand(function, "Step", byRef ? new RefArgumentSyntax(field) : field);

        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        capture.Initialization.Value.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("i");
        var selected = LanguageFrontend.SelectedElements(expansion.Statements.Skip(1).ToList()).Should().ContainSingle().Subject;
        (NamePath.Text(selected.ArrayBase), selected.IndexCapture, selected.Accesses, selected.AccessedOnEveryPath).Should().Be(("shots", capture.Name, 2, true));
        var read = expansion.Statements.Skip(1).OfType<ExpressionStatementSyntax>().Single().Expression
            .Should().BeOfType<AssignmentSyntax>().Subject.Right;
        var speed = (read is BinaryExpressionSyntax binary ? binary.Right : read).Should().BeOfType<MemberAccessSyntax>().Subject;
        speed.Member.Should().Be("speed");
        var motion = speed.Target.Should().BeOfType<MemberAccessSyntax>().Subject;
        motion.Member.Should().Be("motion");
        motion.Target.Should().BeOfType<MemberAccessSyntax>().Which.Member.Should().Be("body");
    }

    // A capture is the local a name reads (#3158): a name spelled as the compiler spells its captures, which reads no
    // capture, is an index like any other, and a local so named that no capture declared is no capture.
    [Fact]
    public void A_name_is_a_capture_by_the_local_it_reads_not_by_its_spelling()
    {
        var spelled = Element("walkers", "$indexed_ref_0");

        var expansion = Expand("void Touch(this Walker walker) { walker.y = walker.z; }", "Touch", spelled);

        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        capture.Initialization.Value.Should().BeSameAs(spelled.Index);
        LanguageFrontend.SelectedElements([new ExpressionStatementSyntax(spelled)]).Should().BeEmpty();
        LanguageFrontend.IsElementIndexCapture(Capture("i"), out _).Should().BeFalse();
        var evaluatedOnce = new DeclarationSyntax("u8", "$indexed_ref_0", CSharpFunctionalExtensions.Maybe.From<ExpressionSyntax>(new IdentifierSyntax("i")))
        {
            CompilerStorage = new("i", "index of the struct copy, evaluated once", default, Element: Element("walkers", "$indexed_ref_0")),
        };
        LanguageFrontend.IsElementIndexCapture(evaluatedOnce, out _).Should().BeFalse();
    }

    // A helper's ref local whose index the block writes captures it; the helper's expansion renames that capture, and
    // its uses still read it.
    [Fact]
    public void A_capture_a_helper_declares_stays_one_where_the_helper_is_expanded()
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            {{Types}}
            Walker walkers[4];
            void Touch(u8 k) { ref Walker walker = ref walkers[k]; k = 0; walker.y = walker.z; }
            void Main() { Touch(1); }
            """);
        parsed.Should().Succeed();
        var functions = LanguageFrontend.FunctionsByName(Prepared.Of(parsed.Value).Program);

        var expansion = LanguageFrontend.ExpandStatementHelper(functions["Touch"], new FunctionCall("Touch", [new IdentifierSyntax("i")]), functions);

        var capture = expansion.Statements.Where(statement => LanguageFrontend.IsElementIndexCapture(statement, out _)).Should().ContainSingle().Subject;
        var selected = LanguageFrontend.SelectedElements(expansion.Statements).Should().ContainSingle().Subject;
        (NamePath.Text(selected.ArrayBase), selected.IndexCapture, selected.Accesses).Should().Be(("walkers", ((DeclarationSyntax)capture).Name, 2));
    }

    [Fact]
    public void A_constant_index_is_not_captured()
    {
        var expansion = Expand("void Touch(this Walker walker) { walker.y = 1; }", "Touch", new IndexExpressionSyntax(new IdentifierSyntax("walkers"), new ConstantSyntax("1")));

        expansion.Statements.Where(statement => LanguageFrontend.IsElementIndexCapture(statement, out var unused)).Should().BeEmpty();
    }

    [Fact]
    public void A_value_helper_keeps_its_index_in_its_expression()
    {
        var functions = Functions("inline u8 Height(this Walker walker) => walker.y;");

        var value = LanguageFrontend.ExpandValueHelper(functions["Height"], new FunctionCall("Height", [Element("walkers", "i")]), functions);

        value.Should().BeOfType<MemberAccessSyntax>().Which.Target.Should().BeOfType<IndexExpressionSyntax>()
            .Which.Index.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("i");
    }

    [Fact]
    public void A_new_capture_does_not_shadow_one_a_forwarded_argument_names()
    {
        var forwarded = Captured("walkers", "i");

        var expansion = Expand("void Pair(Walker a, Walker b) { a.y = b.z; }", "Pair", Element("others", "k"), forwarded);

        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        capture.Name.Should().NotBe("$indexed_ref_0");
        LanguageFrontend.SelectedElements(expansion.Statements.Skip(1).ToList()).Select(selected => (NamePath.Text(selected.ArrayBase), selected.IndexCapture))
            .Should().BeEquivalentTo([("others", capture.Name), ("walkers", "$indexed_ref_0")]);
    }

    [Fact]
    public void Two_arrays_indexed_by_one_forwarded_capture_are_two_selected_elements()
    {
        var forwarded = Captured("walkers", "i");

        var expansion = Expand("void Pair(Walker a, Walker b) { a.y = b.z; }", "Pair", forwarded, new IndexExpressionSyntax(new IdentifierSyntax("others"), forwarded.Index));

        LanguageFrontend.SelectedElements(expansion.Statements).Select(selected => (NamePath.Text(selected.ArrayBase), selected.IndexCapture, selected.Accesses))
            .Should().BeEquivalentTo([("walkers", "$indexed_ref_0", 1), ("others", "$indexed_ref_0", 1)]);
    }

    [Theory]
    [InlineData("walker.y = 1; if (flag) { walker.z = 2; }", 2, true)]
    [InlineData("if (flag) { walker.y = 1; } walker.z = 2;", 2, true)]
    [InlineData("if (flag) { walker.y = 1; } else { walker.z = 2; }", 2, false)]
    [InlineData("if (flag && walker.y == 1) { walker.z = 2; }", 2, false)]
    [InlineData("if (walker.y == 1 && flag) { flag = false; }", 1, true)]
    [InlineData("if (flag) { return; } walker.y = 1; walker.z = 2;", 2, false)]
    [InlineData("u8 copy = flag ? walker.y : walker.z;", 2, false)]
    [InlineData("while (walker.y > 0) { walker.y -= 1; }", 2, true)]
    public void An_access_counts_on_every_path_only_where_nothing_can_skip_it(string body, int accesses, bool everyPath)
    {
        var expansion = Expand($"void Touch(this Walker walker, bool flag) {{ {body} }}", "Touch", Element("walkers", "i"), new IdentifierSyntax("flag"));

        var selected = LanguageFrontend.SelectedElements(expansion.Statements.Skip(1).ToList()).Should().ContainSingle().Subject;
        selected.Accesses.Should().Be(accesses);
        selected.AccessedOnEveryPath.Should().Be(everyPath);
    }

    // #4656: what the scope writes is the fact's (FunctionEffects). A call writes an argument when the body of its
    // function writes the parameter that takes it, a by-value scalar being the body's copy and a receiver the caller's
    // storage whatever its type, and an extern or a call of
    // no known function what it takes by ref; a ref local writes its target where the alias is written; a write of
    // storage no name identifies may be the index.
    [Theory]
    [InlineData("slot = 2;", "slot", true)]
    [InlineData("slot += 1;", "slot", true)]
    [InlineData("game.slot = 2;", "game.slot", true)]
    [InlineData("game = other;", "game.slot", true)]
    [InlineData("Advance(ref game);", "game.x", true)]
    [InlineData("Grow(slot);", "slot", true)]
    [InlineData("Peek(slot);", "slot", false)]
    [InlineData("Look(game);", "game.x", false)]
    [InlineData("Bump(slot);", "slot", false)]
    [InlineData("Bump((u8)slot);", "slot", false)]
    [InlineData("Set(ref slot);", "slot", true)]
    [InlineData("Unknown(ref slot);", "slot", true)]
    [InlineData("Fill(ref slot);", "slot", true)]
    [InlineData("Unknown(slot);", "slot", false)]
    [InlineData("ref u8 alias = ref slot; alias = 2;", "slot", true)]
    [InlineData("ref u8 alias = ref slot; u8 copy = alias;", "slot", false)]
    [InlineData("*pointer = 2;", "slot", true)]
    [InlineData("u8 slot = 1;", "slot", true)]
    [InlineData("if (flag) { u8 slot = 1; }", "slot", true)]
    [InlineData("u8 copy = slot + 1; game.other = slot;", "slot", false)]
    [InlineData("game.speed = 1; Advance(ref game.inner);", "game.x", false)]
    public void A_write_is_found_through_assignments_declarations_aliases_and_the_calls_that_write_their_arguments(string statements, string path, bool written)
    {
        var functions = Functions("""
            void Advance(ref Motion motion) { motion.x = 2; }
            void Grow(this u8 value) { value = 3; }
            void Peek(this u8 value) { u8 copy = value; }
            void Look(Motion motion) { u8 copy = motion.x; }
            void Bump(u8 value) { value = 1; }
            void Set(ref u8 value) { value = 1; }
            extern void Fill(ref u8 value);
            """);

        LanguageFrontend.InPlaceElementIndex(Capture(path), Statements(statements), functions).Should().Be(written ? null : path);
    }

    // Through a parameter, a ref local and a further call too (#181).
    [Theory]
    [InlineData("void Poke() { game.slot = 3; }")]
    [InlineData("void Set(ref u8 to) { to = 3; } void Poke() { ref u8 alias = ref game.slot; Set(ref alias); }")]
    [InlineData("void Set(ref Game to) { to.slot = 3; } void Pass(ref Game to) { Set(ref to); } void Poke() { Pass(ref game); }")]
    public void A_call_writes_the_storage_its_function_names(string functions)
    {
        var written = new FunctionEffects(Functions(functions), type => type != "Game").PathsOf(Statements("Poke();").Single());

        written.MayWrite(["game", "slot"]).Should().BeTrue();
        written.MayWrite(["game", "other"]).Should().BeFalse();
        written.MayWrite(["slot"]).Should().BeFalse();
    }

    // The cases of a union share their bytes, whoever writes one: an assignment, or a call that takes it by ref (#181).
    [Fact]
    public void A_write_of_one_case_of_a_union_writes_the_others()
    {
        var functions = Functions("void Set(ref u8 value) { value = 1; } void Look(ref u8 value) { u8 copy = value; }");
        MemberAccessSyntax Case(string field) => new(new IdentifierSyntax("mode"), field) { Union = new UnionLayoutMember(field, IsCaseField: true) };
        StatementSyntax Call(string function) => new ExpressionStatementSyntax(new FunctionCall(function, [new RefArgumentSyntax(Case("other"))]));
        StatementSyntax written = new ExpressionStatementSyntax(new AssignmentSyntax(new MemberAccessLValue(Case("other")), "=", new ConstantSyntax("1")));
        var capture = new DeclarationSyntax("u8", "index", CSharpFunctionalExtensions.Maybe.From<ExpressionSyntax>(Case("slot")));

        LanguageFrontend.InPlaceElementIndex(capture, [written], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(capture, [Call("Set")], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(capture, [Call("Look")], functions).Should().Be("mode.slot");
    }

    [Fact]
    public void A_call_on_a_receiver_writes_it_when_its_method_does()
    {
        var functions = Functions("""
            void Next(this Motion motion) { motion.x += 1; }
            void Look(this Motion motion) { u8 copy = motion.x; }
            void Grow(this u8 value) { value = 3; }
            void Peek(this u8 value) { u8 copy = value; }
            """);
        StatementSyntax Call(string method, string receiver = "game") =>
            new ExpressionStatementSyntax(new FunctionCall(method, [new IdentifierSyntax(receiver)], hasExplicitReceiver: true));

        LanguageFrontend.InPlaceElementIndex(Capture("game.x"), [Call("Next")], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(Capture("game.x"), [Call("Look")], functions).Should().Be("game.x");
        LanguageFrontend.InPlaceElementIndex(Capture("slot"), [Call("Grow", "slot")], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(Capture("slot"), [Call("Peek", "slot")], functions).Should().Be("slot");
    }

    [Fact]
    public void A_capture_reads_its_index_in_place_only_when_no_body_can_name_or_write_it()
    {
        var functions = Functions("void Bump(u8 amount) { u8 local = amount; k = local; }");

        // Bump's local as an expansion of Bump without a call-site ordinal names it, the name the free roots' own renaming
        // gives it too: a local the body binds, which no body names freely.
        LanguageFrontend.InPlaceElementIndex(Capture("$substitution_Bump_0_local"), [], functions).Should().Be("$substitution_Bump_0_local");
        LanguageFrontend.InPlaceElementIndex(Capture("game.slot"), [], functions).Should().Be("game.slot");
        LanguageFrontend.InPlaceElementIndex(Capture("k"), [], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(Capture("local"), [], functions).Should().Be("local");
        LanguageFrontend.InPlaceElementIndex(Capture("amount"), [], functions).Should().Be("amount");
        LanguageFrontend.InPlaceElementIndex(Capture("game.slot"), Statements("game.slot = 2;"), functions).Should().BeNull();
    }

    [Fact]
    public void An_index_read_from_an_array_element_is_copied()
    {
        var capture = new DeclarationSyntax("u8", "$indexed_ref_0", CSharpFunctionalExtensions.Maybe.From<ExpressionSyntax>(Element("slots", "k")));

        LanguageFrontend.InPlaceElementIndex(capture, [], Functions("void Noop() { }")).Should().BeNull();
    }

    [Fact]
    public void A_name_a_body_declares_only_inside_one_of_its_blocks_names_the_global_after_it()
    {
        var functions = Functions("void Clobber(bool f) { if (f) { u8 slot = 9; slot = slot + 1; } slot = 0; }");

        LanguageFrontend.InPlaceElementIndex(Capture("slot"), [], functions).Should().BeNull();
        LanguageFrontend.InPlaceElementIndex(Capture("other"), [], functions).Should().Be("other");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pending_capture_reads_an_index_that_is_already_fixed(bool captured)
    {
        var fixedIndex = captured ? Captured("walkers", "i").Index : new ConstantSyntax("1");

        var expansion = Expand(
            "void Touch(ref Walker walker, u8 amount) { walker.y = amount; }",
            "Touch",
            new RefArgumentSyntax(new IndexExpressionSyntax(new IdentifierSyntax("walkers"), fixedIndex)),
            PendingRead());

        ReadIndex(expansion).Should().BeEquivalentTo(fixedIndex, options => options.RespectingRuntimeTypes().Excluding(member => member.Path.StartsWith("Span", StringComparison.Ordinal) || member.Path == nameof(Syntax.RebuiltFrom)));
    }

    [Fact]
    public void A_pending_capture_reads_the_capture_its_call_makes()
    {
        var expansion = Expand("void Touch(ref Walker walker, u8 amount) { walker.y = amount; }", "Touch", new RefArgumentSyntax(Element("walkers", "i")), PendingRead());

        LanguageFrontend.IsElementIndexCapture(expansion.Statements[0], out var capture).Should().BeTrue();
        ReadIndex(expansion).Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be(capture.Name);
        LanguageFrontend.SelectedElements(expansion.Statements.Skip(1).ToList()).Should().ContainSingle().Which.Accesses.Should().Be(2);
    }

    [Fact]
    public void Freely_named_roots_include_transitive_callees_and_exclude_parameters_and_locals()
    {
        var functions = Functions("""
            void Leaf(u8 param)
            {
                u8 local = param + sharedLeaf;
            }
            void Mid()
            {
                u8 own = sharedMid;
                Leaf(own);
            }
            void Clean(u8 x)
            {
                u8 y = x + 1;
            }
            """);

        functions.FreelyNamedRootsOf("Leaf").Should().BeEquivalentTo(["sharedLeaf"]);
        functions.FreelyNamedRootsOf("Mid").Should().BeEquivalentTo(["sharedMid", "sharedLeaf"]);
        functions.FreelyNamedRootsOf("Clean").Should().BeEmpty();
        functions.FreelyNamedRootsOf("Missing").Should().BeEmpty();
    }

    // walkers[pending capture of parameter 0].z, as a default that reads a ref element binds it.
    private static ExpressionSyntax PendingRead() =>
        new MemberAccessSyntax(new IndexExpressionSyntax(new IdentifierSyntax("walkers"), new IdentifierSyntax("$indexed_ref_pending_0")), "z");

    // The index the expansion's `walker.y = amount` reads `amount` through.
    private static ExpressionSyntax ReadIndex(BlockSyntax expansion)
    {
        var assignment = expansion.Statements.OfType<ExpressionStatementSyntax>().Single().Expression.Should().BeOfType<AssignmentSyntax>().Subject;
        return assignment.Right.Should().BeOfType<MemberAccessSyntax>().Subject.Target.Should().BeOfType<IndexExpressionSyntax>().Subject.Index;
    }

    private static ProgramFunctions Functions(string functions) =>
        LanguageFrontend.FunctionsByName(Parse($"{Types}\n{functions}\nvoid Main() {{ }}"));

    // A capture of the index the names written with dots name: a name, or a member access over the names before it.
    private static DeclarationSyntax Capture(string index) =>
        new("u8", "$indexed_ref_0", CSharpFunctionalExtensions.Maybe.From(NamePath.Of(index.Split('.').Select(name => new IdentifierSyntax(name)).ToList())));

    private static IndexExpressionSyntax Element(string array, string index) => new(new IdentifierSyntax(array), new IdentifierSyntax(index));

    // The element a call selects through the capture it makes, as the call passes it on to a nested one.
    private static IndexExpressionSyntax Captured(string array, string index) =>
        (IndexExpressionSyntax)Expand("void Hold(ref Walker walker) { }", "Hold", new RefArgumentSyntax(Element(array, index)))
            .Statements.OfType<DeclarationSyntax>().Single().CompilerStorage!.Element!;

    private static BlockSyntax Expand(string function, string name, params ExpressionSyntax[] arguments)
    {
        var functions = Functions(function);
        return LanguageFrontend.ExpandStatementHelper(functions[name], new FunctionCall(name, arguments), functions);
    }

    private static IReadOnlyList<StatementSyntax> Statements(string statements) =>
        Parse($"void Main() {{ {statements} }}").Functions.Single(function => function.Name == "Main").Block.Statements.ToList();

    private static ProgramSyntax Parse(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        return parse.Value;
    }
}
