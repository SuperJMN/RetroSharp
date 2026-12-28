using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

// #3949: every expanded call binds each by-value scalar/enum parameter once by one rule,
// substituting or sinking the binding when that costs nothing.
public sealed class BoundArgumentsTests
{
    private const string Helpers = """
                                   inline i16 Twice(i16 v) => v + v;
                                   inline i16 Once(i16 v) => v + 1;
                                   inline u8 Wide(u8 v) => v + v;
                                   inline bool Between(i16 v, i16 low, i16 high) => low < v && v < high;
                                   inline bool Late(bool ready, i16 v) => ready && v > 2 && v < 9;
                                   inline i16 PickOnce(bool first, i16 v) => first ? v + 1 : v - 1;
                                   inline i16 Sign(bool up, i16 v) => up ? v + v : v - 1;
                                   inline i16 Size(i16 v) => v < 0 ? -v : v;
                                   inline i16 Pick(u8 kind, i16 v) => kind switch { 0 => v + v, 1 => v, _ => 0 };
                                   i16 Plain(i16 v) => v + v;
                                   i16 Far(u8 k) => Twice(cells[k] + 1);
                                   i16 WithDefault(u8 k, i16 v = cells[k] + 1) => v + v;
                                   void AddTwice(i16 v) { hits += v; hits += v; }
                                   void AddGuarded(bool on, i16 v) { if (on) { hits += v; hits += v; } }
                                   """;

    [Theory]
    [InlineData("hits = Twice(a + b);", "(i16 $bound_0 = a + b; (i16)($bound_0 + $bound_0))")]
    [InlineData("hits = Twice(cells[i]);", "(i16 $bound_0 = cells[i]; (i16)($bound_0 + $bound_0))")]
    [InlineData("kind = Wide(bytes[i] + 1);", "(u8 $bound_0 = (u8)(bytes[i] + 1); (u8)($bound_0 + $bound_0))")]
    [InlineData("hits = Plain(cells[i]);", "(i16 $bound_0 = cells[i]; (i16)($bound_0 + $bound_0))")]
    [InlineData("hits = WithDefault(i);", "(i16 $bound_1 = cells[i] + 1; (i16)($bound_1 + $bound_1))")]
    [InlineData("hits = Size(a - b);", "(i16 $bound_0 = a - b; (i16)(($bound_0 < 0) ? (0 - $bound_0) : $bound_0))")]
    [InlineData("if (Late(on, a + b)) { hits = 1; }", "on && (i16 $bound_1 = a + b; ($bound_1 > 2) && ($bound_1 < 9))")]
    [InlineData("if (Between(a + b, 0, 9)) { hits = 1; }", "(i16 $bound_0 = a + b; (0 < $bound_0) && ($bound_0 < 9))")]
    [InlineData("hits = Sign(on, a + b);", "(i16)(on ? (i16 $bound_1 = a + b; $bound_1 + $bound_1) : (a + b - 1))")]
    [InlineData("hits = Pick(kind, a + b);", "(i16)((kind == 0) ? (i16 $bound_1 = a + b; $bound_1 + $bound_1) : ((kind == 1) ? (a + b) : 0))")]
    public void An_expanded_value_call_binds_multi_read_arguments_where_first_read(string statement, string expected)
    {
        var expanded = ExpandSingleValueCall(statement);

        LanguageFrontend.SourceText(expanded).Should().Be(expected);
    }

    [Theory]
    [InlineData("hits = Twice(a);")]
    [InlineData("hits = Twice(point.x);")]
    [InlineData("hits = Twice(cells[1]);")]
    [InlineData("hits = Twice(cells[(u8)Kind.Second]);")]
    [InlineData("hits = Twice((i16)kind);")]
    [InlineData("hits = Once(a + b);")]
    [InlineData("hits = PickOnce(on, a + b);")]
    public void Free_or_single_read_arguments_substitute_without_a_binding(string statement)
    {
        var expanded = ExpandSingleValueCall(statement);

        LanguageFrontend.SourceText(expanded).Should().NotContain("$bound_");
    }

    [Fact]
    public void A_statement_helper_binds_multi_read_arguments_and_sinks_into_branches()
    {
        var direct = ExpandSingleStatementCall("AddTwice(cells[i]);");
        Render(direct).Should().Be("i16 $bound_0 = cells[i] | hits += $bound_0 | hits += $bound_0");

        var guarded = ExpandSingleStatementCall("AddGuarded(on, cells[i]);");
        Render(guarded).Should().Be("if (on)");
        var branch = guarded.Statements.OfType<IfElseSyntax>().Single();
        Render(branch.ThenBlock).Should().Be("i16 $bound_1 = cells[i] | hits += $bound_1 | hits += $bound_1");
    }

    [Fact]
    public void An_enum_parameter_read_twice_binds_a_non_free_argument_once()
    {
        var expanded = ExpandSingleStatementCall(
            "Face(kinds[i]);",
            """
            Kind kinds[4];
            inline void Face(Kind k) { if (k == Kind.First) { hits += 1; } if (k == Kind.Second) { hits += 2; } }
            """);

        Render(expanded).Should().Be("u8 $indexed_ref_0 = i | Kind $bound_0 = kinds[$indexed_ref_0] | if ($bound_0 == Kind.First) | if ($bound_0 == Kind.Second)");
    }

    [Fact]
    public void The_binding_records_the_argument_as_written_for_the_build_report()
    {
        var expanded = ExpandSingleValueCall("hits = Twice(a + b);").Should().BeOfType<BoundArgumentsExpressionSyntax>().Subject;
        var local = expanded.Bindings.OfType<DeclarationSyntax>().Single();

        local.CompilerStorage!.Construct.Should().Be("a + b");
        local.CompilerStorage.Reason.Should().Be("argument for Twice parameter v, read more than once, evaluated once where it is first read");
    }

    // #4656: an argument that spells a write is judged as one that calls a function that writes: bound where the body
    // reads it twice, read in place where the body reads it once and first.
    [Theory]
    [InlineData("v + v", true)]
    [InlineData("v + 1", false)]
    public void A_value_helper_passing_a_write_to_another_binds_it_without_RS1109_unless_it_is_read_once_and_first(string body, bool bound)
    {
        var source = $$"""
                     struct Counter { u8 calls; }
                     inline u8 Inner(u8 v) => {{body}};
                     u8 Four(ref Counter c) => Inner(c.calls = c.calls + 1) + 2;
                     void Main() {
                         Counter c;
                         u8 total = Four(ref c);
                     }
                     """;
        var program = Finalized(source);
        var functions = LanguageFrontend.FunctionsByName(program);
        var main = functions["Main"];
        var call = main.Block.Statements.OfType<DeclarationSyntax>().Last().Initialization.Value.Should().BeOfType<FunctionCall>().Subject;
        var expandedFour = LanguageFrontend.ExpandValueHelper(functions[call.Name], call, functions);
        while (expandedFour is CastSyntax cast) expandedFour = cast.Expression;
        var innerCall = ((BinaryExpressionSyntax)expandedFour).Left.Should().BeOfType<FunctionCall>().Subject;
        var expandedInner = LanguageFrontend.ExpandValueHelper(functions[innerCall.Name], innerCall, functions);

        LanguageFrontend.SourceText(expandedInner).Should().Contain("c.calls = c.calls + 1");
        LanguageFrontend.SourceText(expandedInner).Contains("$bound_0").Should().Be(bound);
    }

    // An argument that calls a function reading a variable is held at the call when the body first writes that
    // variable, whichever part of it, itself or through a call (#4656).
    [Theory]
    [InlineData("point.y = 1;", "i16 $bound_0 = ReadX() | point.y = 1 | hits = $bound_0")]
    [InlineData("cells[0] = 1;", "cells[0] = 1 | hits = ReadX()")]
    [InlineData("point.x = 1;", "i16 $bound_0 = ReadX() | point.x = 1 | hits = $bound_0")]
    [InlineData("Clear(ref point);", "i16 $bound_0 = ReadX() | Clear(ref point) | hits = $bound_0")]
    public void An_argument_that_calls_is_held_at_the_call_only_when_the_body_first_writes_a_variable_its_function_reads(string write, string expected)
    {
        var expanded = ExpandSingleStatementCall(
            "Store(ReadX());",
            $$"""
            i16 ReadX() => point.x;
            void Clear(ref Point target) { target.x = 0; }
            void Store(i16 v) { {{write}} hits = v; }
            """);

        Render(expanded).Should().Be(expected);
    }

    // An argument that calls on one part of a variable is held at the call when the body first writes another part
    // of it: a call is judged by the variable (#4656).
    [Fact]
    public void An_argument_that_calls_on_a_part_of_a_variable_is_held_when_the_body_first_writes_another_part()
    {
        var expanded = ExpandSingleStatementCall(
            "Store(pair.first.Px());",
            """
            interface IFoe { pure i16 Px(); }
            struct Walker : IFoe { i16 x; pure i16 Px() => x; }
            struct Flyer : IFoe { i16 x; pure i16 Px() => x + 1; }
            union Foe(Walker, Flyer) : IFoe;
            struct Pair { Foe first; i16 second; }
            Pair pair;
            void Store(i16 v) { pair.second = 1; hits = v; }
            """);

        Render(expanded).Should().StartWith("i16 $bound_0 = pair.first.").And.EndWith(" | pair.second = 1 | hits = $bound_0");
    }

    [Fact]
    public void A_compile_time_parameter_stays_substituted_rather_than_bound_in_a_local()
    {
        var source = """
                     pure extern u8 sprite_width(u8 id);
                     extern void query(u8 width);
                     inline void Probe(u8 width) { query(width); query(width); }
                     void Main() { Probe(sprite_width(1)); }
                     """;
        var parsed = Parse(source);
        var binding = LanguageFrontend.Bind(parsed);
        var frontend = LanguageFrontend.WithCompileTimeParameters(f => f.Name == "query" ? ["width"] : []);
        var prepared = frontend.PrepareAuthoredProgram(parsed, binding);
        var finalized = frontend.FinalizeGeneratedProgram(prepared.Program, binding).Program;
        var functions = LanguageFrontend.FunctionsByName(finalized);
        var call = functions["Main"].Block.Statements.OfType<ExpressionStatementSyntax>().Single().Expression.Should().BeOfType<FunctionCall>().Subject;
        var expanded = LanguageFrontend.ExpandStatementHelper(functions[call.Name], call, functions: functions);

        Render(expanded).Should().Be("query(sprite_width(1)) | query(sprite_width(1))");
    }

    [Theory]
    [InlineData("hits = DefBoth(i);", "(i16 $bound_1 = cells[i] + 1; i16 $bound_2 = $bound_1 + $bound_1; (i16)($bound_2 + $bound_2))")]
    [InlineData("hits = DefMixed(i);", "(i16 $bound_1 = cells[i] + 1; i16 $bound_2 = $bound_1 + 2; (i16)($bound_2 + $bound_2 + $bound_1))")]
    [InlineData("hits = ArgDef(cells[i] + 1);", "(i16 $bound_0 = cells[i] + 1; i16 $bound_1 = $bound_0 + $bound_0; (i16)($bound_1 + $bound_1))")]
    public void Omitted_defaults_referencing_earlier_parameters_or_defaults_bind_them_once(string statement, string expected)
    {
        var expanded = ExpandSingleValueCall(
            statement,
            """
            inline i16 DefBoth(u8 k, i16 a = cells[k] + 1, i16 b = a + a) => b + b;
            inline i16 DefMixed(u8 k, i16 a = cells[k] + 1, i16 b = a + 2) => (b + b) + a;
            inline i16 ArgDef(i16 a, i16 b = a + a) => b + b;
            """);

        LanguageFrontend.SourceText(expanded).Should().Be(expected);
    }

    [Fact]
    public void Named_constants_passed_inside_a_class_method_stay_unsubstituted_for_constant_folding()
    {
        var source = """
                     static class Config { const i16 Speed = 3; }
                     enum Mode { Idle, One, Fast }
                     struct Climber
                     {
                         i16 y;
                         inline i16 Step(i16 speed, Mode mode) { y += 1; return y * speed * (i16)mode; }
                         void Update() { i16 next = Step(Config.Speed, Mode.Fast); i16 next2 = Step(Config.Speed + 1, Mode.Fast); y = next + next2; }
                     }
                     void Main() { Climber c; c.y = 2; c.Update(); }
                     """;
        var program = Finalized(source);
        var update = program.Functions.Single(f => f.Name.EndsWith("Update", StringComparison.Ordinal));
        var declarations = update.Block.Statements.OfType<DeclarationSyntax>().ToList();

        declarations.Should().NotContain(d => d.Name.StartsWith("$bound_", StringComparison.Ordinal));
    }

    [Fact]
    public void Expanding_a_deep_non_constant_expression_does_not_refold_at_every_level()
    {
        var terms = string.Join(" + ", Enumerable.Repeat("1", 100));
        var program = Finalized($$"""
            i16 hits;
            inline void Warm(i16 v) { hits = v + 1; }
            inline void Deep(i16 v) { hits = v + {{terms}}; }
            void Main() {
                i16 a = 4;
                Warm(a);
                Deep(a);
            }
            """);
        var functions = LanguageFrontend.FunctionsByName(program);
        var calls = functions["Main"].Block.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(statement => (FunctionCall)statement.Expression)
            .ToList();
        var warmCall = calls[0];
        var deepCall = calls[1];

        // Warm up JIT on the small helper so the measurement covers only the deep expansion's work.
        LanguageFrontend.ExpandStatementHelper(functions[warmCall.Name], warmCall, functions: functions);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var expanded = LanguageFrontend.ExpandStatementHelper(functions[deepCall.Name], deepCall, functions: functions);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        expanded.Statements.Should().NotBeEmpty();
        Assert.True(
            allocated <= 512L << 10,
            $"Expanding a depth-100 non-constant expression allocated {allocated >> 10} KB, over the 512 KB linear budget.");
    }

    [Fact]
    public void Asking_whether_a_non_constant_expression_has_a_value_stays_cheap()
    {
        var terms = string.Join(" + ", Enumerable.Repeat("1", 40));
        var parsed = Parse($$"""
            void Main() {
                i16 a = 4;
                i16 warm = a + 1;
                i16 deep = a + {{terms}};
            }
            """);
        var binding = LanguageFrontend.Bind(parsed);
        var declarations = parsed.Functions.Single(f => f.Name == "Main").Block.Statements.OfType<DeclarationSyntax>().ToList();
        var warm = declarations[1].Initialization.Value;
        var deep = declarations[2].Initialization.Value;

        Assert.Null(LanguageFrontend.ConstantValue(warm, binding));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 500; i++)
        {
            Assert.Null(LanguageFrontend.ConstantValue(deep, binding));
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(
            allocated <= 256L << 10,
            $"500 constant-value checks on a depth-40 non-constant expression allocated {allocated >> 10} KB, over the 256 KB budget.");
    }

    [Theory]
    [InlineData("WrapDiv(200, 100);", 151)]
    [InlineData("PickConst(true, a);", 6)]
    [InlineData("SameTag(\"go\");", 2)]
    [InlineData("SameTag(\"no\");", 1)]
    [InlineData("Flip(false);", 1)]
    [InlineData("Flip(true);", 0)]
    public void Statement_expansion_folds_constant_operations(string statement, int expected)
    {
        var expanded = ExpandSingleStatementCall(
            statement,
            """
            inline void WrapDiv(u8 x, u8 y) { hits = (i16)((u16)((x + y) / 2) + 1); }
            inline void PickConst(bool flag, i16 fallback) { hits = (flag ? 5 : fallback) + 1; }
            inline void SameTag(string tag) { hits = (tag == "go" ? 1 : 0) + 1; }
            inline void Flip(bool flag) { hits = (i16)(!flag); }
            """);

        var assigned = expanded.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(s => s.Expression)
            .OfType<AssignmentSyntax>()
            .Single()
            .Right;
        LanguageFrontend.ConstantValue(assigned).Should().Be(expected);
        // The inner operation itself folded to a literal (not left as an unreduced binary/unary tree).
        var inner = assigned is CastSyntax cast ? cast.Expression : assigned;
        inner.Should().BeOfType<ConstantSyntax>();
    }

    [Fact]
    public void Statement_expansion_selects_constant_conditional_arm_inside_runtime_operation_and_keeps_writes()
    {
        var selected = ExpandSingleStatementCall(
            "PickRuntime(true, a, b);",
            "inline void PickRuntime(bool flag, i16 fallback, i16 add) { hits = (flag ? 5 : fallback) + add; }");
        Render(selected).Should().Be("hits = 5 + b");

        var withWrite = ExpandSingleStatementCall(
            "KeepWrite(true);",
            "inline void KeepWrite(bool flag) { hits = (flag ? 5 : (hits = 2)) + 1; }");
        var assigned = withWrite.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(s => s.Expression)
            .OfType<AssignmentSyntax>()
            .Single()
            .Right;
        assigned.Should().BeOfType<BinaryExpressionSyntax>()
            .Which.Left.Should().BeOfType<ConditionalExpressionSyntax>();
    }

    // #181: a struct passed by value is copied before a later argument that may write it, but one with a struct inside has
    // no copy yet, so the call is reported rather than given what the later argument left.
    [Fact]
    public void A_nested_struct_passed_before_a_call_that_may_write_it_is_reported()
    {
        const string helpers =
            """
            struct Body { Point at; i16 mass; }
            Body body;
            i16 Grow() { hits += 1; body.mass = 9; return 2; }
            i16 Weigh(Body b, i16 v) => b.mass + v;
            i16 Weighed(ref Body b) => Weigh(b, Grow());
            """;
        var source = Source("hits = Weighed(ref body);", helpers);

        DiagnosticAssert.Throws(() => Finalized(source), DiagnosticCodes.ArgumentEvaluationOrder, source, "b");
    }

    private static ExpressionSyntax ExpandSingleValueCall(string statement, string helpers = "")
    {
        var program = Finalized(Source(statement, helpers));
        var functions = LanguageFrontend.FunctionsByName(program);
        var main = functions["Main"];
        var call = main.Block.Statements.Last() switch
        {
            ExpressionStatementSyntax { Expression: AssignmentSyntax { Right: FunctionCall c } } => c,
            IfElseSyntax { Condition: FunctionCall c } => c,
            var other => throw new InvalidOperationException(other.GetType().Name),
        };
        return LanguageFrontend.ExpandValueHelper(functions[call.Name], call, functions);
    }

    private static BlockSyntax ExpandSingleStatementCall(string statement, string helpers = "")
    {
        var program = Finalized(Source(statement, helpers));
        var functions = LanguageFrontend.FunctionsByName(program);
        var main = functions["Main"];
        var call = main.Block.Statements.Last().Should().BeOfType<ExpressionStatementSyntax>().Subject.Expression.Should().BeOfType<FunctionCall>().Subject;
        return LanguageFrontend.ExpandStatementHelper(functions[call.Name], call, functions: functions);
    }

    private static ProgramSyntax Finalized(string source) => Prepared.Finalized(Parse(source)).Program;

    private static string Source(string statement, string helpers = "") =>
        $$"""
              struct Point { i16 x; i16 y; }
              enum Kind { First, Second }
              Point point;
              i16 cells[4];
              u8 bytes[4];
              i16 hits;
              {{Helpers}}
              {{helpers}}
              void Main() {
                  i16 a = 4;
                  i16 b = 6;
                  u8 i = 1;
                  u8 kind = 1;
                  bool on = true;
                  hits = 0;
                  {{statement}}
              }
              """;

    private static string Render(BlockSyntax block) =>
        string.Join(" | ", block.Statements.Select(statement => statement switch
        {
            DeclarationSyntax { Initialization.HasValue: false } declaration => $"{declaration.Type} {declaration.Name}",
            DeclarationSyntax declaration => $"{declaration.Type} {declaration.Name} = {LanguageFrontend.SourceText(declaration.Initialization.Value)}",
            ExpressionStatementSyntax expression => LanguageFrontend.SourceText(expression.Expression),
            IfElseSyntax ifElse => $"if ({LanguageFrontend.SourceText(ifElse.Condition)})",
            _ => statement.GetType().Name,
        }));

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
