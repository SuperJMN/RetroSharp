using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class InlineValueStatementLowererTests
{
    [Fact]
    public void Direct_result_calls_are_erased_with_unique_capture_and_local_names()
    {
        const string source = """
                              struct State { u8 value; }
                              inline bool Try(ref State state, u8 amount)
                              {
                                  u8 fresh = amount;
                                  if (state.value == 0) { state.value = fresh; }
                                  return state.value == fresh;
                              }
                              void Main()
                              {
                                  State states[2];
                                  u8 index = 1;
                                  bool first = Try(ref states[index], 7);
                                  bool second = false;
                                  second = Try(amount: 8, state: ref states[index]);
                              }
                              """;

        var lowered = Lower(source);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");
        var declarations = DescendantStatements(main.Block).OfType<DeclarationSyntax>().ToList();

        Assert.DoesNotContain(DescendantExpressions(main.Block), expression => expression is FunctionCall { Name: "Try" });
        Assert.DoesNotContain(declarations, declaration => declaration.CompilerStorage?.Construct.StartsWith("Try(", StringComparison.Ordinal) == true);
        Assert.Contains(declarations, declaration => declaration.Name == "$indexed_ref_0_0");
        Assert.Contains(declarations, declaration => declaration.Name == "$indexed_ref_1_0");
        Assert.Contains(declarations, declaration => declaration.Name == "$substitution_Try_0_0_fresh");
        Assert.Contains(declarations, declaration => declaration.Name == "$substitution_Try_1_0_fresh");
        Assert.Contains(
            DescendantExpressions(main.Block).OfType<AssignmentSyntax>(),
            assignment => assignment.Left is IdentifierLValue { Identifier: "first" });
        Assert.Contains(
            DescendantExpressions(main.Block).OfType<AssignmentSyntax>(),
            assignment => assignment.Left is IdentifierLValue { Identifier: "second" });
    }

    // A parameter is not a local the expansion fills, so the value is stored in compiler storage the report lists
    // (#1366).
    [Fact]
    public void A_value_assigned_to_a_parameter_is_stored_in_compiler_storage()
    {
        var lowered = Lower("inline u8 Bump() { u8 fresh = 1; return fresh; } void Award(u8 points) { points = Bump(); } void Main() { Award(0); }");
        var award = Assert.Single(lowered.Functions, function => function.Name == "Award");

        Assert.DoesNotContain(DescendantExpressions(award.Block), expression => expression is FunctionCall { Name: "Bump" });
        Assert.Contains(
            DescendantStatements(award.Block).OfType<DeclarationSyntax>(),
            declaration => declaration.CompilerStorage is { Construct: "Bump()" });
    }

    // An inline helper whose one returned expression holds a value computed by statements computes it with
    // statements of its own, wherever it is called (#1366).
    [Theory]
    [InlineData("inline u8 Roll(ref Counter counter) { return Next(ref counter); }")]
    [InlineData("inline u8 Roll(ref Counter counter) { return Next(ref counter) + 1; }")]
    [InlineData("inline u8 Roll(ref Counter counter) => Next(ref counter) + 1;")]
    public void A_helper_returning_a_value_computed_by_statements_computes_it_with_statements(string helper)
    {
        var lowered = Lower($$"""
                             struct Counter { u8 calls; }
                             inline u8 Next(ref Counter counter) { counter.calls += 1; return counter.calls; }
                             {{helper}}
                             void Main() { Counter counter = { calls: 0 }; u8 rolled = 1 + Roll(ref counter); }
                             """);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");

        Assert.DoesNotContain(DescendantExpressions(main.Block), expression => expression is FunctionCall { Name: "Next" or "Roll" });
    }

    // A value helper's copy ends where its body returns (#2986). What follows a guard goes into the guard's other branch,
    // so the copy keeps no flag; a return in a loop that code follows leaves a flag of the compiler's, which the build
    // report lists at the call. A body returns on every path through an if and its else, a switch and its default, and
    // an endless loop that no break of its own leaves.
    [Theory]
    [InlineData("if (v > 200) { return 200; } return v;", 0)]
    [InlineData("if (v > 200) { return 200; } else if (v > 100) { return 100; } return v;", 0)]
    [InlineData("u8 r = v; if (r < 100) { r = r + 1; } else { return 100; } return r;", 0)]
    [InlineData("for (u8 i = 0; i < 4; i++) { if (i == v) { return i; } } return 9;", 1)]
    [InlineData("if (v > 200) { return 200; } else { return v; }", 0)]
    [InlineData("switch (v) { case 1 { return 5; } default { return v; } }", 0)]
    [InlineData("u8 i = 0; while (true) { for (u8 j = 0; j < 2; j++) { if (j == v) { break; } } i++; if (i > v) { return i; } }", 0)]
    [InlineData("u8 i = 0; do { i++; if (i > v) { return i; } } while (true);", 0)]
    [InlineData("u8 i = 0; for (;;) { i++; if (i > v) { return i; } }", 0)]
    public void An_early_return_keeps_a_flag_only_where_code_follows_a_return_that_may_not_run(string body, int flags)
    {
        var lowered = Lower($"inline u8 Pick(u8 v) {{ {body} }} void Main() {{ u8 a = 3; u8 b = Pick(a); }}");
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");

        Assert.Equal(
            Enumerable.Repeat("Pick(a)", flags),
            DescendantStatements(main.Block).OfType<DeclarationSyntax>()
                .Select(declaration => declaration.CompilerStorage)
                .Where(origin => origin?.Reason == "whether Pick has returned, so its copy skips what follows the return")
                .Select(origin => origin!.Construct));
    }

    [Theory]
    [InlineData("const bool Forever = true;", "while (Forever) { if (v > 0) { return v; } return 0; }")]
    [InlineData("const bool Forever = true;", "do { if (v > 0) { return v; } return 0; } while (Forever);")]
    [InlineData("const bool Forever = true;", "for (; Forever; ) { if (v > 0) { return v; } return 0; }")]
    [InlineData("static class Flags { const bool Forever = true; }", "while (Flags.Forever) { return v; }")]
    [InlineData("enum Mode { On = 1 }", "while (Mode.On != 0) { return v; }")]
    [InlineData("struct Box { u8 a; }", "while (sizeof(Box) > 0) { return v; }")]
    [InlineData("struct Box { u8 a; u8 b; }", "while (offsetof(Box, b) == 1) { return v; }")]
    [InlineData("const u8 Flags[2] = [1, 0];", "while (Flags[0] != 0) { return v; }")]
    [InlineData("const bool Forever = true;", "while (Forever ? true : false) { return v; }")]
    [InlineData("const bool Forever = true; u8 Probe() { return 1; }", "while (Forever || Probe() == 1) { return v; }")]
    [InlineData("const bool Forever = true;", "if (v == 0) { while (Forever) { return 1; } } return v;")]
    public void A_loop_over_a_named_constant_true_returns_on_every_path(string declarations, string body)
    {
        var lowered = Lower($$"""
                              {{declarations}}
                              inline u8 Pick(u8 v) { {{body}} }
                              void Main() { u8 a = 3; u8 b = 1 + Pick(a); }
                              """);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");

        Assert.DoesNotContain(DescendantExpressions(main.Block), expression => expression is FunctionCall { Name: "Pick" });
        Assert.DoesNotContain(
            DescendantStatements(main.Block).OfType<DeclarationSyntax>(),
            declaration => declaration.CompilerStorage?.Reason == "whether Pick has returned, so its copy skips what follows the return");
    }

    // An argument the helper reads after writing through a ref parameter is held at the call when that write can
    // reach it: any element of an array may be another, but a field of one is never a different field (#2785).
    [Theory]
    [InlineData("items[j].pos.v", true)]
    [InlineData("items[j].vel.v", false)]
    public void An_argument_is_held_when_the_helpers_earlier_write_reaches_its_storage(string argument, bool held)
    {
        var lowered = Lower($$"""
                             struct In { u8 v; }
                             struct Body { In pos; In vel; }
                             inline u8 Set(ref In dst, u8 v) { dst.v = 1; return v; }
                             void Main() { Body items[2]; u8 i = 0; u8 j = 1; u8 read = Set(ref items[i].pos, {{argument}}); }
                             """);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");

        Assert.Equal(
            held,
            DescendantStatements(main.Block).OfType<DeclarationSyntax>()
                .Any(declaration => declaration.CompilerStorage?.Construct == argument));
    }

    // A function nothing calls is never compiled, so a value it could not store does not fail the build (#1366).
    [Theory]
    [InlineData("void Unused() { do { } while (Bump() < 9); }")]
    [InlineData("void Unused(u8 p) { for (p = Bump(); p < 5; p++) { } }")]
    [InlineData("void Unused() { for (u8 i = Bump(); i < 5; i++) { } }")]
    public void An_uncalled_function_does_not_fail_the_build(string unused)
    {
        var lowered = Lower($"inline u8 Bump() {{ u8 fresh = 1; return fresh; }} {unused} void Main() {{ }}");

        Assert.Contains(lowered.Functions, function => function.Name == "Main");
    }

    // A program without an entry starts nowhere, so each of its functions is code a target may compile, and is judged.
    [Fact]
    public void A_program_without_an_entry_judges_every_function()
    {
        var lower = () => Lower("inline u8 Bump() { u8 fresh = 1; return fresh; } void Unused() { u8 values[Bump()]; }");

        Assert.Equal(DiagnosticCodes.InlineValueHelperPlacement, Assert.Throws<CompilerDiagnosticException>(lower).Diagnostics.Single().Code);
    }

    [Theory]
    [InlineData("inline bool Try() { u8 value = 1; }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "inline bool Try() { u8 value = 1; }")]
    [InlineData("inline bool Try() { if (true) { return true; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "inline bool Try() { if (true) { return true; } }")]
    [InlineData("bool Try(u8 v) { while (true) { if (v > 1) { break; } return true; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "bool Try(u8 v) { while (true) { if (v > 1) { break; } return true; } }")]
    [InlineData("u8 Try(u8 v) { switch (v) { case 1 { return 5; } } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { switch (v) { case 1 { return 5; } } }")]
    [InlineData("u8 Try(u8 v) { switch (v) { case 1 { return 5; } case 2 { } default { return 6; } } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { switch (v) { case 1 { return 5; } case 2 { } default { return 6; } } }")]
    [InlineData("u8 Try(u8 v) { u8 i = 0; do { i++; if (i > v) { return i; } } while (i < 9); }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { u8 i = 0; do { i++; if (i > v) { return i; } } while (i < 9); }")]
    [InlineData("u8 Try(u8 v) { for (u8 i = 0; i < 9; i++) { if (i > v) { return i; } } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { for (u8 i = 0; i < 9; i++) { if (i > v) { return i; } } }")]
    [InlineData("u8 Try(u8 v) { for (;;) { if (v > 1) { break; } return v; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { for (;;) { if (v > 1) { break; } return v; } }")]
    [InlineData("u8 Try(u8 v) { do { if (v > 1) { break; } return v; } while (true); }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { do { if (v > 1) { break; } return v; } while (true); }")]
    [InlineData("const bool Forever = true; u8 Try(bool Forever) { while (Forever) { return 1; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(bool Forever) { while (Forever) { return 1; } }")]
    [InlineData("const bool Forever = true; u8 Try(u8 v) { while (Forever) { if (v > 1) { break; } return v; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { while (Forever) { if (v > 1) { break; } return v; } }")]
    [InlineData("const bool Never = false; u8 Try(u8 v) { while (Never) { return v; } }", "does not return a value on every path", DiagnosticCodes.InlineValueHelperContract, "u8 Try(u8 v) { while (Never) { return v; } }")]
    [InlineData("u8 Try(u8 v) { if (v > 1) { return; } return v; }", "returns without a value; write the value it returns", DiagnosticCodes.InlineValueHelperContract, "return;")]
    public void Invalid_helper_contracts_fail_target_neutrally(string helper, string expected, string code, string located)
    {
        var source = $"{helper} void Main() {{ }}";

        var error = DiagnosticAssert.Throws(() => Lower(source), code, source, located);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Game Boy", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("NES", error.Message, StringComparison.Ordinal);
    }

    // An argument with effects that a helper does not read once in place (#1885), and the value of a helper computed by
    // statements (#1366), run once before their statement; where that would move them out of a loop or a
    // one-expression body, or where the statement has no place before it, the build says so instead.
    [Theory]
    [InlineData("u8 values[Bump()];", "where the language needs a constant", DiagnosticCodes.InlineValueHelperPlacement, "Bump()")]
    [InlineData("u8 value = 0; switch (value) { case Bump() { value = 1; } }", "where the language needs a constant", DiagnosticCodes.InlineValueHelperPlacement, "Bump()")]
    public void A_value_that_cannot_run_before_its_statement_fails(string mainBody, string expected, string code, string located)
    {
        var source = $$"""
                       struct Counter { u8 calls; }
                       inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
                       inline u8 Bump() { u8 fresh = 1; return fresh; }
                       inline u8 Twice(u8 value) => value + value;
                       inline u8 Four(ref Counter counter) => Twice(counter.calls = counter.calls + 1) + 2;
                       void Main() { Counter counter = { calls: 0 }; {{mainBody}} }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), code, source, located);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Game Boy", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("NES", error.Message, StringComparison.Ordinal);
    }

    // #2987, #3949: repeated loop positions and value helpers bind arguments and statement-bodied helpers in place without RS1109.
    [Theory]
    [InlineData("do { } while (Twice(counter.Next()) < 9);")]
    [InlineData("u8 four = Four(ref counter);")]
    [InlineData("for (u8 i = 0; i < 9; i += Bump()) { }")]
    [InlineData("for (u8 i in 0..Bump()) { }")]
    public void A_value_in_a_repeated_loop_position_or_value_helper_lowers_without_RS1109(string mainBody)
    {
        var source = $$"""
                       struct Counter { u8 calls; }
                       inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
                       inline u8 Bump() { u8 fresh = 1; return fresh; }
                       inline u8 Twice(u8 value) => value + value;
                       inline u8 Four(ref Counter counter) => Twice(counter.calls = counter.calls + 1) + 2;
                       void Main() { Counter counter = { calls: 0 }; {{mainBody}} }
                       """;

        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        var lowered = Prepared.Finalized(parse.Value).Program;

        Assert.Contains(lowered.Functions, function => function.Name == "Main");
    }

    // A default value in a repeated loop position lowers cleanly without RS1109 (#2987, #3949).
    [Theory]
    [InlineData("Bump()")]
    [InlineData("Pad()")]
    public void A_default_in_a_repeated_loop_position_lowers_without_RS1109(string value)
    {
        var source = $$"""
                       [intrinsic("pad_read")]
                       extern u8 Pad();
                       inline u8 Bump() { u8 fresh = 1; return fresh; }
                       inline u8 Doubled(u8 value = {{value}}) => value + value;
                       void Main() { u8 calls = 0; do { calls += 1; } while (Doubled() == 2); }
                       """;

        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        var lowered = Prepared.Finalized(parse.Value).Program;

        Assert.Contains(lowered.Functions, function => function.Name == "Main");
    }

    // A selection one of whose values is stored first becomes one local, assigned in each branch of an if or a switch
    // statement over the condition or subject as written, which is read once (#3850): the build report shows the
    // local as the selection the author wrote, beside the local of that value.
    [Theory]
    [InlineData("bool both = calls == 3 && Bump() == 2;", "calls == 3 && Bump() == 2", "bool", "value of '&&', whose right side is evaluated only when its left side lets it")]
    [InlineData("bool any = calls == 3 || Bump() == 2;", "calls == 3 || Bump() == 2", "bool", "value of '||', whose right side is evaluated only when its left side lets it")]
    [InlineData("u8 picked = calls == 3 ? Bump() : 0;", "calls == 3 ? Bump() : 0", "u8", "value of '?:', assigned where its condition lets each of its values be evaluated")]
    [InlineData("u16 wide = calls == 3 ? seed + seed : Bump();", "calls == 3 ? seed + seed : Bump()", "u16", "value of '?:', assigned where its condition lets each of its values be evaluated")]
    [InlineData("i16 wide = calls == 3 ? seed + seed : Bump();", "calls == 3 ? seed + seed : Bump()", "i16", "value of '?:', assigned where its condition lets each of its values be evaluated")]
    [InlineData("u8 picked = calls switch { 3 => Bump(), _ => 0 };", "calls switch { 3 => Bump(), _ => 0 }", "u8", "value of 'switch', assigned in the arm its subject selects")]
    public void A_selection_whose_value_is_stored_first_is_one_local_assigned_in_each_branch(string statement, string construct, string type, string reason)
    {
        var source = $$"""
                       inline u8 Bump() { u8 fresh = 1; return fresh; }
                       void Main() { u8 calls = 3; u8 seed = 200; {{statement}} }
                       """;
        var main = Assert.Single(Lower(source).Functions, function => function.Name == "Main");

        var statements = DescendantStatements(main.Block).ToList();
        var local = Assert.Single(statements.OfType<DeclarationSyntax>(), declaration => declaration.CompilerStorage?.Reason == reason);
        Assert.Equal(type, local.Type);
        Assert.Equal(construct, source.Substring(local.CompilerStorage!.Span.Start, local.CompilerStorage.Span.Length));
        Assert.Contains(statements.OfType<DeclarationSyntax>(), declaration => declaration.CompilerStorage?.Construct == "Bump()");
        Assert.DoesNotContain(DescendantExpressions(main.Block), expression => expression is ConditionalExpressionSyntax or SwitchExpressionSyntax or BinaryExpressionSyntax { Operator.Symbol: "&&" or "||" });
        Assert.Single(DescendantExpressions(main.Block), expression => expression is IdentifierSyntax { Identifier: "calls" });
    }

    // The build report shows a default the compiler stores where the call that leaves it out stands (#3199, #3949).
    [Theory]
    [InlineData("u8 Pair(u8 n = Pad()) => n * 16 + n;", "default with effects for Pair parameter n, evaluated once")]
    [InlineData("u8 Pair(u8 n = Tally.x) { u8 t = 0; for (u8 s in 0..3) { Tally.x += 1; t += n; } return t; }", "default for Pair parameter n, held as the value at the call")]
    [InlineData("pure extern u8 Query(); u8 Pair(u8 q = Query(), u8 n = Pad()) => n * 16 + q;", "default with effects for Pair parameter n, evaluated once")]
    public void A_stored_default_is_reported_at_the_call_that_leaves_it_out(string helper, string reason)
    {
        var source = $$"""
                       [intrinsic("pad_read")]
                       extern u8 Pad();
                       static class Tally { static u8 x; }
                       {{helper}}
                       void Main() { u8 paired = Pair(); }
                       """;
        var program = Lower(source);
        var functions = LanguageFrontend.FunctionsByName(program);
        var main = functions["Main"];
        var call = DescendantExpressions(main.Block).OfType<FunctionCall>().Single(c => c.Name is "Pair" or "Pair$result");
        var callee = functions[call.Name];
        IEnumerable<DeclarationSyntax> declarations = callee.Type == "void"
            ? LanguageFrontend.ExpandStatementHelper(callee, call, functions: functions).Statements.OfType<DeclarationSyntax>()
            : ((BoundArgumentsExpressionSyntax)LanguageFrontend.ExpandValueHelper(callee, call, functions)).Bindings.OfType<DeclarationSyntax>();

        var origin = Assert.Single(
            declarations.Select(declaration => declaration.CompilerStorage).OfType<CompilerStorageOrigin>(),
            origin => origin.Reason == reason);
        Assert.Equal("Pair()", origin.Construct);
        Assert.Equal("Pair()", source.Substring(origin.Span.Start, origin.Span.Length));
    }

    // A returned value is stored in the helper's result as in any other function, so it takes what that type takes.
    [Theory]
    [InlineData("u16", "u8 kept = seed; kept += 1; return kept;")]
    [InlineData("u16", "u8 kept = seed; kept += 1; return 5;")]
    [InlineData("i16", "i8 kept = (i8)seed; kept += 1; return kept;")]
    [InlineData("u8", "u16 kept = seed; kept += 1; return kept;")]
    public void A_statement_helper_returns_any_value_its_result_stores(string type, string body)
    {
        var source = $"inline {type} Make(u8 seed) {{ {body} }} void Main() {{ {type} made = Make(3); }}";

        var main = Assert.Single(Lower(source).Functions, function => function.Name == "Main");

        Assert.DoesNotContain(DescendantExpressions(main.Block), expression => expression is FunctionCall { Name: "Make" });
    }

    [Fact]
    public void Composed_statement_value_helpers_use_the_lowered_inner_body()
    {
        const string source = """
                              struct State { u8 value; }
                              inline bool Inner(ref State state)
                              {
                                  u8 innerFresh = 1;
                                  state.value += innerFresh;
                                  return true;
                              }
                              inline bool Outer(ref State state)
                              {
                                  bool innerResult = Inner(ref state);
                                  u8 outerFresh = 2;
                                  if (innerResult) { state.value += outerFresh; }
                                  return innerResult;
                              }
                              void Main()
                              {
                                  State states[2];
                                  u8 index = 0;
                                  bool result = Outer(ref states[index]);
                              }
                              """;

        var lowered = Lower(source);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");
        var expressions = DescendantExpressions(main.Block).ToList();

        Assert.DoesNotContain(expressions, expression => expression is FunctionCall { Name: "Inner" or "Outer" });
        Assert.Contains(
            DescendantStatements(main.Block).OfType<DeclarationSyntax>(),
            declaration => declaration.Name.Contains("innerFresh", StringComparison.Ordinal));
        Assert.Contains(
            DescendantStatements(main.Block).OfType<DeclarationSyntax>(),
            declaration => declaration.Name.Contains("outerFresh", StringComparison.Ordinal));
        Assert.Single(
            DescendantStatements(main.Block).OfType<DeclarationSyntax>(),
            declaration => LanguageFrontend.IsElementIndexCapture(declaration, out _));
    }

    [Fact]
    public void Composed_statement_value_helper_cycle_has_one_shared_diagnostic()
    {
        const string source = """
                              inline bool First() { bool result = Second(); return result; }
                              inline bool Second() { bool result = First(); return result; }
                              void Main() { bool result = First(); }
                              """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InlineValueHelperCycle, source, "inline bool First() { bool result = Second(); return result; }");

        Assert.Contains("composition cycle", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Game Boy", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("NES", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_expanded_sdk_helper_body_is_located_at_the_call_and_its_arguments_keep_their_own_place()
    {
        const string source = """
                              u8 bonus = 2;
                              inline u8 Twice(u8 amount)
                              {
                                  u8 doubled = amount + bonus + 7;
                                  return doubled;
                              }
                              void Main()
                              {
                                  u8 n = 3;
                                  u8 result = Twice(n + 1);
                              }
                              """;

        var parse = new RetroSharpParser().Parse(new RetroSharp.Core.SourceFile("sdk.rcs", source) { IsLibrary = true });
        Assert.True(parse.IsSuccess);
        var main = Assert.Single(Prepared.Finalized(parse.Value).Program.Functions, function => function.Name == "Main");
        var statements = DescendantStatements(main.Block).ToList();
        var doubled = Assert.Single(statements.OfType<DeclarationSyntax>(), declaration => declaration.Name.Contains("doubled", StringComparison.Ordinal));
        var argument = DescendantExpressions(main.Block).OfType<BinaryExpressionSyntax>().First(binary => binary.Left is IdentifierSyntax { Identifier: "n" });

        Assert.Equal("Twice(n + 1)", doubled.SourceText());
        Assert.Equal("n + 1", argument.SourceText());
        var leaves = DescendantExpressions(main.Block).Where(expression => expression is IdentifierSyntax { Identifier: "bonus" } or ConstantSyntax { Value: "7" }).ToList();
        Assert.Equal(2, leaves.Count);
        Assert.All(leaves, leaf => Assert.Equal("Twice(n + 1)", leaf.SourceText()));
    }

    [Fact]
    public void An_expanded_author_helper_body_keeps_its_own_place_and_its_arguments_theirs()
    {
        const string source = """
                              u8 bonus = 2;
                              inline u8 Twice(u8 amount)
                              {
                                  u8 doubled = amount + bonus + 7;
                                  return doubled;
                              }
                              void Main()
                              {
                                  u8 n = 3;
                                  u8 result = Twice(n + 1);
                              }
                              """;

        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess);
        var main = Assert.Single(Prepared.Finalized(parse.Value).Program.Functions, function => function.Name == "Main");
        var statements = DescendantStatements(main.Block).ToList();
        var doubled = Assert.Single(statements.OfType<DeclarationSyntax>(), declaration => declaration.Name.Contains("doubled", StringComparison.Ordinal));
        var argument = DescendantExpressions(main.Block).OfType<BinaryExpressionSyntax>().First(binary => binary.Left is IdentifierSyntax { Identifier: "n" });

        Assert.Equal("u8 doubled = amount + bonus + 7;", doubled.SourceText());
        Assert.Equal("n + 1", argument.SourceText());
        var leaves = DescendantExpressions(main.Block).Where(expression => expression is IdentifierSyntax { Identifier: "bonus" } or ConstantSyntax { Value: "7" }).ToList();
        Assert.Equal(2, leaves.Count);
        Assert.Equal(["bonus", "7"], leaves.Select(leaf => leaf.SourceText()));
    }

    [Fact]
    public void RefLocal_renaming_keeps_the_exact_place_of_the_authors_leaves()
    {
        const string source = """
                              u8 table[4];
                              u8 gv;
                              void Main()
                              {
                                  ref u8 e = ref table[2];
                                  e = gv + 9;
                                  {
                                      u8 table = 3;
                                      table = 4;
                                  }
                              }
                              """;

        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess);
        var main = Assert.Single(Prepared.Finalized(parse.Value).Program.Functions, function => function.Name == "Main");
        var leaves = DescendantExpressions(main.Block).Where(expression => expression is IdentifierSyntax { Identifier: "gv" } or ConstantSyntax { Value: "9" }).ToList();

        Assert.Equal(2, leaves.Count);
        Assert.Equal(["gv", "9"], leaves.Select(leaf => leaf.SourceText()));
    }

    // A aggregate member passed to a helper that mutates it in a repeated loop position binds its value as written (#2987, #3949).
    [Fact]
    public void A_class_member_argument_in_a_loop_condition_is_quoted_as_written()
    {
        const string source = """
                              static class V { static u8 n; }
                              u8 Poke() { V.n += 1; return 0; }
                              u8 Get(u8 v) => v + Poke() + v;
                              void Main() { do { V.n = 0; } while (Get(V.n) > 100); }
                              """;

        var program = Lower(source);
        var functions = LanguageFrontend.FunctionsByName(program);
        var call = DescendantExpressions(functions["Main"].Block).OfType<FunctionCall>().Single(c => c.Name is "Get" or "Get$result");
        var callee = functions[call.Name];
        var decls = callee.Type == "void"
            ? LanguageFrontend.ExpandStatementHelper(callee, call, functions: functions).Statements.OfType<DeclarationSyntax>()
            : ((BoundArgumentsExpressionSyntax)LanguageFrontend.ExpandValueHelper(callee, call, functions)).Bindings.OfType<DeclarationSyntax>();
        var decl = Assert.Single(decls, d => d.CompilerStorage?.Reason == "argument for Get parameter v, held as the value at the call");

        Assert.Equal("V.n", decl.CompilerStorage!.Construct);
    }

    // Value becomes a helper computed by statements once its argument is held, so a later pass holds the values of its
    // callers: that pass passes the local an earlier one held Bump's argument in as it is, though Bump writes its
    // parameter, and names its own locals apart from that one.
    [Fact]
    public void A_later_pass_keeps_the_argument_locals_of_an_earlier_one()
    {
        var lowered = Lower("""
                            u8 g;
                            inline u8 Next() { g = g + 1; return g; }
                            void Bump(u8 x) { x = x + 1; g = x; }
                            inline u8 Twice(u8 v) => v + v;
                            inline u8 Value() => Twice(Next());
                            void Main() { Bump(Next()); u8 v = Value() + Value(); }
                            """);
        var main = Assert.Single(lowered.Functions, function => function.Name == "Main");
        var bump = Assert.Single(DescendantExpressions(main.Block).OfType<FunctionCall>(), call => call.Name == "Bump");
        var passed = Assert.IsType<IdentifierSyntax>(Assert.Single(bump.Parameters));
        var names = DescendantStatements(main.Block).OfType<DeclarationSyntax>().Select(declaration => declaration.Name).ToList();

        Assert.Contains(
            DescendantExpressions(main.Block).OfType<AssignmentSyntax>(),
            assignment => assignment.Left is IdentifierLValue { Identifier: var local } && local == passed.Identifier
                && assignment.Right is IdentifierSyntax { Identifier: "g" });
        Assert.Equal(names.Distinct(StringComparer.Ordinal), names);
    }

    // By the last pass, the lowering has filled the local an earlier one held V's value in by an assignment, which writes
    // the local but leaves this call its one reader: W, though it writes its parameter, takes that local as it is.
    [Fact]
    public void A_held_value_filled_by_an_assignment_is_passed_to_a_writer_without_a_copy()
    {
        var parsed = new RetroSharpParser().Parse("""
                                                  static class S { static u8 g; static u8 h; }
                                                  inline u8 V() { S.g = S.g + 1; return S.g; }
                                                  inline void W(u8 x) { x = x + 1; S.h = x; }
                                                  void Main() { while (true) { W(V()); } }
                                                  """);
        Assert.True(parsed.IsSuccess);

        var main = Assert.Single(Prepared.Finalized(parsed.Value).Program.Functions, function => function.Name == "Main");
        var w = Assert.Single(DescendantExpressions(main.Block).OfType<FunctionCall>(), call => call.Name == "W");
        var passed = Assert.IsType<IdentifierSyntax>(Assert.Single(w.Parameters));

        Assert.Contains(
            DescendantExpressions(main.Block).OfType<AssignmentSyntax>(),
            assignment => assignment.Left is IdentifierLValue { Identifier: var local } && local == passed.Identifier);
    }

    // A local that hides a constant of its name is the variable (#4048): its argument is bound as a variable's, so the
    // helper that writes it through its ref argument returns the value it had at the call, as it would with no constant
    // of that name.
    [Fact]
    public void An_argument_naming_a_local_that_hides_a_constant_is_bound_as_the_variable()
    {
        const string source =
            """
            const u8 Limit = 5;
            struct Counter { u8 calls; }
            u8 result;
            inline u8 Bump(ref Counter counter, u8 seen) { counter.calls = counter.calls + 1; return seen; }
            void Main() { Counter Limit = { calls: 2 }; result = Bump(ref Limit, Limit.calls); }
            """;

        PreparedMain(source).Should().Be(PreparedMain(source.Replace("const u8 Limit", "const u8 Other", StringComparison.Ordinal)));
    }

    // An expansion made while the program is prepared reads a constant through the bind (#4048): a body's operation the
    // arguments make constant is its value, whatever its leaves, the body's or the argument's, as the program's fold
    // writes it later.
    [Theory]
    [InlineData("2", "Limit")]
    [InlineData("2", "Limits.Few")]
    [InlineData("2", "Side.Far")]
    [InlineData("2", "sizeof(Quad)")]
    [InlineData("Local", "2")]
    [InlineData("Limits.Few", "2")]
    [InlineData("Side.Far", "2")]
    public void An_expansion_while_preparing_reads_a_constant_through_the_bind(string argument, string leaf)
    {
        var main = PreparedMain(
            $$"""
            const u8 Limit = 5;
            static class Limits { const u8 Few = 5; }
            enum Side { Near = 4, Far = 5 }
            struct Quad { u8 a; u8 b; u8 c; u8 d; u8 e; }
            inline u8 Next(u8 n) { if (n == 0) { return 0; } return n + {{leaf}}; }
            void Main() { const u8 Local = 5; u8 r = Next({{argument}}); }
            """);

        main.Should().Contain("7").And.NotContain("+");
    }

    private static string PreparedMain(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        return Assert.Single(Prepared.Of(parse.Value).Program.Functions, function => function.Name == "Main").ToSyntaxString();
    }

    private static ProgramSyntax Lower(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        return Prepared.FinalizedUnprepared(parse.Value).Program;
    }

    private static IEnumerable<StatementSyntax> DescendantStatements(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            yield return statement;
            foreach (var nested in statement switch
            {
                IfElseSyntax conditional => new[] { conditional.ThenBlock }.Concat(conditional.ElseBlock.HasValue ? [conditional.ElseBlock.Value] : []),
                WhileSyntax loop => [loop.Body],
                DoWhileSyntax loop => [loop.Body],
                ForSyntax loop => [loop.Body],
                RangeForSyntax loop => [loop.Body],
                SwitchSyntax switchSyntax => switchSyntax.Cases.Select(item => item.Block).Concat(switchSyntax.DefaultBlock.HasValue ? [switchSyntax.DefaultBlock.Value] : []),
                _ => [],
            })
                foreach (var child in DescendantStatements(nested)) yield return child;
        }
    }

    private static IEnumerable<ExpressionSyntax> DescendantExpressions(BlockSyntax block)
    {
        foreach (var statement in DescendantStatements(block))
        {
            IEnumerable<ExpressionSyntax> roots = statement switch
            {
                DeclarationSyntax declaration when declaration.Initialization.HasValue => [declaration.Initialization.Value],
                ConstDeclarationSyntax constant => [constant.Value],
                ExpressionStatementSyntax expression => [expression.Expression],
                IfElseSyntax conditional => [conditional.Condition],
                WhileSyntax loop => [loop.Condition],
                DoWhileSyntax loop => [loop.Condition],
                RangeForSyntax loop => [loop.Start, loop.End],
                SwitchSyntax switchSyntax => [switchSyntax.Subject],
                ReturnSyntax returnSyntax when returnSyntax.Expression.HasValue => [returnSyntax.Expression.Value],
                _ => [],
            };
            foreach (var root in roots)
            {
                yield return root;
                foreach (var child in Children(root).SelectMany(DescendantsAndSelf)) yield return child;
            }
        }
    }

    private static IEnumerable<ExpressionSyntax> DescendantsAndSelf(ExpressionSyntax expression)
    {
        yield return expression;
        foreach (var child in Children(expression).SelectMany(DescendantsAndSelf)) yield return child;
    }

    private static IEnumerable<ExpressionSyntax> Children(ExpressionSyntax expression) => expression switch
    {
        FunctionCall call => call.Parameters,
        NamedArgumentSyntax named => [named.Expression],
        RefArgumentSyntax reference => [reference.Target],
        AssignmentSyntax assignment => [assignment.Right],
        BinaryExpressionSyntax binary => [binary.Left, binary.Right],
        UnaryExpressionSyntax unary => [unary.Operand],
        CastSyntax cast => [cast.Expression],
        MemberAccessSyntax member => [member.Target],
        IndexExpressionSyntax index => [index.Index],
        ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
        BoundArgumentsExpressionSyntax bound => bound.Bindings.SelectMany(s => DescendantExpressions(new BlockSyntax([s]))).Append(bound.Expression),
        _ => [],
    };
}
