using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class FixedUnionLowererTests
{
    // The lowering holds the argument of Lo, which it expands for the view it takes, and Lo passes it on twice to G, a
    // helper that writes its parameter: expanding G binds its own local copy each time, leaving the held value intact.
    [Fact]
    public void A_held_argument_an_expansion_passes_twice_to_a_writer_is_copied_when_expanded()
    {
        var parsed = new RetroSharpParser().Parse("""
            struct Inner { u8 x; }
            struct A { Inner nested; }
            union N(u16, A);
            static class S { static u8 g; static u8 h; static u8 seed; }
            u8 Next() { S.seed = S.seed + 1; return 1; }
            inline void G(u8 x) { x = x + 1; S.g = x; }
            inline void Lo(Inner m, u8 p) { S.h = m.x; G(p); G(p); }
            void Main() { N n; switch (n) { case u16 w { } case A a { Lo(a.nested, Next()); } } }
            """);
        parsed.Should().Succeed();

        var program = Prepared.Finalized(parsed.Value).Program;
        var functions = LanguageFrontend.FunctionsByName(program);
        var main = functions["Main"];
        var gCalls = Calls.To("G", main.Block);
        Assert.Equal(2, gCalls.Count);
        var passed = Assert.IsType<IdentifierSyntax>(Assert.Single(gCalls[0].Parameters)).Identifier;
        var expanded = LanguageFrontend.ExpandStatementHelper(functions["G"], gCalls[0], functions: functions);
        var bound = Assert.Single(expanded.Statements.OfType<DeclarationSyntax>());
        Assert.NotEqual(passed, bound.Name);
        Assert.Equal(passed, Assert.IsType<IdentifierSyntax>(bound.Initialization.Value).Identifier);
    }

    [Fact]
    public void A_union_or_view_helper_with_an_endless_loop_over_a_named_constant_lowers()
    {
        var parsed = new RetroSharpParser().Parse("""
            const bool Forever = true;
            struct Playing { u8 x; }
            struct Complete { u8 bonus; }
            union Mode(Playing, Complete);

            Mode Pick(u8 v)
            {
                Playing playing = { x: v };
                Complete complete = { bonus: 9 };
                while (Forever)
                {
                    if (v > 0) { return playing; }
                    return complete;
                }
            }

            u8 ReadView(Playing playing)
            {
                while (Forever)
                {
                    return playing.x;
                }
            }

            void Main()
            {
                u8 value = Pick(4) switch
                {
                    Playing playing => ReadView(playing),
                    Complete complete => complete.bonus,
                };
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Unions.Should().BeEmpty();
        var main = lowered.Functions.Single(function => function.Name == "Main");
        Calls.To("Pick", main.Block).Should().BeEmpty();
        Calls.To("ReadView", main.Block).Should().BeEmpty();
    }

    private sealed class Calls(string name) : SyntaxWalker
    {
        private readonly List<FunctionCall> found = [];

        public static IReadOnlyList<FunctionCall> To(string name, BlockSyntax block)
        {
            var walker = new Calls(name);
            walker.Visit(block);
            return walker.found;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            if (node.Name == name)
            {
                found.Add(node);
            }

            base.VisitFunctionCall(node);
        }
    }

    [Fact]
    public void Erases_union_to_tag_plus_max_payload_and_lowers_exhaustive_expression()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Playing { u8 x; u16 score; }
            struct Complete { u8 bonus; }
            union Mode(Playing, Complete);

            void Main()
            {
                Playing playing = { x: 4, score: 900 };
                Mode mode = playing;
                Mode copy = mode;
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Unions.Should().BeEmpty();
        var layout = lowered.Structs.Single(structure => structure.Name == "Mode");
        layout.ExplicitSize.Should().Be(4);
        layout.Fields.Single(field => field.Name == "__rs_union_tag").StorageOffset.Should().Be(0);
        layout.Fields.Where(field => field.Name.StartsWith("__rs_union_payload_", StringComparison.Ordinal))
            .Select(field => field.StorageOffset)
            .Should().Equal(1, 2, 3);

        var declarations = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>().ToList();
        Assert.IsType<StructInitializerSyntax>(declarations.Single(declaration => declaration.Name == "mode").Initialization.Value)
            .Fields.Last().Name.Should().Be("__rs_union_tag");
        Assert.IsType<StructInitializerSyntax>(declarations.Single(declaration => declaration.Name == "copy").Initialization.Value)
            .Fields.Should().Contain(field => field.Name == "__rs_union_payload_0");
    }

    [Fact]
    public void Resolves_forward_case_references_in_declared_order_and_zero_initializes_as_case_zero()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            union Mode(Playing, Complete);
            struct Complete { u8 bonus; }
            struct Playing { u16 score; }
            pure u8 Read(Mode mode) => mode switch
            {
                Playing playing => 0,
                Complete complete => complete.bonus,
            };
            void Main() { Mode mode; u8 value = Read(mode); }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var layout = lowered.Structs.Single(structure => structure.Name == "Mode");
        layout.ExplicitSize.Should().Be(3);
        var read = lowered.Functions.Single(function => function.Name == "Read");
        var returned = Assert.IsType<ReturnSyntax>(Assert.Single(read.Block.Statements));
        var conditional = Assert.IsType<ConditionalExpressionSyntax>(returned.Expression.Value);
        Assert.IsType<ConstantSyntax>(Assert.IsType<BinaryExpressionSyntax>(conditional.Condition).Right).Value.Should().Be("0");
    }

    [Fact]
    public void Union_fields_and_selected_case_values_lower_to_flat_storage_and_zero_copy_aliases()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u16 value; }
            union U(A, B);
            struct Holder { u8 before; U value; u8 after; }
            inline void Mutate(ref A value) { value.value += 1; }
            void Main()
            {
                A source = { value: 4 };
                Holder holder;
                holder.value = source;
                switch (holder.value)
                {
                    case A selected
                    {
                        A copy = selected;
                        Mutate(ref selected);
                        holder.value = selected;
                    }
                    case B other { other.value += 1; }
                }
                U copied = holder.value;
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var holder = lowered.Structs.Single(structure => structure.Name == "Holder");
        holder.ExplicitSize.Should().Be(5);
        holder.Fields.Single(field => field.Name == "value.__rs_union_tag").StorageOffset.Should().Be(1);
        holder.Fields.Where(field => field.Name.StartsWith("value.__rs_union_payload_", StringComparison.Ordinal))
            .Select(field => field.StorageOffset)
            .Should().Equal(2, 3);
        holder.Fields.Single(field => field.Name == "after").StorageOffset.Should().Be(4);
        var patterns = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<SwitchSyntax>()
            .SelectMany(@switch => @switch.Cases)
            .SelectMany(@case => @case.Patterns);
        Assert.DoesNotContain(patterns, pattern => pattern.TypePattern.HasValue);
    }

    [Fact]
    public void Expands_union_valued_aggregate_field_initializers_and_runtime_indexed_access()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            struct Holder { u8 before; U value; u8 after; }
            void Main()
            {
                A a = { value: 7 };
                Holder holder = { before: 1, value: a, after: 2 };
                Holder holders[2] = [holder, holder];
                u8 i = 1;
                switch (holders[i].value)
                {
                    case A selected { selected.value += 1; }
                    case B other { other.value += 1; }
                }
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var main = lowered.Functions.Single(function => function.Name == "Main");
        var holder = main.Block.Statements.OfType<DeclarationSyntax>()
            .Single(declaration => declaration.Name == "holder");
        var initialization = Assert.IsType<StructInitializerSyntax>(holder.Initialization.Value);

        initialization.Fields.Select(field => field.Name).Should().Contain([
            "value.__rs_union_tag",
            "value.__rs_union_case_0_value",
        ]);
    }

    [Fact]
    public void Union_array_field_keeps_one_element_per_slot_and_is_reached_through_its_field_path()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IThing { pure bool IsOn(); pure u8 X(); }
            struct A : IThing { bool on; u8 x; pure bool IsOn() => on; pure u8 X() => x; }
            struct B : IThing { bool on; u16 x; pure bool IsOn() => on; pure u8 X() => 9; }
            union U(A, B) : IThing;
            struct Pool<T, const N> where T : IThing
            {
                T slots[N];
                inline u8 Sum()
                {
                    u8 sum = 0;
                    for (u8 i in 0..N) { if (slots[i].IsOn()) { sum += slots[i].X(); } }
                    return sum;
                }
            }
            void Main()
            {
                Pool<U, 3> pool;
                A a = { on: true, x: 1 };
                B b = { on: true, x: 2 };
                pool.slots[0] = a;
                pool.slots[2] = b;
                pool.slots[1] = pool.slots[2];
                u8 sum = pool.Sum();
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var pool = lowered.Structs.Single(structure => structure.Fields.Any(field => field.Name == "slots"));
        var slots = Assert.Single(pool.Fields);
        slots.Type.Should().Be("U");
        Assert.IsType<ConstantSyntax>(slots.ArrayLength.Value).Value.Should().Be("3");
        var assigned = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Expression)
            .OfType<AssignmentSyntax>()
            .Select(assignment => assignment.Left)
            .OfType<MemberAccessLValue>()
            .Select(member => (Assert.IsType<IndexExpressionSyntax>(member.MemberAccess.Target), member.MemberAccess.Member))
            .ToList();
        assigned.Should().OnlyContain(target => target.Item1.BaseIdentifier == "pool.slots");
        assigned.Select(target => target.Member).Should().Contain([
            "__rs_union_case_0_x",
            "__rs_union_case_1_x",
            "__rs_union_payload_0",
            "__rs_union_tag",
        ]);
        lowered.ToSyntaxString().Should().Contain("pool.slots[$substitution_Sum_");
    }

    [Fact]
    public void Nested_case_aggregates_flatten_into_the_payload_and_their_views_reach_the_physical_fields()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Motion
            {
                i16 x;
                bool left;
                inline void Step(i8 speed) { if (left) { x -= speed; } else { x += speed; } }
                inline pure bool Moving() => x != 0;
            }
            struct Walker { u8 hp; Motion motion; bool on; }
            struct Sitter { u16 wait; }
            union Mover(Walker, Sitter);
            inline void Nudge(ref Motion motion) { motion.x += 1; }
            void Main()
            {
                Mover movers[2];
                u8 slot = 1;
                bool moving = false;
                i16 copied = 0;
                switch (movers[slot])
                {
                    case Walker w
                    {
                        w.motion.Step(2);
                        w.motion.left = true;
                        Nudge(ref w.motion);
                        moving = w.motion.Moving();
                        Motion motion = w.motion;
                        copied = motion.x;
                    }
                    case Sitter s { }
                }
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        // Walker's u8, then Motion's i16 and bool in its place, then its own bool: five bytes after the tag.
        var layout = lowered.Structs.Single(structure => structure.Name == "Mover");
        layout.ExplicitSize.Should().Be(6);
        layout.Fields.Where(field => field.Name.StartsWith("__rs_union_case_0_", StringComparison.Ordinal))
            .Select(field => (field.Name, field.StorageOffset))
            .Should().Equal(
                ("__rs_union_case_0_hp", 1),
                ("__rs_union_case_0_motion.x", 2),
                ("__rs_union_case_0_motion.left", 4),
                ("__rs_union_case_0_on", 5));
        var main = lowered.Functions.Single(function => function.Name == "Main").ToSyntaxString();
        main.Should().Contain("__rs_union_case_0_motion.x")
            .And.Contain("__rs_union_case_0_motion.left=true")
            .And.NotContain("w.motion")
            .And.NotContain("Nudge(")
            .And.NotContain("Moving(");
    }

    [Fact]
    public void Rejects_an_array_field_beside_a_single_union_field_of_the_same_aggregate()
    {
        const string source = """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            struct Holder { U current; U slots[2]; }
            void Main() { Holder holder; }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.FixedUnionLayout, source, "struct Holder { U current; U slots[2]; }");

        Assert.Contains("array field 'slots'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Captures_mutable_union_storage_indices_once_before_switch_and_copy()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            inline u8 Next() => 1;
            void Main()
            {
                A a = { value: 1 };
                B b = { value: 2 };
                U modes[2] = [a, b];
                u8 i = 0;
                u8 j = 1;
                switch (modes[Next()])
                {
                    case A selected { i = 1; selected.value += 1; modes[0] = selected; }
                    case B complete { i = 0; complete.value += 1; }
                }
                U copied = modes[Next()];
                modes[i] = modes[j];
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var statements = lowered.Functions.Single(function => function.Name == "Main").Block.Statements;
        var captures = statements.OfType<DeclarationSyntax>()
            .Where(declaration => declaration.Name.StartsWith("$__rs_union_index_", StringComparison.Ordinal))
            .ToList();

        captures.Should().HaveCount(4);
        captures.Should().OnlyContain(declaration => declaration.IsTransient,
            "fixed-union index captures must use transient stack storage");
        lowered.ToSyntaxString().Should().NotContain("$__rs_union_case_snapshot_");
        Assert.IsType<FunctionCall>(captures[0].Initialization.Value);
        var loweredSwitch = Assert.IsType<SwitchSyntax>(statements[statements.IndexOf(captures[0]) + 1]);
        var switchSubject = Assert.IsType<MemberAccessSyntax>(loweredSwitch.Subject).Target;
        Assert.IsType<IdentifierSyntax>(Assert.IsType<IndexExpressionSyntax>(switchSubject).Index);
        Assert.IsType<FunctionCall>(captures[1].Initialization.Value);
        var copied = statements.OfType<DeclarationSyntax>().Single(declaration => declaration.Name == "copied");
        Assert.IsType<StructInitializerSyntax>(copied.Initialization.Value).Fields
            .Select(field => Assert.IsType<IndexExpressionSyntax>(Assert.IsType<MemberAccessSyntax>(field.Expression).Target).Index)
            .Should().OnlyContain(index => index is IdentifierSyntax);
        captures[2].Initialization.Value.Should().BeOfType<IdentifierSyntax>();
        captures[3].Initialization.Value.Should().BeOfType<IdentifierSyntax>();
    }

    [Fact]
    public void Preserves_union_storage_case_views_through_case_helpers()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            inline pure u8 ReadA(A value) => value.value;
            void Main()
            {
                A source = { value: 7 };
                U stored = source;
                u8 observed = stored switch
                {
                    A selected => ReadA(selected),
                    B other => other.value,
                };
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var observed = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>()
            .Single(declaration => declaration.Name == "observed");

        observed.Initialization.Value.ToSyntaxString().Should()
            .Contain("stored.__rs_union_case_0_value")
            .And.NotContain("stored.value");
    }

    [Fact]
    public void Discards_inline_union_value_helper_results_without_returning_from_the_caller()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            inline pure u8 Read(U value) => value switch
            {
                A selected => selected.value,
                B other => other.value,
            };
            void Main()
            {
                A source = { value: 7 };
                u8 result = 1;
                Read(source);
                result = 2;
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var statements = lowered.Functions.Single(function => function.Name == "Main").Block.Statements;

        statements.Should().NotContain(statement => statement is ReturnSyntax);
        statements.Should().Contain(statement => statement is ExpressionStatementSyntax);
        statements.Last().Should().BeOfType<ExpressionStatementSyntax>();
    }

    [Theory]
    [InlineData(
        "struct A { u8 x; } union Bad(A, A); void Main() { }",
        "duplicate or equivalent case type 'A'",
        DiagnosticCodes.FixedUnionLayout,
        "union Bad(A, A);")]
    [InlineData(
        "union Bad(Missing); void Main() { }",
        "case 'Missing' is unknown",
        DiagnosticCodes.FixedUnionLayout,
        "union Bad(Missing);")]
    [InlineData(
        "union Bad(ptr<u8>); void Main() { }",
        "case 'ptr<u8>' is not a storable fixed value",
        DiagnosticCodes.FixedUnionLayout,
        "union Bad(ptr<u8>);")]
    [InlineData(
        "union Bad(Bad); void Main() { }",
        "case 'Bad' is another union",
        DiagnosticCodes.FixedUnionLayout,
        "union Bad(Bad);")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); u8 Read(U value) => value switch { A a => a.x };",
        "missing case(s): B",
        DiagnosticCodes.FixedUnionPattern,
        "value switch { A a => a.x }")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); u8 Read(U value) => value switch { A a => a.x, A again => again.x, B b => b.y };",
        "Duplicate fixed union case pattern 'A'",
        DiagnosticCodes.FixedUnionPattern,
        "A again")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } struct C { u8 z; } union U(A, B); u8 Read(U value) => value switch { A a => a.x, C c => c.z, B b => b.y };",
        "Type pattern 'C' is not a case",
        DiagnosticCodes.FixedUnionPattern,
        "C c")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } struct C { u8 z; } union U(A, B); void F(U value) { u8 r = 0; switch (value) { case C c { let k = c.x; r = k; } case A a { } case B b { } } }",
        "Type pattern 'C' is not a case",
        DiagnosticCodes.FixedUnionPattern,
        "C c")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); void F(U value) { switch (value) { case A a, B b { } } }",
        "requires one C# type/declaration pattern per arm",
        DiagnosticCodes.FixedUnionPattern,
        "B b")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); u8 Read(U value) => value switch { A a, B b => 1 };",
        "requires one C# type/declaration pattern per arm",
        DiagnosticCodes.FixedUnionPattern,
        "B b")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); u8 Read(U value) => value switch { A a => a.x, B b => b.y, _ => 0 };",
        "unreachable fallback",
        DiagnosticCodes.FixedUnionPattern,
        "value switch { A a => a.x, B b => b.y, _ => 0 }")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); void Main() { U value; value.__rs_union_tag = 7; }",
        "a union has no fields",
        DiagnosticCodes.AggregateOperand,
        "value")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); void Main() { u8 tagOffset = offsetof(U, __rs_union_tag); }",
        "has no publicly observable fields",
        DiagnosticCodes.FixedUnionAccess,
        "offsetof(U, __rs_union_tag)")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } struct C { u8 z; } union U(A, B); void Main() { C c; U value = c; }",
        "does not match any declared case",
        DiagnosticCodes.FixedUnionConversion,
        "c")]
    [InlineData(
        "struct A { u8 x; u8 z; } struct B { u8 y; } union U(A, B); A Make() { A made; made.x = 1; return made; } void Main() { U value = Make(); }",
        "Fixed union 'U' requires a simple local, field, parameter, or fixed-array element here",
        DiagnosticCodes.FixedUnionAccess,
        "Make()")]
    [InlineData(
        "struct A { u8 x; u8 z; } struct B { u8 y; } union U(A, B); A Make() { A made; made.x = 1; return made; } void Main() { U value; value = Make(); }",
        "Fixed union 'U' requires a simple local, field, parameter, or fixed-array element here",
        DiagnosticCodes.FixedUnionAccess,
        "Make()")]
    [InlineData(
        "struct Inner { u8 xs[2]; } struct A { Inner nested; } union U(A); void Main() { }",
        "case 'A' field 'nested.xs' is an array",
        DiagnosticCodes.FixedUnionLayout,
        "struct Inner { u8 xs[2]; }")]
    [InlineData(
        "struct A { u8 xs[2]; } union U(A); void Main() { }",
        "case 'A' field 'xs' is an array",
        DiagnosticCodes.FixedUnionLayout,
        "struct A { u8 xs[2]; }")]
    [InlineData(
        "struct B { u8 x; } union V(B); struct A { V inner; } union U(A); void Main() { }",
        "case 'A' field 'inner' is the union 'V'",
        DiagnosticCodes.FixedUnionLayout,
        "struct A { V inner; }")]
    [InlineData(
        "struct B { u8 x; } union V(B); struct Inner { V inner; } struct A { Inner nested; } union U(A); void Main() { }",
        "case 'A' field 'nested' has type 'Inner', which holds a union field",
        DiagnosticCodes.FixedUnionLayout,
        "struct A { Inner nested; }")]
    [InlineData(
        "struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B); inline pure u8 Read(ref Inner inner) => inner.x; void Main() { U value; u8 n = value switch { A a => Read(ref a.nested), B b => b.y }; }",
        "'a.nested' is a 'Inner' inside a selected payload, with no storage of its own: assign its fields one by one instead of the whole value, and pass it to a helper without ref where the helper is called in an expression.",
        DiagnosticCodes.FixedUnionAccess,
        "a.nested")]
    [InlineData(
        "struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B); void Main() { U value; Inner other; switch (value) { case A a { a.nested = other; } case B b { } } }",
        "'a.nested' is a 'Inner' inside a selected payload, with no storage of its own: assign its fields one by one",
        DiagnosticCodes.FixedUnionAccess,
        "a.nested")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); void F(U value) { switch (value) { case A a { } } } void Main() { }",
        "missing case(s): B",
        DiagnosticCodes.FixedUnionPattern,
        "switch (value) { case A a { } }")]
    [InlineData(
        "struct A { u8 x; } struct B { u8 y; } union U(A, B); void F(U value) { switch (value) { case A a { } case B b { } case 3 { } } } void Main() { }",
        "value and range patterns are subsumed",
        DiagnosticCodes.FixedUnionPattern,
        "3")]
    [InlineData(
        "struct A { u8 x; } void Main() { u8 value = 1; switch (value) { case A a { } } }",
        "only supported when the switch subject is a fixed union",
        DiagnosticCodes.FixedUnionPattern,
        "switch (value) { case A a { } }")]
    [InlineData(
        "struct A { u8 x; } u8 Read(u8 value) => value switch { A a => a.x };",
        "only supported when the switch subject is a fixed union",
        DiagnosticCodes.FixedUnionPattern,
        "value switch { A a => a.x }")]
    public void Rejects_illegal_layouts_conversions_and_non_exhaustive_or_unreachable_patterns(
        string source,
        string expected,
        string code,
        string located)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), code, source, located);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    // A view of a selected payload, or a case value for a union parameter, passed in an expression to a helper that is
    // neither inline nor pure compiles, as it does called as a statement (#3050): a program never needs inline to compile.
    [Theory]
    [InlineData("u8 Count(Inner inner) => inner.x;", "u8 n = value switch { A a => Count(a.nested), B b => b.y };")]
    [InlineData("u8 Count(Inner inner) { u8 k = inner.x; return k + 1; }", "switch (value) { case A a { u8 n = Count(a.nested) + 1; } case B b { } }")]
    [InlineData("u8 Count(A whole) => whole.nested.x;", "u8 n = value switch { A a => Count(a), B b => b.y };")]
    [InlineData("struct Counter { u8 c; u8 Score(Inner inner) => c + inner.x; }", "Counter counter; u8 n = value switch { A a => counter.Score(a.nested), B b => b.y };")]
    [InlineData("u8 Kind(U value) => value switch { A a => a.nested.x, B b => b.y }; static class Score { static u8 cells[4]; }", "A plain; Score.cells[Kind(plain)] = 3;")]
    public void A_view_or_case_value_passed_in_an_expression_to_any_helper_compiles(string helper, string statement)
    {
        var parsed = new RetroSharpParser().Parse($"struct Inner {{ u8 x; }} struct A {{ Inner nested; }} struct B {{ u8 y; }} union U(A, B); {helper} void Main() {{ U value; {statement} }}");
        parsed.Should().Succeed();

        Assert.Contains(Prepare(parsed.Value).Functions, function => function.Name == "Main");
    }

    // The union a case value converts to for a union parameter is built by statements before the one that passes it
    // (#3791), so where no statement stands, as in an array length, it is reported with the local to declare; and a
    // ref parameter takes no conversion.
    [Theory]
    [InlineData("u8 cells[Kind(plain)];", "plain", DiagnosticCodes.FixedUnionConversion,
        "Case-to-union conversion for argument 'value' of 'U' requires statement storage in this context; introduce a union local.")]
    [InlineData("Take(ref plain);", "ref plain", DiagnosticCodes.FixedUnionConversion,
        "Case-to-union conversion cannot satisfy ref parameter 'taken' of 'U'; introduce writable union storage and pass it by ref.")]
    public void A_case_value_for_a_union_parameter_where_no_statement_builds_the_union_is_reported(string statement, string located, string code, string expected)
    {
        var source = $"struct Inner {{ u8 x; }} struct A {{ Inner nested; }} struct B {{ u8 y; }} union U(A, B); u8 Kind(U value) => value switch {{ A a => a.nested.x, B b => b.y }}; u8 Bodied(A plain) => Kind(plain); void Take(ref U taken) {{ }} void Main() {{ U value; A plain; {statement} }}";

        var error = DiagnosticAssert.Throws(() => Prepare(new RetroSharpParser().Parse(source).Value), code, source, located);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    // The union lowering erases every function, so the union of a case value is built in one nothing calls too.
    [Fact]
    public void A_case_value_passed_for_a_union_parameter_in_an_uncalled_function_compiles()
    {
        var parsed = new RetroSharpParser().Parse(
            "struct A { u8 x; } struct B { u8 y; } union U(A, B); u8 Kind(U value) => value switch { A a => a.x, B b => b.y }; void Unused(A plain) { u8 n = Kind(plain); } void Main() { }");
        parsed.Should().Succeed();

        Assert.Contains(Prepare(parsed.Value).Functions, function => function.Name == "Unused");
    }

    // An argument with effects to a call expanded on a designation binds once in place inside the loop condition (#2987, #3949).
    [Fact]
    public void An_argument_with_effects_on_a_designation_in_a_loop_condition_binds_once()
    {
        const string source = """
                              struct Ctr { u8 c; }
                              struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
                              pure u8 Sum(Inner m, u8 k) => k + k + m.x;
                              void Main() { U value; Ctr ctr; switch (value) { case A a { do { } while (Sum(a.nested, ctr.c = ctr.c + 1) < 9); } case B b { } } }
                              """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var prepared = Prepare(parsed.Value);
        var main = prepared.Functions.Single(function => function.Name == "Main");
        var doWhile = main.Block.Statements.OfType<SwitchSyntax>().Single().Cases[0].Block.Statements.OfType<DoWhileSyntax>().Single();

        LanguageFrontend.SourceText(doWhile.Condition).Should().Contain("$bound_1");
    }

    // A value computed by statements on a designation that no statement before its own can compute, where the language
    // needs a constant, is reported as on a local (#2929).
    [Theory]
    [InlineData("u8 values[Held(a.nested)];")]
    [InlineData("u8 v = 0; switch (v) { case Held(a.nested) { v = 1; } }")]
    public void A_value_computed_by_statements_on_a_designation_where_a_constant_is_needed_fails(string caseBody)
    {
        var source = $$"""
                     struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
                     inline u8 Held(Inner m) { u8 k = m.x; return k; }
                     void Main() { U value; switch (value) { case A a { {{caseBody}} } case B b { } } }
                     """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.InlineValueHelperPlacement, source, "Held(a.nested)");

        Assert.Contains("where the language needs a constant", error.Message, StringComparison.Ordinal);
    }

    // A function nothing calls is never compiled, so a value computed by statements on a designation there, which nothing
    // stores, does not fail the build, as on a local.
    [Fact]
    public void A_value_computed_by_statements_on_a_designation_in_an_uncalled_function_does_not_fail_the_build()
    {
        const string source = """
                              struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
                              inline u8 Held(Inner m) { u8 k = m.x; return k; }
                              void Unused(U value) { switch (value) { case A a { u8 n = Held(a.nested) + 1; } case B b { } } }
                              void Main() { }
                              """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        Assert.Contains(Prepare(parsed.Value).Functions, function => function.Name == "Main");
    }

    // The union lowering lowers every function, so the union a helper computes with statements is built in a function
    // nothing calls yet as in one Main calls (#3896): returned by another helper, or as a switch subject.
    [Fact]
    public void A_union_a_helper_computes_with_statements_is_built_in_an_uncalled_function()
    {
        const string source = """
                              static class G { static u8 g; }
                              struct Walker { u8 hp; } union Mode(Walker, u8);
                              Mode Make(u8 a) { G.g = G.g; return a; }
                              Mode Outer(u8 a) { G.g = G.g; return Make(a); }
                              u8 Unused(u8 a) => Make(a) switch { Walker w => w.hp, u8 n => n };
                              void Main() { }
                              """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        Assert.Contains(Prepare(parsed.Value).Functions, function => function.Name == "Main");
    }

    // A helper the lowering copies for a view is judged as written, as on a local (#3029): one that calls itself,
    // directly or through another, is recursion, which no copy could finish, and one that writes a parameter it takes
    // by value writes its own copy, not the case.
    [Theory]
    [InlineData("inline void Rec(Inner m, ref G g) { g.k = m.x; Rec(m, ref g); }", "Rec(a.nested, ref g);", "Rec(m, ref g)", DiagnosticCodes.RecursiveFunction)]
    [InlineData("void Rec(ref Inner m) { m.x = 1; Rec(ref m); }", "Rec(ref a.nested);", "Rec(ref m)", DiagnosticCodes.RecursiveFunction)]
    [InlineData("inline u8 Get(Inner m) => Get(m);", "g.k = Get(a.nested);", "Get(m)", DiagnosticCodes.RecursiveFunction)]
    [InlineData("void Ping(Inner m, ref G g) { Pong(m, ref g); } void Pong(Inner m, ref G g) { Ping(m, ref g); }", "Ping(a.nested, ref g);", "Ping(m, ref g)", DiagnosticCodes.RecursiveFunction)]
    [InlineData("inline void Set(Inner m) { m.x = 1; }", "Set(a.nested);", "m.x = 1", DiagnosticCodes.FixedAggregateRefViolation)]
    public void A_helper_called_on_a_view_is_judged_as_on_a_local(string helper, string call, string located, string code)
    {
        var source = $$"""
                     struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
                     struct G { u8 k; }
                     {{helper}}
                     void Main() { U value; G g; switch (value) { case A a { {{call}} } case B b { } } }
                     """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        DiagnosticAssert.Throws(() => Prepare(parsed.Value), code, source, located);
    }

    // Only the calls the union lowering expands are judged before it, with the calls in their arguments, whose value
    // Next computes by statements as it does without a view: one under a ref local, which the union lowering does not
    // expand, is judged once the ref locals are lowered, and holds nothing here.
    [Fact]
    public void A_call_the_union_lowering_does_not_expand_holds_no_argument_before_it()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Ctr { u8 c; inline u8 Next() { c = c + 1; return c; } }
            struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
            pure u8 Sum(Inner m, u8 k) => k + k + m.x;
            struct Bolt { bool active; i16 x; inline void Fire(i16 fromX) { active = true; x = fromX; } }
            struct Game
            {
                i16 playerX;
                Bolt bolts[2];
                void Move() { ref Bolt shot = ref bolts[0]; shot.Fire(playerX + 1); }
            }
            void Main()
            {
                U value; Ctr ctr; u8 n = 0; Game game;
                switch (value) { case A a { n = Sum(a.nested, ctr.Next()); } case B b { } }
                game.Move();
            }
            """);
        parsed.Should().Succeed();

        var reasons = Prepare(parsed.Value).Functions.SelectMany(function => StoredLocals.Reasons(function.Block));

        Assert.Equal(["value of Next, computed by its statements before the statement that uses it"], reasons);
    }

    // A copied body is held as its declaration is (#2920), and only for the calls the copy expands: the call under a
    // ref local in the same body, judged once the ref locals are lowered, holds nothing.
    [Fact]
    public void A_call_a_copied_body_does_not_expand_holds_no_argument_before_it()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Ctr { u8 c; inline u8 Next() { c = c + 1; return c; } }
            struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
            pure u8 Sum(Inner m, u8 k) => k + k + m.x;
            struct Bolt { bool active; i16 x; inline void Fire(i16 fromX) { active = true; x = fromX; } }
            struct Game { u8 n; i16 playerX; Bolt bolts[2]; }
            void Pass(Inner m, ref Ctr counter, ref Game game)
            {
                game.n = Sum(m, counter.Next());
                ref Bolt shot = ref game.bolts[0];
                shot.Fire(game.playerX + 1);
            }
            void Main()
            {
                U value; Ctr ctr; Game game;
                switch (value) { case A a { Pass(a.nested, ref ctr, ref game); } case B b { } }
            }
            """);
        parsed.Should().Succeed();

        var main = Prepare(parsed.Value).Functions.Single(function => function.Name == "Main");

        Assert.Equal(["value of Next, computed by its statements before the statement that uses it"], StoredLocals.Reasons(main.Block));
    }

    // A void body copied on a designation keeps a flag of the compiler's, which the build report lists, only when code
    // follows a return that may not run (#3028, #2986): a return in a loop that code follows needs it; a guard, whose
    // rest goes into its other branch, a terminal return and a return that ends a loop at the end of the body do not.
    [Theory]
    [InlineData("for (u8 i = 0; i < 2; i++) { if (m.x == i) { return; } } g.k = 9;", 1)]
    [InlineData("if (m.x == 5) { return; } g.k = 9;", 0)]
    [InlineData("g.k = m.x; return;", 0)]
    [InlineData("while (true) { if (m.x == g.k) { return; } g.k = g.k + 1; }", 0)]
    public void A_void_copy_on_a_designation_keeps_a_returned_flag_only_when_code_follows_a_return(string body, int flags)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            struct G { u8 k; }
            struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
            inline void Early(Inner m, ref G g) { {{body}} }
            void Main()
            {
                U value; G g;
                switch (value) { case A a { Early(a.nested, ref g); g.k = 42; } case B b { } }
            }
            """);
        parsed.Should().Succeed();

        var main = Prepare(parsed.Value).Functions.Single(function => function.Name == "Main");

        Assert.Equal(
            Enumerable.Repeat("whether Early has returned, so its copy skips what follows the return", flags),
            StoredLocals.Reasons(main.Block));
    }

    // A value helper computed by statements on a designation, filled in place or called as a statement, hands back the
    // calls its copy expands (#2929), so an argument with effects in its body is held once, as for a statement copy.
    [Theory]
    [InlineData("u8 rolled = Rolled(a.nested, ref ctr);")]
    [InlineData("Rolled(a.nested, ref ctr);")]
    public void A_value_copy_on_a_designation_holds_the_arguments_of_the_calls_it_expands(string statement)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            struct Ctr { u8 c; }
            struct Inner { u8 x; } struct A { Inner nested; } struct B { u8 y; } union U(A, B);
            pure u8 Sum(Inner m, u8 k) => k + k + m.x;
            inline u8 Rolled(Inner m, ref Ctr counter) { u8 j = 1; return Sum(m, counter.c = counter.c + 1) + j; }
            void Main() { U value; Ctr ctr; switch (value) { case A a { {{statement}} } case B b { } } }
            """);
        parsed.Should().Succeed();

        var main = Prepare(parsed.Value).Functions.Single(function => function.Name == "Main");

        Assert.Equal(["argument with effects for Sum parameter k, evaluated once"], StoredLocals.Reasons(main.Block));
    }

    [Fact]
    public void A_type_pattern_of_an_expanded_sdk_helper_is_located_at_its_call()
    {
        const string source = "struct A { u8 x; } struct B { u8 y; } union U(A, B); inline void Pick(U value) { switch (value) { case A a { } case B b { } } } void Main() { U chosen; Pick(chosen); }";
        var program = new RetroSharpParser().Parse(new RetroSharp.Core.SourceFile("sdk.rcs", source) { IsLibrary = true }).Value;
        var call = program.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>().Select(statement => statement.Expression).OfType<FunctionCall>().Single();

        var expansion = LanguageFrontend.ExpandStatementHelper(program.Functions.Single(function => function.Name == "Pick"), call, LanguageFrontend.FunctionsByName(program));

        expansion.Statements.OfType<SwitchSyntax>().Single().Cases.SelectMany(@case => @case.Patterns)
            .Select(pattern => pattern.Start.SourceText()).Should().Equal("Pick(chosen)", "Pick(chosen)");
    }

    [Fact]
    public void Case_types_stored_alike_are_rejected_at_the_union_declaration()
    {
        const string source = "enum Big { A = 300 } union Bad(Big, u16); void Main() { }";
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.TypeAliasViolation, source, "union Bad(Big, u16);");

        Assert.Contains("Fixed union 'Bad' declares case types 'Big' and 'u16', which are both stored as 'u16'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_ref_union_parameter_keeps_selected_payload_read_only()
    {
        const string source =
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            void Mutate(U value)
            {
                switch (value)
                {
                    case A a { a.value = 1; }
                    case B b { b.value = 2; }
                }
            }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.FixedAggregateRefViolation, source, "a.value = 1");

        Assert.Contains("parameter 'value' is read-only", error.Message, StringComparison.Ordinal);
    }


    [Fact]
    public void Pure_single_return_validation_traverses_transient_union_capture_expressions()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            U values[1];
            u8 index = 0;
            inline pure u8 Read() => true
                ? values[index] switch { A selected => selected.value, B other => other.value }
                : 0;
            """);
        parsed.Should().Succeed();

        Prepare(parsed.Value);
    }

    [Fact]
    public void Parameter_substitution_descends_into_transient_union_capture_initializers()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            U values[1];
            inline u8 Next() => 0;
            inline pure u8 Read(u8 index) => values[index] switch
            {
                A selected => selected.value,
                B other => other.value,
            };
            void Main()
            {
                u8 direct = Read(0);
                u8 dynamic = Read(Next());
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var read = lowered.Functions.Single(function => function.Name == "Read");
        var main = lowered.Functions.Single(function => function.Name == "Main");
        var calls = main.Block.Statements
            .OfType<DeclarationSyntax>()
            .Select(declaration => Assert.IsType<FunctionCall>(declaration.Initialization.Value))
            .ToList();

        var direct = Assert.IsType<TransientCaptureExpressionSyntax>(
            LanguageFrontend.ExpandValueHelper(read, calls[0], LanguageFrontend.FunctionsByName(lowered)));
        var dynamic = Assert.IsType<TransientCaptureExpressionSyntax>(
            LanguageFrontend.ExpandValueHelper(read, calls[1], LanguageFrontend.FunctionsByName(lowered)));

        Assert.Equal("Next", Assert.IsType<FunctionCall>(Assert.Single(dynamic.Captures).Initialization.Value).Name);
        direct.ToSyntaxString().Should().NotContain(" = index");
        dynamic.ToSyntaxString().Should().NotContain(" = index");
        direct.ToSyntaxString().Split(direct.Captures[0].Name, StringSplitOptions.None).Should().HaveCountGreaterThan(2);
        dynamic.ToSyntaxString().Split(dynamic.Captures[0].Name, StringSplitOptions.None).Should().HaveCountGreaterThan(2);
    }

    [Fact]
    public void Indexed_union_return_keeps_capture_inside_the_return_expression()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            U values[1];
            u8 index = 0;
            inline pure U Current() => values[index];
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var current = lowered.Functions.Single(function => function.Name == "Current");
        var returned = Assert.IsType<ReturnSyntax>(Assert.Single(current.Block.Statements));
        var capture = Assert.IsType<TransientCaptureExpressionSyntax>(returned.Expression.Value);

        Assert.Single(capture.Captures);
        capture.Captures[0].IsTransient.Should().BeTrue();
    }


    [Fact]
    public void Rejects_word_backed_transient_union_indices_with_an_actionable_frontend_diagnostic()
    {
        const string source = """
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            void Main()
            {
                A first = { value: 1 };
                U values[1] = [first];
                i16 index = 0;
                u8 observed = values[index] switch { A selected => selected.value, B other => other.value };
            }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.FixedUnionAccess, source, "index");

        error.Message.Should().Contain("index type 'i16' is not byte-backed").And.Contain("convert it to u8 after checking its range");
    }

    // A union of a struct (tag 0), an enum (tag 1) and a word (tag 2); `source` converts to the case of the type the
    // expression type rule gives it, or a constant to the one scalar case that holds its value.
    [Theory]
    [InlineData("Color.Blue", 1)]
    [InlineData("f ? Color.Red : Color.Blue", 1)]
    [InlineData("w + 1", 2)]
    [InlineData("3", 2)]
    [InlineData("K", 2)]
    public void A_case_source_converts_to_the_case_of_the_type_the_rule_gives_it(string source, int tag)
    {
        var program = $$"""
            enum Color { Red, Blue }
            struct A { u8 x; }
            union Paint(A, Color, u16);
            const K = 300;
            void Main() { bool f = true; u16 w = 2; Paint p = {{source}}; }
            """;

        var lowered = Prepare(new RetroSharpParser().Parse(program).Value);

        var paint = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>().Single(declaration => declaration.Name == "p");
        Assert.IsType<StructInitializerSyntax>(paint.Initialization.Value).Fields
            .Single(field => field.Name == "__rs_union_tag").Expression
            .Should().BeOfType<ConstantSyntax>().Which.Value.Should().Be(tag.ToString());
    }

    [Theory]
    [InlineData("union U(i8, u16, A); void Main() { U u = 3; }", "3", DiagnosticCodes.FixedUnionConversion, "cast it to the case")]
    [InlineData("union U(u8, A); void Main() { U u = 300; }", "300", DiagnosticCodes.FixedUnionConversion, "no case of type u8 holds it")]
    [InlineData("union U(A, B); void Main() { A a; U values[4]; i16 s = 1; u16 t = 2; values[s + t] = a; }", "s + t", DiagnosticCodes.MixedWordValues, "mixes i16 and u16 word values")]
    [InlineData("union U(A, B); void Main() { A a; U values[4]; i16 w = 1; values[w - 1] = a; }", "w - 1", DiagnosticCodes.FixedUnionAccess, "index type 'i16' is not byte-backed")]
    public void A_case_source_or_index_the_rule_types_otherwise_is_reported(string declarations, string located, string code, string message)
    {
        var source = "struct A { u8 x; } struct B { u8 y; } " + declarations;

        var error = DiagnosticAssert.Throws(() => Prepare(new RetroSharpParser().Parse(source).Value), code, source, located);

        error.Message.Should().Contain(message);
    }

    private static IEnumerable<ExpressionSyntax> TestExpressions(BlockSyntax block) =>
        block.Statements.SelectMany(statement => statement switch
        {
            DeclarationSyntax declaration => declaration.Initialization.HasValue
                ? TestSelfAndChildren(declaration.Initialization.Value)
                : [],
            ExpressionStatementSyntax expression => TestSelfAndChildren(expression.Expression),
            RangeForSyntax range => TestSelfAndChildren(range.Start)
                .Concat(TestSelfAndChildren(range.End))
                .Concat(TestExpressions(range.Body)),
            _ => [],
        });

    private static IEnumerable<ExpressionSyntax> TestSelfAndChildren(ExpressionSyntax expression)
    {
        yield return expression;
        var children = expression switch
        {
            TransientCaptureExpressionSyntax capture => capture.Captures
                .SelectMany(declaration => declaration.Initialization.HasValue
                    ? new[] { declaration.Initialization.Value }
                    : [])
                .Append(capture.Expression),
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            MemberAccessSyntax member => [member.Target],
            IndexExpressionSyntax index => [index.Index],
            FunctionCall call => call.Parameters,
            _ => [],
        };
        foreach (var child in children.SelectMany(TestSelfAndChildren))
        {
            yield return child;
        }
    }

    private static bool IsUnionStore(StatementSyntax statement, string target) =>
        statement is ExpressionStatementSyntax
        {
            Expression: AssignmentSyntax
            {
                Left: MemberAccessLValue
                {
                    MemberAccess.Target: IdentifierSyntax identifier,
                },
            },
        } && identifier.Identifier == target;

    private static string UnionStoreMember(StatementSyntax statement) =>
        Assert.IsType<MemberAccessLValue>(
            Assert.IsType<AssignmentSyntax>(
                Assert.IsType<ExpressionStatementSyntax>(statement).Expression).Left).MemberAccess.Member;

    [Fact]
    public void A_statement_the_union_lowering_rewrites_stays_where_the_author_wrote_it()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Playing { u8 x; }
            struct Complete { u8 bonus; }
            union Mode(Playing, Complete);
            inline u8 Next() => 1;
            void Main()
            {
                Playing playing = { x: 4 };
                Mode mode = playing;
                Mode copy = mode;
                Mode modes[2] = [mode, copy];
                Mode picked = modes[Next()];
            }
            """);
        parsed.Should().Succeed();

        var main = Prepare(parsed.Value).Functions.Single(function => function.Name == "Main");

        main.Block.Statements.Select(statement => statement.SourceText()).Distinct().Should().Equal(
            ["Playing playing = { x: 4 };", "Mode mode = playing;", "Mode copy = mode;", "Mode modes[2] = [mode, copy];", "Mode picked = modes[Next()];"]);
    }

    // The fold reads the lowered aggregate, so offsetof of a union field is where its aggregate holds it, as the bind and
    // the type rule measure it before the lowering (#3127), in a body, a constant or an enum member: after the 2-byte field
    // a, then after the 4-byte union: the word field takes its two bytes, by the one size rule (#2663).
    [Fact]
    public void Offsetof_a_union_field_is_where_its_aggregate_holds_it()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Dot { u8 x; u8 y; }
            struct Line { u8 a; u8 b; u8 c; }
            union Shape(Dot, Line);
            struct Holder { u16 a; Shape s; u8 z; }
            const u8 Field = offsetof(Holder, s);
            enum Place { At = offsetof(Holder, s) }
            void Main() { u8 s = offsetof(Holder, s); u8 z = offsetof(Holder, z); u8 size = sizeof(Holder); u8 c = Field; u8 e = (u8)Place.At; }
            """);
        parsed.Should().Succeed();

        var finalized = Prepared.Finalized(parsed.Value).Program;

        var values = finalized.Functions.Single(function => function.Name == "Main").Block.Statements.OfType<DeclarationSyntax>()
            .ToDictionary(declaration => declaration.Name, declaration => declaration.Initialization.Value);
        new[] { "s", "z", "size", "c" }.Select(name => Assert.IsType<ConstantSyntax>(values[name]).Value.ToString())
            .Should().Equal("2", "6", "7", "2u8");
        Assert.IsType<ConstantSyntax>(Assert.IsType<CastSyntax>(values["e"]).Expression).Value.ToString().Should().Be("2u8");
    }

    // An offsetof of a union field is its value in a struct field's length too (#4049): where the field is as its author
    // wrote it, the bind's, which is where the lowering spreads its tag.
    [Fact]
    public void An_offsetof_of_a_union_field_is_its_value_in_a_struct_fields_length()
    {
        const string source = """
            struct Dot { u8 x; u8 y; }
            union Shape(Dot, u8);
            struct Holder { u8 a; Shape s; u8 after; }
            struct Room { u8 bytes[offsetof(Holder, s) + offsetof(Holder, after) + sizeof(Holder)]; }
            void Main() { Room room; room.bytes[0] = 1; }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var finalized = Prepared.Finalized(parsed.Value).Program;

        var length = finalized.Structs.Single(structure => structure.Name == "Room").Fields.Single().ArrayLength.Value;
        Assert.IsType<ConstantSyntax>(length).Value.ToString().Should().Be("10");
    }

    private static ProgramSyntax Prepare(ProgramSyntax program) =>
        Prepared.Of(program).Program;

    // The statements a block runs in order, those of the blocks it holds included.
    private static List<StatementSyntax> Statements(BlockSyntax block) =>
        [.. block.Statements.SelectMany(statement => statement is BlockSyntax nested ? Statements(nested) : [statement])];

    [Fact]
    public void Rejects_more_cases_than_the_u8_tag_can_represent()
    {
        var cases = Enumerable.Range(0, 257).Select(index => $"C{index}").ToList();
        var source = string.Join(" ", cases.Select(@case => $"struct {@case} {{ }}"))
                     + $" union TooMany({string.Join(", ", cases)}); void Main() {{ }}";
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepare(parsed.Value), DiagnosticCodes.FixedUnionLayout, source, $"union TooMany({string.Join(", ", cases)});");

        Assert.Contains("u8 tag supports at most 256", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pure_expression_calling_several_union_projections_dispatches_the_tag_once()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IBox
            {
                pure bool IsActive();
                pure i16 X();
                pure i16 HitLeft();
                pure i16 HitWidth();
                pure u8 KindTag();
            }

            struct Slime : IBox
            {
                i16 x;
                u8 pad;
                bool live;
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 HitLeft() => x + 2;
                pure i16 HitWidth() => 12;
                pure u8 KindTag() => 7;
            }

            struct Bat : IBox
            {
                i16 x;
                bool live;
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 HitLeft() => x + 3;
                pure i16 HitWidth() => 10;
                pure u8 KindTag() => 7;
            }

            struct Turret : IBox
            {
                i16 x;
                u8 a;
                u8 b;
                bool live;
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 HitLeft() => x + 1;
                pure i16 HitWidth() => 14;
                pure u8 KindTag() => 7;
            }

            union Foe(Slime, Bat, Turret) : IBox;

            inline pure bool Overlaps(i16 sx, i16 left, i16 width) => sx < left + width && sx + 6 > left;

            struct Arena
            {
                Foe foes[4];
                bool shotLive;
                i16 sx;

                pure bool Hits(u8 i) =>
                    shotLive &&
                    foes[i].IsActive() &&
                    Overlaps(sx, foes[i].HitLeft(), foes[i].HitWidth());

                pure i16 ReadX(u8 i) => foes[i].X();
                pure u8 ReadKind(u8 i) => foes[i].KindTag();
            }

            void Main()
            {
                Arena arena;
                bool h = arena.Hits(0);
                i16 x = arena.ReadX(0);
                u8 k = arena.ReadKind(0);
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);
        var hits = lowered.Functions.Single(function => function.Name.EndsWith("Hits", StringComparison.Ordinal));
        var hitsReturn = Assert.IsType<ReturnSyntax>(Assert.Single(hits.Block.Statements)).Expression.Value;

        // Leading guard stays outside the hoisted tag switch.
        var andExpr = Assert.IsType<BinaryExpressionSyntax>(hitsReturn);
        Assert.Equal("&&", andExpr.Operator.Symbol);
        Assert.Equal(0, CountTagReads(andExpr.Left));

        // The union part dispatches the tag once across all three cases (two tag comparisons, not six).
        var hoisted = Assert.IsType<ConditionalExpressionSyntax>(andExpr.Right);
        Assert.Equal(2, CountTagReads(hoisted));

        // Identical physical offset + type (X) and identical constant (KindTag) collapse with no tag read.
        var readX = lowered.Functions.Single(function => function.Name.EndsWith("ReadX", StringComparison.Ordinal));
        var foeXCall = Assert.IsType<FunctionCall>(Assert.IsType<ReturnSyntax>(Assert.Single(readX.Block.Statements)).Expression.Value);
        var foeX = lowered.Functions.Single(function => function.Name == foeXCall.Name);
        var foeXReturn = Assert.IsType<ReturnSyntax>(Assert.Single(foeX.Block.Statements)).Expression.Value;
        Assert.Equal(0, CountTagReads(foeXReturn));

        var readKind = lowered.Functions.Single(function => function.Name.EndsWith("ReadKind", StringComparison.Ordinal));
        var foeKindCall = Assert.IsType<FunctionCall>(Assert.IsType<ReturnSyntax>(Assert.Single(readKind.Block.Statements)).Expression.Value);
        var foeKind = lowered.Functions.Single(function => function.Name == foeKindCall.Name);
        var foeKindReturn = Assert.IsType<ReturnSyntax>(Assert.Single(foeKind.Block.Statements)).Expression.Value;
        Assert.Equal(0, CountTagReads(foeKindReturn));
        var kindConstant = foeKindReturn is CastSyntax cast ? cast.Expression : foeKindReturn;
        Assert.Equal("7", Assert.IsType<ConstantSyntax>(kindConstant).Value.ToString());
    }

    [Fact]
    public void Union_projection_hoisting_preserves_short_circuit_and_side_effect_soundness()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IBox
            {
                pure bool IsActive();
                pure i16 Common();
                pure i16 HitLeft();
                pure i16 HitWidth();
            }

            struct A : IBox
            {
                i16 common;
                i16 x;
                bool live;
                pure bool IsActive() => live;
                pure i16 Common() => common;
                pure i16 HitLeft() => x + 1;
                pure i16 HitWidth() => 8;
            }

            struct B : IBox
            {
                i16 common;
                u8 pad;
                i16 x;
                bool live;
                pure bool IsActive() => live;
                pure i16 Common() => common;
                pure i16 HitLeft() => x + 2;
                pure i16 HitWidth() => 12;
            }

            union Item(A, B) : IBox;
            union IndexKey(u8, i16);

            struct Pool { Item items[2]; }

            bool Guarded(Pool pool, u8 i) =>
                i < 2 && pool.items[i].IsActive() && pool.items[i].HitLeft() + pool.items[i].HitWidth() > 0;

            i16 Mutated(Pool pool, u8 i) =>
                pool.items[i].HitLeft() + (i += 1) + pool.items[i].HitWidth();

            i16 TwoUnions(Item left, Item right) =>
                left.HitLeft() + left.HitWidth() + right.HitLeft() + right.HitWidth();

            bool OneTagDispatchWithCollapsed(Pool pool, u8 i) =>
                pool.items[i].IsActive() && pool.items[i].Common() > 0;

            i16 ShadowedIndex(Pool pool, u8 i, IndexKey key) =>
                pool.items[i].HitLeft() + pool.items[i].HitWidth() + (key switch { u8 i => pool.items[i].HitLeft(), i16 ignored => 0 });

            u8 Limit(u8 x)
            {
                u8 y = x;
                if (y > 9) { y = 9; }
                return y;
            }

            bool StatementValued(Pool pool, u8 i) =>
                pool.items[i].IsActive() && Limit(i) < 5 && pool.items[i].HitLeft() > 3;

            void Main()
            {
                Pool pool;
                IndexKey key = (u8)1;
                bool g = Guarded(pool, 0);
                i16 m = Mutated(pool, 0);
                i16 t = TwoUnions(pool.items[0], pool.items[1]);
                bool o = OneTagDispatchWithCollapsed(pool, 0);
                i16 s = ShadowedIndex(pool, 0, key);
                bool v = StatementValued(pool, 0);
            }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        // Bounds guard stays outside the hoisted tag switch.
        var guarded = lowered.Functions.Single(function => function.Name == "Guarded");
        var guardedAnd = Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<ReturnSyntax>(Assert.Single(guarded.Block.Statements)).Expression.Value);
        Assert.Equal("&&", guardedAnd.Operator.Symbol);
        Assert.Equal(0, CountTagReads(guardedAnd.Left));
        Assert.IsType<ConditionalExpressionSyntax>(guardedAnd.Right);
        Assert.Equal(1, CountTagReads(guardedAnd.Right));

        // Impure expression with an inline index mutation does not hoist across the mutation.
        var mutated = lowered.Functions.Single(function => function.Name == "Mutated");
        var mutatedReturn = Assert.IsType<ReturnSyntax>(Assert.Single(mutated.Block.Statements)).Expression.Value;
        Assert.IsNotType<ConditionalExpressionSyntax>(mutatedReturn);

        // Two unions in one pure expression hoist only one: the outer switch has 1 tag read and neither arm hoists a nested switch for the second union (its projections stay calls).
        var twoUnions = lowered.Functions.Single(function => function.Name == "TwoUnions");
        var twoReturn = Assert.IsType<ConditionalExpressionSyntax>(Assert.IsType<ReturnSyntax>(Assert.Single(twoUnions.Block.Statements)).Expression.Value);
        Assert.Equal(1, CountTagReads(twoReturn));
        Assert.IsNotType<ConditionalExpressionSyntax>(twoReturn.WhenTrue);
        Assert.IsNotType<ConditionalExpressionSyntax>(twoReturn.WhenFalse);

        // A collapsed tag-free projection (Common) does not count as a second tag dispatch, so an expression with only one dispatching projection (IsActive) is not hoisted.
        var oneDispatch = lowered.Functions.Single(function => function.Name == "OneTagDispatchWithCollapsed");
        var oneReturn = Assert.IsType<ReturnSyntax>(Assert.Single(oneDispatch.Block.Statements)).Expression.Value;
        Assert.IsType<BinaryExpressionSyntax>(oneReturn);

        // An inner switch designation that shadows the hoisted index name (u8 i) must not reuse the outer known case for pool.items[i].
        var shadowed = lowered.Functions.Single(function => function.Name == "ShadowedIndex");
        var shadowedReturn = Assert.IsType<ConditionalExpressionSyntax>(Assert.IsType<ReturnSyntax>(Assert.Single(shadowed.Block.Statements)).Expression.Value);
        Assert.IsType<FunctionCall>(Assert.IsType<ConditionalExpressionSyntax>(Assert.IsType<BinaryExpressionSyntax>(UnwrapCast(shadowedReturn.WhenTrue)).Right).WhenTrue);
        Assert.IsType<FunctionCall>(Assert.IsType<ConditionalExpressionSyntax>(Assert.IsType<BinaryExpressionSyntax>(UnwrapCast(shadowedReturn.WhenFalse)).Right).WhenTrue);

        // A chain that calls a function computed by statements, pure or not, is not hoisted: its value is stored before
        // the statement, and a copy in each arm of the tag switch would store it once per arm.
        var statementValued = lowered.Functions.Single(function => function.Name == "StatementValued");
        var statementValuedTags = new TagReadCounter();
        statementValuedTags.Visit(statementValued.Block);
        Assert.Equal(0, statementValuedTags.Count);
    }

    private static ExpressionSyntax UnwrapCast(ExpressionSyntax expression) =>
        expression is CastSyntax cast ? cast.Expression : expression;

    private static int CountTagReads(ExpressionSyntax expression)
    {
        var walker = new TagReadCounter();
        walker.Visit(expression);
        return walker.Count;
    }

    private sealed class TagReadCounter : SyntaxWalker
    {
        public int Count { get; private set; }

        protected override void VisitMemberAccess(MemberAccessSyntax node)
        {
            if (node.Member == "__rs_union_tag")
            {
                Count++;
            }

            base.VisitMemberAccess(node);
        }
    }
}
