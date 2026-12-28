using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// Assigning a whole struct, such as <c>holder.points[i] = p;</c>, copies it field by field (#1318).
/// </summary>
public sealed class StructAssignmentLowererTests
{
    private const string Declarations =
        """
        enum Facing { Left, Right }
        struct Point { u8 X; u16 Y; bool On; Facing Facing; }
        struct Holder
        {
            Point points[4];
            Point pt;
            u8 count;
            void Put(u8 i, Point p) { points[i] = p; points[count] = p; }
        }
        struct Game { Holder holder; }
        """;

    [Fact]
    public void A_whole_struct_copy_is_the_program_written_field_by_field()
    {
        // Every target and source the issue names, with constant and runtime indices, including copies inside a class
        // method that reach the array and the index field through the implicit receiver.
        var copied = Prepare(Declarations +
            """
            void Main()
            {
                Game game;
                Holder holder;
                Point p = { X: 3, Y: 400 };
                Point arr[3];
                Point q;
                u8 i = 1;
                u8 j = 2;
                holder.points[1] = p;
                holder.points[i] = p;
                holder.points[i + 1] = holder.points[j];
                arr[i] = holder.points[Facing.Right];
                game.holder.points[j] = arr[i];
                holder.pt = arr[2];
                q = holder.pt;
                holder.Put(i, q);
            }
            """);
        var byHand = Prepare(Declarations.Replace(
            "void Put(u8 i, Point p) { points[i] = p; points[count] = p; }",
            "void Put(u8 i, Point p) { points[i].X = p.X; points[i].Y = p.Y; points[i].On = p.On; points[i].Facing = p.Facing; "
            + "points[count].X = p.X; points[count].Y = p.Y; points[count].On = p.On; points[count].Facing = p.Facing; }",
            StringComparison.Ordinal) +
            """
            void Main()
            {
                Game game;
                Holder holder;
                Point p = { X: 3, Y: 400 };
                Point arr[3];
                Point q;
                u8 i = 1;
                u8 j = 2;
                holder.points[1].X = p.X; holder.points[1].Y = p.Y; holder.points[1].On = p.On; holder.points[1].Facing = p.Facing;
                holder.points[i].X = p.X; holder.points[i].Y = p.Y; holder.points[i].On = p.On; holder.points[i].Facing = p.Facing;
                holder.points[i + 1].X = holder.points[j].X; holder.points[i + 1].Y = holder.points[j].Y;
                holder.points[i + 1].On = holder.points[j].On; holder.points[i + 1].Facing = holder.points[j].Facing;
                arr[i].X = holder.points[Facing.Right].X; arr[i].Y = holder.points[Facing.Right].Y;
                arr[i].On = holder.points[Facing.Right].On; arr[i].Facing = holder.points[Facing.Right].Facing;
                game.holder.points[j].X = arr[i].X; game.holder.points[j].Y = arr[i].Y;
                game.holder.points[j].On = arr[i].On; game.holder.points[j].Facing = arr[i].Facing;
                holder.pt.X = arr[2].X; holder.pt.Y = arr[2].Y; holder.pt.On = arr[2].On; holder.pt.Facing = arr[2].Facing;
                q.X = holder.pt.X; q.Y = holder.pt.Y; q.On = holder.pt.On; q.Facing = holder.pt.Facing;
                holder.Put(i, q);
            }
            """);

        copied.ToSyntaxString().Should().Contain("holder.points[1].X=p.X",
            "the copy must still assign the element field by field, or the comparison proves nothing");
        copied.ToSyntaxString().Should().Be(byHand.ToSyntaxString());
    }

    [Fact]
    public void An_index_with_effects_runs_once_and_the_target_is_selected_before_the_source()
    {
        var program = Prepare(
            """
            struct Point { u8 X; u8 Y; }
            struct Counter { u8 calls; }
            inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
            void Main()
            {
                Counter counter;
                Point points[4];
                Point p = { X: 3, Y: 4 };
                u8 i = 0;
                points[counter.Next()] = p;
                points[i] = points[counter.Next()];
            }
            """);

        var main = program.Functions.Single(function => function.Name == "Main").Block.Statements;
        var text = string.Join("\n", main.Select(statement => statement.ToSyntaxString()));
        text.Split("counter.calls+=1").Should().HaveCount(3, "each of the two calls runs once, not once per field");
        var captures = main.OfType<DeclarationSyntax>()
            .Where(declaration => declaration.Name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal))
            .ToList();
        captures.Should().HaveCount(3, "each call and the target index of the second copy are stored once");
        Assert.IsType<IdentifierSyntax>(captures[1].Initialization.Value).Identifier.Should().Be("i",
            "the target index is read before the source's call can change it");
        main.IndexOf(captures[1]).Should().BeLessThan(main.IndexOf(captures[2]));
        var storedIndices = main.OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Expression)
            .OfType<AssignmentSyntax>()
            .Select(assignment => assignment.Left)
            .OfType<MemberAccessLValue>()
            .Select(member => member.MemberAccess.Target)
            .OfType<IndexExpressionSyntax>()
            .Select(element => element.Index)
            .ToList();
        storedIndices.Should().HaveCount(4);
        storedIndices.Should().OnlyContain(index => index is IdentifierSyntax
            && ((IdentifierSyntax)index).Identifier.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal));
    }

    // A copy of a helper's value is lowered after the helper is expanded, beside the copies the author wrote, which were
    // lowered before (#2989): its captures take names of their own.
    [Fact]
    public void A_copy_of_a_helper_value_captures_its_index_under_a_name_of_its_own()
    {
        var program = Prepare(
            """
            struct Box { u8 left; u8 rows; }
            Box Make(u8 x) { Box box; box.left = x; return box; }
            void Main()
            {
                Box slots[4];
                Box p = { left: 1, rows: 2 };
                slots[slots[1].left] = p;
                slots[slots[0].left] = Make(3);
            }
            """);

        var main = program.Functions.Single(function => function.Name == "Main").Block.Statements;
        var captures = main.OfType<DeclarationSyntax>()
            .Select(declaration => declaration.Name)
            .Where(name => name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal))
            .ToList();
        captures.Should().HaveCount(2, "each copy reads its target index, which the copy changes, once").And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void An_index_that_reads_the_element_being_written_runs_once()
    {
        // Storing points[k].X first would change points[0].X, the index of the next store, when k is 0.
        var program = Prepare(
            """
            struct Point { u8 X; u8 Y; }
            void Main()
            {
                Point points[2];
                Point p = { X: 1, Y: 4 };
                u8 other[2];
                points[points[0].X] = p;
                points[other[0]] = p;
            }
            """);

        var main = program.Functions.Single(function => function.Name == "Main").Block.Statements;
        var capture = Assert.Single(main.OfType<DeclarationSyntax>(),
            declaration => declaration.Name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal));
        capture.Initialization.Value.ToSyntaxString().Should().Be("points[0].X");
        main.IndexOf(capture).Should().Be(3, "the index is stored before the stores of its copy");
        main.Skip(4).Take(2).Select(statement => statement.ToSyntaxString().Trim()).Should().Equal(
            $"points[{capture.Name}].X=p.X;",
            $"points[{capture.Name}].Y=p.Y;");
    }

    [Fact]
    public void An_index_that_reads_an_element_of_an_array_field_is_stored_with_the_field_type()
    {
        // let cannot type an element of an array field such as h.points[3].x, so the stored index takes the
        // field's declared type, through a local and through a class method's implicit field.
        var program = Prepare(
            """
            enum Slot { First, Second }
            struct Point { u8 x; u16 y; Slot slot; }
            struct Holder { Point points[4]; Point pt; void Self() { points[points[0].x] = pt; } }
            void Main()
            {
                Holder h;
                h.points[3] = h.points[h.points[3].x];
                h.points[1] = h.points[h.points[1].slot];
                h.Self();
            }
            """);

        var captures = program.Functions
            .SelectMany(function => function.Block.Statements.OfType<DeclarationSyntax>().Select(declaration => (function.Name, declaration)))
            .Where(capture => capture.declaration.Name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal))
            .Select(capture => (capture.Name, capture.declaration.Type, Index: capture.declaration.Initialization.Value.ToSyntaxString()))
            .ToList();

        captures.Should().Equal(
            ("Self", "u8", "Holder::this.points[0].x"),
            ("Main", "u8", "h.points[3].x"),
            ("Main", "Slot", "h.points[1].slot"));
    }

    // A value a helper computes with statements is copied from the local the compiler holds it in, which the message
    // writes as the call (#2989).
    [Theory]
    [InlineData("struct Line { Point from; u8 width; }", "line", "'drawing.lines[1] = line' copies a whole 'Line', whose field 'from' is a nested 'Point'")]
    [InlineData("struct Line { u8 xs[2]; u8 width; }", "line", "'drawing.lines[1] = line' copies a whole 'Line', whose field 'xs' is an array")]
    [InlineData("struct Line { Point from; u8 width; }", "Make(3)", "'drawing.lines[1] = Make(3)' copies a whole 'Line', whose field 'from' is a nested 'Point'")]
    public void A_struct_with_a_nested_aggregate_field_is_reported_at_the_copy(string line, string copied, string message)
    {
        var source = $$"""
            struct Point { u8 X; u8 Y; }
            {{line}}
            struct Drawing { Line lines[2]; }
            Line Make(u8 width) { Line made; made.width = width; return made; }
            void Main()
            {
                Drawing drawing;
                Line line;
                drawing.lines[1] = {{copied}};
            }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Of(parsed.Value), DiagnosticCodes.StructCopyNestedField, source, $"drawing.lines[1] = {copied}");

        error.Message.Should().StartWith(message);
    }

    [Fact]
    public void An_aggregate_whose_union_case_holds_a_class_copies_the_payload_and_tag_only()
    {
        var copied = Prepare(
            """
            struct Motion { i16 x; bool left; }
            struct Walker { Motion motion; bool on; }
            struct Bat { u8 wing; }
            union Flyer(Walker, Bat);
            struct Rider { u8 hp; Flyer mount; }
            void Main()
            {
                Rider first;
                Rider second;
                second = first;
            }
            """).ToSyntaxString();

        // Walker's four bytes are the larger payload; the views of its Motion over them are not copied.
        var main = copied[copied.IndexOf("void Main()", StringComparison.Ordinal)..];
        main.Split('\n').Select(line => line.Trim().TrimEnd(';')).Where(line => line.StartsWith("second.", StringComparison.Ordinal))
            .Should().Equal(
                "second.hp=first.hp",
                "second.mount.__rs_union_payload_0=first.mount.__rs_union_payload_0",
                "second.mount.__rs_union_payload_1=first.mount.__rs_union_payload_1",
                "second.mount.__rs_union_payload_2=first.mount.__rs_union_payload_2",
                "second.mount.__rs_union_payload_3=first.mount.__rs_union_payload_3",
                "second.mount.__rs_union_tag=first.mount.__rs_union_tag");
    }

    [Fact]
    public void A_copy_of_sixteen_bytes_or_more_is_named_in_a_warning_with_its_cost_and_a_cheaper_form()
    {
        // 16 bytes warns and 15 does not; the same copy written twice is a warning at each, and a copy in a class
        // method is quoted as written there, without its implicit receiver (#1869), in the method named as written
        // even when two classes declare it, as a static method is (#1905).
        var parsed = new RetroSharpParser().Parse(
            """
            struct Big { u16 A; u16 B; u16 C; u16 D; u16 E; u16 F; u16 G; u8 H; u8 I; }
            struct Small { u16 A; u16 B; u16 C; u16 D; u16 E; u16 F; u16 G; u8 H; }
            struct Holder { Big items[2]; Big cur; void Store(u8 i) { items[i] = cur; } }
            struct Shelf { Big items[2]; Big cur; void Store(u8 i) { items[i] = cur; } }
            static class Geometry { static void Move(ref Big to, Big from) { to = from; } }
            void Main()
            {
                Big p;
                Big q;
                Small s;
                Small t;
                q = p;
                q = p;
                t = s;
            }
            """);
        parsed.Should().Succeed();

        var warnings = Prepared.Of(parsed.Value).Warnings;

        warnings.Select(warning => warning.Message).Should().Equal(
            "'items[i] = cur' in function 'Holder.Store' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.",
            "'items[i] = cur' in function 'Shelf.Store' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.",
            "'to = from' in function 'Geometry.Move' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.",
            "'q = p' in function 'Main' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.",
            "'q = p' in function 'Main' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.");
        warnings.Select(warning => warning.Location.Length).Should().OnlyContain(length => length > 0);
        warnings[^2].Location.Start.Should().BeLessThan(warnings[^1].Location.Start);
    }

    // An index whose argument has effects is held once, and that argument once before it: each local says why it
    // exists, for the build report, once the argument is stored ahead of the index (#1885), here the value of a
    // helper computed by statements (#1366).
    [Fact]
    public void An_index_whose_argument_has_effects_keeps_why_each_local_is_stored()
    {
        var prepared = Prepare(Declarations +
            """
            inline u8 Next(this Holder holder) { holder.count += 1; return holder.count; }
            inline u8 Twice(u8 value) => value + value;
            void Main() { Holder holder; Point p = { X: 3, Y: 400 }; holder.points[Twice(holder.Next())] = p; }
            """);

        var main = prepared.Functions.Single(function => function.Name == "Main");
        StoredLocals.Reasons(main.Block).Should().SatisfyRespectively(
            argument => argument.Should().Be("value of Next, computed by its statements before the statement that uses it"),
            index => index.Should().StartWith("index of the struct copy 'holder.points["));
    }

    // A stored index takes the type a let of it takes, a constant's value included, read by any form that names it: so
    // `(i + K) / 100` with K of 300 is computed whole and not in a byte, and `j & T[0]` with T[0] of 15 is a byte mask
    // (#2837).
    [Theory]
    [InlineData("const K = sizeof(S) * 100;", "", "(i + K) / 100", "i16")]
    [InlineData("", "const K = sizeof(S) * 100;", "(i + K) / 100", "i16")]
    [InlineData("const u8 T[] = [15];", "", "j & T[0]", "u8")]
    public void An_index_over_a_constant_is_stored_with_the_type_a_let_of_it_takes(string globals, string locals, string index, string type)
    {
        var program = Prepare(
            $$"""
            struct S { u8 a; u8 b; u8 c; }
            struct Q { u8 v; }
            struct P { u8 x; Q q; }
            {{globals}}
            void Main() { {{locals}} P ps[4]; u8 i = 1; i8 j = 1; ps[{{index}}] = P { x: 1 }; let probe = {{index}}; }
            """);

        var main = program.Functions.Single(function => function.Name == "Main").Block.Statements.OfType<DeclarationSyntax>().ToList();
        var capture = Assert.Single(main, declaration => declaration.Name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal));
        (capture.Type, main.Single(declaration => declaration.Name == "probe").Type).Should().Be((type, type));
    }

    // The index of an initializer's target is a constant by the bind's symbols (#4027): a constant of the top level, of the
    // function or of a class, an enum member, a const array's element and arithmetic over them are read in place.
    [Theory]
    [InlineData("const u8 Slot = 1;", "", "Slot")]
    [InlineData("", "const u8 Slot = 1;", "Slot")]
    [InlineData("const u8 Slot = 1;", "", "Slot + sizeof(Q)")]
    [InlineData("static class Limits { const u8 Slot = 1; }", "", "Limits.Slot")]
    [InlineData("enum Side { Left, Right }", "", "Side.Right")]
    [InlineData("const u8 Slots[] = [2, 1];", "", "Slots[1]")]
    public void A_constant_index_of_an_initializers_target_is_read_in_place(string globals, string locals, string index) =>
        IndexCaptures(globals, locals, index).Should().BeEmpty();

    // A variable that hides a constant of its name is the variable (#4027): its index is stored once, as any other's.
    [Fact]
    public void An_index_that_a_local_hides_a_constant_with_is_stored_once() =>
        IndexCaptures("const u8 Slot = 1;", "u8 Slot = 2;", "Slot").Should().ContainSingle();

    private static List<DeclarationSyntax> IndexCaptures(string globals, string locals, string index)
    {
        var program = Prepare(
            $$"""
            struct Q { u8 v; }
            struct P { u8 x; Q q; }
            {{globals}}
            void Main() { {{locals}} P ps[4]; ps[{{index}}] = P { x: 1 }; }
            """);
        return program.Functions.Single(function => function.Name == "Main").Block.Statements.OfType<DeclarationSyntax>()
            .Where(declaration => declaration.Name.StartsWith("$__rs_struct_copy_index_", StringComparison.Ordinal))
            .ToList();
    }

    private static ProgramSyntax Prepare(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value).Program;
    }
}
