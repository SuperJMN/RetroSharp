using System.Globalization;
using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public class LanguageFrontendTests
{
    [Fact]
    public void Authored_preparation_erases_closed_language_abstractions()
    {
        var (program, binding) = Bound("""
                            interface IValue { pure u8 Value(); }
                            struct Value : IValue { u8 value; }
                            union Slot(Value) : IValue;
                            inline pure u8 Value(this Value value) => value.value;
                            inline pure u8 Read<T>(T value) where T : IValue => value.Value();
                            void Main()
                            {
                                {
                                    Value value = { value: 3 };
                                    Slot slot = value;
                                    u8 observed = Read<Slot>(slot);
                                }
                            }
                            """);

        var result = LanguageFrontend.Default.PrepareAuthoredProgram(program, binding);

        result.Should().BeOfType<AuthoredProgramPreparation>();
        result.Program.Interfaces.Should().BeEmpty();
        result.Program.Unions.Should().BeEmpty();
        result.Program.Structs.Should().NotContain(type => type.TypeParameters.Count != 0);
        result.Program.Functions.Should().NotContain(function => function.TypeParameters.Count != 0);
        Assert.IsType<BlockSyntax>(Assert.Single(
            result.Program.Functions.Single(function => function.Name == "Main").Block.Statements));
    }

    [Fact]
    public void Preparation_without_a_build_target_checks_the_effects_of_the_variant_in_the_program()
    {
        const string source = """
            u8 frame;
            [target("gb")] void Advance() { frame += 1; }
            pure void Update() { Advance(); }
            void Main() { Update(); }
            """;
        var (program, binding) = Bound(source);

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding),
            DiagnosticCodes.FunctionContractViolation, source, "Advance()");
    }

    [Fact]
    public void Generated_finalization_preserves_diagnostic_precedence()
    {
        const string source = """
                            u8 last;
                            pure u8 Read(u8 value)
                            {
                                last = 2;
                                return value;
                            }
                            void Main() { u8 observed = Read(1); }
                            """;

        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.FunctionContractViolation, source, "last = 2");

        error.Message.Should().StartWith("pure function 'Read' writes outside its own locals");
    }

    [Fact]
    public void Generated_finalization_rejects_countof_across_scalar_shadow()
    {
        var (program, binding) = Bound(
            """
            void Main()
            {
                u8 values[4];
                if (true)
                {
                    u8 values;
                    const u8 Count = countof(values);
                }
            }
            """);

        var action = () => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding);

        action.Should().Throw<InvalidOperationException>().WithMessage("*countof(values)*");
    }

    [Fact]
    public void Authored_preparation_infers_non_literal_let_type()
    {
        var result = Prepared.Of(new RetroSharpParser().Parse("void Main(){ i16 worldY = 273; let footWorldY = worldY + 31; }").Value).Program;

        var function = Assert.Single(result.Functions);
        var declaration = Assert.IsType<DeclarationSyntax>(function.Block.Statements[1]);
        declaration.Type.Should().Be("i16");
        declaration.IsImmutable.Should().BeTrue();
    }

    [Fact]
    public void Shared_transforms_preserve_nested_block_bodies()
    {
        var (program, binding) = Bound(
            """
            inline u8 Increment(u8 value)
            {
                u8 result = value + 1;
                return result;
            }

            void Main()
            {
                {
                    let original = 1;
                    u8 next = Increment(original);
                    {
                        next = Increment(next);
                    }
                }
            }
            """);

        var authored = LanguageFrontend.Default.PrepareAuthoredProgram(program, binding).Program;
        var finalized = LanguageFrontend.Default.FinalizeGeneratedProgram(authored, binding).Program;

        var block = Assert.IsType<BlockSyntax>(Assert.Single(
            finalized.Functions.Single(function => function.Name == "Main").Block.Statements));
        Assert.IsType<BlockSyntax>(block.Statements.Last());
        var calls = new CallCollector();
        calls.Visit(block);
        calls.Names.Should().NotContain("Increment");
        Assert.IsType<DeclarationSyntax>(block.Statements[0]).Type.Should().Be("u8");
    }

    [Fact]
    public void Struct_field_array_length_and_countof_are_folded()
    {
        var finalized = Compiled("""
                            static class Board
                            {
                                const u8 CellCount = 120;
                            }
                            const u8 Rows = 3;
                            struct Enemy
                            {
                                u8 hp;
                            }
                            struct Game
                            {
                                u8 board[Board.CellCount];
                                Enemy enemies[2];
                                u8 rows[Rows];
                            }
                            struct Mirror
                            {
                                u8 cells[countof(Game.board)];
                            }
                            const u8 Slots = countof(Game.enemies);
                            void Main()
                            {
                                const u8 Rows = 7;
                                Game game;
                                const u8 BoardCells = countof(game.board);
                                const u8 EnemyCount = countof(game.enemies);
                                u8 x = BoardCells + EnemyCount + countof(game.rows) + Slots;
                            }
                            """);

        var gameStruct = finalized.Structs.Single(s => s.Name == "Game");
        var boardField = gameStruct.Fields.Single(f => f.Name == "board");
        boardField.ArrayLength.HasValue.Should().BeTrue();
        Folded(boardField.ArrayLength.Value).Should().Be("120");
        // A field's length may count another struct's field.
        Folded(finalized.Structs.Single(s => s.Name == "Mirror").Fields.Single().ArrayLength.Value).Should().Be("120");

        var mainFunc = finalized.Functions.Single(f => f.Name == "Main");
        var xDecl = mainFunc.Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "x");
        xDecl.Initialization.HasValue.Should().BeTrue();
        // A field's length is its struct's, which a local constant of the same name does not change.
        Folded(xDecl.Initialization.Value).Should().Be("127");
    }

    [Fact]
    public void Top_level_constants_fold_static_class_constants()
    {
        var (program, binding) = Bound("""
                            static class Follow
                            {
                                const i16 Lead = 12;
                                const i16 Window = Span + 1;
                            }
                            const i16 Doubled = Follow.Lead * 2;
                            const i16 Span = 3;
                            struct Game
                            {
                                u8 cells[Doubled];
                            }
                            void Main()
                            {
                                u8 x = Doubled + Follow.Window;
                            }
                            """);

        var finalized = LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding).Program;
        var cells = finalized.Structs.Single(s => s.Name == "Game").Fields.Single(f => f.Name == "cells");
        Folded(cells.ArrayLength.Value).Should().Be("24");
        var x = finalized.Functions.Single(f => f.Name == "Main").Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "x");
        Folded(x.Initialization.Value).Should().Be("28");
    }

    // A typed constant holds the value a variable of its type gives where it is stored, a word computing at 16 bits, while
    // a length, which has no type, reads its exact value (#2885).
    [Fact]
    public void A_typed_constant_holds_the_value_its_destination_computes()
    {
        var (program, binding) = Bound("""
                            const u8 Rows = 20;
                            const u8 Cols = 18;
                            const u16 Half = Rows * Cols / 2;
                            const Wide = (u16)(Rows * Cols / 2);
                            struct Board { u8 cells[Rows * Cols / 2]; }
                            void Main() { u16 half = Half; u16 wide = Wide; }
                            """);

        var finalized = LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding).Program;
        var locals = finalized.Functions.Single(f => f.Name == "Main").Block.Statements.OfType<DeclarationSyntax>().ToList();

        Folded(finalized.Structs.Single(s => s.Name == "Board").Fields.Single().ArrayLength.Value).Should().Be("180");
        Folded(locals.Single(d => d.Name == "half").Initialization.Value).Should().Be("180");
        Folded(locals.Single(d => d.Name == "wide").Initialization.Value).Should().Be("180");
    }

    [Fact]
    public void A_byte_constant_whose_value_depends_on_the_width_names_the_cast_that_fixes_it()
    {
        const string source = "const u8 Two = 2; const u8 Half = (Two - 3) / 2; void Main() { }";

        var error = DiagnosticAssert.Throws(() => Prepared.FinalizedUnprepared(new RetroSharpParser().Parse(source).Value), DiagnosticCodes.ConstantNotComputable, source, "(Two - 3) / 2");

        error.Message.Should().Contain("Two - 3 leaves its u8 type").And.Contain("Write (u8)(Two - 3) to compute it in its type").And.Contain("or declare the constant with a word type");
    }

    [Theory]
    [InlineData("const u8 Two = 2; const u16 Pick = Two * 200 > 150 ? 1 : 2; void Main() { }", "Two * 200 > 150 ? 1 : 2")]
    [InlineData("const u8 Two = 2; const u16 Truth = Two * 200 > 150; void Main() { }", "Two * 200 > 150")]
    public void A_constant_whose_comparison_reads_a_value_that_left_its_type_names_the_cast_and_no_word_type(string source, string located)
    {
        var error = DiagnosticAssert.Throws(() => Prepared.FinalizedUnprepared(new RetroSharpParser().Parse(source).Value), DiagnosticCodes.ConstantNotComputable, source, located);

        error.Message.Should().Contain("Write (u8)(Two * 200) to compute it in its type").And.NotContain("word type");
    }

    [Fact]
    public void A_class_constant_names_its_sibling_members_without_qualifying_them()
    {
        var program = Compiled("""
                            const u8 A = 1;
                            static class V
                            {
                                const i16 A = 12 * 16;
                                const u8 N = 3;
                                const u8 Table[N] = [1, N - 1, 3];
                                const u8 Sibling = A / 16;
                                const u8 Last = Table[1] + countof(Table);
                                const u8 Qualified = V.A / 16 + V.Table[1] + countof(V.Table);
                            }
                            void Main()
                            {
                                u8 a = V.Sibling;
                                u8 b = V.Last;
                                u8 c = V.Qualified;
                            }
                            """);

        var main = program.Functions.Single(f => f.Name == "Main");
        string Value(string name) => Folded(main.Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == name).Initialization.Value);

        Value("a").Should().Be("12");
        Value("b").Should().Be("5");
        Value("c").Should().Be("17");
    }

    [Fact]
    public void A_class_method_names_the_constants_of_its_class_without_qualifying_them_unless_a_parameter_or_local_hides_them()
    {
        var (program, binding) = Bound("""
                            static class V
                            {
                                const u8 A = 3;
                                const u8 T[2] = [5, 7];
                                static pure u8 Plain() => A + T[1] + countof(T);
                                static pure u8 Qualified() => V.A + V.T[1] + countof(V.T);
                                static pure u8 Param(u8 A) => A;
                                static inline u8 Local() { const u8 T = 9; return T + A; }
                                static pure u8 Default(u8 x = A) => x;
                                static pure u8 Pattern(Phase p) => p switch { Walk A => A.x, Fly f => f.y };
                                static void Statement(Phase p, u8 o) { switch (p) { case Walk A { o = A.x; } case Fly f { } } }
                            }
                            const u16 A = 300;
                            struct Walk { u8 x; }
                            struct Fly { u8 y; }
                            union Phase(Walk, Fly);
                            struct Box
                            {
                                const u8 K = 4;
                                u8 field;
                                void Read() { field = K + field; }
                                void Shadowed(u8 K) { field = K + field; }
                                pure u8 DefaultRead(u8 x = K) => x;
                            }
                            void Main() { }
                            """);

        var functions = Compiled(program, binding).Functions;
        // A type pattern's designation hides the member in its own case or arm, before any union lowering.
        var arm = Assert.IsType<SwitchExpressionSyntax>(program.Functions.Single(f => f.Name == "V::Pattern").Block.Statements
            .OfType<ReturnSyntax>().Single().Expression.Value).Arms.First();
        Render(arm.Value).Should().Be("A.x");
        var switchCase = Assert.IsType<SwitchSyntax>(program.Functions.Single(f => f.Name == "V::Statement").Block.Statements.Single()).Cases.First();
        Assert.IsType<AssignmentSyntax>(Assert.IsType<ExpressionStatementSyntax>(switchCase.Block.Statements.Single()).Expression).Right
            .Should().BeOfType<MemberAccessSyntax>().Which.Target.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("A");
        static string Render(ExpressionSyntax expression) => expression switch
        {
            _ when LanguageFrontend.ConstantValue(expression) is int => Folded(expression),
            IdentifierSyntax identifier => identifier.Identifier,
            MemberAccessSyntax member => Render(member.Target) + "." + member.Member,
            BinaryExpressionSyntax { Operator: var _ } binary => $"{Render(binary.Left)}+{Render(binary.Right)}",
            _ => expression.GetType().Name,
        };
        string Returned(string name) => Render(functions.Single(f => f.Name == name).Block.Statements
            .OfType<ReturnSyntax>().Single().Expression.Value);

        Returned("V::Plain").Should().Be("12");
        Returned("V::Qualified").Should().Be("12");
        Returned("V::Param").Should().Be("A");
        Returned("V::Local").Should().Be("12");
        Returned("V::Default").Should().Be("x");
        Folded(functions.Single(f => f.Name == "V::Default").Parameters.Single().DefaultValue.Value).Should().Be("3");
        Folded(functions.Single(f => f.Name == "DefaultRead").Parameters.Last().DefaultValue.Value).Should().Be("4");
        string Assigned(string name) => Render(((AssignmentSyntax)functions.Single(f => f.Name == name).Block.Statements
            .OfType<ExpressionStatementSyntax>().Single().Expression).Right);
        Assigned("Read").Should().Be("4+Box::this.field");
        Assigned("Shadowed").Should().Be("K+Box::this.field");
    }

    [Theory]
    [InlineData("A = 4;", "A")]
    [InlineData("V.A = 4;", "V.A")]
    [InlineData("A++;", "A")]
    public void Writing_a_class_constant_is_refused_naming_the_constant(string write, string located)
    {
        var source = $"static class V {{ const u8 A = 3; static void F() {{ {write} }} }} void Main() {{ V.F(); }}";
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.ConstantWrite, source, located);

        error.Message.Should().StartWith("Cannot write to constant 'V.A' in function 'V.F': ").And.EndWith("declare an ordinary variable instead.");
    }

    [Fact]
    public void A_parameter_named_like_the_class_compiles_when_no_member_is_named_unqualified()
    {
        var program = Parse("static class V { const u8 A = 3; static u8 F(u8 V) => V; } void Main() { }");

        program.Functions.Should().Contain(f => f.Name == "V::F");
    }

    [Fact]
    public void Writing_an_element_of_a_class_const_array_is_refused_naming_the_array()
    {
        const string write = "T[0] = 1;";
        var source = $"static class V {{ const u8 T[2] = [5, 7]; static void F() {{ {write} }} }} void Main() {{ V.F(); }}";
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.ConstArrayWrite, source, "T[0] = 1");

        error.Message.Should().StartWith("Cannot write to const array 'V.T': ");
    }

    [Fact]
    public void An_invalid_constant_is_reported_rather_than_the_constants_that_name_it()
    {
        const string source = """
                              const i16 Doubled = Lead * 2;
                              static class Follow
                              {
                                  const i16 Window = Lead + 1;
                              }
                              const i16 Lead = Missing;
                              void Main()
                              {
                                  u8 x = Doubled + Follow.Window;
                              }
                              """;
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.ConstantNotLiteral, source, "Missing");

        error.Message.Should().Be("Constant 'Lead' must be initialized with a literal, earlier constant, or constant integer expression.");
    }

    [Theory]
    [InlineData(
        "interface IValue { i16 Value(); } static class Holder { static IValue current; } void Main() { }",
        DiagnosticCodes.StaticInterfaceViolation,
        "static IValue current;",
        "Interface type 'IValue' may only appear as a helper parameter; static field 'Holder.current' would require runtime interface storage. Declare a named closed union whose cases implement the interface instead.")]
    [InlineData(
        "static class Box { static u8 seed; static u8 copy = seed + 1; } void Main() { }",
        DiagnosticCodes.ConstantNotLiteral,
        "seed + 1",
        "Static field 'Box.copy' must start at a constant, since no code runs before it is read; assign the value in a function instead.")]
    [InlineData(
        "static class Box { static i16 w = Four(); } inline pure i16 Four() => 4; void Main() { }",
        DiagnosticCodes.ConstantNotLiteral,
        "Four()",
        "Static field 'Box.w' must start at a constant, since no code runs before it is read; assign the value in a function instead.")]
    [InlineData(
        "static class A { static u8 n = 300; } void Main() { }",
        DiagnosticCodes.ConstantOutOfRange,
        "300",
        "Constant 300 does not fit u8 static field 'A.n' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    public void A_static_field_that_cannot_work_is_an_error_at_the_field(string source, string code, string located, string message)
    {
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(
            () => Compiled(program, binding),
            code,
            source,
            located);

        error.Diagnostics.Single().Message.Should().Be(message);
    }

    // A stage that reads the functions, structs or globals of a lowered program fails in sight when the types are
    // still as written, instead of missing what they declare.
    public static TheoryData<Func<ProgramSyntax, object>> StagesOfALoweredProgram() => new(
        program => LanguageFrontend.Default.PrepareAuthoredProgram(program, LanguageFrontend.Bind(program)),
        program => LanguageFrontend.Default.FinalizeGeneratedProgram(program, LanguageFrontend.Bind(program)),
        program => LanguageFrontend.RemoveBranchesDecidedBy(program, new Dictionary<string, int>()),
        program => LanguageFrontend.CaptureInPlaceOperands(program, (_, _, _) => null));

    [Theory]
    [MemberData(nameof(StagesOfALoweredProgram))]
    public void A_stage_of_a_lowered_program_given_classes_still_as_written_is_an_internal_error(Func<ProgramSyntax, object> stage)
    {
        var program = new RetroSharpParser().Parse("struct A { u8 x; } void Main() { A a; }").Value;

        var run = () => stage(program);

        run.Should().Throw<InternalCompilerError>().WithMessage("Type 'A' reached a stage after the lowering of aggregates; lower the program's aggregates first.");
    }

    // The program's entry holds the static fields, so a program with static fields and no entry is an error that says to
    // declare one (#3186).
    [Fact]
    public void A_static_field_with_no_entry_to_hold_it_is_an_error_that_asks_for_Main()
    {
        var (program, binding) = Bound("static class A { static u8 n; } void Run() { A.n = 1; }");

        var finalize = () => Compiled(program, binding);

        finalize.Should().Throw<CompilerDiagnosticException>().Which.Diagnostics.Select(error => (error.Code, error.Message))
            .Should().Equal((DiagnosticCodes.MissingMain, "The program has no entry; declare 'void Main()', where it starts."));
    }

    [Fact]
    public void Countof_uses_the_array_field_on_the_parameter_type()
    {
        var finalized = Compiled("""
                            struct Short { u8 items[2]; }
                            struct Long { u8 items[5]; }
                            void ReadShort(ref Short value)
                            {
                                u8 count = countof(value.items);
                            }
                            void Main()
                            {
                                Short value;
                                ReadShort(ref value);
                            }
                            """);

        var readShort = finalized.Functions.Single(function => function.Name == "ReadShort");
        var count = Assert.IsType<DeclarationSyntax>(Assert.Single(readShort.Block.Statements));
        Assert.IsType<ConstantSyntax>(count.Initialization.Value).Value.Should().Be("2");
    }

    [Fact]
    public void Countof_rejects_a_field_that_is_not_an_array_on_the_parameter_type()
    {
        const string source = """
                              struct HasArray { u8 items[5]; }
                              struct HasScalar { u8 items; }
                              void Read(ref HasScalar value)
                              {
                                  u8 count = countof(value.items);
                              }
                              void Main() { HasScalar value; Read(ref value); }
                              """;
        var error = DiagnosticAssert.Throws(() => Compiled(source), DiagnosticCodes.ConstantNotComputable, source, "countof(value.items)");
        error.Message.Should().Contain("countof(value.items)");
    }

    [Fact]
    public void Fixed_field_array_rejects_nonconstant_length()
    {
        const string source = "struct Game { u8 board[unknown]; } void Main() { Game game; }";
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.ConstantNotLiteral, source, "unknown");
        error.Message.Should().Contain("Game.board array length");
    }

    [Fact]
    public void An_aggregate_that_contains_itself_by_value_is_refused_at_its_declaration()
    {
        const string source = "struct A { B b; } struct B { A a; } void Main() { }";
        var (program, binding) = Bound(source);

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.RecursiveStructure, source, "struct A { B b; }");
    }

    // The type rule's scopes measure sizeof before the fold refuses the type, and give a type that holds itself no size.
    [Fact]
    public void A_size_of_an_aggregate_that_contains_itself_is_refused_at_its_declaration()
    {
        const string source = "struct A { u8 x; A inner; } void Main() { let w = sizeof(A) * 100; }";
        var (program, binding) = Bound(source);

        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(program, binding).Program;

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(prepared, binding), DiagnosticCodes.RecursiveStructure, source, "struct A { u8 x; A inner; }");
    }

    // A field of a type no value of which is stored is refused where its struct is declared, before anything is folded.
    [Fact]
    public void A_struct_field_of_a_type_with_no_storage_is_refused()
    {
        const string source = "struct S { string s; } void Main() { }";
        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding), DiagnosticCodes.StringUse, source, "string s;");
        error.Message.Should().Contain("sizeof(string) in 'S' has no size");
    }

    // A struct field's length reads sizeof and offsetof as every other constant position does (#4049): the bind's
    // layouts, of a scalar, of a struct and of a type parameter its struct is closed over.
    [Theory]
    [InlineData("struct R { u8 more[sizeof(u16)]; }", "R", 2)]
    [InlineData("struct P { u8 a; u16 b; } struct R { u8 more[offsetof(P, b) + sizeof(P)]; }", "R", 4)]
    [InlineData("struct P { u8 a; u16 b; } struct Buf<T> { u8 raw[sizeof(T) + 1]; }", "Buf<P>", 4)]
    public void A_struct_fields_length_reads_sizeof_and_offsetof(string declarations, string type, int size)
    {
        var source = $"{declarations} u8 held; void Main() {{ {type} r; held = sizeof({type}); while (true) {{ }} }}";

        var finalized = Prepared.Finalized(Parse(source)).Program;

        var field = finalized.Structs.Single(structure => structure.Fields.Any(each => each.ArrayLength.HasValue)).Fields.Single();
        Assert.IsType<ConstantSyntax>(field.ArrayLength.Value).Value.ToString().Should().Be(size.ToString(CultureInfo.InvariantCulture));
        finalized.ToSyntaxString().Should().Contain($"held={size};");
    }

    // The size of a struct with an array field is one value wherever a constant may stand (#4004), and so is a field's
    // offset: the fold of an expansion, which holds no layout, leaves them for the program's fold.
    [Fact]
    public void A_size_of_a_struct_with_an_array_field_is_its_value_in_every_position()
    {
        const string source =
            """
            struct Progress { u8 hearts; bool cleared[4]; }
            u8 Take(u8 value) => value;
            void Main()
            {
                Progress progress;
                u8 size = sizeof(Progress);
                u8 marks[sizeof(Progress)];
                if (progress.hearts != sizeof(Progress)) { progress.hearts = size + sizeof(Progress); }
                marks[0] = Take(sizeof(Progress));
                if (progress.hearts != offsetof(Progress, cleared)) { progress.hearts = 0; }
            }
            """;

        Finalized(source).Should().Be(Finalized(source
            .Replace("sizeof(Progress)", "5", StringComparison.Ordinal)
            .Replace("offsetof(Progress, cleared)", "1", StringComparison.Ordinal)));

        static string Finalized(string text)
        {
            var (program, binding) = Bound(text);
            var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(program, binding).Program;
            return LanguageFrontend.Default.FinalizeGeneratedProgram(prepared, binding).Program.ToSyntaxString();
        }
    }

    [Fact]
    public void Generated_finalization_rejects_language_abstractions_that_the_target_ready_result_forbids()
    {
        var (program, binding) = Bound("interface IValue { pure u8 Value(); } void Main() { }");

        var error = Assert.Throws<InternalCompilerError>(
            () => LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding));

        error.Message.Should().Be("Language frontend postcondition failed: interface declarations remain.");
    }

    [Fact]
    public void A_qualified_call_to_a_static_method_that_writes_breaks_the_pure_contract()
    {
        const string source = """
                            static class Geometry
                            {
                                static u8 tests;
                                static bool Axis(i16 a, i16 b) { tests++; return a < b; }
                                static inline pure bool Rect(i16 a, i16 b) => Geometry.Axis(a, b);
                            }
                            void Main() { bool hit = Geometry.Rect(1, 2); }
                            """;

        var (program, binding) = Bound(source);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding), DiagnosticCodes.FunctionContractViolation, source, "Geometry.Axis(a, b)");

        error.Message.Should().Be("pure function 'Geometry.Rect' writes outside its own locals here; a pure function writes only its locals and its by-value parameters, so write to a local and return it, or remove 'pure'.");
    }

    // Purity is what the body does, not a keyword (#3415): a function that writes only its locals and its by-value
    // parameters is pure, statements and early returns included, whether or not it says so. A pure function whose
    // value takes such a call becomes statements in turn, as any value helper does.
    [Fact]
    public void A_function_that_writes_nothing_its_caller_sees_is_pure_without_saying_so()
    {
        const string source = """
                            u8 limit;
                            u8 Clamp(u8 v) { u8 top = limit; if (v > top) { return top; } return v; }
                            pure u8 Twice(u8 v) => Clamp(v) * 2;
                            void Main() { u8 observed = Twice(3); }
                            """;

        var calls = new CallCollector();
        calls.Visit(Compiled(source).Functions.Single(function => function.Name == "Main").Block);

        calls.Names.Should().NotContain(["Twice", "Clamp"]);
    }

    // An argument whose evaluation writes nothing is passed as written, at no cost, whether its function says pure or not.
    [Fact]
    public void A_call_of_a_function_that_writes_nothing_is_passed_as_written()
    {
        const string source = """
                            u8 limit;
                            u8 Half(u8 v) => v / 2;
                            u8 Twice(u8 v) => v + v;
                            void Main() { u8 observed = Twice(Half(limit)); }
                            """;

        var main = Compiled(source).Functions.Single(function => function.Name == "Main");

        main.Block.Statements.OfType<DeclarationSyntax>().Select(declaration => declaration.Name).Should().Equal("observed");
    }

    // What a function writes is read from its body (#3415): its locals and by-value scalar parameters are its own, and
    // anything else it writes, directly or through what it calls, breaks a pure promise at the first such write.
    [Theory]
    [InlineData("u8 g; pure u8 F() { g += 1; return g; }", "g += 1")]
    [InlineData("u8 g; pure u8 F() { g++; return g; }", "g++")]
    [InlineData("u8 table[4]; pure u8 F(u8 i) { table[i] = 1; return i; }", "table[i] = 1")]
    [InlineData("struct P { u8 x; } pure u8 F(ref P p) { p.x = 1; return 1; }", "p.x = 1")]
    [InlineData("struct P { u8 x; } void Set(ref P p) { p.x = 1; } P shared; pure u8 F() { Set(ref shared); return 1; }", "Set(ref shared)")]
    [InlineData("u8 g; void Bump() { g = g + 1; } pure u8 F() { Bump(); return g; }", "Bump()")]
    [InlineData("extern u8 Read(); pure u8 F() => Read();", "Read()")]
    [InlineData("u8 g; u8 Tick() { g = g + 1; return g; } u8 Pick(u8 v = Tick()) => v; pure u8 F() => Pick();", "Pick()")]
    [InlineData("u8 g; u8 Tick() { g = g + 1; return g; } pure extern u8 Read(u8 v = Tick()); pure u8 F() => Read();", "Read()")]
    [InlineData("u8 n; pure u8 F() { ref u8 r = ref n; r = r + 1; return r; }", "r = r + 1")]
    [InlineData("u8 cells[4]; pure u8 F() { ref u8 cell = ref cells[1]; cell = 9; return cell; }", "cell = 9")]
    [InlineData("u8 g; pure u8 F(bool b = true) { if (b) { u8 g = 0; g = 1; return g; } g = 2; return g; }", "g = 2")]
    [InlineData("u8 g; pure u8 F() { g = 1; g = 2; return g; }", "g = 1")]
    [InlineData("u8 g; u8 Bump() { g = 1; return g; } pure u8 F() { u8 x = Bump(); return x; }", "Bump()")]
    [InlineData("u8 g; u8 Bump() { g = 1; return 0; } pure u8 F() { u8 cells[2]; cells[Bump()] = 3; return cells[0]; }", "Bump()")]
    [InlineData("u8 g; u8 Bump() { g = 1; return 0; } pure u8 F() { u8 cells[2]; cells[Bump()]++; return cells[0]; }", "Bump()")]
    [InlineData("u8 g; u8 Bump() { g = 1; return 0; } pure u8 F() { u8 s = 0; for (u8 i in Bump()..4) { s += i; } return s; }", "Bump()")]
    [InlineData("u8 g; u8 Bump() { g = 1; return 4; } pure u8 F() { u8 s = 0; for (u8 i in 0..Bump()) { s += i; } return s; }", "Bump()")]
    [InlineData("extern void Poke(); void Tick() { Poke(); } pure u8 F() { Tick(); return 1; }", "Tick()")]
    [InlineData("extern void Poke(); void Tick() { Poke(); } pure u8 F() { Poke(); Tick(); return 1; }", "Poke()")]
    [InlineData("pure u8 F() { Video.Wait(); return 1; }", "Video.Wait()")]
    [InlineData("ptr<u8> p; void Poke() { *p = 1; } pure u8 F() { Poke(); return 1; }", "Poke()")]
    [InlineData("ptr<u8> p; pure u8 F() { *p = 1; return 1; }", "*p = 1")]
    [InlineData("ptr<u8> p; void Poke() { *p = 1; } pure u8 F() { *p = 2; Poke(); return 1; }", "*p = 2")]
    public void A_pure_function_is_reported_at_its_first_write_its_caller_sees(string declarations, string write)
    {
        var source = declarations + "\nvoid Main() { u8 observed = F(); }";

        var (program, binding) = Bound(source);

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding), DiagnosticCodes.FunctionContractViolation, source, write);
    }

    [Theory]
    [InlineData("pure u8 F() { u8 local = 1; local += 2; local++; return local; }")]
    [InlineData("pure u8 F() { u8 cells[2]; cells[1] = 3; return cells[1]; }")]
    [InlineData("pure u8 F(u8 v = 2) { v += 1; v++; return v; }")]
    [InlineData("enum Mode { Off, On } Mode current; pure u8 F(Mode m = Mode.Off) { m = current; return (u8)m; }")]
    [InlineData("pure extern u8 Read(); pure u8 F() => Read();")]
    [InlineData("u8 g; u8 Peek(u8 v = 1) => g + v; pure u8 F() => Peek();")]
    [InlineData("pure u8 F() { u8 own = 1; ref u8 r = ref own; r = 2; return own; }")]
    [InlineData("u8 n; pure u8 F(bool b = true) { if (b) { ref u8 r = ref n; return r; } else { u8 r = 0; r = 5; return r; } }")]
    [InlineData("u8 i; pure u8 F() { u8 s = 0; for (u8 i in 0..4) { s += i; i += 1; } return s; }")]
    [InlineData("struct P { u8 x; } P shared; u8 Get(ref P p) => p.x; pure u8 F() => Get(ref shared);")]
    [InlineData("struct P { u8 x; } P shared; pure extern u8 Get(ref P p); pure u8 F() => Get(ref shared);")]
    public void A_function_that_writes_only_its_own_is_pure(string declarations)
    {
        var source = declarations + "\nvoid Main() { u8 observed = F(); }";

        var (program, binding) = Bound(source);

        var prepare = () => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding);

        prepare.Should().NotThrow();
    }

    // What a function writes is read through its callees, so a recursive one reports its recursion, not its promise.
    [Fact]
    public void A_recursive_pure_function_reports_its_recursion()
    {
        const string source = """
                            pure u8 Count(u8 n) => n == 0 ? 0 : Count(n - 1);
                            void Main() { u8 observed = Count(3); }
                            """;

        var (program, binding) = Bound(source);

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding), DiagnosticCodes.RecursiveFunction, source, "Count(n - 1)");
    }

    [Fact]
    public void A_recursive_implementation_of_a_pure_member_reports_its_recursion()
    {
        const string source = """
                            interface ICount { pure u8 Count(u8 n); }
                            struct Item : ICount { u8 Count(u8 n) => n == 0 ? 0 : Count(n - 1); }
                            void Main() { Item item; u8 observed = item.Count(3); }
                            """;

        var (program, binding) = Bound(source);

        DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(program, binding), DiagnosticCodes.RecursiveFunction, source, "Count(n - 1)");
    }

    [Fact]
    public void A_constant_reads_a_named_bool_shows_each_cast_outermost_first_and_refuses_a_literal_that_is_not_an_integer()
    {
        var casts = new List<string>();

        new OperandTypes(_ => null, cast => casts.Add(cast.Type), [])
            .TryConstant(new CastSyntax("u8", new CastSyntax("i8", new IdentifierSyntax("true"))), out var value)
            .Should().BeTrue();

        value.Should().Be(1);
        casts.Should().Equal("u8", "i8");
        var text = TextLiteral(out var source);
        DiagnosticAssert.Throws(() => new OperandTypes(_ => null, _ => { }, []).TryConstant(text, out _), DiagnosticCodes.ConstantNotLiteral, source, "\"text\"")
            .Message.Should().Be("constant must be a constant integer.");
    }

    private static ConstantSyntax TextLiteral(out string source)
    {
        source = "void Main() { u8 a = \"text\"; }";
        var main = Parse(source).Functions.Single();
        return Assert.IsType<ConstantSyntax>(Assert.IsType<DeclarationSyntax>(main.Block.Statements[0]).Initialization.Value);
    }

    private static ProgramSyntax Parse(string source) => Bound(source).Program;

    // The program as written compiled through the authored preparation and the finalization, as the compiler does.
    private static ProgramSyntax Compiled(string source)
    {
        var (program, binding) = Bound(source);
        return Compiled(program, binding);
    }

    private static ProgramSyntax Compiled(ProgramSyntax program, NameBinding binding) =>
        LanguageFrontend.Default.FinalizeGeneratedProgram(LanguageFrontend.Default.PrepareAuthoredProgram(program, binding).Program, binding).Program;

    // The program as written lowered, with the bind it was lowered from.
    private static (ProgramSyntax Program, NameBinding Binding) Bound(string source)
    {
        var result = new RetroSharpParser().Parse(source);
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        var binding = LanguageFrontend.Bind(result.Value);
        return (LanguageFrontend.LowerAggregates(binding), binding);
    }

    private sealed class CallCollector : SyntaxWalker
    {
        public List<string> Names { get; } = [];

        protected override void VisitFunctionCall(FunctionCall node)
        {
            Names.Add(node.Name);
            base.VisitFunctionCall(node);
        }
    }

    // The value the fold gives an expression, whatever literal it writes it as.
    internal static string Folded(ExpressionSyntax expression) =>
        LanguageFrontend.ConstantValue(expression) is int value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"no constant: {expression.GetType().Name}";
}
