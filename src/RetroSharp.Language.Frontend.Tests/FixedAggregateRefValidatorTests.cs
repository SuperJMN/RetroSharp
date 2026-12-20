using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class FixedAggregateRefValidatorTests
{
    [Fact]
    public void Indexed_ref_accepts_only_writable_fixed_aggregate_elements()
    {
        const string source = """
                              struct State { u8 value; }
                              void Set(ref State state) { state.value = 7; }
                              void Main()
                              {
                                  State states[2];
                                  u8 index = 1;
                                  Set(ref states[index]);
                                  Set(state: ref states[index]);
                              }
                              """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Indexed_ref_accepts_a_statement_value_helper_whose_loop_uses_a_named_constant_true()
    {
        const string source = """
                              const bool Forever = true;
                              struct State { u8 value; }
                              u8 Pick(ref State state)
                              {
                                  while (Forever)
                                  {
                                      state.value = 7;
                                      return state.value;
                                  }
                              }
                              void Main()
                              {
                                  State states[2];
                                  u8 index = 1;
                                  u8 result = Pick(ref states[index]);
                              }
                              """;

        Assert.Empty(Validate(source));
    }

    [Theory]
    [InlineData("State state; u8 index = 0; Set(ref state[index]);", "fixed local array base", "'state' is not an array")]
    [InlineData("State states[2]; Set(ref states);", "is a whole array", "ref states[index]")]
    [InlineData("SpriteAsset hero; Set(ref hero);", "'hero' is not eligible for ref", "exact type 'State'")]
    [InlineData("SpriteAsset heroes[2]; u8 index = 0; Set(ref heroes[index]);", "an element of 'heroes' is not eligible for ref", "exact type 'State'")]
    [InlineData("const u8 frozen[] = [1, 2]; ref u8 mine = ref frozen[0];", "is read-only", "copy the value")]
    [InlineData("State states[2]; ref u8 mine = ref states[0];", "has type 'State', not 'u8'", "ref State mine")]
    [InlineData("State states[2]; ref State mine = ref states;", "is a whole array", "ref states[index]")]
    [InlineData("State states[2]; ref State mine = states[0];", "starts with 'ref'", "drop the leading 'ref'")]
    [InlineData("ref u8 mine = ref Pick();", "is a value, not storage", "copy the value")]
    public void Indexed_ref_rejects_invalid_targets_with_target_neutral_diagnostics(
        string mainBody,
        string expected,
        string distinguishingDetail)
    {
        var source = $$"""
                       struct State { u8 value; }
                       struct Other { u8 value; }
                       void Set(ref State state) { state.value = 7; }
                       void Main() { {{mainBody}} }
                       """;

        var error = Assert.Single(Validate(source));

        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Contains(distinguishingDetail, error, StringComparison.Ordinal);
        Assert.DoesNotContain("Game Boy", error, StringComparison.Ordinal);
        Assert.DoesNotContain("NES", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexed_ref_rejects_nonlocal_and_read_only_array_bindings()
    {
        const string nonlocalSource = """
                                      struct State { u8 value; }
                                      State states[2];
                                      void Set(ref State state) { state.value = 7; }
                                      void Main() { u8 index = 0; Set(ref states[index]); }
                                      """;
        var nonlocalError = Assert.Single(Validate(nonlocalSource));
        Assert.Contains("'states' is not local storage", nonlocalError, StringComparison.Ordinal);

        const string localSource = """
                                   struct State { u8 value; }
                                   void Set(ref State state) { state.value = 7; }
                                   void Main() { State states[2]; u8 index = 0; Set(ref states[index]); }
                                   """;
        var parse = new RetroSharpParser().Parse(localSource);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        var program = Prepared.Of(parse.Value).Program;
        var main = Assert.Single(program.Functions, function => function.Name == "Main");
        var statements = main.Block.Statements.ToList();
        var declaration = Assert.IsType<DeclarationSyntax>(statements[0]);
        statements[0] = new DeclarationSyntax(
            declaration.Type,
            declaration.Name,
            declaration.ArrayLength,
            declaration.Initialization,
            isImmutable: true);
        var rewrittenMain = new FunctionSyntax(
            main.Type,
            main.Name,
            main.Parameters,
            new BlockSyntax(statements),
            main.IsExpressionBodied,
            main.IsInline,
            main.IsPure,
            main.IsExtern,
            main.Attributes,
            main.IsCompilerGenerated);
        program = new ProgramSyntax(
            program.Imports,
            program.TypeAliases,
            program.Constants,
            program.Enums,
            program.Structs,
            program.TopLevelDeclarations,
            program.Functions.Select(function => function.Name == "Main" ? rewrittenMain : function).ToList());

        var readOnlyError = Assert.Single(Validate(program));

        Assert.Contains("'states' is read-only", readOnlyError, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexed_ref_rejects_value_helpers_before_target_lowering()
    {
        const string source = """
                              struct State { u8 value; }
                              pure u8 Read(ref State state) => state.value;
                              void Main() { State states[2]; u8 index = 0; u8 value = Read(ref states[index]); }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Contains("supported only for mutating void statement helpers or direct-result statement value helpers", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Game Boy", error, StringComparison.Ordinal);
        Assert.DoesNotContain("NES", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexed_ref_accepts_direct_result_inline_statement_value_helper_only_at_supported_destination()
    {
        const string accepted = """
                                struct State { u8 value; }
                                inline bool Set(ref State state) { state.value = 7; return true; }
                                void Main() { State states[2]; u8 index = 0; bool result = Set(ref states[index]); }
                                """;
        Assert.Empty(Validate(accepted));

        const string nested = """
                              struct State { u8 value; }
                              inline bool Set(ref State state) { state.value = 7; return true; }
                              void Main() { State states[2]; u8 index = 0; bool result = Set(ref states[index]) && true; }
                              """;
        var error = Assert.Single(Validate(nested));
        Assert.Contains("direct-result statement value helpers", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexed_ref_keeps_expression_only_inline_value_helpers_rejected()
    {
        const string source = """
                              struct State { u8 value; }
                              inline bool Read(ref State state) { return true; }
                              void Main() { State states[2]; u8 index = 0; bool result = Read(ref states[index]); }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Contains("direct-result statement value helpers", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_ref_aggregate_parameter_rejects_direct_member_assignment()
    {
        const string source = "struct State { u8 value; } void Mutate(State state) { state.value = 1; }";

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Mutate' parameter 'state' is read-only at direct member assignment 'state.value'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    // A parameter the lowered program names apart, as it does one named like an enum (#2251), is spelled as written.
    [Fact]
    public void A_parameter_named_like_an_enum_is_spelled_as_written()
    {
        const string source = "enum Anim { A, value } struct State { u8 value; } void Mutate(State Anim) { Anim.value = 1; }";

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Mutate' parameter 'Anim' is read-only at direct member assignment 'Anim.value'; declare 'ref State Anim' and pass 'ref Anim'.",
            error);
    }

    [Fact]
    public void Non_ref_aggregate_parameter_rejects_assignment_to_an_element_of_its_array_field()
    {
        const string source = "struct State { u8 items[2]; } void Mutate(State state) { state.items[0] = 1; }";

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Mutate' parameter 'state' is read-only at direct member assignment 'state.items[...]'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    [Theory]
    [InlineData("state.value += 1;", "compound member assignment 'state.value +='")]
    [InlineData("state.value++;", "postfix member mutation 'state.value++'")]
    public void Non_ref_aggregate_parameter_rejects_compound_and_postfix_member_mutation(
        string mutation,
        string expectedSite)
    {
        var source = $"struct State {{ u8 value; }} void Mutate(State state) {{ {mutation} }}";

        var error = Assert.Single(Validate(source));

        Assert.Contains("Helper 'Mutate' parameter 'state' is read-only", error, StringComparison.Ordinal);
        Assert.Contains(expectedSite, error, StringComparison.Ordinal);
        Assert.EndsWith("declare 'ref State state' and pass 'ref state'.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_ref_aggregate_parameter_rejects_forwarding_to_ref_parameter()
    {
        const string source = """
                              struct State { u8 value; }
                              void Write(ref State target) { target.value = 1; }
                              void Forward(State state) { Write(target: ref state); }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Forward' parameter 'state' is read-only at ref forwarding to helper 'Write' parameter 'target'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    // A read-only parameter is no ref argument, even to a helper that does not write it.
    [Fact]
    public void Non_ref_aggregate_parameter_rejects_forwarding_to_a_ref_parameter_that_is_only_read()
    {
        const string source = """
                              struct State { u8 value; }
                              u8 Peek(ref State target) => target.value;
                              u8 Forward(State state) => Peek(ref state);
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Forward' parameter 'state' is read-only at ref forwarding to helper 'Peek' parameter 'target'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    // A read-only parameter is no ref argument to an extern either.
    [Fact]
    public void Non_ref_aggregate_parameter_rejects_forwarding_to_an_extern_ref_parameter()
    {
        const string source = """
                              struct State { u8 value; }
                              extern void Load(ref State target);
                              void Forward(State state) { Load(ref state); }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Forward' parameter 'state' is read-only at ref forwarding to helper 'Load' parameter 'target'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    // A ref local is not storage of its own: writing it writes the parameter it aliases.
    [Fact]
    public void Non_ref_aggregate_parameter_rejects_a_write_through_a_ref_local()
    {
        const string source = """
                              struct State { u8 value; }
                              void Mutate(State state) { ref u8 value = ref state.value; value = 1; }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Equal(
            "Helper 'Mutate' parameter 'state' is read-only at direct member assignment 'value'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    [Theory]
    [InlineData("state.Touch();", "mutating receiver call 'Touch'")]
    [InlineData("state.Relay();", "mutating receiver call 'Relay'")]
    public void Non_ref_aggregate_parameter_rejects_direct_and_transitive_mutating_receiver_calls(
        string call,
        string expectedSite)
    {
        var source = $$"""
                       class State
                       {
                           u8 value;
                           void Touch() { value++; }
                           void Relay() { Touch(); }
                       }
                       void Forward(State state) { {{call}} }
                       """;

        var error = Assert.Single(Validate(source));

        Assert.Contains("Helper 'Forward' parameter 'state' is read-only", error, StringComparison.Ordinal);
        Assert.Contains(expectedSite, error, StringComparison.Ordinal);
        Assert.EndsWith("declare 'ref State state' and pass 'ref state'.", error, StringComparison.Ordinal);
    }

    // An argument that converts to its parameter binds the call, so the receiver's mutation reaches the helper.
    [Theory]
    [InlineData("Walker")]
    [InlineData("IMove")]
    public void Non_ref_aggregate_parameter_rejects_a_mutating_receiver_call_given_an_argument_that_converts(string helperParameter)
    {
        var source = $$"""
                       static class Speed { const u8 Max = 3; }
                       interface IMove { void Update(i16 step); }
                       class Walker : IMove { i16 x; void Update(i16 step) { x += step; } }
                       void Tick({{helperParameter}} w) { w.Update(Speed.Max); }
                       void Main() { Walker a; Tick(a); }
                       """;

        var errors = Validate(source);

        Assert.Contains(errors, error => error.Contains("parameter 'w' is read-only at mutating receiver call 'Update'", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_only_helpers_receivers_comparisons_and_projections_do_not_require_ref()
    {
        const string source = """
                              class State
                              {
                                  u8 value;
                                  pure u8 Read() => value;
                              }
                              pure u8 Project(State state) => state.value;
                              pure bool Same(State left, State right) => left.value == right.value;
                              void Observe(State state)
                              {
                                  u8 member = state.value;
                                  u8 receiver = state.Read();
                                  u8 projected = Project(state);
                                  bool compared = Same(state, state);
                              }
                              """;

        Assert.Empty(Validate(source));
    }

    // A by-value scalar parameter is the helper's own copy, which it may write, also through a receiver call (#4663):
    // a scalar, an enum or a type alias of a scalar, which reaches the validator already resolved.
    [Fact]
    public void A_by_value_scalar_parameter_is_written_without_ref()
    {
        const string source = """
                              struct State { u8 value; }
                              enum Dir { Up, Down }
                              type Speed = u8;
                              void Grow(this u8 n) { n = 5; }
                              void Turn(this Dir d) { d = Dir.Down; }
                              u8 Step(State state, u8 amount, Dir dir, Speed speed)
                              {
                                  amount += state.value;
                                  amount++;
                                  amount.Grow();
                                  dir.Turn();
                                  speed.Grow();
                                  return amount + speed;
                              }
                              """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Ref_parameter_and_implicit_receiver_mutation_remain_accepted()
    {
        const string source = """
                              class State
                              {
                                  u8 value;
                                  void Touch() { value++; }
                              }
                              void Mutate(ref State state) { state.Touch(); state.value += 1; }
                              void Main() { State state; Mutate(ref state); }
                              """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Call_binding_uses_receiver_type_arity_and_default_arguments()
    {
        const string source = """
                              class Hot
                              {
                                  u8 value;
                                  void Apply() { value++; }
                              }
                              class Cold
                              {
                                  u8 value;
                                  void Apply(u8 amount = 0) { }
                              }
                              void Observe(Cold state) { state.Apply(); }
                              """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Call_binding_uses_named_arguments_types_and_defaults()
    {
        const string source = """
                              struct Hot { u8 value; }
                              struct Cold { u8 value; }
                              void ApplyHot(ref Hot target) { target.value++; }
                              void ApplyCold(Cold target, u8 amount = 0) { }
                              void Observe(Cold state) { ApplyCold(target: state); }
                              """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Alias_typed_named_ref_forwarding_is_classified_as_mutation()
    {
        const string source = """
                              struct State { u8 value; }
                              type Alias = State;
                              void Write(ref State target, u8 amount = 1) { target.value += amount; }
                              void Forward(Alias state) { Write(amount: 2, target: ref state); }
                              """;

        var error = Assert.Single(Validate(source));

        Assert.Contains("Helper 'Forward' parameter 'state' is read-only", error, StringComparison.Ordinal);
        Assert.Contains("ref forwarding to helper 'Write' parameter 'target'", error, StringComparison.Ordinal);
        Assert.EndsWith("declare 'ref State state' and pass 'ref state'.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Local_shadow_does_not_mutate_the_same_named_parameter()
    {
        const string source = """
                              struct State { u8 value; }
                              void Observe(State state)
                              {
                                  if (state.value == 0)
                                  {
                                      State state;
                                      state.value = 1;
                                  }
                              }
                              """;

        Assert.Empty(Validate(source));
    }

    // A compiled program is rejected for its recursion first; the audit of a set of sources, which judges no recursion,
    // still classifies a cycle of helpers.
    [Fact]
    public void Recursive_helper_cycle_reaches_a_stable_mutation_classification()
    {
        const string source = """
                              struct State { u8 value; }
                              void First(State state) { Second(state); }
                              void Second(State state) { First(state); state.value++; }
                              """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var violations = LanguageFrontend.AuditAggregateParameterRefs([new LanguageSourceProgram("cycle", parsed.Value)]);

        Assert.Contains(violations, violation => violation.Contains("helper 'First' mutates aggregate parameter 'state'", StringComparison.Ordinal));
        Assert.Contains(violations, violation => violation.Contains("helper 'Second' mutates aggregate parameter 'state'", StringComparison.Ordinal));
    }

    [Fact]
    public void Compiler_generated_non_ref_helper_cannot_mutate_aggregate_parameter()
    {
        const string source = "struct State { u8 value; } void Generated(State state) { state.value++; }";
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : null);
        var program = parse.Value;
        var function = Assert.Single(program.Functions);
        var generated = new FunctionSyntax(
            function.Type,
            function.Name,
            function.Parameters,
            function.Block,
            function.IsExpressionBodied,
            function.IsInline,
            function.IsPure,
            function.IsExtern,
            function.Attributes,
            isCompilerGenerated: true);
        program = new ProgramSyntax(
            program.Imports,
            program.TypeAliases,
            program.Constants,
            program.Enums,
            program.Structs,
            program.TopLevelDeclarations,
            [generated]);

        var error = Assert.Single(Validate(program));

        Assert.Equal(
            "Helper 'Generated' parameter 'state' is read-only at postfix member mutation 'state.value++'; declare 'ref State state' and pass 'ref state'.",
            error);
    }

    [Fact]
    public void Nested_aggregate_member_ref_is_accepted()
    {
        const string source = """
            struct Player { u8 x; }
            struct Game { Player player; }
            void UpdatePlayer(ref Player p) { p.x = 10; }
            void Main()
            {
                Game game;
                UpdatePlayer(ref game.player);
            }
            """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Nested_aggregate_struct_array_element_ref_is_accepted()
    {
        const string source = """
            struct Enemy { u8 x; }
            struct Game { Enemy enemies[2]; }
            void UpdateEnemy(ref Enemy e) { e.x = 10; }
            void Main()
            {
                Game game;
                u8 index = 0;
                UpdateEnemy(ref game.enemies[index]);
            }
            """;

        Assert.Empty(Validate(source));
    }

    [Fact]
    public void Nested_aggregate_whole_array_ref_is_rejected_with_diagnostic()
    {
        const string source = """
            struct Enemy { u8 x; }
            struct Game { Enemy enemies[2]; }
            void UpdateEnemy(ref Enemy e) { e.x = 10; }
            void Main()
            {
                Game game;
                UpdateEnemy(ref game.enemies);
            }
            """;

        var error = Assert.Single(Validate(source));
        Assert.Contains("parameter 'e' of type 'Enemy' does not take an argument of type 'Enemy[2]'", error);
        Assert.Contains("'game.enemies' is a whole array", error);
        Assert.Contains("ref game.enemies[index]", error);
    }

    [Fact]
    public void Unsupported_ref_expression_is_rejected_without_cast_exception()
    {
        var source = new ProgramSyntax(
            [],
            [],
            [],
            [],
            [new StructSyntax("Player", [new StructFieldSyntax("u8", "x")])],
            [],
            [
                new FunctionSyntax("void", "UpdatePlayer", [new ParameterSyntax("Player", "p", CSharpFunctionalExtensions.Maybe<ExpressionSyntax>.None, false, true)], new BlockSyntax([]), false),
                new FunctionSyntax("void", "Main", [], new BlockSyntax([
                    new DeclarationSyntax("Player", "a", CSharpFunctionalExtensions.Maybe<ExpressionSyntax>.None, CSharpFunctionalExtensions.Maybe<ExpressionSyntax>.None),
                    new ExpressionStatementSyntax(new FunctionCall("UpdatePlayer", [new RefArgumentSyntax(new BinaryExpressionSyntax(new IdentifierSyntax("a"), new IdentifierSyntax("a"), RetroSharp.Core.Operator.Get("+")))]))
                ]), false)
            ]);

        var error = Assert.Single(Validate(source));
        Assert.Contains("requires a writable fixed aggregate variable of exact type 'Player'", error);
        Assert.Contains("target expression is not an assignable aggregate", error);
    }

    private static IReadOnlyList<string> Validate(string source)
    {
        try
        {
            var parse = new RetroSharpParser().Parse(source);
            return parse.IsFailure ? [parse.Error.Message] : Validate(parse.Value);
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message.Split(Environment.NewLine);
        }
    }

    private static IReadOnlyList<string> Validate(ProgramSyntax program)
    {
        try
        {
            Prepared.Of(program);
            return [];
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message.Split(Environment.NewLine);
        }
    }
}
