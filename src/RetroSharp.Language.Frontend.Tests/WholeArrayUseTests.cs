namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// An array's name is read or written one element at a time: used whole where a value is read, stored, compared,
/// computed with or passed, or written whole, it is an error at the name before any backend, naming the array as its
/// author writes it (#2850). Whatever names it (a local, a const array, a static field, a field through a value, a
/// field of a type parameter's value in an instantiation), an element, a countof and a ref of an element compile.
/// </summary>
public sealed class WholeArrayUseTests
{
    private const string Prelude = """
        struct P { u8 x; }
        struct S { u8 arr[3]; }
        static class Store { static u8 arr[3]; }
        static class Board { const u8 Kinds[] = [1, 2]; }
        const u8 Steps[] = [1, 2, 4];
        interface IActor { }
        struct Crawler : IActor { u8 arr[3]; }
        inline u8 Total(u8 values) => values;
        u8 Id(u8 x) => x;
        S Body() { S s; return s; }
        inline void Touch(ref P p) { p.x = 1; }

        """;

    private const string Read = "can only be read or written one element at a time";

    public static TheoryData<string, string, string, string, string> Errors => new()
    {
        { "", "u8 a[3]; u8 v = a;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; let v = a;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 b[3]; u8 v; v = b;", "b", DiagnosticCodes.WholeArrayUse, $"Array 'b' {Read}, as in 'b[index]'." },
        { "", "u8 a[3]; a = 1;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; u8 v = a + 1;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; if (a == 2) { }", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; u16 v = (u16)a;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "bool f[2]; if (f) { }", "f", DiagnosticCodes.WholeArrayUse, $"Array 'f' {Read}, as in 'f[index]'." },
        { "", "u8 a[3]; a += 1;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; a *= 2;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "S s; s.arr %= 2;", "s.arr", DiagnosticCodes.WholeArrayUse, $"Array 's.arr' {Read}, as in 's.arr[index]'." },
        { "", "Steps <<= 1;", "Steps", DiagnosticCodes.ConstArrayWrite, "Cannot write to const array 'Steps': its elements are constants placed in ROM. To change them, declare an ordinary array ('u8 Steps[] = [...];') instead." },
        { "", "u8 a[3]; a++;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; u8 v = a switch { 1 => 2, _ => 3 };", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; u8 v = Id(x: a);", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3]; u8 v = Total(a);", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "u8 F() { u8 a[3]; return a; }\n", "u8 v = F();", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 v = Store.arr;", "Store.arr", DiagnosticCodes.WholeArrayUse, $"Array 'Store.arr' {Read}, as in 'Store.arr[index]'." },
        { "", "Store.arr = 1;", "Store.arr", DiagnosticCodes.WholeArrayUse, $"Array 'Store.arr' {Read}, as in 'Store.arr[index]'." },
        { "static class A { static u8 arr[3]; static u8 G() => arr; }\n", "u8 v = A.G();", "arr", DiagnosticCodes.WholeArrayUse, $"Array 'arr' {Read}, as in 'arr[index]'." },
        { "", "S s; u8 v = s.arr;", "s.arr", DiagnosticCodes.WholeArrayUse, $"Array 's.arr' {Read}, as in 's.arr[index]'." },
        { "", "S s; s.arr = 1;", "s.arr", DiagnosticCodes.WholeArrayUse, $"Array 's.arr' {Read}, as in 's.arr[index]'." },
        { "", "u8 v = Body().arr;", "Body().arr", DiagnosticCodes.WholeArrayUse, $"Array 'Body().arr' {Read}, as in 'Body().arr[index]'." },
        { "struct C { u8 arr[3]; u8 Get() => arr; }\n", "C c; u8 v = c.Get();", "arr", DiagnosticCodes.WholeArrayUse, $"Array 'arr' {Read}, as in 'arr[index]'." },
        { "", "P ps[2]; u8 v = ps.x;", "ps", DiagnosticCodes.WholeArrayUse, $"Array 'ps' {Read}, as in 'ps[index]'." },
        { "", "P ps[2]; u8 v = ps.x[0];", "ps", DiagnosticCodes.WholeArrayUse, $"Array 'ps' {Read}, as in 'ps[index]'." },
        { "struct K { u8 x; u8 Get() => x; }\n", "K ks[2]; u8 v = ks.Get();", "ks", DiagnosticCodes.WholeArrayUse, $"Array 'ks' {Read}, as in 'ks[index]'." },
        { "", "P ps[2]; P q; q = ps;", "ps", DiagnosticCodes.WholeArrayUse, $"Array 'ps' {Read}, as in 'ps[index]'." },
        { "", "P ps[2]; ps = P { x: 1 };", "ps", DiagnosticCodes.WholeArrayUse, $"Array 'ps' {Read}, as in 'ps[index]'." },
        { "", "u8 a[2]; u8 b[2] = a;", "a", DiagnosticCodes.WholeArrayUse, $"Array 'a' {Read}, as in 'a[index]'." },
        { "", "u8 a[3] = 5;", "5", DiagnosticCodes.WholeArrayUse, "Array 'a' takes an array initializer, not a single value; write '[ a, b, ... ]'." },
        { "", "P ps[2] = P { x: 1 };", "{ x: 1 }", DiagnosticCodes.WholeArrayUse, "Array 'ps' takes an array initializer, not a single value; write '[ P { ... }, ... ]'." },
        { "static class Init { static u8 arr[3] = 5; }\n", "u8 v = 0;", "5", DiagnosticCodes.WholeArrayUse, "Array 'arr' takes an array initializer, not a single value; write '[ a, b, ... ]'." },
        { "", "u8 v = Total(Steps);", "Steps", DiagnosticCodes.WholeArrayUse, "Const array 'Steps' can only be read one element at a time, as in 'Steps[index]'." },
        { "", "u8 v = Total(Board.Kinds);", "Board.Kinds", DiagnosticCodes.WholeArrayUse, "Const array 'Board.Kinds' can only be read one element at a time, as in 'Board.Kinds[index]'." },
        { "", "const u8 Local[] = [1, 2]; u8 v = Local;", "Local", DiagnosticCodes.WholeArrayUse, "Const array 'Local' can only be read one element at a time, as in 'Local[index]'." },
        { "", "Steps = 1;", "Steps", DiagnosticCodes.ConstArrayWrite, "Cannot write to const array 'Steps': its elements are constants placed in ROM. To change them, declare an ordinary array ('u8 Steps[] = [...];') instead." },
        { "", "Board.Kinds += 1;", "Board.Kinds", DiagnosticCodes.ConstArrayWrite, "Cannot write to const array 'Board.Kinds': its elements are constants placed in ROM. To change them, declare an ordinary array ('u8 Kinds[] = [...];') outside class 'Board' instead." },
        { "u8 F<T>(T t) where T : IActor => t.arr;\n", "Crawler g; u8 v = F(g);", "t.arr", DiagnosticCodes.WholeArrayUse, $"Array 't.arr' {Read}, as in 't.arr[index]'." },
        { "struct Holder<T> where T : IActor { T item; u8 Get() => item.arr; }\n", "Holder<Crawler> h; u8 v = h.Get();", "item.arr", DiagnosticCodes.WholeArrayUse, $"Array 'item.arr' {Read}, as in 'item.arr[index]'." },
        { "struct Pool<T, const N> { T slots[N]; T Get() => slots; }\n", "Pool<u8, 2> pool; u8 v = pool.Get();", "slots", DiagnosticCodes.WholeArrayUse, $"Array 'slots' {Read}, as in 'slots[index]'." },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void A_whole_array_where_a_value_or_a_target_is_needed_is_an_error_at_the_name(string declarations, string statement, string located, string code, string message)
    {
        var source = Source(declarations, statement);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length), diagnostic.Message)
            .Should().Be((code, located, message));
    }

    [Theory]
    [InlineData("", "u8 a[3] = [1, 2, 3]; a[2] = 1; u8 v = a[0] + countof(a); Store.arr[1] = v; S s; s.arr[2] = countof(s.arr);")]
    [InlineData("", "P ps[2]; ps[1].x = Steps[1] + Board.Kinds[0] + countof(Steps); Touch(ref ps[1]); ref P one = ref ps[0]; one.x = 2;")]
    [InlineData("", "const u8 Local[] = [1, 2]; u8 v = Local[1];")]
    [InlineData("struct C { u8 arr[3]; u8 Get() => arr[1] + countof(arr); }\n", "C c; u8 v = c.Get();")]
    [InlineData("u8 F<T>(T t) where T : IActor => t.arr[1] + countof(t.arr);\n", "Crawler g; u8 v = F(g);")]
    public void An_element_a_countof_and_a_ref_of_an_element_compile(string declarations, string statement)
    {
        var prepare = () => Prepare(Source(declarations, statement));

        prepare.Should().NotThrow();
    }

    private static string Source(string declarations, string statement) => $"{Prelude}{declarations}void Main() {{ {statement} }}";

    private static ProgramSyntax Prepare(string source)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value, whole: new WholeProgram([]) { Documents = [file], Target = "gb" }).Program;
    }
}
