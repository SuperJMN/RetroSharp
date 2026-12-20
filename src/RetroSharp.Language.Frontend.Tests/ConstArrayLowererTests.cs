using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A const array holds byte-sized constants in ROM: what cannot hold or be written there is a language
/// error that says why and what to write instead, the same on every target.
/// </summary>
public class ConstArrayLowererTests
{
    public static TheoryData<string, string, string, string> Rejected => new()
    {
        { "Steps[i] = 1;", "Cannot write to const array 'Steps': its elements are constants placed in ROM. To change them, declare an ordinary array ('u8 Steps[] = [...];') instead.", DiagnosticCodes.ConstArrayWrite, "Steps[i] = 1" },
        { "Board.Kinds[0] += 1;", "Cannot write to const array 'Board.Kinds': its elements are constants placed in ROM. To change them, declare an ordinary array ('Kind Kinds[] = [...];') outside class 'Board' instead.", DiagnosticCodes.ConstArrayWrite, "Board.Kinds[0] += 1" },
        { "Steps[i]++;", "Cannot write to const array 'Steps': its elements are constants placed in ROM. To change them, declare an ordinary array ('u8 Steps[] = [...];') instead.", DiagnosticCodes.ConstArrayWrite, "Steps[i]++" },
        { "const u8 Seeds[] = [i, 2]; u8 r = Seeds[i];", "Const array 'Seeds' has element 'i', which is not a constant.", DiagnosticCodes.ConstArrayDeclaration, "i" },
        { "u8 r = Steps[Steps[i] + 1];", "Const array 'Steps' is read inside its own index, which the compiler cannot lower yet: store the inner element in a local first, as in 'u8 k = Steps[i];', and index with 'k'.", DiagnosticCodes.ConstArrayReadInOwnIndex, "Steps[i]" },
        { "const u16 Wide[] = [1, 2]; u8 r = Wide[i];", "Const array 'Wide' has 'u16' elements, but a const array holds byte-sized elements for now: u8, i8, bool or an enum whose values fit 0..255. Declare an ordinary array instead.", DiagnosticCodes.ConstArrayDeclaration, "const u16 Wide[] = [1, 2];" },
        { "const Far Path[] = [Far.Away]; Far r = Path[i];", "Const array 'Path' has 'Far' elements, but a const array holds byte-sized elements for now: u8, i8, bool or an enum whose values fit 0..255. Declare an ordinary array instead.", DiagnosticCodes.ConstArrayDeclaration, "const Far Path[] = [Far.Away];" },
        { "const u8 Big[257] = [1]; u8 r = Big[i];", "Const array 'Big' has 257 elements, but a const array holds at most 256 for now: split it into const arrays of up to 256 elements each.", DiagnosticCodes.ConstArrayDeclaration, "const u8 Big[257] = [1];" },
        { "const u8 Short[1] = [1, 2]; u8 r = Short[i];", "Const array 'Short' declares 1 element, but its initializer lists 2: raise the length, or leave the brackets empty to take the initializer's count.", DiagnosticCodes.ConstArrayDeclaration, "const u8 Short[1] = [1, 2];" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void What_a_const_array_cannot_hold_or_take_is_rejected(string statement, string diagnostic, string code, string located)
    {
        var source = Source(statement);

        var error = DiagnosticAssert.Throws(() => Finalize(source), code, source, located);

        Assert.Equal(diagnostic, error.Message);
    }

    [Fact]
    public void A_const_array_read_that_is_a_condition_selects_the_arm()
    {
        var finalization = Finalize(Source("const bool Flags[] = [true, false]; u8 r = Flags[0] ? i : 7;"));

        Assert.Equal("i", Assert.IsType<IdentifierSyntax>(Read(finalization)).Identifier);
        Assert.Empty(finalization.ConstArrayTables);
    }

    [Fact]
    public void A_const_array_only_code_the_program_never_runs_reads_takes_no_table()
    {
        var finalization = Finalize("""
            const u8 Steps[] = [1, 2, 4, 8];
            const u8 Spare[] = [3, 5, 7];
            u8 Unused(u8 i) => Spare[i];
            void Main()
            {
                u8 i = 1;
                u8 r = Steps[i];
            }
            """);

        Assert.Equal(["__rs_const_Steps"], finalization.ConstArrayTables.Keys);
        Assert.DoesNotContain(finalization.Program.Functions, function => function.Name == "__rs_const_Spare");
    }

    // The value Main declares `r` with after finalization.
    private static ExpressionSyntax Read(TargetProgramFinalization finalization) =>
        finalization.Program.Functions.Single(function => function.Name == "Main").Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "r").Initialization.Value;

    private static string Source(string statement) => $$"""
            enum Kind { Empty, Wall }
            enum Far { Near, Away = 300 }
            const u8 Steps[] = [1, 2, 4, 8];
            static class Board { const Kind Kinds[] = [Kind.Wall, Kind.Empty]; }
            inline u8 Total(u8 values) => values;
            u8 Five() => 5;
            void Main()
            {
                u8 i = 1;
                {{statement}}
            }
            """;

    private static TargetProgramFinalization Finalize(string source)
    {
        var result = new RetroSharpParser().Parse(source);
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        return Prepared.FinalizedUnprepared(result.Value);
    }
}
