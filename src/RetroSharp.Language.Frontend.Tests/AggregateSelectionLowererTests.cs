namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

public sealed class AggregateSelectionLowererTests
{
    private const string Prelude = """
        struct Walker { u8 hp; bool on; }
        struct Pair { Walker l; Walker r; }
        struct Lamp { u8 lit; u8 Glow() => lit; }
        type Hero = Walker;
        union Mode(u8, Walker);
        u8 Hp(Walker w) => w.hp;
        u8 Score(Mode m) => m switch { u8 n => n, Walker w => w.hp };
        Mode MakeMode(u8 x) => x;

        """;

    // Direct local declarations and assignments assign the destination local in each branch with no compiler-owned local.
    [Theory]
    [InlineData("Walker a; Walker b; u8 c = 1; Walker s = c == 1 ? a : b;")]
    [InlineData("Walker a; Walker b; u8 c = 1; Hero s = c == 1 ? a : b;")]
    [InlineData("Walker a; Walker b; u8 c = 1; Walker s; s = c switch { 1 => a, _ => b };")]
    [InlineData("Lamp a; Lamp b; u8 c = 1; Lamp l = c == 1 ? a : b; l = c switch { 1 => a, _ => b };")]
    [InlineData("Mode a = 1; Mode b = 2; u8 c = 1; Mode m = c == 1 ? a : b; m = c switch { 1 => a, _ => b };")]
    [InlineData("Walker a; u8 c = 1; Walker s = c switch { _ => a };")]
    public void Direct_local_declaration_or_assignment_assigns_the_local_without_compiler_storage(string body)
    {
        var source = Prelude + $"void Main() {{ {body} }}";
        var prepared = Prepare(source);
        var main = Assert.Single(prepared.Program.Functions, function => function.Name == "Main");

        Assert.DoesNotContain(
            SyntaxNodes.Of<DeclarationSyntax>(main.Block),
            declaration => declaration.CompilerStorage is not null);

        Prepared.Finalized(Parse(source));
    }

    // Elsewhere (arguments, fields, elements, returns, immutable let, nested selections, non-storage union switch subjects),
    // the selection uses a compiler-owned local listed in the build report.
    [Theory]
    [InlineData("", "Walker a; Walker b; u8 c = 1; u8 v = Hp(c == 1 ? a : b);", "Main", "'?:'")]
    [InlineData("", "Walker a; Walker b; u8 c = 1; let s = c == 1 ? a : b;", "Main", "'?:'")]
    [InlineData("", "Walker a; Walker b; u8 c = 1; Pair p; p.l = c == 1 ? a : b;", "Main", "'?:'")]
    [InlineData("", "Walker a; Walker b; u8 c = 1; Walker ws[2]; ws[0] = c switch { 1 => a, _ => b };", "Main", "'switch'")]
    [InlineData("Walker Pick(bool f, Walker a, Walker b) => f ? a : b;\n", "Walker a; Walker b; Walker s = Pick(true, a, b);", "Pick", "'?:'")]
    [InlineData("", "Mode a = 1; Mode b = 2; u8 c = 1; u8 v = Score(c == 1 ? a : b);", "Main", "'?:'")]
    [InlineData("", "Walker a; Walker b; Walker d; bool f = true; bool g = false; Walker s = f ? (g ? a : b) : d;", "Main", "'?:'")]
    [InlineData("", "Walker a; Walker b; u8 c = 1; for (Walker s = c == 1 ? a : b; s.hp > 0; s.hp--) { }", "Main", "'?:'")]
    [InlineData("", "Walker b; Walker s = MakeMode(1) switch { Walker w => w, u8 n => b };", "Main", "subject of 'switch'")]
    [InlineData("static class S { static u8 n; }\nu8 Bump() => S.n = S.n + 1;\n", "Walker a; Walker b; Walker s = Bump() switch { 1 => a, 2 => b, _ => a };", "Main", "subject of 'switch'")]
    public void Non_direct_selection_uses_a_compiler_owned_local_with_build_report_origin(string declarations, string body, string functionName, string kind)
    {
        var source = Prelude + declarations + $"void Main() {{ {body} }}";
        var prepared = Prepare(source);
        var function = Assert.Single(prepared.Program.Functions, each => each.Name == functionName);

        Assert.Contains(
            SyntaxNodes.Of<DeclarationSyntax>(function.Block),
            declaration => declaration.CompilerStorage is { } origin && origin.Reason.Contains(kind, StringComparison.Ordinal));

        Prepared.Finalized(Parse(source));
    }

    // #2987 positions (do-while condition, for increment, range end) report a diagnostic rather than binding in place.
    [Fact]
    public void Aggregate_selection_in_do_while_condition_with_union_reports_a_diagnostic()
    {
        var source = Prelude + """
            interface IThing { u8 Hp(); }
            struct Bat : IThing { u8 hp; u8 Hp() => hp; }
            struct Cat : IThing { u8 hp; u8 Hp() => hp; }
            union Pet(Bat, Cat) : IThing;
            void Main()
            {
                Walker a = { hp: 1, on: true };
                Walker b = { hp: 3, on: false };
                u8 c = 1;
                u8 i = 0;
                do { i++; } while (Hp(c == 1 ? a : b) > i);
            }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.ArgumentNotStorableFirst);
    }

    [Theory]
    [InlineData("do { i++; } while (Hp(c == 1 ? a : b) > i);")]
    [InlineData("for (u8 k = 0; k < 2; k += Hp(c == 1 ? a : b)) { }")]
    [InlineData("for (u8 k in 0..Hp(c == 1 ? a : b)) { }")]
    public void Aggregate_selection_in_for_increment_or_range_end_reports_a_diagnostic(string loop)
    {
        var source = $$"""
            struct Walker { u8 hp; bool on; }
            u8 Hp(Walker w) => w.hp;
            void Main()
            {
                Walker a = { hp: 1, on: true };
                Walker b = { hp: 3, on: false };
                u8 c = 1;
                u8 i = 0;
                {{loop}}
            }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.ArgumentNotStorableFirst);
    }

    [Fact]
    public void Non_union_aggregate_switch_expression_without_default_is_rejected()
    {
        var source = Prelude + "void Main() { Walker a; u8 c = 1; Walker s = c switch { 1 => a }; }";

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.InvalidSwitchExpression);
    }

    [Fact]
    public void Whole_copy_warnings_still_fire_for_large_struct_selections()
    {
        var prepared = Prepare("""
            struct Big { u16 a; u16 b; u16 c; u16 d; u16 e; u16 f; u16 g; u16 h; }
            void Main()
            {
                Big x;
                Big y;
                u8 c = 1;
                Big z = c == 1 ? x : y;
            }
            """);

        Assert.Contains(
            prepared.Warnings,
            warning => warning.Code == DiagnosticCodes.CostlyConstruct
                       && warning.Message.Contains("copies 16 bytes of 'Big'", StringComparison.Ordinal));
    }

    private static AuthoredProgramPreparation Prepare(string source) => Prepared.Of(Parse(source));

    private static ProgramSyntax Parse(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error.Message : null);
        return parsed.Value;
    }
}
