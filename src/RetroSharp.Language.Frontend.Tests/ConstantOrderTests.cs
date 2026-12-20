using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The program's constants, const arrays and enum members fold each after what it names, whichever kind it is and
/// wherever it is declared, and names that name each other are an error.
/// </summary>
public class ConstantOrderTests
{
    public static TheoryData<string, string> Folded => new()
    {
        // A top-level and a static class constant that name an enum member, declared after it and before it.
        { "enum Level { Low = 200, High } const Named = Level.Low; void F() { u8 r = Named; }", "200" },
        { "enum Level { Low = 200, High } static class Limits { const Named = Level.Low; } void F() { u8 r = Limits.Named; }", "200" },
        { "const Named = Level.High; enum Level { Low = 200, High } void F() { u8 r = Named; }", "201" },

        // An enum member that names a constant, declared before it and after it.
        { "const K = 3; enum E { A = K } void F() { u8 r = E.A; }", "3" },
        { "enum E { A = K } const K = 3; void F() { u8 r = E.A; }", "3" },

        // An enum member that names a member of a later enum, through a constant and directly.
        { "enum A { X = K } const K = B.Y + 1; enum B { Y = 4 } void F() { u8 r = A.X; }", "5" },
        { "enum A { X = B.Y } enum B { Y = 4 } void F() { u8 r = A.X; }", "4" },

        // A constant that names a member which names an earlier member of its own enum.
        { "const K = E.B; enum E { A = 1, B = E.A + 1 } void F() { u8 r = K; }", "2" },

        // A const array element that names an enum member, read by a constant.
        { "const K = T[1]; const u8 T[] = [1, E.A]; enum E { A = 7 } void F() { u8 r = K; }", "7" },

        // A const array and an enum or a constant that read each other at different elements, which no value reads
        // through itself.
        { "enum E { A = T[0] } const u8 T[] = [3, E.A]; void F() { u8 r = T[1]; }", "3" },
        { "enum E { A = T[0] } const u8 T[] = [3, E.A]; void F() { const L = T[1]; u8 r = L; }", "3" },
        { "const K = T[0]; const u8 T[] = [1, E.A]; enum E { A = K } void F() { u8 r = K + T[1]; }", "2" },

        // The same, at an index a constant or an enum member names.
        { "enum E { A = T[K] } const K = 0; const u8 T[] = [3, E.A]; void F() { const L = T[1]; u8 r = L; }", "3" },
        { "enum Idx { Zero, One } enum E { A = T[Idx.Zero] } const u8 T[] = [3, E.A]; void F() { const L = T[Idx.One]; u8 r = L; }", "3" },

        // A constant that reads an element at an index a later enum member names.
        { "const L = T[E.B]; const u8 T[] = [1, 5]; enum E { A, B } void F() { u8 r = L; }", "5" },

        // An enum member that names a later constant sizes a struct's array, before types are sized.
        { "struct S { u8 a[E.A]; } enum E { A = K } const K = 3; void F() { u8 r = sizeof(S); }", "3" },

        // An enum stored in a word by a value it reads through a constant that names a member of another one.
        { "enum A { X = 300 } const K = A.X; enum B { Y = K } void F() { u16 r = B.Y; }", "300" },
    };

    [Theory]
    [MemberData(nameof(Folded))]
    public void A_constant_folds_after_what_it_names_whichever_kind_it_is(string source, string expected)
    {
        var program = Compile(source);

        Assert.Equal(expected, LanguageFrontendTests.Folded(Read(program, "F")));
    }

    // The first of them, constants before enums, is reported, where it names the other.
    [Theory]
    [InlineData("const K = E.A; enum E { A = K } void F() { u8 r = K; }", "E.A", "Constant 'K' ")]
    [InlineData("enum E { A = K } const K = E.A; void F() { u8 r = K; }", "E.A", "Constant 'K' ")]
    [InlineData("enum A { X = B.Y } enum B { Y = A.X } void F() { u8 r = A.X; }", "B.Y", "Constant 'A.X' ")]
    public void Names_that_name_each_other_are_an_error(string source, string located, string message)
    {
        var error = DiagnosticAssert.Throws(() => Compile(source), DiagnosticCodes.ConstantNotLiteral, $"{source}\nvoid Main() {{ }}", located);

        Assert.StartsWith(message, error.Message);
    }

    private static ExpressionSyntax Read(ProgramSyntax program, string function) =>
        program.Functions.Single(f => f.Name == function).Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "r").Initialization.Value;

    private static ProgramSyntax Compile(string source)
    {
        var result = new RetroSharpParser().Parse($"{source}\nvoid Main() {{ }}");
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        return Prepared.Finalized(result.Value).Program;
    }
}
