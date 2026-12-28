namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using Xunit;

/// <summary>
/// A value in a position that does not take it is a diagnostic at a place of the source, on every target, never an
/// internal error (#3810). The positions are the syntax tree's: a program that writes every form of the language is
/// parsed, and each expression and each assignment target the walk meets is replaced, in the source, by a value of a
/// struct, of a class, of a union, of a type parameter with a constraint and without one, and by an array's name. So a
/// new slot of a node is replaced like the others, and a new node fails the test until the program writes it.
/// </summary>
public sealed class ValuePositionTests : IDisposable
{
    private const string Program = """
        const u8 Size = 4;
        const u8 Last = Size - 1;
        enum Dir { Left = 1, Right = Size + 1 }
        interface IThing { u8 Hp(); }
        struct Walker { u8 hp; bool on; }
        struct Trail { u8 steps[Size]; }
        struct Lamp : IThing { u8 lit; u8 Hp() => lit; void Dim(u8 by) { lit -= by; } }
        struct Bat : IThing { u8 hp; u8 Hp() => hp; }
        union Mode(u8, Walker);
        static class Store { static u8 total = Size; static u8 Twice(u8 n) => n * 2; }
        [text_sink] struct Probe
        {
            void Begin(u8 x) { }
            void Text(string text) { }
            void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { }
        }
        static class Out { static void Print(u8 x, [text_sink_args("x")] Probe text) { } }
        static class G
        {
            static Walker walker;
            static Trail trail;
            static Lamp lamp;
            static Mode mode;
            static u8 cells[Size];
            static u8 counts[2];
        }
        ref u8 First() => ref G.counts[0];
        u8 Add(u8 x, u8 y = Size) => x + y;
        void Bump(ref Walker w) { w.hp++; }
        u8 Run<T, U>(T t, U u, u8 n) where T : IThing
        {
            u8 x = n + 1;
            let y = x + 2;
            bool flag = !(x == 2) && n < 3;
            x = flag ? x : 2;
            x += 1;
            x++;
            G.cells[x & 3] = 3;
            G.cells[n & 3] *= 2;
            G.walker.hp = x;
            G.trail.steps[1] = 2;
            First() = 3;
            u16 wide = (u16)x << 2;
            i8 negative = -1;
            Walker made = { hp: x, on: flag };
            made = Walker { hp: 1, on: true };
            u8 pair[2] = [x, 2];
            u8 picked = x switch { 1 => 2, 3..5 => n, _ => 0 };
            switch (x) { case 1 { x = 2; } case 2..3, 7 { x = 4; } default { x = 5; } }
            switch (G.mode) { case u8 v { x = v; } case Walker w { x = w.hp; } }
            if (flag) { x = 1; } else { x = 2; }
            while (x < 3) { x++; }
            do { x--; } while (x > 1);
            for (u8 i = 0; i < n; i++) { if (i == 2) { continue; } break; }
            for (u8 j in 0..n) { x += j; }
            { x = Add(x, y: 2); }
            Bump(ref made);
            G.lamp.Dim(x);
            Out.Print(1, $"A{x}");
            x = G.lamp.Hp() + t.Hp() + Store.Twice(x) + Store.total + picked + y + pair[0];
            x = sizeof(Walker) + offsetof(Walker, on) + countof(G.cells);
            x = G.cells[n & 3] + G.trail.steps[0] + Last;
            Dir d = Dir.Left;
            return x;
        }
        void Main() { Bat bat; u8 r = Run(bat, bat, 1); while (true) { } }
        """;

    // A value of each kind the rule judges, in scope wherever the program takes an expression (a type parameter's inside
    // Run): of a struct, a class, a union, a type parameter with a constraint and one without, and an array's name.
    private static readonly string[] Values = ["G.walker", "G.lamp", "G.mode", "t", "u", "G.cells"];

    // The nodes no source writes: the pipeline makes them, or the parser makes them of a source it could not read.
    private static readonly Type[] NeverWritten =
    [
        typeof(TransientCaptureExpressionSyntax), typeof(BoundArgumentsExpressionSyntax), typeof(TransientReleaseSyntax), typeof(TextSinkCallSyntax), typeof(MissingExpressionSyntax), typeof(SkippedSyntax),
        // A write through a pointer parses, and no target stores a pointer to write through.
        typeof(PointerDerefLValue),
    ];

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-value-positions-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void The_program_writes_every_expression_statement_and_target_the_language_has()
    {
        var written = Slots.Of(Program).Types;

        var missing = typeof(ISyntax).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && (type.IsSubclassOf(typeof(ExpressionSyntax)) || type.IsSubclassOf(typeof(StatementSyntax)) || type.IsSubclassOf(typeof(LValue))))
            .Except(NeverWritten)
            .Except(written)
            .Select(type => type.Name);

        Assert.Empty(missing);
    }

    [Fact]
    public void The_program_compiles_on_every_target()
    {
        Assert.Equal("", Check(Program));
    }

    [Fact]
    public void A_value_of_each_kind_in_any_position_is_a_located_diagnostic_or_compiles()
    {
        // The language's stages judge every variant. The targets judge, by `check`, one variant per position and kind of
        // value, the first those stages accept: a slot's node type and the type of the node that holds it name its
        // position. This samples the targets' paths: a later slot of the same position may lower differently.
        var failures = new List<string>();
        var checkedPositions = new HashSet<(Type Holder, Type Node, string Value)>();
        foreach (var slot in Slots.Of(Program).Places)
        {
            foreach (var value in Values)
            {
                var variant = Program[..slot.Span.Start] + value + Program[(slot.Span.Start + slot.Span.Length)..];
                var failure = Frontend(variant);
                if (failure is null && checkedPositions.Add((slot.Holder, slot.Node, value)))
                {
                    failure = Check(variant, located: true);
                }

                if (failure is { Length: > 0 })
                {
                    failures.Add($"'{value}' for '{Program.Substring(slot.Span.Start, slot.Span.Length)}' at {slot.Span.Start}: {failure}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // What the language's own stages, which every target runs, say of a source: nothing wrong ("") when it does not parse
    // or they report diagnostics that all have a place, what is wrong when they fail any other way, and null when they
    // accept it, which leaves it to the targets.
    private static string? Frontend(string source)
    {
        var file = new SourceFile("main.rcs", source);
        var parsed = new RetroSharpParser().Parse(file);
        if (parsed.IsFailure)
        {
            return "";
        }

        try
        {
            var binding = LanguageFrontend.Bind(parsed.Value, new WholeProgram([]) { Documents = [file] });
            var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
            LanguageFrontend.Default.FinalizeGeneratedProgram(prepared.Program, binding);
            return null;
        }
        catch (CompilerDiagnosticException error)
        {
            return string.Join("; ", error.Diagnostics.Where(diagnostic => diagnostic.Location.Document is null).Select(diagnostic => $"no place: {diagnostic.Code} {diagnostic.Message}"));
        }
        catch (InternalCompilerError error)
        {
            return $"internal: {error.Message}";
        }
    }

    // What `check` reports of a source on the four targets that the test does not allow: any error or diagnostic, or with
    // located only an error the compiler has no place for, such as an internal one (a diagnostic without a place fails
    // the report's parse).
    private string Check(string source, bool located = false)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), source);
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb", "nes", "sms", "gg"], "sources": ["main.rcs"] }""");
        var stdout = new StringWriter();

        CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var refused = report.RootElement.GetProperty("targets").EnumerateArray()
            .SelectMany(target => target.GetProperty("errors").EnumerateArray().Select(error => error.GetString())
                .Concat(target.GetProperty("diagnostics").EnumerateArray().Where(_ => !located).Select(diagnostic => diagnostic.GetProperty("message").GetString()))
                .Select(message => $"{target.GetProperty("target").GetString()}: {message}"))
            .ToList();
        var error = report.RootElement.GetProperty("error");
        return string.Join("; ", error.ValueKind == JsonValueKind.Null ? refused : refused.Append(error.ToString()));
    }

    /// <summary>
    /// The expressions and assignment targets of a source, by their place in it, with the type of their node and of the
    /// node that holds them, and the types of its nodes.
    /// </summary>
    private sealed class Slots : SyntaxWalker
    {
        private readonly Dictionary<SourceSpan, Slot> slots = [];
        private readonly HashSet<Type> types = [];
        private readonly Stack<ISyntax> holders = [];

        public static (IReadOnlyList<Slot> Places, IReadOnlySet<Type> Types) Of(string source)
        {
            var walker = new Slots();
            walker.Visit(new RetroSharpParser().Parse(new SourceFile("main.rcs", source)).Value);
            return (walker.slots.Values.OrderBy(slot => slot.Span.Start).ThenBy(slot => slot.Span.Length).ToList(), walker.types);
        }

        protected override void Enter(ISyntax syntax)
        {
            types.Add(syntax.GetType());
            if (syntax is ExpressionSyntax or LValue && syntax is Syntax { Span: { Document: not null, Start: >= 0, Length: > 0 } span })
            {
                slots.TryAdd(span, new Slot(span, holders.Peek().GetType(), syntax.GetType()));
            }

            holders.Push(syntax);
        }

        protected override void Leave(ISyntax syntax) => holders.Pop();
    }

    private sealed record Slot(SourceSpan Span, Type Holder, Type Node);
}
