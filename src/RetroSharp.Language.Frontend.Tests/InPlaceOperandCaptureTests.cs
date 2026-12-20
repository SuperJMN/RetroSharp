using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

// #1358: an argument that reaches an operand a call reads in place is stored once in a local declared just before
// the statement that evaluates the call, wherever in that statement the call is evaluated once; where it is evaluated
// conditionally or on each pass of a loop the argument is reported instead. The policy here plays the SDK: `probe`
// reads its first argument in place when it is a variable, a field, an element with a constant index or a
// constant, and `offset` reads it in place also plus or minus a constant, as the SDK readers do.
public sealed class InPlaceOperandCaptureTests
{
    private const string Externs = """
                                   extern i16 probe(i16 x, i16 y);
                                   extern i16 offset(i16 x);
                                   """;

    [Theory]
    [InlineData("i16 hit = probe(a + b, a);", "i16 $in_place_operand_0 = a + b | i16 hit = probe($in_place_operand_0, a)")]
    [InlineData("hits = hits + probe(a + b, a);", "i16 $in_place_operand_0 = a + b | hits = hits + probe($in_place_operand_0, a)")]
    [InlineData("if (probe(a * 2, a) > 0) { hits = 1; }", "i16 $in_place_operand_0 = a * 2 | if (probe($in_place_operand_0, a) > 0)")]
    [InlineData("if (probe(a + 1, a) > 0 && probe(b, a) > 0) { hits = 1; }", "i16 $in_place_operand_0 = a + 1 | if ((probe($in_place_operand_0, a) > 0) && (probe(b, a) > 0))")]
    [InlineData("hits = probe(probe(a + 1, b) + 2, b);", "i16 $in_place_operand_0 = a + 1 | i16 $in_place_operand_1 = probe($in_place_operand_0, b) + 2 | hits = probe($in_place_operand_1, b)")]
    [InlineData("hits = probe((u8)(a + 1), b);", "i16 $in_place_operand_0 = a + 1 | hits = probe((u8)$in_place_operand_0, b)")]
    [InlineData("hits = offset(a + 1) + offset(a - 2) + probe(a, 1);", "hits = offset(a + 1) + offset(a - 2) + probe(a, 1)")]
    [InlineData("hits = offset(a * 2);", "i16 $in_place_operand_0 = a * 2 | hits = offset($in_place_operand_0)")]
    [InlineData("hits = Hits(a + b);", "i16 $in_place_operand_0 = a + b | hits = Hits($in_place_operand_0)")]
    [InlineData("hits = Hits(b) + Above(a);", "hits = Hits(b) + Above(a)")]
    [InlineData("hits = Above(a + 1);", "i16 $in_place_operand_0 = a + 1 | hits = Above($in_place_operand_0)")]
    public void An_argument_evaluated_once_is_stored_just_before_its_statement(string statement, string expected)
    {
        RenderMain(Capture(statement)).Should().Be($"i16 a = 4 | i16 b = 6 | i16 hits = 0 | {expected}");
    }

    [Fact]
    public void A_returned_argument_is_stored_before_the_return()
    {
        var program = Capture("hits = Probed(a);", "i16 Probed(i16 v) { i16 w = v; return probe(w + 1, w); }");

        Render(program.Functions.Single(function => function.Name == "Probed").Block)
            .Should().Be("i16 w = v | i16 $in_place_operand_0 = w + 1 | return probe($in_place_operand_0, w)");
    }

    // A loop evaluates such an argument again on each pass, after its body, so it binds in place via
    // BoundArgumentsExpressionSyntax (#2987), under a condition too.
    [Theory]
    [InlineData("do { hits = 1; } while (probe(a + 1, a) > 0);")]
    [InlineData("do { hits = 1; } while (hits > 0 && probe(a + 1, a) > 0);")]
    [InlineData("for (i16 i = 0; i < 4; i = i + probe(a + 1, a)) { hits = 1; }")]
    public void An_argument_evaluated_repeatedly_binds_in_place(string statement)
    {
        var program = Capture(statement);
        var main = program.Functions.Single(function => function.Name == "Main");
        var loop = main.Block.Statements.Last();
        var expr = loop switch
        {
            DoWhileSyntax doWhile => doWhile.Condition,
            ForSyntax forLoop => forLoop.Increment.Value,
            _ => throw new InvalidOperationException(loop.GetType().Name),
        };

        expr.Should().BeOfType<BoundArgumentsExpressionSyntax>();
        LanguageFrontend.SourceText(expr).Should().Contain("$in_place_operand_0");
    }

    [Fact]
    public void A_range_start_is_stored_before_the_loop()
    {
        RenderMain(Capture("for (i16 i in probe(a * 2, a)..10) { hits = i; }"))
            .Should().Be("i16 a = 4 | i16 b = 6 | i16 hits = 0 | i16 $in_place_operand_0 = a * 2 | RangeForSyntax");
    }

    // #1885: what the statement evaluates before the call and writes what the stored argument reads is stored before
    // it too, so both run in source order: an assignment, or a value with one inside it, such as a value helper that
    // returns one, an operator, a cast or a call's arguments, is stored whole, as the targets evaluate an assignment as
    // a value (#4015); a write after the call, or to a variable the argument does not read, or to a helper's own local,
    // leaves the statement as it is.
    [Theory]
    [InlineData("hits = (b = 2) + probe(a + b, a);", "i16 $in_place_operand_0 = b = 2 | i16 $in_place_operand_1 = a + b | hits = $in_place_operand_0 + probe($in_place_operand_1, a)")]
    [InlineData("hits = Bump() + probe(g * 2, a);", "i16 $in_place_operand_0 = Bump() | i16 $in_place_operand_1 = g * 2 | hits = $in_place_operand_0 + probe($in_place_operand_1, a)")]
    [InlineData("hits = (b = 2) + probe(a * 2, a);", "i16 $in_place_operand_0 = a * 2 | hits = (b = 2) + probe($in_place_operand_0, a)")]
    [InlineData("hits = probe(g * 2, a) + Bump();", "i16 $in_place_operand_0 = g * 2 | hits = probe($in_place_operand_0, a) + Bump()")]
    [InlineData("Note(probe(a * 2, a));", "i16 $in_place_operand_0 = a * 2 | Note(probe($in_place_operand_0, a))")]
    [InlineData("hits = Add((b = 2) * 3, probe(a + b, a));", "i16 $in_place_operand_0 = (b = 2) * 3 | i16 $in_place_operand_1 = a + b | hits = Add($in_place_operand_0, probe($in_place_operand_1, a))")]
    [InlineData("hits = Add(Bump() * 2, probe(g * 2, a));", "i16 $in_place_operand_0 = Bump() * 2 | i16 $in_place_operand_1 = g * 2 | hits = Add($in_place_operand_0, probe($in_place_operand_1, a))")]
    [InlineData("hits = (i16)(b = 2) + probe(a + b, a);", "i16 $in_place_operand_0 = (i16)(b = 2) | i16 $in_place_operand_1 = a + b | hits = $in_place_operand_0 + probe($in_place_operand_1, a)")]
    [InlineData("hits = (gs[g] = Bump()) + probe(g * 2, a);", "i16 $in_place_operand_0 = gs[g] = Bump() | i16 $in_place_operand_1 = g * 2 | hits = $in_place_operand_0 + probe($in_place_operand_1, a)")]
    [InlineData("hits = Add(Add(g = 2, 1), probe(g * 2, a));", "i16 $in_place_operand_0 = Add(g = 2, 1) | i16 $in_place_operand_1 = g * 2 | hits = Add($in_place_operand_0, probe($in_place_operand_1, a))")]
    public void A_write_the_statement_makes_before_a_stored_argument_is_stored_before_it(string statement, string expected)
    {
        RenderMain(Capture(statement, Writers)).Should().Be($"i16 a = 4 | i16 b = 6 | i16 hits = 0 | {expected}");
    }

    // A helper that returns a write at a narrower type gives the value its type holds (#2886), so the local that keeps
    // it ahead of the stored argument holds it at that type.
    [Fact]
    public void A_write_a_helper_returns_at_a_narrower_type_is_kept_at_that_type()
    {
        var finalized = Prepared.FinalizedUnprepared(Parse(Source("hits = Low() + probe(g * 2, a);", Writers))).Program;

        RenderMain(LanguageFrontend.CaptureInPlaceOperands(finalized, Policy)).Should().Be(
            "i16 a = 4 | i16 b = 6 | i16 hits = 0 | u8 $in_place_operand_0 = Low() | i16 $in_place_operand_1 = g * 2 | hits = $in_place_operand_0 + probe($in_place_operand_1, a)");
    }

    // The index of the element an assignment writes is evaluated before its value but is not a value of its own, so a
    // call or a write there that the stored argument reads cannot be ordered and is reported with what to write instead.
    [Theory]
    [InlineData("gs[Bump()] = probe(g * 2, a);", "'Bump()' before it, which the compiler cannot store ahead of it; store 'Bump()' in a local before the statement.", DiagnosticCodes.ArgumentEvaluationOrder, "Bump()")]
    [InlineData("gs[(g = g + 1)] = probe(g * 2, a);", "'g = g + 1' before it, a write whose value the compiler cannot hold ahead of it; make 'g = g + 1' a statement of its own before this one.", DiagnosticCodes.ArgumentEvaluationOrder, "g = g + 1")]
    public void A_write_the_compiler_cannot_store_ahead_of_a_stored_argument_is_reported(string statement, string reason, string code, string located)
    {
        var source = Source(statement, Writers);

        var error = DiagnosticAssert.Throws(() => CaptureSource(source), code, source, located);

        error.Message.Should().Be($"'g * 2' needs a local of its own to reach probe parameter x, but the statement evaluates {reason}");
    }

    // A write through a pointer before a stored argument has no local type to be held at, so it is reported as a write,
    // to be made a statement of its own.
    [Fact]
    public void A_write_through_a_pointer_before_a_stored_argument_is_reported_as_a_write()
    {
        var source = Source("hits = (*pg = 2) + probe(g * 2, a);", Writers);

        var error = DiagnosticAssert.Throws(() => CaptureSource(source), DiagnosticCodes.ArgumentEvaluationOrder, source, "*pg = 2");

        error.Message.Should().Contain("a write whose value the compiler cannot hold ahead of it").And.Contain("a statement of its own before this one");
    }

    [Fact]
    public void A_range_variable_named_like_a_parameter_does_not_hand_the_parameter_on()
    {
        var program = Capture("hits = Scan(a + b);", "i16 Scan(i16 v) { i16 sum = 0; for (i16 v in 0..3) { sum = sum + probe(v, 0); } return sum; }");

        RenderMain(program).Should().Be("i16 a = 4 | i16 b = 6 | i16 hits = 0 | hits = Scan(a + b)");
    }

    [Fact]
    public void A_function_main_never_calls_is_left_as_written()
    {
        var program = Capture("hits = 0;", "void Unused(i16 x) { while (probe(x * 2, 0) > 0) { } i16 h = probe(x * 3, 0); }");

        Render(program.Functions.Single(function => function.Name == "Unused").Block).Should().Be("WhileSyntax | i16 h = probe(x * 3, 0)");
    }

    [Fact]
    public void An_argument_in_a_value_helper_body_is_left_to_its_expansion_or_reported()
    {
        // The body must stay one expression: an argument that reads a parameter may be in place once the helper
        // expands with a constant, and one that reads none cannot get a local there.
        var program = Capture("hits = Shifted(1);", "inline i16 Shifted(i16 d) => offset(hits + d);");
        Render(program.Functions.Single(function => function.Name == "Shifted").Block).Should().Be("return offset(hits + d)");

        var doubledSource = Source("hits = Doubled();", "inline i16 Doubled() => offset(hits * 2);");
        var error = DiagnosticAssert.Throws(() => CaptureSource(doubledSource), DiagnosticCodes.ArgumentNotStorableFirst, doubledSource, "hits * 2");
        error.Message.Should().StartWith(
            "'hits * 2' needs a local of its own to reach offset parameter x, but it is written in the body of value helper 'Doubled', which is one expression");
    }

    // An argument in a value helper's body that reads its parameters is judged with each call's arguments: a constant
    // can make it one the operand reads in place, a variable cannot, and the error points at the body.
    [Fact]
    public void An_argument_a_value_helper_body_reads_from_its_parameters_is_judged_at_each_call()
    {
        const string helper = "inline i16 Twice(i16 x) => offset(x * 2);";
        ((Action)(() => Capture("hits = Twice(3);", helper))).Should().NotThrow();

        var source = Source("hits = Twice(a);", helper);
        var error = DiagnosticAssert.Throws(() => CaptureSource(source), DiagnosticCodes.InPlaceCapture, source, "x * 2");
        error.Message.Should().Be(
            "'x * 2' needs a local of its own to reach offset parameter x, but it is written in the body of value helper 'Twice', which is one expression, " +
            "and the call 'Twice(a)' makes it 'a * 2'; compute it before the call and pass it to the helper as a parameter.");
    }

    // A report quotes the argument, and what the statement evaluates before it, as their author wrote them, a class's
    // member as V.s.
    [Theory]
    [InlineData("hits = Doubled();", DiagnosticCodes.ArgumentNotStorableFirst, "V.s * 2", "'V.s * 2' needs a local of its own to reach offset parameter x, but it is written in the body of value helper 'Doubled'")]
    [InlineData("gs[V.Next()] = probe(g * 2, a);", DiagnosticCodes.ArgumentEvaluationOrder, "V.Next()", "'g * 2' needs a local of its own to reach probe parameter x, but the statement evaluates 'V.Next()' before it")]
    [InlineData("hits = Scaled(V.s);", DiagnosticCodes.InPlaceCapture, "V.s * p", "'V.s * p' needs a local of its own to reach offset parameter x, but it is written in the body of value helper 'Scaled', which is one expression, and the call 'Scaled(V.s)' makes it 'V.s * V.s'")]
    public void A_report_spells_a_class_member_as_written(string statement, string code, string located, string message)
    {
        var source = Source(statement, $"{Writers}\nstatic class V {{ static i16 s; static inline i16 Next() => g = g + 1; }}\ninline i16 Doubled() => offset(V.s * 2);\ninline i16 Scaled(i16 p) => offset(V.s * p);");
        var error = DiagnosticAssert.Throws(
            () => LanguageFrontend.CaptureInPlaceOperands(LanguageFrontend.LowerClasses(LanguageFrontend.Bind(Parse(source))), Policy),
            code,
            source,
            located);
        error.Message.Should().StartWith(message);
    }

    // #1540: an i8 variable, field or element that a 16-bit parameter widens with its sign reaches an operand read in
    // place as (i8) of it, the cast whose sign extension the operand reads, also through a helper that hands it on;
    // one stored in a local first, as an element with a runtime index is, keeps the cast around the local, and one
    // plus or minus a constant, which `offset` reads in place, is passed as (i8) of it plus or minus the constant. A
    // u8 one, a byte cast and a byte parameter keep their form, and so do an argument the call does not read in place
    // and one of an undeclared operation, whose parameter has no type. #1523: a byte expression stored in a local
    // takes the word parameter's type, as the call computes it at that width: c + 1 is -11 and u + 100 is 300, not
    // their low bytes. A byte parameter gives no type, so a + 1 keeps the width a has passed alone, and under a byte
    // cast an expression let cannot type, i16 + u16, takes the parameter's type.
    [Theory]
    [InlineData("hits = probe(c, a);", "hits = probe((i8)c, a)")]
    [InlineData("hits = probe(p.y, a);", "hits = probe((i8)p.y, a)")]
    [InlineData("hits = probe(ps[1].y, a);", "hits = probe((i8)ps[1].y, a)")]
    [InlineData("hits = probe(cs[1], a);", "hits = probe((i8)cs[1], a)")]
    [InlineData("hits = probe((i16)c, a);", "hits = probe((i8)(i16)c, a)")]
    [InlineData("hits = Hits(c);", "hits = Hits((i8)c)")]
    [InlineData("hits = offset(c);", "hits = offset((i8)c)")]
    [InlineData("hits = probe(u, a);", "hits = probe(u, a)")]
    [InlineData("hits = probe((u8)c, a);", "hits = probe((u8)c, a)")]
    [InlineData("hits = probe(c + 1, a);", "i16 $in_place_operand_0 = c + 1 | hits = probe($in_place_operand_0, a)")]
    [InlineData("hits = probe(u + 100, a);", "i16 $in_place_operand_0 = u + 100 | hits = probe($in_place_operand_0, a)")]
    [InlineData("hits = Narrow(a + 1);", "i16 $in_place_operand_0 = a + 1 | hits = Narrow($in_place_operand_0)")]
    [InlineData("hits = probe((u8)(a + w), a);", "i16 $in_place_operand_0 = a + w | hits = probe((u8)$in_place_operand_0, a)")]
    [InlineData("hits = probe(a, c);", "hits = probe(a, c)")]
    [InlineData("hits = Narrow(c);", "hits = Narrow(c)")]
    [InlineData("hits = probe(cs[u], a);", "i8 $in_place_operand_0 = cs[u] | hits = probe((i8)$in_place_operand_0, a)")]
    [InlineData("hits = offset(c + 4);", "hits = offset((i8)c + 4)")]
    [InlineData("hits = offset(4 + p.y);", "hits = offset(4 + (i8)p.y)")]
    [InlineData("hits = offset(c - 4);", "hits = offset((i8)c - 4)")]
    [InlineData("hits = offset(u + 4);", "hits = offset(u + 4)")]
    public void An_i8_argument_a_word_parameter_widens_reaches_its_operand_as_an_i8_cast(string statement, string expected)
    {
        RenderMain(CaptureSigned(statement)).Should().Be($"i16 a = 4 | i16 b = 6 | i16 hits = 0 | i8 c = -12 | u8 u = 200 | u16 w = 8 | {expected}");
    }

    [Fact]
    public void An_i8_argument_in_a_loop_condition_reaches_its_operand_as_an_i8_cast()
    {
        var loop = CaptureSigned("while (probe(c, a) > 0) { hits = 1; }")
            .Functions.Single(function => function.Name == "Main").Block.Statements.OfType<WhileSyntax>().Single();

        LanguageFrontend.SourceText(loop.Condition).Should().Be("probe((i8)c, a) > 0");
    }

    // A report quotes the argument as the caller wrote it, without the cast that keeps its sign.
    [Fact]
    public void An_i8_argument_that_cannot_get_a_local_is_reported_as_written()
    {
        var source = SignedSource("hits = Read();", "u8 idx;\ninline i16 Read() => probe(cs[idx], 0);");
        var error = DiagnosticAssert.Throws(() => CaptureSource(source), DiagnosticCodes.ArgumentNotStorableFirst, source, "cs[idx]");

        error.Message.Should().StartWith(
            "'cs[idx]' needs a local of its own to reach probe parameter x, but it is written in the body of value helper 'Read'");
    }

    // A write cannot be stored in a local ahead of the call's other arguments, so it is reported at the argument.
    [Fact]
    public void An_argument_that_writes_a_variable_is_reported_at_the_argument()
    {
        var source = Source("hits = probe(g = g + 1, a);", Writers);

        var error = DiagnosticAssert.Throws(() => CaptureSource(source), DiagnosticCodes.InPlaceCapture, source, "g = g + 1");

        error.Message.Should().StartWith("'g = g + 1' writes a variable, so it cannot be stored in a local for probe parameter x");
    }

    // An enum value is stored like any scalar: in a local of the enum parameter it is passed to, which converts it as
    // the call would, a cast to the enum included, or else in a local of the type let gives it.
    [Theory]
    [InlineData("hits = Marked((Fx)(a + 1));", "Fx $in_place_operand_0 = (Fx)(a + 1) | hits = Marked($in_place_operand_0)")]
    [InlineData("hits = Marked(fxs[a]);", "Fx $in_place_operand_0 = fxs[a] | hits = Marked($in_place_operand_0)")]
    [InlineData("hits = Narrow(fxs[a]);", "Fx $in_place_operand_0 = fxs[a] | hits = Narrow($in_place_operand_0)")]
    public void An_enum_argument_is_stored_in_a_local_of_its_enum(string statement, string expected)
    {
        var program = Capture(statement, "enum Fx { Off, On, Bright }\nFx fxs[2];\ninline i16 Marked(Fx f) => probe(f, 0);\ninline i16 Narrow(u8 x) => probe(x, 0);");

        RenderMain(program).Should().Be($"i16 a = 4 | i16 b = 6 | i16 hits = 0 | {expected}");
    }

    private const string Writers = "i16 g = 1;\ni16 gs[2];\nptr<i16> pg;\ninline i16 Bump() => g = g + 1;\ninline u8 Low() => g = g + 1;\ninline i16 Add(i16 p, i16 q) => p + q;\nvoid Note(i16 v) { i16 a = 0; a = v; g = a; }";

    private static ProgramSyntax CaptureSigned(string statement) => CaptureSource(SignedSource(statement));

    private static string SignedSource(string statement, string helpers = "") =>
        Source(
            "i8 c = -12; u8 u = 200; u16 w = 8; " + statement,
            "struct P { i8 y; }\nP p;\nP ps[2];\ni8 cs[2];\ninline i16 Narrow(u8 x) => probe(x, 0);\n" + helpers);

    private static ProgramSyntax Capture(string statement, string helpers = "") => CaptureSource(Source(statement, helpers));

    private static string Source(string statement, string helpers = "") =>
        $$"""
              {{Externs}}
              inline i16 Hits(i16 x) => probe(x, 0);
              inline i16 Above(i16 y) => offset(y - 1);
              {{helpers}}
              void Main() {
                  i16 a = 4;
                  i16 b = 6;
                  i16 hits = 0;
                  {{statement}}
              }
              """;

    private static ProgramSyntax CaptureSource(string source) =>
        LanguageFrontend.CaptureInPlaceOperands(Parse(source), Policy);

    private static Func<ExpressionSyntax, bool>? Policy(string callee, FunctionSyntax declaration, int slot) =>
        (callee, declaration.IsExtern, slot) switch
        {
            ("probe", true, 0) => Stored,
            ("offset", true, 0) => expression =>
                Stored(expression)
                || expression is BinaryExpressionSyntax { Operator.Symbol: "+" or "-", Right: ConstantSyntax } binary && Stored(binary.Left)
                || expression is BinaryExpressionSyntax { Operator.Symbol: "+", Left: ConstantSyntax } sum && Stored(sum.Right),
            _ => null,
        };

    private static bool Stored(ExpressionSyntax expression) =>
        expression is IdentifierSyntax or ConstantSyntax or MemberAccessSyntax or IndexExpressionSyntax { Index: ConstantSyntax }
        || expression is CastSyntax cast && Stored(cast.Expression);

    private static string RenderMain(ProgramSyntax program) =>
        Render(program.Functions.Single(function => function.Name == "Main").Block);

    private static string Render(BlockSyntax block) =>
        string.Join(" | ", block.Statements.Select(statement => statement switch
        {
            DeclarationSyntax { Initialization.HasValue: false } declaration => $"{declaration.Type} {declaration.Name}",
            DeclarationSyntax declaration => $"{declaration.Type} {declaration.Name} = {LanguageFrontend.SourceText(declaration.Initialization.Value)}",
            ExpressionStatementSyntax expression => LanguageFrontend.SourceText(expression.Expression),
            IfElseSyntax ifElse => $"if ({LanguageFrontend.SourceText(ifElse.Condition)})",
            ReturnSyntax returned => $"return {LanguageFrontend.SourceText(returned.Expression.Value)}",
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
