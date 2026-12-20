using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A <c>string</c> is a compile-time constant with no storage (#2978): a literal, a <c>const string</c> or a
/// function's <c>string</c> parameter, which each call gives (#3050). Comparisons between strings fold; what would hold a string at run time is an
/// error at it that says what to write instead.
/// </summary>
public class StringConstantTests
{
    [Theory]
    [InlineData("const string L = \"triggers\"; void F() { bool r = L == \"triggers\"; }", "1")]
    [InlineData("const L = \"triggers\"; void F() { bool r = L != \"triggers\"; }", "0")]
    [InlineData("static class V { const string K = \"a\\\"b\"; } void F() { bool r = V.K == \"a\\\"b\"; }", "1")]
    [InlineData("void F() { const string L = \"x\"; bool r = \"y\" != L; }", "1")]
    [InlineData("const string L = \"a\"; void F() { u8 r = L == \"a\" ? 3 : 4; }", "3")]
    [InlineData("const string L = \"a\"; void F() { u8 r = (L == \"b\" ? \"a\" : \"c\") == \"c\" ? 5 : 6; }", "5")]
    public void Comparisons_between_string_constants_fold(string source, string expected)
    {
        var program = Compile(source);

        Assert.Equal(expected, LanguageFrontendTests.Folded(Read(program, "F")));
    }

    [Theory]
    [InlineData("void F() { string s = \"a\"; }", "string s = \"a\";", "local 's' would hold one at run time")]
    [InlineData("void F() { let s = \"a\"; }", "let s = \"a\";", "local 's' would hold one at run time")]
    [InlineData("static class V { static string s; } void F() { }", "static string s;", "field 'V.s' would hold one at run time")]
    [InlineData("struct S { string name; } void F() { S s; }", "string name;", "field 'S.name' would hold one at run time")]
    [InlineData("void F() { string names[2]; }", "string names[2];", "local 'names' would hold them at run time, and an array of strings has no form yet")]
    [InlineData("string Title = \"hello\"; void F() { }", "string Title = \"hello\";", "global 'Title' would hold one at run time. Declare it `const string` instead.")]
    [InlineData("const string Names[2] = [\"a\", \"b\"]; void F() { }", "const string Names[2] = [\"a\", \"b\"];", "const array 'Names' would hold them at run time")]
    [InlineData("union Label(u8, string); void F() { }", "union Label(u8, string);", "union 'Label' would hold one at run time in its case 'string'")]
    [InlineData("const u8 Size = sizeof(string); void F() { }", "sizeof(string)", "no string is stored")]
    [InlineData("void F(ref string layer) { }", "ref string layer", "parameter 'layer' of 'F' would refer to one at run time")]
    [InlineData("inline string F() => \"a\";", "inline string F() => \"a\";", "'F' would return one at run time")]
    [InlineData("void F(string layer) { layer = \"b\"; }", "layer = \"b\"", "'layer' is a constant and cannot be written")]
    [InlineData("static class S { static bool flag; } void Take(string layer) { } void F() { Take(S.flag ? \"a\" : \"b\"); }", "S.flag ? \"a\" : \"b\"", "this choice of strings is made at run time")]
    [InlineData("void Take(string layer) { } inline void F() { u8 n = 1; Take(n switch { 1 => \"a\", _ => \"b\" }); }", "n switch { 1 => \"a\", _ => \"b\" }", "this choice of strings is made at run time")]
    [InlineData("void Take(string layer) { } void F(u8 scene) { u8 n = scene; Take(n == 1 ? \"a\" : \"b\"); }", "n == 1 ? \"a\" : \"b\"", "this choice of strings is made at run time")]
    public void What_would_hold_a_string_at_run_time_is_refused_at_it(string source, string located, string message)
    {
        var error = DiagnosticAssert.Throws(() => Compile(source), DiagnosticCodes.StringUse, $"{source}\nvoid Main() {{ }}", located);

        Assert.StartsWith("Strings are compile-time only for now: ", error.Message);
        Assert.Contains(message, error.Message);
    }

    // A choice of strings whose condition is a constant, of any form, is the string it selects; one over a function's
    // own parameter, inline or not, is decided where each call is expanded, as is a string parameter (#3050).
    [Theory]
    [InlineData("void F() { Take(Kind.A == Kind.B ? \"a\" : \"b\"); }")]
    [InlineData("void F() { Take(sizeof(Pair) == 2 ? \"a\" : \"b\"); }")]
    [InlineData("void F() { Take(countof(Cells) == 3 ? \"a\" : \"b\"); }")]
    [InlineData("void F() { Take(Cells[1] == 2 ? \"a\" : \"b\"); }")]
    [InlineData("void F() { Take(Settings.Level == 2 ? \"a\" : \"b\"); }")]
    [InlineData("void F() { Take(Kind.B switch { Kind.A => \"a\", _ => \"b\" }); }")]
    [InlineData("inline void F(u8 scene) { Take(scene == 1 ? \"a\" : \"b\"); }")]
    [InlineData("void F(u8 scene) { Take(scene == 1 ? \"a\" : \"b\"); }")]
    [InlineData("void F(string layer) { Take(layer); }")]
    public void A_choice_of_strings_decided_at_compile_time_is_accepted(string source)
    {
        Compile($$"""
            enum Kind { A, B }
            struct Pair { u8 x; u8 y; }
            const u8 Cells[] = [1, 2, 3];
            static class Settings { const u8 Level = 2; }
            void Take(string layer) { }
            {{source}}
            """);
    }

    // A string is no number: the integer parameters that took one take a number, and a string parameter takes a string.
    [Theory]
    [InlineData("inline void Take(i16 layer) { } void F() { Take(\"triggers\"); }", "\"triggers\"", DiagnosticCodes.CallArgumentMismatch, "parameter 'layer' of type 'i16' does not take an argument of type 'string'")]
    [InlineData("inline void Take(string layer) { } void F() { Take(3); }", "3", DiagnosticCodes.CallArgumentMismatch, "parameter 'layer' of type 'string' does not take an argument of type 'u8'")]
    [InlineData("void F() { u8 x = \"a\"; }", "\"a\"", DiagnosticCodes.StringUse, "Cannot store '\"a\"', a string, in")]
    [InlineData("const string L = 3; void F() { }", "3", DiagnosticCodes.StringUse, "only a string is a string")]
    [InlineData("void F() { bool b = \"a\" == 1; }", "\"a\" == 1", DiagnosticCodes.StringUse, "applies '==' to a string and a value that is not one")]
    [InlineData("const B = \"a\" == 1; void F() { }", "\"a\" == 1", DiagnosticCodes.StringUse, "applies '==' to a string and a value that is not one")]
    [InlineData("void F() { u8 b = \"a\" + \"b\"; }", "\"a\" + \"b\"", DiagnosticCodes.StringUse, "applies '+' to a string and another")]
    [InlineData("void F() { bool b = !\"a\"; }", "!\"a\"", DiagnosticCodes.StringUse, "applies '!' to a string")]
    [InlineData("void F() { u8 b = (u8)\"a\"; }", "(u8)\"a\"", DiagnosticCodes.StringUse, "casts from a string")]
    public void A_string_and_a_number_do_not_convert(string source, string located, string code, string message)
    {
        var error = DiagnosticAssert.Throws(() => Compile(source), code, $"{source}\nvoid Main() {{ }}", located);

        Assert.Contains(message, error.Message);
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
