namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// Which word accessors finalization replaces with the field they return: those whose path the caller's arguments
/// fill in completely, or that a static field roots, which no local or parameter can name, so that no name of the
/// helper's body can be captured by a same-named local or parameter where the call is.
/// </summary>
public class TrivialAccessorSubstitutionTests
{
    private const string Declarations = """
                                        struct Box { i16 x; }
                                        struct Holder { Box items[3]; }
                                        u8 cursor = 1;
                                        pure i16 ItemX(Holder holder, u8 slot) => holder.items[slot].x;
                                        pure i16 FirstX(Holder holder) => holder.items[0].x;
                                        pure i16 CursorX(Holder holder) => holder.items[cursor].x;
                                        const bool UseFirst = true;
                                        pure i16 ChosenX(Holder holder) => UseFirst ? holder.items[0].x : holder.items[1].x;
                                        const bool Flags[] = [true, false];
                                        pure i16 FlaggedX(Holder holder) => Flags[0] ? holder.items[0].x : holder.items[1].x;
                                        i16 PlainX(Holder holder) { return holder.items[0].x; }
                                        static class Shared { static i16 word; static Box box; static inline i16 Word() { return Shared.word; } }
                                        pure i16 BoxX() => Shared.box.x;
                                        i16 ThroughWord() { return Shared.Word(); }
                                        [extension] inline i16 MarkedWord() { return Shared.word; }
                                        """;

    [Theory]
    [InlineData("ItemX(holder, 2)", "holder.items[2].x")]
    [InlineData("ItemX(holder, index)", "holder.items[index].x")]
    [InlineData("FirstX(holder)", "holder.items[0].x")]
    [InlineData("ChosenX(holder)", "holder.items[0].x")]
    [InlineData("FlaggedX(holder)", "holder.items[0].x")]
    // Reading a field has no effects whether or not the helper says pure.
    [InlineData("PlainX(holder)", "holder.items[0].x")]
    [InlineData("Shared.Word()", "Shared::word")]
    [InlineData("BoxX()", "Shared::box.x")]
    // An accessor whose value is another accessor's is that accessor's path.
    [InlineData("ThroughWord()", "Shared::word")]
    // An attribute, such as an SDK extension point's, does not change what the body reads.
    [InlineData("MarkedWord()", "Shared::word")]
    public void An_accessor_whose_path_its_arguments_fill_becomes_that_path(string call, string expected)
    {
        Written(Returned(call)).Should().Be(expected);
    }

    [Fact]
    public void An_accessor_that_indexes_with_a_name_of_its_own_body_stays_a_call()
    {
        Returned("CursorX(holder)").Should().BeOfType<FunctionCall>().Which.Name.Should().Be("CursorX");
    }

    // The expression Main assigns to `value` after finalization.
    private static ExpressionSyntax Returned(string call)
    {
        var program = Prepared.FinalizedUnprepared(Parse($$"""
            {{Declarations}}
            void Main() { Holder holder; u8 index = 1; u8 cursor = 2; i16 value = 0; value = {{call}}; }
            """)).Program;
        var main = program.Functions.Single(function => function.Name == "Main");
        return main.Block.Statements.OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Expression)
            .OfType<AssignmentSyntax>()
            .Single()
            .Right;
    }

    private static string Written(ExpressionSyntax expression) => expression switch
    {
        ConstantSyntax constant => Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture)!,
        IdentifierSyntax identifier => identifier.Identifier,
        MemberAccessSyntax member => $"{Written(member.Target)}.{member.Member}",
        IndexExpressionSyntax index => $"{index.BaseIdentifier}[{Written(index.Index)}]",
        _ => expression.GetType().Name,
    };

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
