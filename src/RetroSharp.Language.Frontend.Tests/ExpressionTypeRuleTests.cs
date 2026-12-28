using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// One rule gives an expression its type: the type a <c>let</c> takes and the type the bool and enum checks read are
/// the same for every form a value is named by.
/// </summary>
public sealed class ExpressionTypeRuleTests
{
    // Declarations before Main, statements in Main, a bool of the form, a number of the form and the number's type.
    public static TheoryData<string, string, string, string, string> Forms => new()
    {
        { "", "bool f = true; u8 n = 1;", "f", "n", "u8" },
        { "struct S { bool f; i16 n; } ", "S s; s.f = true; s.n = 1;", "s.f", "s.n", "i16" },
        { "", "bool fs[2]; u16 ns[2];", "fs[1]", "ns[1]", "u16" },
        { "", "bool fs[2]; i16 ns[2]; ref bool f = ref fs[1]; ref i16 n = ref ns[1];", "f", "n", "i16" },
        { "type Flag = bool; type Count = u16; ", "Flag f = true; Count n = 1;", "f", "n", "u16" },
        { "", "let f = 1 > 0; let n = (i8)1;", "f", "n", "i8" },
        { "const F = true; const N = 40000; ", "", "F", "N", "u16" },
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public void A_let_takes_the_type_of_the_value_it_names_and_only_a_bool_of_it_is_a_bool(string declarations, string statements, string flag, string number, string numberType)
    {
        var source = $"{declarations}void Main() {{ {statements} let v = {flag}; bool b = v; let w = {number}; }}";
        var stored = source.Replace("let w = " + number + ";", "let w = " + number + "; bool c = w;");

        var program = Prepare(source);

        LetType(program, "v").Should().Be("bool");
        LetType(program, "w").Should().Be(numberType);
        DiagnosticAssert.Throws(() => Prepare(stored), DiagnosticCodes.BoolConversion, stored, "w")
            .Message.Should().Contain("Cannot store an integer in bool 'c'");
    }

    [Fact]
    public void A_selection_of_one_enum_is_that_enum_to_a_let_and_to_the_enum_check()
    {
        const string source = "enum E { X, Y } enum F { P } void Main() { u8 n = 1; let e = n != 0 ? E.X : E.Y; let k = (E)n; F f = e; }";

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Diagnostics.Select(diagnostic => diagnostic.Code).Should().Equal(DiagnosticCodes.EnumConversion);
        error.Message.Should().Contain("a value of enum E, in enum F 'f'");
        LetType(Prepare(source.Replace("F f = e;", "E f = e;")), "e").Should().Be("E");
        LetType(Prepare(source.Replace("F f = e;", "E f = e;")), "k").Should().Be("E");
    }

    [Fact]
    public void A_let_error_and_a_bool_error_are_reported_together_each_at_its_node()
    {
        const string source = "void Main() { i16 i = 1; u16 u = 2; u8 x = 3; let m = i + u; bool b = x; }";

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Diagnostics
            .Select(diagnostic => (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length)))
            .Should().BeEquivalentTo([(DiagnosticCodes.MixedWordValues, "i + u"), (DiagnosticCodes.BoolConversion, "x")]);
    }

    [Fact]
    public void An_initializer_of_another_struct_is_reported_as_that_and_not_as_its_fields()
    {
        const string source = "struct P { u8 on; } struct Q { bool on; } void Main() { u8 x = 1; Q q; q = P { on: x }; }";

        DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, "{ on: x }");
    }

    [Fact]
    public void A_call_has_the_aggregate_type_it_returns()
    {
        const string source = "struct A { u8 x; } inline A Pass(A value) => value; void Main() { A a; let p = Pass(a); }";

        LetType(Prepare(source), "p").Should().Be("A");
    }

    // Declarations before Main, statements in Main, a constant an i8 is masked by, by each form that names it, and the
    // type of the mask: a byte when the constant is a byte integer, and not when it is a bool.
    public static TheoryData<string, string, string, string> Masks => new()
    {
        { "const K = 15; ", "", "K", "u8" },
        { "", "const K = 15; ", "K", "u8" },
        { "static class Rules { const u8 Mask = 15; } ", "", "Rules.Mask", "u8" },
        { "const K = (u8)0x0F; ", "", "K", "u8" },
        { "const A = 7; const K = A | 8; ", "", "K", "u8" },
        { "const K = 3 > 2; ", "", "K", "i8" },
        { "const bool K = true; ", "", "K", "i8" },
        { "const K = 1 > 0 ? true : false; ", "", "K", "i8" },
        { "const K = 6; ", "", "(K | 1)", "u8" },
        { "", "", "(u8)-1", "u8" },
        { "enum E { A, B = 15 } const K = E.B; ", "", "K", "u8" },
        { "enum E { A, B = 15 } ", "", "E.B", "u8" },
        { "", "", "(3 > 2)", "i8" },
    };

    [Theory]
    [MemberData(nameof(Masks))]
    public void A_mask_by_a_constant_has_one_type_in_the_pipeline_and_in_the_bind(string declarations, string statements, string mask, string type)
    {
        var source = $"{declarations}void Main() {{ {statements}i8 v = 1; let w = v & {mask}; }}";

        LetType(Prepare(source), "w").Should().Be(type);
        BoundType(source, "w").Should().Be(type);
    }

    // A union of a 2-byte and a 3-byte case takes 4 bytes, its tag and its largest case; a struct holding one, 6; four, 16.
    private const string Shapes = "struct Dot { u8 x; u8 y; } struct Line { u8 a; u8 b; u8 c; } union Shape(Dot, Line); union Pair<T>(T, Line); struct Holder { u8 a; Shape s; u8 z; } struct Pool { Shape slots[4]; } ";

    // Declarations before Main, statements in Main, a let's value and its type: each leaf the fold gives a value, read by
    // any form that names it, gives the let the type of the value it folds to, and a typed one keeps its type (#2837).
    public static TheoryData<string, string, string, string> Leaves => new()
    {
        { "const u8 T[] = [1, 2, 3]; ", "", "countof(T) * 100", "u16" },
        { "struct S { u8 a; u8 b; u8 c; } ", "", "sizeof(S) * 100", "u16" },
        { "struct S { u8 a; u8 b; u8 c; u8 d; } ", "", "offsetof(S, d) * 100", "u16" },
        { "", "u8 a[3]; ", "countof(a) * 100", "u16" },
        { "const u8 T[] = [1, 2, 3]; ", "const K = countof(T); ", "K * 100", "u16" },
        { "const u8 T[] = [1, 2, 3]; const K = countof(T); ", "", "K * 100", "u16" },
        { "struct S { u8 a; u8 b; u8 c; } const K = sizeof(S); ", "", "K * 100", "u16" },
        { "struct S { u8 a; u8 b; u8 c; } const K = J * 100; const J = sizeof(S); ", "", "K", "u16" },
        { "", "u8 a[3]; const K = countof(a); ", "K * 100", "u16" },
        { Shapes, "", "sizeof(Shape) * 100", "u16" },
        { Shapes, "", "sizeof(Pair<Dot>) * 100", "u16" },
        { Shapes, "", "sizeof(Holder) * 100", "u16" },
        { Shapes, "", "offsetof(Holder, z) * 100", "u16" },
        { Shapes, "", "sizeof(Pool) * 20", "u16" },
        { "struct C { u8 a; u8 b; u8 c; } ", "", "sizeof(C) * 100", "u16" },
        { "struct Bag { u8 items[3]; } ", "Bag bag; ", "countof(bag.items) * 100", "u16" },
        { "", "", "true ? 1 : 300", "u8" },
        { "enum E { A, B = 3 } ", "", "E.B * 100", "u8" },
        { "const u8 T[] = [1, 2, 3]; ", "", "T[2] * 100", "u8" },
        { "", "", "(u8)3 * 100", "u8" },
        { "", "", "~200 + 100", "i16" },
        { "", "bool c = true; ", "~(c ? 1 : 2)", "i16" },
    };

    [Theory]
    [MemberData(nameof(Leaves))]
    public void A_let_of_a_constant_leaf_takes_the_type_of_its_value_in_the_pipeline_and_in_the_bind(string declarations, string statements, string value, string type)
    {
        var source = $"{declarations}void Main() {{ {statements}let w = {value}; }}";

        LetType(Prepare(source), "w").Should().Be(type);
        BoundType(source, "w").Should().Be(type);
    }

    [Fact]
    public void A_constant_shift_takes_the_type_of_the_value_it_folds_to()
    {
        LetType(Prepare("void Main() { let w = 1 << 40; }"), "w").Should().Be("u16");
    }

    // The type the bind gives a let's initializer, on the program as written.
    private static string? BoundType(string source, string name)
    {
        var parse = new RetroSharpParser().Parse(source);
        parse.Should().Succeed();
        var initializer = parse.Value.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>()
            .Single(declaration => declaration.Name == name)
            .Initialization.Value;
        return LanguageFrontend.Bind(parse.Value).TypeOf(initializer)?.Name;
    }

    private static string LetType(ProgramSyntax program, string name) =>
        program.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>()
            .Single(declaration => declaration.Name == name)
            .Type;

    private static ProgramSyntax Prepare(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        parse.Should().Succeed();
        return Prepared.Of(parse.Value).Program;
    }
}
