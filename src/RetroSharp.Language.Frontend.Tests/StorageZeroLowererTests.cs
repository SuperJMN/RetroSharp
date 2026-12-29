using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The compiler's internal zero form, <c>__rs_zero(storage);</c>, which the SDK generates to empty an
/// ActorSlots slot (#1448), is the program that stores each field's zero value by hand, through nested
/// structs, arrays and union fields, in declaration order.
/// </summary>
public sealed class StorageZeroLowererTests
{
    // Piece stands for a type another source declares, such as a library's: the frontend sees the
    // composed program, where it is one more type.
    private const string Declarations =
        """
        enum Facing { Left, Right }
        struct Point { i16 X; bool On; }
        struct Piece { i16 x; Facing facing; Point point; }
        struct Hud { u8 marks[3]; Piece piece; u8 count; }
        """;

    [Fact]
    public void Clearing_storage_is_the_program_that_stores_every_field_zero_by_hand()
    {
        var cleared = Prepare(Declarations +
            """
            void Main()
            {
                Hud hud;
                Piece pieces[2];
                u8 i = 1;
                __rs_zero(hud);
                __rs_zero(pieces[i]);
                __rs_zero(hud.piece.point);
            }
            """);
        var byHand = Prepare(Declarations +
            """
            void Main()
            {
                Hud hud;
                Piece pieces[2];
                u8 i = 1;
                hud.marks[0] = 0; hud.marks[1] = 0; hud.marks[2] = 0;
                hud.piece.x = 0; hud.piece.facing = (Facing)0; hud.piece.point.X = 0; hud.piece.point.On = false;
                hud.count = 0;
                pieces[i].x = 0; pieces[i].facing = (Facing)0; pieces[i].point.X = 0; pieces[i].point.On = false;
                hud.piece.point.X = 0; hud.piece.point.On = false;
            }
            """);

        cleared.ToSyntaxString().Should().Contain("hud.marks[2]=0",
            "the form must still store each element, or the comparison proves nothing");
        cleared.ToSyntaxString().Should().Be(byHand.ToSyntaxString());
    }

    [Fact]
    public void A_union_field_is_cleared_through_its_payload_and_tag()
    {
        var cleared = Prepare(
            """
            struct Walker { i16 x; bool on; }
            struct Bat { u8 wing; }
            union Flyer(Walker, Bat);
            struct Rider { bool on; Flyer mount; u8 hp; }
            void Main()
            {
                Rider riders[2];
                u8 slot = 1;
                __rs_zero(riders[slot]);
            }
            """).ToSyntaxString();

        // Walker's three bytes are the larger payload; the case views over them are not stored.
        var main = cleared[cleared.IndexOf("void Main()", StringComparison.Ordinal)..];
        main.Split('\n').Select(line => line.Trim().TrimEnd(';')).Where(line => line.StartsWith("riders[slot]", StringComparison.Ordinal))
            .Should().Equal(
                "riders[slot].on=false", "riders[slot].mount.__rs_union_payload_0=0", "riders[slot].mount.__rs_union_payload_1=0",
                "riders[slot].mount.__rs_union_payload_2=0", "riders[slot].mount.__rs_union_tag=0", "riders[slot].hp=0");
        cleared.Should().NotContain("__rs_zero");
    }

    [Fact]
    public void A_union_whose_case_holds_a_class_is_cleared_through_its_payload_and_tag_only()
    {
        var cleared = Prepare(
            """
            struct Motion { i16 x; bool left; }
            struct Walker { Motion motion; bool on; }
            struct Bat { u8 wing; }
            union Flyer(Walker, Bat);
            struct Rider { Flyer mount; }
            void Main()
            {
                Rider riders[2];
                u8 slot = 1;
                __rs_zero(riders[slot]);
            }
            """).ToSyntaxString();

        // Walker's four bytes are the larger payload; the views of its Motion over them are not stored.
        var main = cleared[cleared.IndexOf("void Main()", StringComparison.Ordinal)..];
        main.Split('\n').Select(line => line.Trim().TrimEnd(';')).Where(line => line.StartsWith("riders[slot]", StringComparison.Ordinal))
            .Should().Equal(
                "riders[slot].mount.__rs_union_payload_0=0", "riders[slot].mount.__rs_union_payload_1=0",
                "riders[slot].mount.__rs_union_payload_2=0", "riders[slot].mount.__rs_union_payload_3=0", "riders[slot].mount.__rs_union_tag=0");
    }

    [Theory]
    [InlineData("u8 n = __rs_zero(hud);", "'__rs_zero(hud)' clears storage, so it must be a statement of its own.", DiagnosticCodes.ZeroFormMisuse, "__rs_zero(hud)")]
    [InlineData("__rs_zero(pieces[Next()]);", "'__rs_zero(pieces[Next()])' reads the index 'Next()' at each store", DiagnosticCodes.ZeroIndexNotStable, "Next()")]
    [InlineData("__rs_zero(pieces[pieces[0].point.X]);", "'__rs_zero(pieces[pieces[0].point.X])' reads the index 'pieces[0].point.X' at each store", DiagnosticCodes.ZeroIndexNotStable, "pieces[0].point.X")]
    [InlineData("Hud panels[2]; __rs_zero(panels[0].marks);", "Field 'marks'", DiagnosticCodes.StructElementLayout, "marks")]
    [InlineData("u8 n = 3; u8 buffer[n]; __rs_zero(buffer);", "'buffer' is an array of length 'n', which is no integer constant, so it cannot be cleared to zero.", DiagnosticCodes.StorageCannotBeCleared, "__rs_zero(buffer)")]
    public void A_zero_form_whose_stores_would_not_clear_the_storage_once_is_reported(string statement, string message, string code, string located)
    {
        var source = Declarations +
            $$"""
            u8 Next() => 1;
            void Main()
            {
                Hud hud;
                Piece pieces[2];
                {{statement}}
            }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Of(parsed.Value), code, source, located);

        error.Message.Should().StartWith(message);
    }

    // A length is a constant by the bind's symbols (#4033): every leaf the evaluator reads, not the integer constants of
    // the top level alone.
    [Theory]
    [InlineData("-Base + Count * 2 + 1")]
    [InlineData("Kind.Four")]
    [InlineData("sizeof(Pair) + Limits.Two")]
    [InlineData("Lengths[1]")]
    public void An_array_length_named_by_constant_arithmetic_is_cleared_element_by_element(string length)
    {
        const string constants =
            """
            const u8 Base = 1;
            const u8 Count = Base + 1;
            enum Kind { Zero, Four = 4 }
            struct Pair { u8 a; u8 b; }
            static class Limits { const u8 Two = 2; }
            const u8 Lengths[] = [9, 4];

            """;
        var cleared = Prepare(constants + $$"""void Main() { u8 marks[{{length}}]; __rs_zero(marks); }""");
        var byHand = Prepare(constants + $$"""void Main() { u8 marks[{{length}}]; marks[0] = 0; marks[1] = 0; marks[2] = 0; marks[3] = 0; }""");

        cleared.ToSyntaxString().Should().Be(byHand.ToSyntaxString());
    }

    private static ProgramSyntax Prepare(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value).Program;
    }
}
