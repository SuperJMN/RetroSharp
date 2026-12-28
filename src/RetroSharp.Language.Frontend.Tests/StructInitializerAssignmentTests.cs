using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// <c>target = T { ... };</c> stores the fields written and zeroes the others, as the program written field by
/// field does (#1369).
/// </summary>
public sealed class StructInitializerAssignmentTests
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
        }
        """;

    [Fact]
    public void A_value_that_reads_the_target_is_held_before_the_first_store()
    {
        var prepared = Prepare(Declarations +
            """
            void Main()
            {
                Point p;
                Holder holder;
                p = Point { X: p.On ? 1 : 2, Y: p.X };
                holder.pt = Point { X: holder.count };
            }
            """);

        var main = prepared.Functions.Single(function => function.Name == "Main");
        StoredLocals.Reasons(main.Block).Should().HaveCount(2).And.AllSatisfy(reason => reason.Should().Contain("read before"));
    }

    [Fact]
    public void A_union_case_value_that_a_call_computes_is_held_before_the_union_changes()
    {
        var prepared = Prepare(
            """
            struct Walk { u8 x; }
            struct Fly { u8 wing; }
            union Phase(Walk, Fly);
            u8 Roll() { return 4; }
            void Main() { Phase phase; phase = Walk { x: Roll() }; }
            """);

        StoredLocals.Reasons(prepared.Functions.Single(function => function.Name == "Main").Block)
            .Should().ContainSingle().Which.Should().Contain("read before the union changes");
    }

    // A value is a constant by the bind's symbols, for a struct and for a union case alike (#4027): no store through a
    // parameter changes it, so it is stored as written, while a read of a global, which the parameter may name, is held.
    [Theory]
    [InlineData("7", 0)]
    [InlineData("(u8)Facing.Right", 0)]
    [InlineData("sizeof(Point) + Top", 0)]
    [InlineData("Marks[1]", 0)]
    [InlineData("Limits.Low", 0)]
    [InlineData("table[1]", 2)]
    public void A_constant_value_is_stored_as_written_and_a_global_read_is_held(string value, int held)
    {
        var prepared = Prepare(Declarations +
            $$"""
            const u8 Top = 3;
            const u8 Marks[] = [4, 5];
            static class Limits { const u8 Low = 1; }
            struct Walk { u8 x; }
            struct Fly { u8 wing; }
            union Phase(Walk, Fly);
            u8 table[2];
            void Set(ref Point p, ref Phase phase) { p = Point { X: {{value}} }; phase = Walk { x: {{value}} }; }
            void Main() { Point p; Phase phase; Set(ref p, ref phase); }
            """);

        StoredLocals.Reasons(prepared.Functions.Single(function => function.Name == "Set").Block).Should().HaveCount(held);
    }

    // An error about one field of the initializer is placed at that field's value; one about the whole assignment, at the assignment.
    [Theory]
    [InlineData("Point p; p = Point { Z: 1 };", "has no field named 'Z'", DiagnosticCodes.InvalidStructInitializer, "1")]
    [InlineData("Point p; p = Point { X: 1, X: 2 };", "more than once", DiagnosticCodes.InvalidStructInitializer, "2")]
    [InlineData("Point p; p = Point { On: p.X };", "Cannot store an integer in bool 'p.On'", DiagnosticCodes.BoolConversion, "p.X")]
    public void An_initializer_that_does_not_fit_its_target_says_why_and_what_to_write(string body, string message, string code, string located)
    {
        var source = Declarations + "struct Size { u8 W; } struct Walk { u8 x; } struct Fly { u8 y; } union Phase(Walk, Fly); static class Tools { const u8 K = 1; } void Main() { " + body + " }";
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Of(parsed.Value), code, source, located);

        error.Message.Should().Contain(message);
    }

    // The union's own initializer errors come from the union lowering and are placed at the initializer.
    [Theory]
    [InlineData("Phase q; q = Size { W: 1 };", "is not a case of the union 'Phase'", "{ W: 1 }")]
    [InlineData("Phase q; q = Phase { };", "is the union itself", "{ }")]
    public void An_initializer_of_a_union_that_does_not_fit_says_why(string body, string message, string located)
    {
        var source = Declarations + "struct Size { u8 W; } struct Walk { u8 x; } struct Fly { u8 y; } union Phase(Walk, Fly); void Main() { " + body + " }";
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Of(parsed.Value), DiagnosticCodes.FixedUnionConversion, source, located);

        error.Message.Should().Contain(message);
    }

    // A generic struct's method is compiled once per instance, under names its author never wrote, so the message
    // names no function rather than one of those (#2421).
    [Fact]
    public void An_initializer_in_a_generic_class_method_names_no_function_the_compiler_made()
    {
        var source = Declarations + """
            interface IKind { pure u8 Kind(); }
            struct K : IKind { u8 v; pure u8 Kind() => v; }
            struct J : IKind { u8 v; pure u8 Kind() => 1; }
            struct Pool<T> where T : IKind { T slot; Point p; void Mark() { p = Point { Z: 1 }; } }
            void Main() { Pool<K> pool; Pool<J> other; pool.Mark(); other.Mark(); }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Of(parsed.Value), DiagnosticCodes.InvalidStructInitializer, source, "1");

        error.Message.Should().StartWith("The initializer in 'p = Point { ... }' has no field named 'Z';");
    }

    private static ProgramSyntax Prepare(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value).Program;
    }
}
