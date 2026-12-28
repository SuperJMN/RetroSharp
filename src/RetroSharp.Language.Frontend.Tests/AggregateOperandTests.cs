namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// A value of a struct, class or union type is no number and no bool (#3774, #3810): as an operand, a condition, an
/// index, a cast's operand, a range bound, a case value, a value of a selection or a struct's or class's switch subject
/// it is one error at the value, before any backend, that names the operator or the position and the type as its
/// author writes it and says what to write instead. Whatever names the value or writes its type, and whatever a helper
/// is called with, called or not; its fields, its stores and a union's cases compile. A value that is no statement and
/// storage of a static class are one error each too.
/// </summary>
public sealed class AggregateOperandTests
{
    private const string Prelude = """
        struct Walker { u8 hp; bool on; }
        struct Pair { Walker l; Walker r; }
        struct Box<T> { T v; }
        struct Lamp { u8 lit; }
        type Hero = Walker;
        union Mode(u8, Walker);
        interface IThing { u8 Hp(); }
        struct Bat : IThing { u8 hp; u8 Hp() => hp; }
        static class Store { static Walker current; }
        enum Dir { Left, Right }
        Walker Make() { Walker w; return w; }

        """;

    private const string Struct = "a struct is no number or bool.";
    private const string Compare = "Compare its fields instead.";
    private const string Fields = "Use one of its fields instead.";
    private const string Case = "a union is no number or bool. Select one of its cases with a type pattern and use that case instead.";
    private const string Patterns = "a value of a type parameter is no number or bool, and is selected by type patterns, as in 'case Bat bat'. Call one of its members instead.";

    public static TheoryData<string, string, string, string> Errors => new()
    {
        // Each position.
        { "", "Walker a; Walker b; if (a == b) { }", "a", $"Cannot apply '==' to 'a', a value of type 'Walker': {Struct} {Compare}" },
        { "", "Walker s; if (3 < s) { }", "s", $"Cannot apply '<' to 's', a value of type 'Walker': {Struct} {Compare}" },
        { "", "Walker a; u8 v = a + 1;", "a", $"Cannot apply '+' to 'a', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker a; let v = 1 << a;", "a", $"Cannot apply '<<' to 'a', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; Walker t; bool v = s && t;", "s", $"Cannot apply '&&' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; u8 v = -s;", "s", $"Cannot apply '-' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; bool v = !s;", "s", $"Cannot apply '!' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; s++;", "s", $"Cannot apply '++' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; s += 1;", "s", $"Cannot apply '+=' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; u8 n = 1; n -= s;", "s", $"Cannot apply '-=' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; s *= 2;", "s", $"Cannot apply '*=' to 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; u16 v = (u16)s;", "s", $"Cannot cast 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "u8 n = 1; Walker s; s = (Walker)n;", "(Walker)n", "Cannot cast 'n' to 'Walker': a cast makes a number, an enum or a bool, and 'Walker' is a struct." },
        { "", "Walker s; if (s) { }", "s", $"Cannot use 's', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "Walker s; while (s) { }", "s", $"Cannot use 's', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "Walker s; do { } while (s);", "s", $"Cannot use 's', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "Walker s; for (u8 i = 0; s; i++) { }", "s", $"Cannot use 's', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "Walker s; u8 v = s ? 1 : 2;", "s", $"Cannot use 's', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "u8 cells[4]; Walker s; u8 v = cells[s];", "s", $"Cannot use 's', a value of type 'Walker', as an index: {Struct} {Fields}" },
        { "", "u8 cells[4]; Walker s; cells[s] = 1;", "s", $"Cannot use 's', a value of type 'Walker', as an index: {Struct} {Fields}" },
        { "", "u8 cells[4]; Walker s; cells[s] *= 2;", "s", $"Cannot use 's', a value of type 'Walker', as an index: {Struct} {Fields}" },
        { "", "u8 cells[4]; cells[Make()] *= 2;", "Make()", $"Cannot use 'Make()', a value of type 'Walker', as an index: {Struct} {Fields}" },
        { "u8 One() => 1;\n", "Walker ws[2]; ws[One()] *= 2;", "ws[One()]", $"Cannot apply '*=' to 'ws[One()]', a value of type 'Walker': {Struct} {Fields}" },
        { "u8 One() => 1;\n", "Walker ws[2]; ws[One()] += 2;", "ws[One()]", $"Cannot apply '+=' to 'ws[One()]', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; for (u8 i in s..3) { }", "s", $"Cannot use 's', a value of type 'Walker', as a range bound: {Struct} {Fields}" },
        { "", "Walker s; for (u8 i in 0..s) { }", "s", $"Cannot use 's', a value of type 'Walker', as a range bound: {Struct} {Fields}" },
        { "", "Walker s; u8 n = 1; switch (n) { case s { } }", "s", $"Cannot use 's', a value of type 'Walker', as a case value: {Struct} {Fields}" },
        { "", "Walker s; u8 n = 1; u8 v = n switch { 0..s => 2, _ => 3 };", "s", $"Cannot use 's', a value of type 'Walker', as a case value: {Struct} {Fields}" },
        { "", "Walker s; switch (s) { case 1 { } }", "s", $"Cannot switch on 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker s; u8 v = s switch { 1 => 2, _ => 3 };", "s", $"Cannot switch on 's', a value of type 'Walker': {Struct} {Fields}" },
        { "", "Walker a; u8 v = true ? 1 : (a + 1);", "a", $"Cannot apply '+' to 'a', a value of type 'Walker': {Struct} {Fields}" },

        // A selection over values of one aggregate type compiles (#3843); mixing an aggregate with another type, or
        // using a selection of an aggregate where a number or a bool is needed, stays an error.
        { "", "Walker a; u8 c = 1; u8 got = c == 1 ? a : 2;", "c == 1 ? a : 2", "Cannot select 'a', a value of type 'Walker', alongside a value of type 'u8' with '?:': every value of a selection of 'Walker' must have type 'Walker'. Use values of one type, or assign each value in an 'if'/'else' instead." },
        { "", "Walker a; u8 c = 1; u8 got = c == 1 ? 2 : a;", "c == 1 ? 2 : a", "Cannot select 'a', a value of type 'Walker', alongside a value of type 'u8' with '?:': every value of a selection of 'Walker' must have type 'Walker'. Use values of one type, or assign each value in an 'if'/'else' instead." },
        { "", "Walker a; Lamp b; u8 c = 1; Walker s = c == 1 ? a : b;", "c == 1 ? a : b", "Cannot select 'a', a value of type 'Walker', alongside a value of type 'Lamp' with '?:': every value of a selection of 'Walker' must have type 'Walker'. Use values of one type, or assign each value in an 'if'/'else' instead." },
        { "", "Walker a; Walker b; u8 c = 1; Walker s; s = c switch { 1 => a.hp, _ => b };", "c switch { 1 => a.hp, _ => b }", "Cannot select 'b', a value of type 'Walker', alongside a value of type 'u8' with 'switch': every value of a selection of 'Walker' must have type 'Walker'. Use values of one type, or assign each value in a 'switch' statement instead." },
        { "", "Box<u8> a; Box<u16> b; bool f = true; let s = f ? a : b;", "f ? a : b", "Cannot select 'a', a value of type 'Box<u8>', alongside a value of type 'Box<u16>' with '?:': every value of a selection of 'Box<u8>' must have type 'Box<u8>'. Use values of one type, or assign each value in an 'if'/'else' instead." },
        { "", "Walker a; Walker b; u8 c = 1; if (c == 1 ? a : b) { }", "c == 1 ? a : b", $"Cannot use '(c == 1) ? a : b', a value of type 'Walker', as a condition: {Struct} {Fields}" },
        { "", "Walker a; Walker b; u8 c = 1; u8 v = (c == 1 ? a : b) + 1;", "c == 1 ? a : b", $"Cannot apply '+' to '(c == 1) ? a : b', a value of type 'Walker': {Struct} {Fields}" },

        // A type parameter's value is selected by type patterns, called or not (#3804), which select a union's cases alone,
        // whatever the type argument; and a union has no fields.
        { "", "Walker s; switch (s) { case Walker w { } }", "s", $"Cannot switch on 's', a value of type 'Walker', by type patterns: a struct has one type, and type patterns select the cases of a union. {Fields}" },
        { "u8 Pick<T>(T t) where T : IThing { switch (t) { case Bat b { return 1; } } return 0; }\n", "Bat b; u8 v = Pick(b);", "t", $"Cannot switch on 't', a value of type 'Bat', by type patterns: a struct has one type, and type patterns select the cases of a union. {Fields}" },
        { "u8 F<T>(T t) where T : IThing { switch (t) { case 1 { return 1; } } return 0; }\n", "Bat b; u8 v = F(b);", "t", $"Cannot switch on 't', a value of type 'T', by a case value: {Patterns}" },
        { "u8 F<T>(T t) where T : IThing { switch (t) { case 1..3 { return 1; } } return 0; }\n", "u8 v = 0;", "t", $"Cannot switch on 't', a value of type 'T', by a case value: {Patterns}" },
        { "u8 F<T>(T t) where T : IThing => t switch { 1 => 2, _ => 3 };\n", "u8 v = 0;", "t", $"Cannot switch on 't', a value of type 'T', by a case value: {Patterns}" },
        { "u8 F<T>(T t) where T : IThing { switch (t) { case Bat b { return 1; } case 2 { return 2; } } return 0; }\n", "u8 v = 0;", "t", $"Cannot switch on 't', a value of type 'T', by a case value: {Patterns}" },
        { "", "Mode u = 5; u8 v = u.hp;", "u", $"Cannot read 'hp' of 'u', a value of type 'Mode': a union has no fields. Select one of its cases with a type pattern and use that case instead." },
        { "", "Mode u = 5; u.hp = 1;", "u", $"Cannot read 'hp' of 'u', a value of type 'Mode': a union has no fields. Select one of its cases with a type pattern and use that case instead." },

        // Each kind of type, as its author writes it.
        { "", "Lamp a; Lamp b; if (a != b) { }", "a", $"Cannot apply '!=' to 'a', a value of type 'Lamp': a struct is no number or bool. {Compare}" },
        { "", "Mode u = 5; u8 v = u + 1;", "u", $"Cannot apply '+' to 'u', a value of type 'Mode': {Case}" },
        { "", "Mode u = 5; if (u) { }", "u", $"Cannot use 'u', a value of type 'Mode', as a condition: {Case}" },
        { "", "u8 n = 1; Mode u = (Mode)n;", "(Mode)n", "Cannot cast 'n' to 'Mode': a cast makes a number, an enum or a bool, and 'Mode' is a union." },
        { "", "Hero a; Hero b; if (a == b) { }", "a", $"Cannot apply '==' to 'a', a value of type 'Hero': {Struct} {Compare}" },
        { "", "Box<Walker> a; Box<Walker> b; if (a == b) { }", "a", $"Cannot apply '==' to 'a', a value of type 'Box<Walker>': {Struct} {Compare}" },
        { "bool Eq<T>(T a, T b) where T : IThing => a == b;\n", "u8 v = 0;", "a", "Cannot apply '==' to 'a', a value of type 'T': a value of a type parameter is no number or bool. Call one of its members instead." },

        // Whatever names the value.
        { "", "Pair p; if (p.l == p.r) { }", "p.l", $"Cannot apply '==' to 'p.l', a value of type 'Walker': {Struct} {Compare}" },
        { "", "Walker ws[2]; if (ws[0] == ws[1]) { }", "ws[0]", $"Cannot apply '==' to 'ws[0]', a value of type 'Walker': {Struct} {Compare}" },
        { "", "if (Make() == Make()) { }", "Make()", $"Cannot apply '==' to 'Make()', a value of type 'Walker': {Struct} {Compare}" },
        { "", "if (Store.current == Store.current) { }", "Store.current", $"Cannot apply '==' to 'Store.current', a value of type 'Walker': {Struct} {Compare}" },
        { "", "let w = Make(); if (w == w) { }", "w", $"Cannot apply '==' to 'w', a value of type 'Walker': {Struct} {Compare}" },
        { "", "Mode u = 5; switch (u) { case Walker w { if (w == w) { } } case u8 n { } }", "w", $"Cannot apply '==' to 'w', a value of type 'Walker': {Struct} {Compare}" },
        { "struct Cage { Walker inside; bool Empty() => inside == inside; }\n", "u8 v = 0;", "inside", $"Cannot apply '==' to 'inside', a value of type 'Walker': {Struct} {Compare}" },
        { "inline u8 X(Mode m) => m + 1;\n", "u8 v = X(5);", "m", $"Cannot apply '+' to 'm', a value of type 'Mode': {Case}" },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void A_struct_class_or_union_value_where_a_number_or_a_bool_is_needed_is_one_error_at_the_value(string declarations, string statement, string located, string message)
    {
        var source = Source(declarations, statement);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length), diagnostic.Message)
            .Should().Be((DiagnosticCodes.AggregateOperand, located, message));
    }

    [Theory]
    [InlineData("", "Walker a; Walker b; if (a.hp == b.hp && a.on) { } u8 v = a.hp + 1; a.hp++; a.hp += 2; a.hp *= 2; u8 cells[4]; cells[a.hp] = (u8)a.on;")]
    [InlineData("", "Walker a; Walker b; b = a; Walker ws[2]; ws[1] = a; Pair p; p.l = ws[1]; let w = Make(); Make(); u8 c = 1; c++; c = c == 1 ? a.hp : 2;")]
    [InlineData("", "Dir d = Dir.Left; u8 v = 0; if (d == Dir.Right || !(d != Dir.Left)) { v = (u8)d + 1; } switch (d) { case Dir.Left { v = 2; } }")]
    [InlineData("", "Mode u = 5; u8 v = 0; switch (u) { case Walker w { v = w.hp; } case u8 n { v = n + 1; } }")]
    [InlineData("u8 More<T>(T t) where T : IThing => t.Hp() + 1;\nu8 Most(IThing t) => t.Hp() + 2;\n", "Bat b; u8 v = More(b) + Most(b);")]
    [InlineData("struct Cat : IThing { u8 hp; u8 Hp() => hp; }\nunion Pet(Bat, Cat) : IThing;\nu8 Pick<T>(T t) where T : IThing { switch (t) { case Bat b { return 1; } case Cat c { return 2; } } return 0; }\n", "Bat b; Pet p = b; u8 v = Pick(p);")]
    [InlineData("struct Cat : IThing { u8 hp; u8 Hp() => hp; }\nunion Pet(Bat, Cat) : IThing;\nu8 Pick<T>(T t) where T : IThing => t switch { Bat => 1, Cat => 2 };\n", "Bat b; Pet p = b; u8 v = Pick(p);")]
    [InlineData("u8 Any<T>(T t) where T : IThing => t switch { _ => 1 };\nstatic class Rules { const u8 K = 2; static u8 Twice(u8 n) => n * K; }\n", "Bat b; u8 v = Any(b) + Rules.K + Rules.Twice(1) + sizeof(Walker);")]
    [InlineData("T Either<T>(bool f, T a, T b) where T : IThing => f ? a : b;\n", "Bat x; Bat y; Bat z = Either(true, x, y);")]
    public void Its_fields_its_stores_and_a_unions_cases_compile(string declarations, string statement)
    {
        var prepare = () => Prepare(Source(declarations, statement));

        prepare.Should().NotThrow();
    }

    // A statement is a call, an assignment or a mutation: any other value there is an error, whatever its type. Nothing is declared of a static class's type: a local, a parameter, a field or a global (#3277).
    [Theory]
    [InlineData("", "Walker a; a;", "a", DiagnosticCodes.ValueStatement, "'a' is a value, not a statement: a statement is a call, an assignment, '++' or '--'. Store the value or remove it.")]
    [InlineData("", "u8 c = 1; c + 1;", "c + 1", DiagnosticCodes.ValueStatement, "'c + 1' is a value, not a statement: a statement is a call, an assignment, '++' or '--'. Store the value or remove it.")]
    [InlineData("static class G { const u8 K = 1; }\n", "G g;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\nvoid Take(G g) { }\n", "u8 v = 0;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\nstruct Has { G g; }\n", "u8 v = 0;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\nG held;\n", "u8 v = 0;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\n", "Box<G> b;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\nunion Slot(u8, G);\n", "u8 v = 0;", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    [InlineData("static class G { const u8 K = 1; }\n", "for (G i in 0..3) { }", "G", DiagnosticCodes.StaticClassStorage, "Nothing can be of type 'G': it is a static class, which has no instances. Use its members through its name, as in 'G.Member'.")]
    public void A_value_that_is_no_statement_and_storage_of_a_static_class_are_one_error_each(string declarations, string statement, string located, string code, string message)
    {
        var source = Source(declarations, statement);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, SourceOf(source, diagnostic), diagnostic.Message).Should().Be((code, located, message));
    }

    // The programs of #3277: each declaration of the static class's type is the error, and no store is judged.
    [Fact]
    public void A_store_between_two_declarations_of_a_static_class_is_the_declarations_errors()
    {
        var source = Source("static class G { const u8 K = 1; }\n", "G g; G h; g = h;");

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Diagnostics.Select(diagnostic => (diagnostic.Code, SourceOf(source, diagnostic))).Should().Equal((DiagnosticCodes.StaticClassStorage, "G"), (DiagnosticCodes.StaticClassStorage, "G"));
    }

    private static string SourceOf(string source, Diagnostic diagnostic) => source.Substring(diagnostic.Location.Start, diagnostic.Location.Length);

    // A variant of another target is not in the build, so the bind of this target's build does not judge its body.
    [Fact]
    public void A_variant_of_another_target_is_not_judged()
    {
        var errors = BindErrors(Source("[target(\"nes\")]\nu8 Odd(Walker a) => a + 1;\n[target(\"gb\")]\nu8 Odd(Walker a) => a.hp;\n", "Walker a; u8 v = Odd(a);"));

        errors.Should().BeEmpty();
    }

    // The parser reads the target of `*=` twice, in its long form; the bind's errors, which an editor shows as they
    // are, hold the value once.
    [Fact]
    public void A_value_the_parser_reads_twice_is_one_error_of_the_bind()
    {
        var errors = BindErrors(Source("", "u8 cells[4]; Walker s; cells[s] *= 2;"));

        errors.Should().ContainSingle();
    }

    private static IReadOnlyList<Diagnostic> BindErrors(string source)
    {
        var file = new SourceFile("game.rs", source);
        return LanguageFrontend.Bind(new RetroSharpParser().Parse(file).Value, new WholeProgram([]) { Documents = [file], Target = "gb" }).Errors;
    }

    // A value of a type parameter without a constraint, a value of an interface type and a cast to one have rules of
    // their own, which say what holds for them: this rule adds no error of its own beside theirs.
    [Theory]
    [InlineData("bool Eq<T>(T a, T b) => a == b;\n", "u8 v = 0;", DiagnosticCodes.GenericTypeUse)]
    [InlineData("bool Eq(IThing a, IThing b) => a == b;\n", "Bat b; bool v = Eq(b, b);", DiagnosticCodes.InterfaceValueUse)]
    [InlineData("u8 Most(IThing t) => t.Hp();\n", "Bat b; u8 v = Most((IThing)b);", DiagnosticCodes.StaticInterfaceViolation)]
    public void A_value_another_rule_judges_is_that_rules_alone(string declarations, string statement, string code)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(Source(declarations, statement)));

        error.Diagnostics.Select(diagnostic => diagnostic.Code).Distinct().Should().Equal(code);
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
