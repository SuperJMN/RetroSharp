using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The types the parser returns as written become structs and <c>Type::Method</c> functions in the language
/// frontend, and a diagnostic of that lowering points at the construct (#2619).
/// </summary>
public sealed class ClassLoweringTests
{
    [Fact]
    public void Static_class_declaration_lowers_to_struct_and_receiver_helper_ast()
    {
        const string source = """
                              struct Actor
                              {
                                 u8 x;

                                 inline void Move(u8 dx)
                                 {
                                    x += dx;
                                 }
                              }

                              void Main()
                              {
                                 Actor actor;
                                 actor.Move(2);
                              }
                              """;

        const string expected = """
                                struct Actor
                                {
                                 u8 x;
                                }
                                inline void Move(this Actor Actor::this, u8 dx)
                                {
                                 Actor::this.x += dx;
                                }
                                void Main()
                                {
                                 Actor actor;
                                 actor.Move(2);
                                }
                                """;

        AssertLowered(source, expected);
    }

    [Fact]
    public void Static_class_self_calls_lower_to_receiver_helper_calls()
    {
        const string source = """
                              struct Actor
                              {
                                 u8 x;

                                 inline void Nudge()
                                 {
                                    x += 1;
                                 }

                                 inline void Move()
                                 {
                                    Nudge();
                                 }
                              }
                              """;

        const string expected = """
                                struct Actor
                                {
                                 u8 x;
                                }
                                inline void Nudge(this Actor Actor::this)
                                {
                                 Actor::this.x += 1;
                                }
                                inline void Move(this Actor Actor::this)
                                {
                                 Actor::this.Nudge();
                                }
                                """;

        AssertLowered(source, expected);
    }

    // A receiver function written for the type is one of its members (#3068): a bare call in a method calls it on the
    // receiver, taking the arguments after its receiver.
    [Fact]
    public void A_bare_call_of_a_receiver_function_written_for_the_class_lowers_to_a_call_on_the_receiver()
    {
        var file = new SourceFile("game.rs", """
                                             struct Actor { u8 x; void Move() { Nudge(2); } }
                                             void Nudge(this Actor actor, u8 by) { actor.x += by; }
                                             """);

        var visitor = new PrintNodeVisitor();
        LowerWhole(file).Accept(visitor);

        WithoutWhitespace(visitor.ToString()).Should().Be(WithoutWhitespace("""
                                                                           struct Actor { u8 x; }
                                                                           void Move(this Actor Actor::this) { Actor::this.Nudge(2); }
                                                                           void Nudge(this Actor actor, u8 by) { actor.x += by; }
                                                                           """));
    }

    [Fact]
    public void Static_class_calls_do_not_shadow_visible_receiver_locals()
    {
        const string source = """
                              struct video
                              {
                                 static inline void WaitVBlank()
                                 {
                                 }
                              }

                              struct Port
                              {
                                 u8 value;
                              }

                              inline void WaitVBlank(this Port video)
                              {
                                 video.value = 1;
                              }

                              void Main()
                              {
                                 Port video;
                                 Video.WaitVBlank();
                              }
                              """;

        const string expected = """
                                struct video
                                {
                                }
                                struct Port
                                {
                                 u8 value;
                                }
                                inline void video::WaitVBlank()
                                {
                                }
                                inline void WaitVBlank(this Port video)
                                {
                                 video.value = 1;
                                }
                                void Main()
                                {
                                 Port video;
                                 Video.WaitVBlank();
                                }
                                """;

        AssertLowered(source, expected);
    }

    [Fact]
    public void Nodes_that_the_class_lowering_produces_take_the_span_of_their_source()
    {
        var file = new SourceFile("game.rcs",
            """
            struct Counter
            {
                u8 value;
                void Bump() { value += 1; }
                static u8 Twice(u8 x) { return x * 2; }
            }
            void Main() { u8 t = Counter.Twice(2); }
            """);

        var program = Lower(file);

        var bump = program.Functions.Single(function => function.Name == "Bump");
        var twice = program.Functions.Single(function => function.Name == "Counter::Twice");
        var call = (FunctionCall)((DeclarationSyntax)program.Functions.Single(function => function.Name == "Main").Block.Statements.Single()).Initialization.Value;

        TextOf(file, program.Structs.Single(structure => structure.Name == "Counter").Span).Should().StartWith("struct Counter").And.EndWith("}");
        TextOf(file, bump.Span).Should().Be("void Bump() { value += 1; }");
        bump.Parameters[0].Span.Document.Should().BeSameAs(file);
        bump.Parameters[0].Span.Start.Should().BeInRange(bump.Span.Start, bump.Span.Start + bump.Span.Length);
        TextOf(file, twice.Span).Should().Be("static u8 Twice(u8 x) { return x * 2; }");
        TextOf(file, call.Span).Should().Be("Counter.Twice(2)");
    }

    [Fact]
    public void Lowering_an_already_lowered_program_again_changes_nothing()
    {
        var lowered = Lower(new SourceFile("game.rcs", "struct A { static u8 F() => 1; } void Main() { }"));

        LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(lowered)).Functions.Select(function => function.Name)
            .Should().Equal("A::F", "Main");
    }

    // The parser builds every form the grammar reads, and the bind reports the errors of the language's rules on
    // their nodes (#2721), in library code as in the author's.
    [Theory]
    [InlineData("interface IValue { } struct Plain where T : IValue { u8 value; }", DiagnosticCodes.ConstraintWithoutTypeParameter, "where T : IValue", "Constraint clause for unknown type parameter 'T' requires a generic declaration with a type parameter list.")]
    [InlineData("interface I { } struct Box where T : I { static u8 count; } void Main() { }", DiagnosticCodes.ConstraintWithoutTypeParameter, "where T : I", "Constraint clause for unknown type parameter 'T' requires a generic declaration with a type parameter list.")]
    [InlineData("static class Bag { u8 count; }", DiagnosticCodes.StaticClassInstanceMember, "static class Bag { u8 count; }", "Static class 'Bag' may only declare const members, static fields and static methods, not instance fields or instance methods.")]
    [InlineData("struct Box { const u8 count = 1; static u8 count; } void Main() { }", DiagnosticCodes.DuplicateMember, "static u8 count;", "Struct 'Box' already declares 'count'; give the static field another name.")]
    [InlineData("struct A { static u8 Go; static void Go() { } } void Main() { }", DiagnosticCodes.DuplicateMember, "static void Go() { }", "Struct 'A' already declares 'Go'; give the static method another name.")]
    [InlineData("struct A { void Go() { } static u8 Go; } void Main() { }", DiagnosticCodes.DuplicateMember, "static u8 Go;", "Struct 'A' already declares 'Go'; give the static field another name.")]
    [InlineData("struct A { u8 x; i16 x; } void Main() { }", DiagnosticCodes.DuplicateMember, "i16 x;", "Struct 'A' already declares 'x'; give the field another name.")]
    [InlineData("struct S { u8 x; i16 x; }", DiagnosticCodes.DuplicateMember, "i16 x;", "Struct 'S' already declares 'x'; give the field another name.")]
    [InlineData("struct A { const u8 K = 4; u8 K; } void Main() { }", DiagnosticCodes.DuplicateMember, "u8 K;", "Struct 'A' already declares 'K'; give the field another name.")]
    [InlineData("struct A { u8 T; const u8 T[1] = [1]; } void Main() { }", DiagnosticCodes.DuplicateMember, "const u8 T[1] = [1];", "Struct 'A' already declares 'T'; give the const array another name.")]
    [InlineData("struct A { const u8 K = 1; const u8 K = 2; } void Main() { }", DiagnosticCodes.DuplicateMember, "const u8 K = 2;", "Struct 'A' already declares 'K'; give the constant another name.")]
    [InlineData("struct A { u8 x; void x() { } } void Main() { }", DiagnosticCodes.DuplicateMember, "void x() { }", "Struct 'A' already declares 'x'; give the method another name.")]
    [InlineData("struct A { u8 F() => 1; u8 F() => 2; } void Main() { }", DiagnosticCodes.DuplicateMember, "u8 F() => 2;", "Struct 'A' already declares 'F'; give the method another name.")]
    [InlineData("struct A { void Go() { } static void Go() { } } void Main() { }", DiagnosticCodes.DuplicateMember, "static void Go() { }", "Struct 'A' already declares 'Go'; give the static method another name.")]
    [InlineData("struct A { u8 Go; static [target(\"gb\")] void Go() { } } void Main() { }", DiagnosticCodes.DuplicateMember, "static [target(\"gb\")] void Go() { }", "Struct 'A' already declares 'Go'; give the static method another name.")]
    [InlineData("struct A { static [target(\"gb\")] u8 F() => 1; static u8 F() => 2; static u8 F() => 3; } void Main() { }", DiagnosticCodes.DuplicateMember, "static u8 F() => 3;", "Struct 'A' already declares 'F'; give the static method another name.")]
    [InlineData("struct A { [target(\"gb\")] void Go() { } static [target(\"gb\")] void Go() { } } void Main() { }", DiagnosticCodes.DuplicateMember, "static [target(\"gb\")] void Go() { }", "Struct 'A' already declares 'Go'; give the static method another name.")]
    [InlineData("struct Box<T> { static u8 count; } void Main() { }", DiagnosticCodes.GenericDeclaration, "static u8 count;", "Generic type 'Box' cannot declare static field 'count': its closed types would share one variable. Declare the field in a non-generic type.")]
    [InlineData("void Main() { u8 a; ref u8 b = a; }", DiagnosticCodes.RefLocalNotAlias, "ref u8 b = a;", "The ref local 'b' must alias storage, so its value starts with 'ref': write 'ref u8 b = ref <variable, field or element>;'. To copy the value instead, drop the leading 'ref': 'u8 b = ...;'.")]
    [InlineData("void Main() { u8 a; ref u8 b = ref a + 1; }", DiagnosticCodes.RefLocalNotAlias, "ref u8 b = ref a + 1;", "The ref local 'b' must alias a variable, a field, an array element or a ref method's call, not a computed value; write 'ref u8 b = ref <variable, field or element>;' or copy the value with 'u8 b = ...;'.")]
    [InlineData("u8 F(u8 a) => a switch { 1 => 2, _ => 3, _ => 4 };", DiagnosticCodes.DuplicateSwitchDefault, "_ => 4", "Switch expression can only contain one default arm.")]
    [InlineData("[note(1 switch { 1 => 2, _ => 3, _ => 4 })] void Main() { }", DiagnosticCodes.DuplicateSwitchDefault, "_ => 4", "Switch expression can only contain one default arm.")]
    [InlineData("void Main() { u8 a[4]; for (u8 i = 0; i < 4; a[f()] *= 2) { } } u8 f() => 1;", DiagnosticCodes.CompoundTargetHasEffects, "a[f()]", "'*=' evaluates its target once, and its target here calls or writes something: write it as a statement of its own.")]
    [InlineData("u8 a[4]; u8 f() => 1; void Draw([note(a[f()] *= 2)] u8 tile) { }", DiagnosticCodes.CompoundTargetHasEffects, "a[f()]", "'*=' evaluates its target once, and its target here calls or writes something: write it as a statement of its own.")]
    public void An_error_of_a_form_the_grammar_reads_is_a_diagnostic_at_the_construct(string text, string code, string located, string message)
    {
        var file = new SourceFile("game.rcs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Lower(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(code);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be(message);
    }

    // A parameter named like an earlier one of the same list is an error at it, as C#'s CS0100, before anything binds a
    // call's arguments to that list by name (#3212). The extern's call writes every argument, so it reaches the bind's
    // judge of a call's shape, which a call that leaves one to its default does not crash in.
    [Theory]
    [InlineData("void F(u8 a, i16 a = 0) { } void Main() { F(1); }", "i16 a = 0", "a")]
    [InlineData("struct Player { u8 x; } inline void Move(this Player p, u8 p) { } void Main() { Player q; q.Move(1); }", "u8 p", "p")]
    [InlineData("struct Box { u8 v; void Set(u8 a, i16 a) { v = a; } } void Main() { Box b; b.Set(1, 2); }", "i16 a", "a")]
    [InlineData("struct Box { static u8 v; static void Set(u8 a, i16 a) { v = a; } } void Main() { Box.Set(1, 2); }", "i16 a", "a")]
    [InlineData("interface IMover { void Move(u8 a, i16 a); } struct Player : IMover { u8 x; void Move(u8 a, i16 b) { x = a; } } void Main() { Player q; q.Move(1, 2); }", "i16 a", "a")]
    [InlineData("interface IMover { void Move(u8 a, i16 a) { } } struct Player : IMover { u8 x; } void Main() { Player q; q.Move(1, 2); }", "i16 a", "a")]
    [InlineData("u8 Pick<T>(T v, u8 w, i16 w) => w; void Main() { u8 r = Pick(1, 2, 3); }", "i16 w", "w")]
    [InlineData("extern void Poke(u8 a, i16 a); void Main() { Poke(1, 2); }", "i16 a", "a")]
    [InlineData("void F<U>(U a, U a) { } void Go<T>(T v) { F(v, v); } void Main() { Go<u8>(1); }", "U a", "a")]
    public void A_parameter_named_like_an_earlier_one_of_its_list_is_an_error_at_it(string text, string located, string name)
    {
        var file = new SourceFile("game.rcs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        (diagnostic.Code, TextOf(file, diagnostic.Location)).Should().Be((DiagnosticCodes.DuplicateParameter, located));
        diagnostic.Message.Should().Be($"Parameter '{name}' is already declared in this list; give this one another name.");
    }

    // The program starts at Main, which nothing passes arguments, so a Main the build keeps that takes parameters is an
    // error at its declaration (#3186); a receiver function named Main is an instance method, never the entry.
    [Theory]
    [InlineData("void Main(u8 unused) { }", "gb", "void Main(u8 unused) { }")]
    [InlineData("[target(\"gb\")] void Main(u8 unused) { } [target(\"nes\")] void Main() { }", "gb", "[target(\"gb\")] void Main(u8 unused) { }")]
    [InlineData("[target(\"gb\")] void Main(u8 unused) { } [target(\"nes\")] void Main() { }", "nes", null)]
    [InlineData("struct Player { u8 x; } void Main(this Player p) { } void Main() { }", "gb", null)]
    public void A_Main_the_build_keeps_that_takes_parameters_is_an_error_at_its_declaration(string text, string target, string? located)
    {
        var file = new SourceFile("game.rcs", text);

        var errors = LanguageFrontend.Bind(new RetroSharpParser().Parse(file).Value, new WholeProgram([]) { Documents = [file], Target = target }).Errors;

        errors.Select(error => (error.Code, TextOf(file, error.Location), error.Message)).Should().BeEquivalentTo(
            located is null ? [] : new[] { (DiagnosticCodes.EntryTakesParameters, located, "'Main' is where the program starts, and nothing passes it arguments; declare it as 'void Main()'.") });
    }

    // The binding errors of the whole program come out together, each at its node and in the order the source writes
    // them: a field the value's type does not declare, calls through a value and not with an argument their functions do
    // not take, a call of a function nothing declares, and a default value that names an instance field, which it does
    // not see.
    [Fact]
    public void The_binding_errors_of_the_whole_program_are_reported_together_at_their_nodes()
    {
        var file = new SourceFile(
            "game.rs",
            "void Main() { u8 x = 42; Player hero; hero.x = 7; hero.y = 8; hero.Read(1, 2); Missing(); u8 y = Math.Twice(1, 2, 3); }\n"
            + "struct Player { u8 x; void Read(u8 a = x) { } }\n"
            + "static class Math { static inline u8 Twice(u8 a, u8 b) { u8 r = a + b; return r; } }");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        thrown.Diagnostics.Select(diagnostic => (diagnostic.Code, TextOf(file, diagnostic.Location))).Should().Equal(
            (DiagnosticCodes.UndeclaredVariable, "hero.y"),
            (DiagnosticCodes.CallArgumentMismatch, "2"),
            (DiagnosticCodes.UndeclaredCall, "Missing()"),
            (DiagnosticCodes.CallArgumentMismatch, "3"),
            (DiagnosticCodes.UndeclaredVariable, "x"));
    }

    // The bind judges the arguments of each call it names against the function's parameters, and names the function as
    // its author writes it: a top-level function, a static method, an instance method called in its type. A member called through a value, a struct's method or a receiver function
    // of any type, a built-in one included, takes the arguments after its receiver and is named after that type; one
    // called with its receiver written first, among members of several types that share its name, takes that receiver as
    // an argument.
    [Theory]
    [InlineData("struct H { u8 n; void Add(u8 a, u8 b) { n = a + b; } } void Main() { H h; h.Add(1); }", "h.Add(1)", "Expected argument 2 for 'H.Add' because parameter 'b' has no default value.")]
    [InlineData("struct H { u8 n; void Add(u8 a, u8 b) { n = a + b; } } void Main() { H items[2]; u8 i = 1; items[i].Add(1, 2, 3); }", "3", "Expected at most 2 argument(s) for 'H.Add', but got 3.")]
    [InlineData("struct P { u8 v; } u8 F(this P p, u8 a) => p.v + a; void Main() { P p; u8 r = p.F(); }", "p.F()", "Expected argument 1 for 'P.F' because parameter 'a' has no default value.")]
    [InlineData("u8 Twice(this u8 v, u8 k) => v + k; void Main() { u8 n = 1; u8 r = n.Twice(); }", "n.Twice()", "Expected argument 1 for 'u8.Twice' because parameter 'k' has no default value.")]
    [InlineData("struct Box { u8 x; } void Move(this Box box, u8 dx) { box.x += dx; } struct Player { u8 x; void Move() { x += 1; } } void Main() { Player player; Move(player, 1); }", "1", "Expected at most 1 argument(s) for 'Player.Move', but got 2.")]
    [InlineData("void Main() { u8 x = Pick(1); }", "Pick(1)", "Expected argument 2 for 'Pick' because parameter 'b' has no default value.")]
    [InlineData("void Main() { u8 x = Pick(1, 2, 3); }", "3", "Expected at most 2 argument(s) for 'Pick', but got 3.")]
    [InlineData("void Main() { u8 x = Pick(1, c: 2); }", "c: 2", "Call 'Pick' has no parameter named 'c'.")]
    [InlineData("void Main() { u8 x = Pick(b: 1, b: 2); }", "b: 2", "Call 'Pick' supplies parameter 'b' more than once.")]
    [InlineData("void Main() { u8 x = Pick(b: 1, 2); }", "2", "Call 'Pick' cannot use positional arguments after named arguments.")]
    [InlineData("void Main() { u8 x = Math.Twice(1); }", "Math.Twice(1)", "Expected argument 2 for 'Math.Twice' because parameter 'b' has no default value.")]
    [InlineData("struct Player { u8 n; void Add(u8 a, u8 b) { n = a + b; } void Run() { Add(1); } }", "Add(1)", "Expected argument 2 for 'Player.Add' because parameter 'b' has no default value.")]
    [InlineData("struct Hero { u8 n; u8 Score(Villain v) => Twice(v); } struct Villain { u8 hp; } u8 Twice(this Hero hero) => hero.n; u8 Twice(this Villain villain) => villain.hp;", "v", "Expected at most 0 argument(s) for 'Hero.Twice', but got 1.")]
    public void A_call_with_arguments_its_function_does_not_take_is_a_binding_error_at_the_argument(string code, string located, string message)
    {
        var file = new SourceFile(
            "game.rs",
            "u8 Pick(u8 a, u8 b) => a + b;\nu8 None() => 0;\n"
            + "static class Math { static inline u8 Twice(u8 a, u8 b) { u8 r = a + b; return r; } }\n"
            + code);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        (diagnostic.Code, TextOf(file, diagnostic.Location), diagnostic.Message).Should().Be((DiagnosticCodes.CallArgumentMismatch, located, message));
    }

    // The bind alone judges whether each argument is passed by ref exactly when its parameter is ref, on every kind of
    // call it names, used or not: the language's ref error at the argument, naming the function as its author writes it.
    [Theory]
    [InlineData("void Set(ref State s) { s.v = 1; } void Main() { State s; Set(s); }", "s", "Helper 'Set' parameter 's' requires argument 'ref s'.")]
    [InlineData("void Set(State s) { } void Main() { State s; Set(ref s); }", "ref s", "Helper 'Set' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("void Set(ref State s) { s.v = 1; } void Main() { State s; Set(s: s); }", "s", "Helper 'Set' parameter 's' requires argument 'ref s'.")]
    [InlineData("void Set(State s) { } void Main() { State s; Set(s: ref s); }", "ref s", "Helper 'Set' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("static class Tools { static void Fill(ref State s) { s.v = 1; } } void Main() { State s; Tools.Fill(s); }", "s", "Helper 'Tools.Fill' parameter 's' requires argument 'ref s'.")]
    [InlineData("static class Tools { static void Fill(State s) { } } void Main() { State s; Tools.Fill(ref s); }", "ref s", "Helper 'Tools.Fill' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("struct Holder { u8 n; void Fill(ref State s) { s.v = n; } void Run() { State s; Fill(s); } }", "s", "Helper 'Holder.Fill' parameter 's' requires argument 'ref s'.")]
    [InlineData("struct Holder { u8 n; void Fill(State s) { n = s.v; } void Run() { State s; Fill(ref s); } }", "ref s", "Helper 'Holder.Fill' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("struct Holder { u8 n; void Fill(ref State s) { s.v = n; } } void Main() { Holder h; State s; h.Fill(s); }", "s", "Helper 'Holder.Fill' parameter 's' requires argument 'ref s'.")]
    [InlineData("struct Holder { u8 n; void Fill(State s) { n = s.v; } } void Main() { Holder h; State s; h.Fill(ref s); }", "ref s", "Helper 'Holder.Fill' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("struct Holder { u8 n; } void Fill(this Holder h, ref State s) { s.v = h.n; } void Main() { Holder h; State s; h.Fill(s); }", "s", "Helper 'Holder.Fill' parameter 's' requires argument 'ref s'.")]
    [InlineData("struct Holder { u8 n; } void Fill(this Holder h, State s) { h.n = s.v; } void Main() { Holder h; State s; h.Fill(ref s); }", "ref s", "Helper 'Holder.Fill' parameter 's' does not accept ref; pass 's' without ref.")]
    [InlineData("void Hold<T>(ref T k) where T : IKind { } void Main() { Mark k; Hold(k); }", "k", "Helper 'Hold' parameter 'k' requires argument 'ref k'.")]
    [InlineData("u8 Pair<T>(T k, State o) where T : IKind => o.v; void Main() { Mark k; State o; u8 r = Pair(k, ref o); }", "ref o", "Helper 'Pair' parameter 'o' does not accept ref; pass 'o' without ref.")]
    [InlineData("struct Holder { u8 n; void Set() { n = 1; } } void Set(ref State s) { s.v = 1; } void Unused() { State s; Set(s); }", "s", "Helper 'Set' parameter 's' requires argument 'ref s'.")]
    [InlineData("struct Holder { u8 n; void Set() { n = 1; } } void Set(State s) { } void Unused() { State s; Set(ref s); }", "ref s", "Helper 'Set' parameter 's' does not accept ref; pass 's' without ref.")]
    public void An_argument_passed_by_ref_or_not_against_its_parameter_is_the_ref_error_of_the_bind(string code, string located, string message)
    {
        var file = new SourceFile(
            "game.rs",
            "struct State { u8 v; }\ninterface IKind { pure u8 Kind(); }\nstruct Mark : IKind { u8 n; pure u8 Kind() => n; }\n" + code);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        (diagnostic.Code, TextOf(file, diagnostic.Location), diagnostic.Message).Should().Be((DiagnosticCodes.FixedAggregateRefViolation, located, message));
    }

    // A call whose function the arguments' types choose is judged by that function alone: between a top-level function
    // that takes no receiver and a struct's method of the same name (here the function, which the method would not
    // take), between receiver functions a struct's method calls on its receiver, which the receiver's type arguments
    // choose between (not by its first argument, of a type with a method of that name), or between declarations of one
    // name that take different parameters, of which the other would refuse an argument.
    [Theory]
    [InlineData("u8 Move(Actor a) => a.x; struct Actor { u8 x; void Move(u8 dx) { x += dx; } }", "Actor actor; u8 r = Move(actor);")]
    [InlineData("struct Coin { u8 worth; } struct Tool { u8 v; void Fill(u8 a, u8 b) { v = a + b; } } struct Box<T> { T item; u8 count; void Run(Tool tool) { Fill(tool); } } void Fill<T>(this Box<T> box, Tool tool) { box.count = tool.v; } void Fill(this Box<Coin> box, Tool tool) { box.count = tool.v + 1; }", "Box<Coin> b; Tool t; b.Run(t);")]
    [InlineData("interface IMark { } struct Other { u8 v; } struct Mark : IMark { u8 v; } u8 Two<T>(T k, Other o) where T : IMark => 1; u8 Two<T>(T k, Mark m) where T : IMark => 2;", "Mark k; Other o; u8 x = Two(k, o);")]
    public void A_call_is_judged_by_the_function_its_arguments_types_choose(string declarations, string body)
    {
        var file = new SourceFile("game.rs", $"{declarations}\nvoid Main() {{ {body} }}");

        var lowered = LowerWhole(file);

        lowered.Functions.Should().Contain(function => function.Name == "Main");
    }

    // A later stage binds the arguments of some functions by rules of its own, as the SDK binds a resource call's: the
    // bind leaves their calls to it, also one whose name several of them share and none of which takes it as written.
    // Only the whole program says which functions those are, so a part of a program, such as a library lowered alone,
    // has no call judged.
    [Theory]
    [InlineData(true, "void Column() { }")]
    [InlineData(false, "void Column() { }")]
    [InlineData(true, "void Column() { }\nvoid Column<T>(T a, T b, T c) { }")]
    public void A_call_whose_arguments_a_later_stage_may_bind_is_not_judged_by_the_bind(bool whole, string declarations)
    {
        var file = new SourceFile("game.rs", $"{declarations}\nvoid Main() {{ Column(1, 2); }}");
        var program = new RetroSharpParser().Parse(file).Value;

        var lowered = LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(
            program,
            whole: whole ? new WholeProgram([]) { Documents = [file], ArgumentsBoundLater = program.Functions.Where(function => function.Name == "Column").ToList() } : null));

        lowered.Functions.Should().Contain(function => function.Name == "Main");
    }

    [Theory]
    [InlineData("struct Player { u8 x; void Read(u8 a = x) { } } void Main() { }", "x", "'a' of 'Player.Read'")]
    [InlineData("u8 Pick(u8 a = b, u8 b = 1) => a; void Main() { }", "b", "'a' of 'Pick'")]
    [InlineData("u8 Pick(u8 a = cells[0]) => a; void Main() { }", "cells", "'a' of 'Pick'")]
    public void A_default_value_that_names_what_its_declaration_does_not_see_is_an_error_at_the_name(string text, string located, string parameter)
    {
        var file = new SourceFile("game.rs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.UndeclaredVariable);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be(
            $"Use of undeclared variable '{located}' in the default value of parameter {parameter}; a default value sees the parameters before it, the constants, const arrays and static fields of its declaring type, the type parameters of its function and its declaring type, and the program's top-level names.");
    }

    // A default value sees its declaration's scope: earlier parameters, its type's statics and type parameters, the
    // program's top-level names and the constants the target declares later, such as Viewport.Width.
    [Fact]
    public void A_default_value_binds_the_names_its_declaration_sees()
    {
        var file = new SourceFile("game.rs", """
                                             enum Mode { Slow, Fast }
                                             const u8 Base = 2;
                                             u8 level = 3;
                                             static class Pace { static u8 step = 1; }
                                             struct Pool<T, const N> { const u8 K = 1; u8 Take(u8 a = K, u8 c = N, u8 d = a) => d; }
                                             struct Store { static u8 count; u8 Take(u8 b = count) => b; }
                                             u8 Pick<const M>(i16 w = Viewport.Width, Mode m = Mode.Fast, u8 l = level, u8 c = Base, u8 s = Pace.step, u8 n = M) => l;
                                             void Main() { }
                                             """);

        var lowered = LowerWhole(file);

        lowered.Aggregates.Should().BeEmpty();
    }

    // A program with no type of its own names a target's constant as one with types does.
    [Fact]
    public void A_program_without_classes_names_a_target_constant_by_its_declaration()
    {
        var visitor = new PrintNodeVisitor();

        LowerWhole(new SourceFile("game.rs", "i16 Width() => Viewport.Width;")).Accept(visitor);

        WithoutWhitespace(visitor.ToString()).Should().Be("i16Width()=>Viewport::Width;");
    }

    // A part of a program is lowered without the names the pipeline declares later, so it gives no error of an
    // undeclared call; a library's names in a default value of the whole program bind as the author's do.
    [Fact]
    public void A_part_of_a_program_gives_no_error_of_an_undeclared_call()
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile("game.rs", "void Helper() { Missing(); }")).Value;

        var lowered = LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(parsed));
        var named = () => LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(
            new RetroSharpParser().Parse(new SourceFile("lib.rs", "u8 Pick(u8 a = yy) => zz;") { IsLibrary = true }).Value,
            whole: new WholeProgram([])));

        lowered.Functions.Select(function => function.Name).Should().Equal("Helper");
        Assert.Throws<CompilerDiagnosticException>(named).Diagnostics.Select(diagnostic => diagnostic.Code)
            .Should().Equal(DiagnosticCodes.UndeclaredVariable, DiagnosticCodes.UndeclaredVariable);
    }

    // Binding is lexical (#2705): a function sees its parameters, its locals, the members of its declaring type and the
    // program's top-level names, never a variable of a function that calls it, whatever kind of function it is and
    // whichever form names the variable.
    [Theory]
    [InlineData("void H() { k = 1; } void Main() { u8 k = 0; H(); }", "k", "H")]
    [InlineData("void Show() { u8 s = i; } void Main() { for (u8 i in 0..2) { Show(); } }", "i", "Show")]
    [InlineData("struct Box { static void Put() { slot = 1; } } void Main() { u8 slot = 0; Box.Put(); }", "slot", "Box.Put")]
    [InlineData("struct Box { u8 v; void Put() { v = seen; } } void Main() { u8 seen = 0; Box b; b.Put(); }", "seen", "Box.Put")]
    public void A_function_that_names_a_variable_of_its_caller_is_an_error_at_the_name(string text, string located, string function)
    {
        var file = new SourceFile("game.rs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.UndeclaredVariable);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be(
            $"Use of undeclared variable '{located}' in '{function}'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it.");
    }

    // The first name of a path, which may also be a type or a namespace, binds by the same rule.
    [Theory]
    [InlineData("void H() { u8 v = cells[1]; } void Main() { u8 cells[2]; H(); }", "cells", "H")]
    [InlineData("u8 Count() => countof(cells); void Main() { u8 cells[2]; u8 n = Count(); }", "cells", "Count")]
    [InlineData("struct Mover { u8 y; void Bump() { y = 1; } } void H() { w.Bump(); } void Main() { Mover w; H(); }", "w", "H")]
    [InlineData("struct P { u8 x; } void H() { p.x = 1; } void Main() { P p; H(); }", "p", "H")]
    public void A_path_that_starts_with_a_variable_of_the_caller_is_an_error_at_its_first_name(string text, string located, string function)
    {
        var file = new SourceFile("game.rs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.UndeclaredVariable);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be(
            $"Use of undeclared name '{located}' in '{function}'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it.");
    }

    // A type is no value: a helper that passes a type's name, or indexes or counts it, cannot reach a caller's local of
    // that name.
    [Theory]
    [InlineData("static class Rules { const u8 Count = 2; } void Take(u8 v) { } void H() { Take(Rules); } void Main() { u8 Rules = 7; H(); }", "Rules", "H")]
    [InlineData("enum Mode { Slow, Fast } u8 R() { return Mode[1]; } void Main() { u8 Mode[2]; u8 r = R(); }", "Mode", "R")]
    [InlineData("enum Mode { Slow, Fast } u8 R() => countof(Mode); void Main() { u8 Mode[2]; u8 r = R(); }", "Mode", "R")]
    [InlineData("enum Mode { Slow, Fast } void W() { Mode[1] = 3; } void Main() { u8 Mode[2]; W(); }", "Mode", "W")]
    public void A_type_written_as_a_value_is_an_error_at_the_name(string text, string located, string function)
    {
        var file = new SourceFile("game.rs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.UndeclaredVariable);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be($"'{located}' in '{function}' names a type, not a variable: write a member of it, such as '{located}.Name', or a variable.");
    }

    // A path that starts with a type names a member the type declares, so it cannot reach a caller's local named like
    // the type.
    [Theory]
    [InlineData("static class Rules { const u8 Count = 2; } struct P { u8 v; } u8 R() { return Rules.v; } void Main() { P Rules; Rules.v = 3; u8 r = R(); }", "Rules.v", "Rules", "v", "R")]
    [InlineData("enum Q { A } struct P { u8 v; } void W() { Q.v = 9; } void Main() { P Q; W(); }", "Q.v", "Q", "v", "W")]
    [InlineData("static class Rules { static u8 cells[2]; } u8 R() { return Rules.marks[1]; } void Main() { u8 r = R(); }", "marks", "Rules", "marks", "R")]
    [InlineData("static class Rules { static u8 cells[2]; } void W() { Rules.marks[0] = 2; } void Main() { W(); }", "marks", "Rules", "marks", "W")]
    [InlineData("struct Mover { u8 y; void Bump() { y = 1; } } static class Rules { static Mover m; } void W() { Rules.n.Bump(); } void Main() { W(); }", "n", "Rules", "n", "W")]
    public void A_path_that_starts_with_a_type_names_a_member_of_it(string text, string located, string type, string member, string function)
    {
        var file = new SourceFile("game.rs", text);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.UndeclaredVariable);
        TextOf(file, diagnostic.Location).Should().Be(located);
        diagnostic.Message.Should().Be($"Use of undeclared name '{type}.{member}' in '{function}': '{type}' is a type, and it declares no constant, const array, static field or enum member '{member}'.");
    }

    // A member written after a value is a field its type declares, whichever form names the value; a scalar or an enum
    // has none, and a type's constant is read through its type.
    [Theory]
    [InlineData("void Main() { P p; p.zz = 1; }", "p.zz", "Use of undeclared field 'zz' in 'Main': 'p' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { u8 A = 2; u8 v = A.n; }", "A.n", "Use of undeclared field 'n' in 'Main': 'A' is a 'u8', which has no fields.")]
    [InlineData("void Main() { Speed s = 1; u8 v = s.n; }", "s.n", "Use of undeclared field 'n' in 'Main': 's' is a 'Speed', which has no fields.")]
    [InlineData("void Main() { Mode m = Mode.Fast; u8 v = m.n; }", "m.n", "Use of undeclared field 'n' in 'Main': 'm' is a 'Mode', which has no fields.")]
    [InlineData("void Main() { P ps[2]; u8 v = ps[1].zz; }", "ps[1].zz", "Use of undeclared field 'zz' in 'Main': 'ps[1]' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { Q q; let v = q.p.zz; }", "q.p.zz", "Use of undeclared field 'zz' in 'Main': 'q.p' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { u8 v = Store.p.zz; }", "Store.p.zz", "Use of undeclared field 'zz' in 'Main': 'Store.p' is a 'P', which declares no field 'zz'.")]
    [InlineData("struct Mover { P at; void Go() { at.zz = 1; } }", "at.zz", "Use of undeclared field 'zz' in 'Mover.Go': 'at' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { Box<P> b; b.zz = 1; }", "b.zz", "Use of undeclared field 'zz' in 'Main': 'b' is a 'Box<P>', which declares no field 'zz'.")]
    [InlineData("void Main() { Box<P> b; b.v.zz = 1; }", "b.v.zz", "Use of undeclared field 'zz' in 'Main': 'b.v' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { U u; switch (u) { case P a { u8 v = a.zz; } case Q b { } } }", "a.zz", "Use of undeclared field 'zz' in 'Main': 'a' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { U u; u8 v = u switch { Q b => b.p.zz, P a => 0 }; }", "b.p.zz", "Use of undeclared field 'zz' in 'Main': 'b.p' is a 'P', which declares no field 'zz'.")]
    [InlineData("void Main() { Store Store; Store.p.zz = 1; }", "Store.p.zz", "Use of undeclared field 'zz' in 'Main': 'Store.p' is a 'P', which declares no field 'zz'.")]
    [InlineData("Box<T> Wrap<T>(T x) { Box<T> b; return b; } void Main() { P p; let b = Wrap(p); b.zz = 1; }", "b.zz", "Use of undeclared field 'zz' in 'Main': 'b' is a 'Box<P>', which declares no field 'zz'.")]
    [InlineData("void Main() { Store s; u8 v = s.K; }", "s.K", "'K' in 'Main' is declared by the type 'Store', not by its values: write 'Store.K'.")]
    public void A_member_a_values_type_does_not_declare_is_an_error_at_the_member_access(string body, string located, string message)
    {
        var file = new SourceFile(
            "game.rs",
            "struct P { u8 x; } struct Q { P p; } union U(P, Q); enum Mode { Slow, Fast } type Speed = u8;\n"
            + "struct Box<T> { T v; u8 n; } struct Store { const u8 K = 3; static P p; u8 x; }\n"
            + body);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        (diagnostic.Code, TextOf(file, diagnostic.Location), diagnostic.Message).Should().Be((DiagnosticCodes.UndeclaredVariable, located, message));
    }

    // A field a generic type declares is one whatever its arguments, and a value named like its own type reads that type's
    // members, as C#'s 'Color Color' does. Where the value's type is known only once a generic is specialized, or a
    // designation holds several types, the bind gives no verdict on its members: each instantiation judges the first, and
    // the union's lowering refuses the second, an arm of several patterns.
    [Theory]
    [InlineData("enum Mode { Slow, Fast } void Pick(Mode Mode) { let m = Mode.Fast; if (Mode == Mode.Slow) { } }")]
    [InlineData("struct P { u8 x; } struct Box<T> { T v; u8 n; } void Main() { Box<P> b; b.n = 1; }")]
    [InlineData("interface IHas { } struct P : IHas { u8 x; } u8 Read<T>(T t) where T : IHas => t.x; void Main() { P p; u8 v = Read(p); }")]
    [InlineData("interface IHas { } struct P : IHas { u8 x; } struct Pool<T, const N> where T : IHas { T slots[N]; u8 First() => slots[0].x; }")]
    [InlineData("struct P { u8 x; } struct Q { u8 x; } union U(P, Q); void Main() { U u; switch (u) { case P a, Q a { u8 v = a.x; } } }")]
    public void A_member_the_values_type_declares_or_the_bind_cannot_type_is_no_binding_error(string text)
    {
        var lowered = LowerWhole(new SourceFile("game.rs", text));

        lowered.Aggregates.Should().BeEmpty();
    }

    // A value named like its own type names the type's constants, static fields and enum members through that name, as
    // in C#'s 'Color Color', and its own fields as a value: a local, and a type's field read on the implicit receiver.
    [Theory]
    [InlineData("struct Store { const u8 K = 3; static u8 s; u8 x; } void Main() { Store Store; Store.s = Store.K; Store.x = Store.s; }", "Store::s=Store::K;Store.x=Store::s;")]
    [InlineData("enum Shade { Dark, Light } struct Shine { Shade Shade; void Set() { Shade = Shade.Light; } } void Main() { Shine s; s.Set(); }", "Shine::this.Shade=Shade.Light;")]
    public void A_value_named_like_its_own_type_reads_the_types_members_through_its_name(string source, string expected)
    {
        var visitor = new PrintNodeVisitor();

        foreach (var function in LowerWhole(new SourceFile("game.rs", source)).Functions)
        {
            function.Accept(visitor);
        }

        WithoutWhitespace(visitor.ToString()).Should().Contain(expected);
    }

    // The receiver a method takes is no name its author wrote, so a bare name in a method reads the type's field of
    // that name, whatever the type is called (#3137).
    [Fact]
    public void A_field_named_like_its_class_is_the_field_in_a_method()
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile("game.rs", "struct C { u8 a; u8 c; u8 Get() => c; } void Main() { C v; u8 n = v.Get(); }"));

        var get = Prepared.Finalized(parsed.Value).Program.Functions.Single(function => function.Name == "Get");

        var read = get.Block.Statements.OfType<ReturnSyntax>().Single().Expression.Value.Should().BeOfType<MemberAccessSyntax>().Subject;
        read.Member.Should().Be("c");
        read.Target.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be(get.Parameters[0].Name);
    }

    // A variable is gone once its block has ended, in any function.
    [Fact]
    public void A_name_used_after_the_block_that_declares_it_is_an_error_at_the_name()
    {
        var file = new SourceFile("game.rs", "void H() { { u8 gone = 1; } u8 x = gone; } void Main() { H(); }");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(file));

        var diagnostic = thrown.Diagnostics.Single();
        diagnostic.Code.Should().Be(DiagnosticCodes.VariableOutOfScope);
        TextOf(file, diagnostic.Location).Should().Be("gone");
        diagnostic.Message.Should().Be(LanguageFrontend.OutOfScopeVariableMessage("gone"));
    }

    // Every scope a body sees binds: its parameters, type parameters and locals in every form, its type's members, the
    // program's top-level names and the constants the target declares later.
    [Fact]
    public void A_body_binds_every_name_its_scopes_declare()
    {
        var file = new SourceFile("game.rs", """
                                             enum Mode { Slow, Fast }
                                             const u8 Base = 2;
                                             u8 level = 3;
                                             struct Walker { u8 x; }
                                             struct Bat { u8 y; }
                                             union Flyer(Walker, Bat);
                                             static class Pace { static u8 step = 1; const u8 Top = 9; }
                                             struct Pool<T, const N> { u8 used; const u8 K = 1; u8 Count() { u8 s = 0; for (u8 i in 0..N) { s += K; } return s + used; } }
                                             u8 Pick<const M>(u8 a, ref u8 b)
                                             {
                                                 let c = a + M + Base + level + Pace.step + Pace.Top;
                                                 const u8 d = 1;
                                                 Walker walkers[2];
                                                 ref Walker w = ref walkers[d];
                                                 for (u8 j = 0; j < 2; j++) { b += j; }
                                                 Flyer f;
                                                 switch (f) { case Walker x { c += x.x; } case Bat y { c += y.y; } }
                                                 c += f switch { Walker => 1, Bat => 2 };
                                                 Mode m = Mode.Fast;
                                                 i16 width = Viewport.Width;
                                                 return c + w.x + countof(walkers);
                                             }
                                             void Main() { }
                                             """);

        var lowered = LowerWhole(file);

        lowered.Aggregates.Should().BeEmpty();
    }

    // A local, a parameter or a type pattern's designation named like the type hides it from where it is declared, for
    // a path, a call, an index, countof and a compound assignment alike; a function that sees no such name reaches the
    // static members.
    [Fact]
    public void A_name_that_hides_the_class_leaves_its_qualified_uses_to_the_local()
    {
        const string source = """
                              struct Holder { u8 n; u8 t[2]; }
                              struct Other { u8 m; }
                              union Slot(Holder, Other);
                              struct Box
                              {
                                 static u8 n;
                                 static u8 t[2];
                                 static u8 M() => 1;
                              }
                              void Plain(u8 i)
                              {
                                 Box.n = Box.M();
                                 Box.t[i] = countof(Box.t);
                                 Box.n *= 2;
                                 Box.t[i] <<= 1;
                              }
                              void Hidden(u8 i)
                              {
                                 Holder Box;
                                 Box.n = Box.M();
                                 Box.t[i] = countof(Box.t);
                                 Box.n *= 2;
                                 Box.t[i] <<= 1;
                              }
                              void Designated(Slot slot)
                              {
                                 switch (slot) { case Holder Box { Box.n = 1; } case Other other { Box.n = 2; } }
                              }
                              """;

        const string expected = """
                                union Slot(Holder, Other);
                                struct Holder { u8 n; u8 t; }
                                struct Other { u8 m; }
                                struct Box { }
                                u8 Box::n;
                                u8 Box::t[2];
                                u8 Box::M() => 1;
                                void Plain(u8 i)
                                {
                                 Box::n = Box::M();
                                 Box::t[i] = countof(Box::t);
                                 Box::n = Box::n * 2;
                                 Box::t[i] = Box::t[i] << 1;
                                }
                                void Hidden(u8 i)
                                {
                                 Holder Box;
                                 Box.n = Box.M();
                                 Box.t[i] = countof(Box.t);
                                 Box.n = Box.n * 2;
                                 Box.t[i] = Box.t[i] << 1;
                                }
                                void Designated(Slot slot)
                                {
                                 switch (slot) { case Holder { Box.n = 1; } case Other { Box::n = 2; } }
                                }
                                """;

        AssertLowered(source, expected);
    }

    // A static method, like a constant's initializer, sees the type's constants and static fields but no instance
    // member, so a field's name there means what it means outside the type. In a method, a loop's variable named like
    // a field ends with the loop. A parameter named like the type
    // leaves its static fields reachable, and a default value reads a static field or calls a static method.
    [Fact]
    public void Each_member_name_binds_to_what_its_scope_holds()
    {
        const string source = """
                              const u8 x = 5;
                              struct video { static u8 count; const u8 K = 2; u8 x; void Tick() { count = K; for (u8 x = 0; x < 1; x = x + 1) { } x = count; } }
                              struct Box { u8 x; static inline pure u8 F() => x; }
                              struct Bin { static u8 n; u8 got; void Put(u8 a = n) { got = a; } static void Set(u8 Bin) { n = Bin; } static u8 Twice(u8 v) => v * 2; static u8 Pick(u8 n, u8 m = n) => m; }
                              u8 G(u8 b = Bin.n) => b;
                              u8 H(u8 b = Bin.Twice(2)) => b;
                              """;

        const string expected = """
                                const u8 x = 5;
                                const u8 video::K = 2;
                                struct video { u8 x; }
                                struct Box { u8 x; }
                                struct Bin { u8 got; }
                                u8 video::count;
                                u8 Bin::n;
                                void Tick(this video video::this)
                                {
                                 video::count = video::K;
                                 for (u8 x = 0; x < 1; x = x + 1) { }
                                 video::this.x = video::count;
                                }
                                inline pure u8 Box::F() => x;
                                void Put(this Bin Bin::this, u8 a = Bin::n)
                                {
                                 Bin::this.got = a;
                                }
                                void Bin::Set(u8 Bin)
                                {
                                 Bin::n = Bin;
                                }
                                u8 Bin::Twice(u8 v) => v * 2;
                                u8 Bin::Pick(u8 n, u8 m = n) => m;
                                u8 G(u8 b = Bin::n) => b;
                                u8 H(u8 b = Bin::Twice(2)) => b;
                                """;

        AssertLowered(source, expected);
    }

    private static string TextOf(SourceFile file, SourceSpan span) => file.Text.Substring(span.Start, span.Length);

    private static ProgramSyntax Lower(SourceFile file) => LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(new RetroSharpParser().Parse(file).Value));

    // The merged whole program, which the target preparation lowers with what its pipeline declares later.
    private static ProgramSyntax LowerWhole(SourceFile file) => LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(
        new RetroSharpParser().Parse(file).Value,
        whole: new WholeProgram([]) { Documents = [file] },
        targetConstants: [new DeclarationSymbol(DeclarationKind.Constant, StaticMemberName.Of("Viewport", "Width"), "Viewport", "Width")]));

    private static string WithoutWhitespace(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private static void AssertLowered(string source, string expected)
    {
        var visitor = new PrintNodeVisitor();
        Lower(new SourceFile("", source)).Accept(visitor);
        WithoutWhitespace(visitor.ToString()).Should().Be(WithoutWhitespace(expected));
    }
}
