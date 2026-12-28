using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A constant zero divisor, a negative constant shift count and arithmetic or a comparison with a constant that fits
/// no integer type are language errors. The frontend reports them
/// before any target lowers the program, so gb, nes and sms give the same diagnostic.
/// </summary>
public class ConstantOperandValidatorTests
{
    // Each message quotes the operation as the source spells it, for the reader; the span places it.
    public static TheoryData<string, string> Rejected => new()
    {
        { "u8 r = a / 0;", "'a / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = a % 0;", "'a % 0' divides by the constant zero in function 'Main'." },
        { "u8 r = a / Nothing;", "'a / Nothing' divides by the constant zero in function 'Main'." },
        { "u8 r = a / Level.Nothing;", "'a / Level.Nothing' divides by the constant zero in function 'Main'." },
        { "const u8 Local = 0; u8 r = a % Local;", "'a % Local' divides by the constant zero in function 'Main'." },
        { "u8 r = a / (Two - 2);", "'a / (Two - 2)' divides by the constant zero in function 'Main'." },
        { "u8 r = a % (u8)0;", "'a % (u8)0' divides by the constant zero in function 'Main'." },
        { "bool c = a > 1; u8 r = (c ? 3 : a) / 0;", "'(c ? 3 : a) / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = a / false;", "'a / false' divides by the constant zero in function 'Main'." },
        { "a /= 0;", "'a /= 0' divides by the constant zero in function 'Main'." },
        { "u8 arr[2]; arr[Pick()] /= 0;", "'arr[Pick()] /= 0' divides by the constant zero in function 'Main'." },
        { "u8 r = a / Less(3, 3);", "'a / Less(3, 3)' divides by the constant zero in function 'Main'." },
        { "a >>= -1;", "'a >>= -1' shifts by the negative constant -1 in function 'Main'." },
        { "u8 r = a / Off;", "'a / Off' divides by the constant zero in function 'Main'." },
        { "u8 r = 6 / 0;", "'6 / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = (a + 1) / 0;", "'(a + 1) / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = a << -1;", "'a << -1' shifts by the negative constant -1 in function 'Main'." },
        { "u8 r = 1 << -3;", "'1 << -3' shifts by the negative constant -3 in function 'Main'." },
        { "if (false) { a = a / 0; }", "'a / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = true ? 1 : 6 / 0;", "'6 / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = true ? a : a / 0;", "'a / 0' divides by the constant zero in function 'Main'." },
        { "u8 r = (true ? 1 : 6 / 0) + 3;", "'6 / 0' divides by the constant zero in function 'Main'." },
        { "const u8 Local = true ? 1 : 6 / 0;", "'6 / 0' divides by the constant zero in constant 'Local'." },
    };

    // The constant that fits no integer type is the node the error is placed on; the message quotes the operation around it.
    public static TheoryData<string, string, string> OutOfRange => new()
    {
        { "u16 w = 5; u16 r = w / 65536;", "'w / 65536' in function 'Main' uses the constant 65536, which fits no integer type (allowed -32768..65535); use a constant in that range.", "65536" },
        { "if (a - 70000 < 0) { }", "'a - 70000' in function 'Main' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.", "70000" },
        { "if (a == 65538) { }", "'a == 65538' in function 'Main' uses the constant 65538, which fits no integer type (allowed -32768..65535); use a constant in that range.", "65538" },
        { "u16 w = 5000; if (w < 70000) { }", "'w < 70000' in function 'Main' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.", "70000" },
        { "if (a > -40000) { }", "'a > -40000' in function 'Main' uses the constant -40000, which fits no integer type (allowed -32768..65535); use a constant in that range.", "-40000" },
        { "u16 w = 5; if (70000 >= w) { }", "'70000 >= w' in function 'Main' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.", "70000" },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_constant_that_fits_no_integer_type_is_rejected_at_the_constant(string statement, string diagnostic, string constant)
    {
        var source = InMain(statement);

        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOutOfRange, source, constant);

        Assert.Equal(diagnostic, error.Message);
    }

    // Const arrays are lowered and constant ?: arms selected after the first check of the constant operands, so a divisor
    // that an element read or the arm a const array read selects makes zero is caught by the second, at the division.
    [Theory]
    [InlineData("const bool Zeros[] = [false]; u8 r = a / Zeros[0];", "a / Zeros[0]")]
    [InlineData("const bool Flags[] = [true, false]; u8 x = 3; u8 r = a / (Flags[0] ? 0 : x);", "a / (Flags[0] ? 0 : x)")]
    public void A_divisor_that_a_const_array_read_makes_zero_is_rejected(string statement, string division)
    {
        var source = InMain(statement);

        DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOperandOutOfRules, source, division);
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Constant_operands_that_cannot_work_are_rejected(string statement, string diagnostic)
    {
        var source = InMain(statement);

        // The message quotes the operation as written, which is the text the error is placed on.
        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOperandOutOfRules, source, diagnostic.Split('\'')[1]);

        Assert.Equal(diagnostic, error.Message);
    }

    [Fact]
    public void Every_rejected_operand_is_reported()
    {
        const string source = """
            void Main() { u8 a = 5; u8 r = a / 0; }
            void Other() { u8 b = 5; u8 r = b << -1; }
            """;
        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOperandOutOfRules, source, "a / 0");

        Assert.Equal(
            ["a / 0", "b << -1"],
            error.Diagnostics.Select(diagnostic => source.Substring(diagnostic.Location.Start, diagnostic.Location.Length)));
        Assert.Equal(
            "'a / 0' divides by the constant zero in function 'Main'." + Environment.NewLine +
            "'b << -1' shifts by the negative constant -1 in function 'Other'.",
            error.Message);
    }

    [Theory]
    [InlineData("const u8 Bit = 1 << -1;", "'1 << -1' shifts by the negative constant -1 in constant 'Bit'.")]
    [InlineData("const u8 None = 0; const u8 Bad = 4 / None;", "'4 / None' divides by the constant zero in constant 'Bad'.")]
    [InlineData("const u8 Bad = true ? 1 : 4 / 0;", "'4 / 0' divides by the constant zero in constant 'Bad'.")]
    [InlineData("enum E { A = true ? 1 : 4 / 0 }", "'4 / 0' divides by the constant zero in constant 'E.A'.")]
    [InlineData("const u8 Z = 0; const u8 A = true ? 1 : 4 / Z;", "'4 / Z' divides by the constant zero in constant 'A'.")]
    public void A_constant_declaration_reads_the_same_diagnostic(string declarations, string diagnostic)
    {
        var source = $$"""
            {{declarations}}
            void Main() { u8 r = 1; }
            """;

        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOperandOutOfRules, source, diagnostic.Split('\'')[1]);

        Assert.Equal(diagnostic, error.Message);
    }

    [Theory]
    [InlineData("u8 b = 0; u8 r = a / b;")]
    [InlineData("u8 r = a / Two;")]
    [InlineData("u8 r = a % 1;")]
    [InlineData("u8 r = a << 0;")]
    [InlineData("u8 r = a >> 9;")]
    [InlineData("i8 n = -1; u8 r = a << n;")]
    [InlineData("u8 r = a - 0;")]
    [InlineData("u16 w = 5; i16 n = 5; if (a < 255 && w < 65535 && n > -32768 && 65535 >= w) { }")]
    [InlineData("i16 r = (i16)65535 * (i16)65535;")]
    public void Runtime_and_valid_constant_operands_are_accepted(string statement)
    {
        Finalize(InMain(statement));
    }

    // Arithmetic made only of untyped constants that overflows is the program's error, as C#'s CS0220, not a value left
    // to wrap at run time: it is placed at the operation that overflows, once, and names the constant, function or
    // declaration it is in; a let names itself, as its rule for a constant that fits no integer type does. Arithmetic over
    // a typed constant computes as over a variable of its type, which wraps (#2885).
    [Theory]
    [InlineData("const u16 A = 50000 * 50000; void Main() { }", "50000 * 50000", "in constant 'A'")]
    [InlineData("void Main() { u16 g = 1; g = g + 50000 * 50000; }", "50000 * 50000", "in function 'Main'")]
    [InlineData("void Main() { u16 g = 1; g += 50000 * 50000; }", "50000 * 50000", "in function 'Main'")]
    [InlineData("void Main() { u16 g = 1; g = g + 50000 * 50000 * 2; }", "50000 * 50000", "in function 'Main'")]
    [InlineData("void Main() { u16 g = 1; if (false) { g = g + 50000 * 50000; } }", "50000 * 50000", "in function 'Main'")]
    [InlineData("u16 x = 50000 * 50000; void Main() { }", "50000 * 50000", "in declaration 'x'")]
    [InlineData("void Main() { let g = 50000 * 50000; }", "50000 * 50000", "let 'g'")]
    [InlineData("void Main() { u16 r = true ? 1 : 50000 * 50000; }", "50000 * 50000", "in function 'Main'")]
    [InlineData("void Main() { u16 r = 0; r = r + (true ? 1 : 50000 * 50000); }", "50000 * 50000", "in function 'Main'")]
    [InlineData("const u16 A = true ? 1 : 50000 * 50000; void Main() { }", "50000 * 50000", "in constant 'A'")]
    [InlineData("enum E { A = true ? 1 : 50000 * 50000 } void Main() { }", "50000 * 50000", "in constant 'E.A'")]
    [InlineData("struct S { u8 a[50000 * 50000]; } void Main() { S s; }", "50000 * 50000", "in constant 'S.a array length'")]
    [InlineData("const u16 A = 256 << 24; void Main() { }", "256 << 24", "in constant 'A'")]
    public void Constant_arithmetic_that_overflows_is_rejected(string source, string located, string owner)
    {
        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOutOfRange, source, located);

        Assert.Single(error.Diagnostics);
        Assert.Contains($" {owner} ", error.Message);
    }

    // Arithmetic over a typed constant computes in its type, as over a variable of that type, so it wraps wherever it
    // stands: in a store, an assignment, a selection or over a helper's value (#2885); and so does a constant arm a
    // constant condition selects of a typed selection, which is a value of the selection's type (#3446).
    [Theory]
    [InlineData("const bool Flags[] = [true, false]; void Main() { u16 x = 3; u16 r = (Flags[0] ? 50000 : x) * 50000; }")]
    [InlineData("const u16 Big = 50000; const u16 A = true ? 1 : Big * Big; void Main() { }")]
    [InlineData("void Main() { u16 g = (u16)50000 * (u16)50000; }")]
    [InlineData("void Main() { u16 g = 1; g = g + (u16)50000 * (u16)50000; }")]
    [InlineData("void Main() { u16 g = (u16)1 << 31; }")]
    [InlineData("inline pure u16 Big() => 50000; void Main() { u16 g = Big() * Big(); }")]
    public void Constant_arithmetic_over_a_typed_constant_wraps_as_over_a_variable(string source) => Finalize(source);

    // A rule only this validator applies to a constant's initializer names the constant too.
    [Theory]
    [InlineData("const u16 A = 70000 - 10000; void Main() { }", "'70000 - 10000' in constant 'A' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.")]
    [InlineData("enum E { A = 70000 - 69999 } void Main() { }", "'70000 - 69999' in constant 'E.A' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.")]
    public void A_constant_declaration_is_named_in_its_out_of_range_operand(string source, string diagnostic)
    {
        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOutOfRange, source, "70000");

        Assert.Equal(diagnostic, error.Message);
    }

    // An error of a helper's body is the body's: it is reported once, at the body as written and in its function, and not
    // again in each copy an expansion makes, whose locals carry coined names and whose parameters are the caller's (#3145).
    [Theory]
    [InlineData(
        "static class Engine { static u8 Div(ref State s) { const u8 z = 0; return 4 / z; } } " +
        "void Main() { State state; u8 seen = Engine.Div(ref state); u8 again = Engine.Div(ref state); }",
        "'4 / z' divides by the constant zero in function 'Engine.Div'.")]
    [InlineData(
        "static class Engine { static inline u8 Shift(ref State s) { const i8 n = -1; return s.v << n; } } " +
        "void Main() { State state; u8 seen = Engine.Shift(ref state); }",
        "'s.v << n' shifts by the negative constant -1 in function 'Engine.Shift'.")]
    [InlineData(
        "static class Engine { static u8 Div<T>(ref T s) { const u8 z = 0; return 4 / z; } } " +
        "void Main() { State state; Mark mark; u8 seen = Engine.Div(ref state); u8 other = Engine.Div(ref mark); }",
        "'4 / z' divides by the constant zero in function 'Engine.Div'.")]
    [InlineData(
        "union Mode(State, Mark); static class Engine { static u8 Div(ref State s) { const u8 z = 0; return 4 / z; } } " +
        "void Main() { State state; u8 seen = Engine.Div(ref state); }",
        "'4 / z' divides by the constant zero in function 'Engine.Div'.")]
    public void An_error_of_a_helper_body_is_reported_once_at_the_body(string program, string diagnostic)
    {
        var source = "struct State { u8 v; } struct Mark { u8 v; } " + program;

        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(parsed.Value), DiagnosticCodes.ConstantOperandOutOfRules, source, diagnostic.Split('\'')[1]);

        Assert.Equal(diagnostic, Assert.Single(error.Diagnostics).Message);
    }

    // An argument the compiler stores first, to keep source order, is quoted as written, not as the local that holds it
    // (#3148): in the body that reports the error and in a copy whose error is the caller's.
    [Theory]
    [InlineData(
        "static class Engine { static u8 Div(ref State s) { const u8 z = 0; return Sum(Bump(ref s), (Bump(ref s) + 1) / z); } } " +
        "void Main() { State state; u8 seen = Engine.Div(ref state); }",
        "'(Bump(ref s) + 1) / z' divides by the constant zero in function 'Engine.Div'.")]
    [InlineData(
        "void Main() { State state; const i8 n = -1; u8 seen = Sum(Bump(ref state), Bump(ref state) << n); }",
        "'Bump(ref state) << n' shifts by the negative constant -1 in function 'Main'.")]
    [InlineData(
        "void Main() { State state; u8 seen = Sum(Bump(ref state), Bump(ref state) == 70000 ? 1 : 0); }",
        "'Bump(ref state) == 70000' in function 'Main' uses the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 At(u8 a, u8 i) => ref cells[a / i]; } " +
        "void Main() { State state; u8 seen = Sum(Bump(ref state), Engine.At(Bump(ref state), 0)); }",
        "'Bump(ref state) / 0' divides by the constant zero in function 'Main'.")]
    public void An_argument_stored_first_is_quoted_as_written(string program, string diagnostic)
    {
        var source = "struct State { u8 v; } u8 Bump(ref State s) { s.v += 1; return s.v; } u8 Sum(u8 a, u8 b) { return a + b; } " + program;

        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepared.Finalized(parsed.Value));

        Assert.Equal(diagnostic, Assert.Single(error.Diagnostics).Message);
    }

    // A body that lowering copies or removes is judged once, where it is written (#3147): an interface's body, which
    // each class that takes it copies, and a ref method's, which each call writes as the storage it names, whether
    // anything calls it or not. A ref method's storage that its own call of another makes constant is its error, which a
    // call of it copies.
    [Theory]
    [InlineData(
        "interface IDiv { u8 Div() { const u8 z = 0; return 4 / z; } } struct A : IDiv { u8 v; } struct B : IDiv { u8 v; } " +
        "void Main() { A a; B b; u8 x = a.Div(); u8 y = b.Div(); }",
        "4 / z",
        "'4 / z' divides by the constant zero in function 'IDiv.Div'.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 At(u8 i) => ref cells[i / 0]; } " +
        "void Main() { u8 seen = Engine.At(1); Engine.At(2) = 3; }",
        "i / 0",
        "'i / 0' divides by the constant zero in function 'Engine.At'.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 At(u8 i) => ref cells[i / 0]; } " +
        "void Main() { u8 seen = 1; }",
        "i / 0",
        "'i / 0' divides by the constant zero in function 'Engine.At'.")]
    [InlineData(
        "static class Store { static u8 cells[4]; } interface IHas { u8 Id(); ref u8 Cell(u8 i) => ref Store.cells[i / 0]; } " +
        "struct A : IHas { u8 v; u8 Id() => 1; } struct B : IHas { u8 v; u8 Id() => 2; } void Main() { A a; B b; u8 x = a.Cell(1); }",
        "i / 0",
        "'i / 0' divides by the constant zero in function 'IHas.Cell'.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 At(u8 i) => ref cells[4 / i]; static ref u8 Zero() => ref Engine.At(0); } " +
        "void Main() { u8 seen = Engine.Zero(); }",
        "Engine.At(0)",
        "'4 / 0' divides by the constant zero in function 'Engine.Zero'.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 Two() => ref Engine.Zero(); static ref u8 Zero() => ref Engine.At(0); static ref u8 At(u8 i) => ref cells[4 / i]; } " +
        "void Main() { u8 seen = Engine.Two(); }",
        "Engine.At(0)",
        "'4 / 0' divides by the constant zero in function 'Engine.Zero'.")]
    [InlineData(
        "static class Engine { static u8 cells[4]; static ref u8 At(u8 i) => ref cells[i / 0]; static ref u8 One() => ref Engine.At(1); } " +
        "void Main() { u8 seen = Engine.One(); }",
        "i / 0",
        "'i / 0' divides by the constant zero in function 'Engine.At'.")]
    public void An_error_of_a_body_lowering_copies_or_removes_is_reported_once_where_it_is_written(string source, string located, string diagnostic)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(parsed.Value), DiagnosticCodes.ConstantOperandOutOfRules, source, located);

        Assert.Equal(diagnostic, Assert.Single(error.Diagnostics).Message);
    }

    // An error only the copy has comes from the call, so it is the caller's.
    [Fact]
    public void An_error_a_call_makes_in_a_copy_is_reported_in_the_caller()
    {
        const string source = "static class Engine { static u8 cells[4]; static ref u8 At(u8 i) => ref cells[4 / i]; } " +
            "void Main() { u8 seen = Engine.At(0); u8 fine = Engine.At(2); }";
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepared.Finalized(parsed.Value));

        Assert.Equal("'4 / 0' divides by the constant zero in function 'Main'.", Assert.Single(error.Diagnostics).Message);
    }

    // A constant argument is a value of the parameter, so a `?:` it decides gives a target only the arm it selects.
    [Fact]
    public void A_helper_parameter_is_a_runtime_operand()
    {
        var program = Finalize("""
            inline u8 Divide(u8 value, u8 divisor) => value / divisor;
            inline u8 SafeDivide(u8 value, u8 divisor) => divisor == 0 ? 0 : value / divisor;
            void Main() { u8 a = 5; u8 r = Divide(a, 0); }
            """);

        var expansion = LanguageFrontend.ExpandValueHelper(
            program.Functions.Single(function => function.Name == "SafeDivide"),
            new FunctionCall("SafeDivide", [new IdentifierSyntax("a"), new ConstantSyntax("0")]),
            LanguageFrontend.FunctionsByName(program));

        Assert.Equal(0, LanguageFrontend.ConstantValue(expansion));
    }

    private static string InMain(string statement) => $$"""
        const u8 Nothing = 0;
        const u8 Two = 2;
        const bool Off = false;
        static class Level { const u8 Nothing = 0; }
        u8 Pick() { return 1; }
        inline pure u8 Less(u8 value, u8 less) => value - less;
        void Main()
        {
            u8 a = 5;
            {{statement}}
        }
        """;

    private static ProgramSyntax Finalize(string source)
    {
        var result = new RetroSharpParser().Parse(source);
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        return Prepared.FinalizedUnprepared(result.Value).Program;
    }
}
