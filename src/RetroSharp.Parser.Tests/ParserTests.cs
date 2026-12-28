namespace RetroSharp.Parser.Tests;

public class ParserTests
{
    [Theory]
    [InlineData("class Actor { u8 x; void Step() { x++; } }")]
    [InlineData("class Tools { static void Tick() { } }")]
    public void A_bare_class_is_rejected_at_the_keyword_with_both_alternatives(string source)
    {
        var result = new RetroSharpParser().Parse(source);

        var error = Assert.Single(result.Error.Diagnostics);
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.SyntaxError, error.Code);
        Assert.Equal("class", source.Substring(error.Location.Start, error.Location.Length));
        Assert.Equal("Use 'struct' for a value with fields or methods, or 'static class' to group functions.", error.Message);
    }

    [Fact]
    public void Empty_main()
    {
        var source = @"i16 main() { }";
        AssertParse(source);
    }

    [Fact]
    public void Line_comment_is_ignored()
    {
        var source = "// header comment\ni16 main() { a = 12; // trailing comment\n }";
        AssertParse(source, "i16 main() { a = 12; }");
    }

    [Fact]
    public void Block_comment_is_ignored()
    {
        var source = "i16 main() { /* block\n spanning lines */ a = 12; }";
        AssertParse(source, "i16 main() { a = 12; }");
    }

    [Theory]
    [InlineData(42)]
    [InlineData(1)]
    [InlineData(2304)]
    public void Return_integer_constant(int constant)
    {
        var source = $@"i16 main() {{ return {constant}; }}";
        AssertParse(source);
    }

    [Fact]
    public void Assignment()
    {
        var source = @"i16 main() { a = 12; }";
        AssertParse(source);
    }

    [Fact]
    public void Declaration()
    {
        var source = """
                     i16 main() 
                     { 
                        i16 a = 1;
                        i16 b = 2;                         
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Multiple_lines()
    {
        var source = @"i16 main() { i16 b = 13; i16 a = 1; }";
        AssertParse(source);
    }

    [Fact]
    public void More_than_one_function()
    {
        var source = @"i16 main() { } void another() { }";
        AssertParse(source);
    }

    [Fact]
    public void Import_declaration()
    {
        var result = new RetroSharpParser().Parse("import RetroSharp.Portable2D; void Main() { }");

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : "");
        result.Value.Imports.Should().ContainSingle().Which.Path.Should().Be("RetroSharp.Portable2D");
    }

    [Fact]
    public void Import_declarations_must_precede_other_declarations()
    {
        new RetroSharpParser().Parse("void Main() { } import RetroSharp.Portable2D;")
            .Should().Fail();
    }

    [Fact]
    public void Using_declaration()
    {
        var result = new RetroSharpParser().Parse("using Runner.Player; void Main() { }");

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : "");
    }

    [Fact]
    public void Using_declarations_must_precede_other_declarations()
    {
        new RetroSharpParser().Parse("void Main() { } using Runner.Player;")
            .Should().Fail();
    }

    [Fact]
    public void Function_with_arguments()
    {
        var source = @"i16 main(i16 a, i16 b) { }";
        AssertParse(source);
    }

    [Fact]
    public void Arithmetic_addition()
    {
        var source = @"i16 main() { a = b + c; }";
        AssertParse(source);
    }

    [Fact]
    public void Arithmetic_mult()
    {
        var source = @"i16 main() { a = b * c; }";
        AssertParse(source);
    }

    [Fact]
    public void Equality()
    {
        var source = @"i16 main() { a = b == c; }";
        AssertParse(source);
    }

    [Fact]
    public void Inequality()
    {
        var source = @"i16 main() { a = b != c; }";
        AssertParse(source);
    }

    [Fact]
    public void Greater_than()
    {
        var source = @"i16 main() { a = b > c; }";
        AssertParse(source);
    }

    [Fact]
    public void Less_than()
    {
        var source = @"i16 main() { a = b < c; }";
        AssertParse(source);
    }

    [Fact]
    public void Less_than_or_equal()
    {
        var source = @"i16 main() { a = b <= c; }";
        AssertParse(source);
    }

    [Fact]
    public void Greater_than_or_equal()
    {
        var source = @"i16 main() { a = b >= c; }";
        AssertParse(source);
    }

    [Fact]
    public void True()
    {
        var source = @"i16 main() { a = true; }";
        AssertParse(source);
    }

    [Fact]
    public void False()
    {
        var source = @"i16 main() { a = false; }";
        AssertParse(source);
    }

    [Fact]
    public void Empty_return()
    {
        var source = @"i16 main() { return; }";
        AssertParse(source);
    }

    [Fact]
    public void If_statement_without_else()
    {
        var source = @"i16 main() { if (a > b) { return a; }}";
        AssertParse(source);
    }

    [Fact]
    public void If_statement_with_else()
    {
        var source = @"i16 main() { if (a > b) { return a; } else { return b; } }";
        AssertParse(source);
    }

    [Fact]
    public void While_loop()
    {
        var source = @"i16 main() { while (true) { a = a + 1; } }";
        AssertParse(source);
    }

    [Fact]
    public void Nested_lexical_block_is_preserved_as_a_statement()
    {
        const string source = "void Main() { { u8 value = 1; } }";

        var result = new RetroSharpParser().Parse(source);

        result.Should().Succeed();
        var block = Assert.IsType<BlockSyntax>(Assert.Single(result.Value.Functions.Single().Block.Statements));
        Assert.IsType<DeclarationSyntax>(Assert.Single(block.Statements));
        result.Value.ToSyntaxString().Should().BeEquivalentToIgnoringWhitespace(source);
    }

    [Fact]
    public void Scope_is_an_ordinary_identifier_and_not_a_block_statement()
    {
        const string source = "u8 scope(u8 scope) { return scope; } void Main() { u8 scope = 1; scope = scope + 1; scope(scope); }";

        AssertParse(source);
        new RetroSharpParser().Parse("void Main() { scope { RunBattle(); } }").Should().Fail();
    }

    [Fact]
    public void Do_while_loop()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        do
                        {
                           x++;
                           if (x == 1)
                           {
                              continue;
                           }
                           x += 2;
                        } while (x < 3);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Parenthesis_are_OK()
    {
        var source = @"i16 main() { a = 2*(3+2); }";
        AssertParse(source);
    }

    [Fact]
    public void Call()
    {
        var source = @"i16 main() { Func(13); }";
        AssertParse(source);
    }

    [Fact]
    public void Expression_bodied_function()
    {
        var source = """
                     u8 choose_speed(u8 moving, u8 fast) => moving != 0 ? fast : 0;

                     void Main()
                     {
                        u8 moving = 1;
                        u8 fast = 2;
                        u8 speed = choose_speed(moving, fast);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Inline_and_pure_function_modifiers()
    {
        var source = """
                     inline pure u8 step(u8 value) => value + 1;

                     void Main()
                     {
                        u8 next = step(4);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Function_modifiers_are_preserved_in_the_ast()
    {
        var result = new RetroSharpParser().Parse("inline pure u8 step(u8 value) => value + 1;");

        result.Should().Succeed();
        var function = Assert.Single(result.Value.Functions);
        function.IsInline.Should().BeTrue();
        function.IsPure.Should().BeTrue();
    }

    [Fact]
    public void Function_parameter_default_value()
    {
        var source = """
                     u8 step(u8 value, u8 amount = value + 1) => value + amount;

                     void Main()
                     {
                        u8 next = step(4);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Switch_expression()
    {
        var source = """
                     void Main()
                     {
                        u8 state = 2;
                        u8 speed = state switch { 0 => 0, 1, 2 => 3, 3..6 => 5, _ => 1 };
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Switch_expression_is_preserved_in_the_ast()
    {
        var result = new RetroSharpParser().Parse("void Main(){ u8 state = 2; u8 speed = state switch { 0 => 0, _ => 1 }; }");

        result.Should().Succeed();
        var function = Assert.Single(result.Value.Functions);
        var declaration = Assert.IsType<DeclarationSyntax>(function.Block.Statements[1]);
        Assert.IsType<SwitchExpressionSyntax>(declaration.Initialization.Value);
    }

    [Fact]
    public void Function_call_named_arguments()
    {
        var source = """
                     u8 step(u8 value, u8 amount = value + 1) => value + amount;

                     void Main()
                     {
                        u8 next = step(amount: 5, value: 4);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Qualified_dot_calls()
    {
        var source = """
                     void Main()
                     {
                        Video.Init();
                        Input.Poll();
                        Camera.SetPosition(4, 0);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Qualified_dot_call_is_preserved_in_the_ast()
    {
        var result = new RetroSharpParser().Parse("void Main(){ Video.Init(); }");

        result.Should().Succeed();
        var function = Assert.Single(result.Value.Functions);
        var statement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(function.Block.Statements));
        var call = Assert.IsType<QualifiedCallSyntax>(statement.Expression);
        call.Qualifier.Should().Be("Video");
        call.Method.Should().Be("Init");
    }

    [Fact]
    public void Receiver_method_declaration_and_call()
    {
        var source = """
                     struct Actor
                     {
                        u8 x;
                     }

                     inline void Move(this Actor actor, u8 dx)
                     {
                        actor.x += dx;
                     }

                     void Main()
                     {
                        Actor actor;
                        actor.Move(2);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void A_class_is_returned_as_written_with_its_members_and_unresolved_qualified_calls()
    {
        var result = new RetroSharpParser().Parse(
            """
            struct Actor
            {
                u8 x;
                const u8 Limit = 3;
                const u8 Steps[] = [1, 2];
                static u8 count = 0;
                inline void Move(u8 dx) { x += dx; }
                static u8 Make() { return Limit; }
            }

            void Main() { u8 made = Actor.Make(); }
            """);

        result.Should().Succeed();
        var program = result.Value;
        var actor = Assert.Single(program.Aggregates);
        actor.Name.Should().Be("Actor");
        actor.Fields.Select(field => field.Name).Should().Equal("x");
        actor.Constants.Select(constant => constant.Name).Should().Equal("Limit");
        actor.ConstArrays.Select(array => array.Name).Should().Equal("Steps");
        actor.StaticFields.Select(field => field.Name).Should().Equal("count");
        actor.InstanceMethods.Select(method => (method.Name, method.Parameters.Count)).Should().Equal(("Move", 1));
        actor.StaticMethods.Select(method => method.Name).Should().Equal("Make");
        program.Structs.Should().BeEmpty();
        program.Constants.Should().BeEmpty();
        program.TopLevelDeclarations.Should().BeEmpty();
        program.Declarations.Should().BeEmpty();
        var main = Assert.Single(program.Functions);
        main.Name.Should().Be("Main");
        var call = Assert.IsType<QualifiedCallSyntax>(((DeclarationSyntax)main.Block.Statements.Single()).Initialization.Value);
        (call.Qualifier, call.Method).Should().Be(("Actor", "Make"));
    }

    [Fact]
    public void Static_class_rejects_runtime_object_features()
    {
        new RetroSharpParser().Parse("struct Actor { virtual void Update() { } }")
            .Should().Fail();
    }

    [Theory]
    [InlineData(
        "struct Actor { virtual void Update() { } }",
        "Unsupported managed-object form 'virtual': virtual dispatch requires a runtime method table; RetroSharp structs lower to fixed static data and receiver helpers.")]
    [InlineData(
        "struct Actor { override void Update() { } }",
        "Unsupported managed-object form 'override': overriding requires a runtime method table; RetroSharp structs lower to fixed static data and receiver helpers.")]
    [InlineData(
        "abstract struct Actor { }",
        "Unsupported managed-object form 'abstract': abstract dispatch requires a runtime method table; RetroSharp structs lower to fixed static data and receiver helpers.")]
    [InlineData(
        "void Main() { Actor actor = new Actor(); }",
        "Unsupported managed-object form 'new': object construction requires heap allocation and object headers; use fixed locals or struct initializers instead.")]
    [InlineData(
        "struct Actor { ~Actor() { } }",
        "Unsupported managed-object form 'destructor': destructors require runtime lifetime tracking and finalization; RetroSharp structs have no managed object lifetime.")]
    [InlineData(
        "void Main() { Actor actor; if (actor is Enemy) { } }",
        "Unsupported managed-object form 'is': runtime type tests require RTTI and object headers; RetroSharp structs have no runtime type identity.")]
    [InlineData(
        "void Main() { Actor actor; Enemy enemy = actor as Enemy; }",
        "Unsupported managed-object form 'as': runtime type tests require RTTI and object headers; RetroSharp structs have no runtime type identity.")]
    [InlineData(
        "void Main() { u8 typeId = typeof(Actor); }",
        "Unsupported managed-object form 'typeof': runtime type identity requires RTTI and object headers; RetroSharp structs have no runtime type identity.")]
    [InlineData(
        "void Main() { Actor actor; Enemy enemy = dynamic_cast<Enemy>(actor); }",
        "Unsupported managed-object form 'dynamic_cast': dynamic casts require RTTI and object headers; RetroSharp structs have no runtime type identity.")]
    public void Managed_object_forms_fail_with_cost_naming_diagnostics(string source, string expectedError)
    {
        var result = new RetroSharpParser().Parse(source);

        result.IsFailure.Should().BeTrue();
        result.Error.Message.Should().Be(expectedError);
    }

    // A string literal's value is its text with \" and \\ decoded (#2978), which are its only escapes.
    [Theory]
    [InlineData("\"triggers\"", "triggers")]
    [InlineData("\"a\\\"b\"", "a\"b")]
    [InlineData("\"dir\\\\\"", "dir\\")]
    public void A_string_literal_has_its_decoded_value(string literal, string value)
    {
        var result = new RetroSharpParser().Parse($"const string S = {literal};");

        result.Should().Succeed();
        Assert.Equal(value, Assert.IsType<ConstantSyntax>(Assert.Single(result.Value.Constants).Value).StringValue);
    }

    [Fact]
    public void A_string_literal_with_another_escape_is_one_error_at_it()
    {
        const string source = "const string S = \"do\\qr\";\nvoid Main() { }";

        var result = new RetroSharpParser().Parse(source);

        var error = Assert.Single(result.Error.Diagnostics);
        Assert.Equal(("\"do\\qr\"", "String \"do\\qr\" has the escape \\q, which a string does not take: a string takes only \\\" and \\\\."),
            (source.Substring(error.Location.Start, error.Location.Length), error.Message));
    }

    // Interpolated text is its segments, decoded, and its holes, each an expression where the author wrote it with its
    // alignment and format as written (#1224); the parser judges neither.
    [Fact]
    public void Interpolated_text_is_its_segments_and_its_holes()
    {
        const string source = """void Main() { Show($"SCORE {score:D6} {{x}} \"q\" {hp , -4}{F(a, b),3:X2}"); }""";

        var result = new RetroSharpParser().Parse(source);

        result.Should().Succeed();
        var call = (FunctionCall)((ExpressionStatementSyntax)Assert.Single(Assert.Single(result.Value.Functions).Block.Statements)).Expression;
        var text = Assert.IsType<InterpolatedStringSyntax>(Assert.Single(call.Parameters));
        Assert.Equal<(string?, string?, string?, string?, string)>(
            [
                ("SCORE ", null, null, null, "SCORE "),
                (null, "score", null, "D6", "{score:D6}"),
                (" {x} \"q\" ", null, null, null, " {{x}} \\\"q\\\" "),
                (null, "hp", "-4", null, "{hp , -4}"),
                (null, "F(a, b)", "3", "X2", "{F(a, b),3:X2}"),
            ],
            text.Parts.Select(part => (part.Text, Hole: part.Hole is { } hole ? source.Substring(hole.Span.Start, hole.Span.Length) : null, part.Alignment, part.Format,
                source.Substring(part.Span.Start, part.Span.Length))).ToArray());
    }

    [Theory]
    [InlineData("""$"{}" """, "{}", "A hole of interpolated text holds no value: write the value to show in it, such as {score}.")]
    [InlineData("""$"{,5}" """, "{,5}", "A hole of interpolated text holds no value: write the value to show in it, such as {score}.")]
    [InlineData("""$"{:D2}" """, "{:D2}", "A hole of interpolated text holds no value: write the value to show in it, such as {score}.")]
    [InlineData("""$"{a`}" """, "`", "token recognition error at: '`'")]
    [InlineData("""$"a{b" """, "{b", "A '{' in interpolated text opens a hole that no '}' closes: close it, or write '{{' for the character.")]
    [InlineData("""$"a}b" """, "}", "A '}' in interpolated text closes no hole: write '}}' for the character.")]
    [InlineData("""$"a\qb" """, "$\"a\\qb\"", "String $\"a\\qb\" has the escape \\q, which a string does not take: a string takes only \\\" and \\\\.")]
    [InlineData("""$"{a +}" """, "}", null)]
    public void Malformed_interpolated_text_is_one_error_where_it_is_written(string text, string located, string? message)
    {
        var source = $"void Main() {{ Show({text.TrimEnd()}); }}";

        var result = new RetroSharpParser().Parse(source);

        var error = Assert.Single(result.Error.Diagnostics);
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.SyntaxError, error.Code);
        Assert.Equal(located, source.Substring(error.Location.Start, error.Location.Length));
        Assert.Equal(message ?? error.Message, error.Message);
    }

    [Fact]
    public void Receiver_parameter_is_preserved_in_the_ast()
    {
        var result = new RetroSharpParser().Parse("struct Actor { u8 x; } void Move(this Actor actor, u8 dx){}");

        result.Should().Succeed();
        var function = Assert.Single(result.Value.Functions);
        function.Parameters[0].IsReceiver.Should().BeTrue();
    }

    [Fact]
    public void Explicit_ref_aggregate_parameter_mutates_caller()
    {
        var result = new RetroSharpParser().Parse("struct State { u8 value; } void Set(ref State state) { state.value = 7; } void Main() { State state; Set(ref state); }");

        result.Should().Succeed();
        var set = result.Value.Functions.Single(function => function.Name == "Set");
        set.Parameters[0].IsRef.Should().BeTrue();
        set.Parameters[0].IsReceiver.Should().BeFalse();
        var main = result.Value.Functions.Single(function => function.Name == "Main");
        var call = Assert.IsType<FunctionCall>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(main.Block.Statements.Skip(1))).Expression);
        Assert.IsType<RefArgumentSyntax>(Assert.Single(call.Parameters));
    }

    [Fact]
    public void Struct_declaration_and_member_access()
    {
        var source = """
                     struct Vec2
                     {
                        i16 x;
                        i16 y;
                     }

                     void Main()
                     {
                        Vec2 position;
                        position.x = 12;
                        position.y = position.x + 4;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Struct_initializer()
    {
        var source = """
                     struct Vec2
                     {
                        u8 x;
                        u8 y;
                     }

                     void Main()
                     {
                        Vec2 position = { x: 12, y: 7 };
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Type_named_struct_initializer_lowers_like_target_typed_initializer()
    {
        const string targetTyped = """
                                   struct Vec2
                                   {
                                      u8 x;
                                      u8 y;
                                   }

                                   void Main()
                                   {
                                      Vec2 position = { x: 12, y: 7 };
                                   }
                                   """;
        const string typeNamed = """
                                 struct Vec2
                                 {
                                    u8 x;
                                    u8 y;
                                 }

                                 void Main()
                                 {
                                    Vec2 position = Vec2 { x: 12, y: 7 };
                                 }
                                 """;

        var parser = new RetroSharpParser();
        var expected = parser.Parse(targetTyped);
        var actual = parser.Parse(typeNamed);

        expected.Should().Succeed();
        actual.Should().Succeed();
        actual.Value.ToSyntaxString().Should().BeEquivalentToIgnoringWhitespace(expected.Value.ToSyntaxString());
    }

    [Fact]
    public void Struct_initializer_field_shorthand()
    {
        var source = """
                     struct Vec2
                     {
                        u8 x;
                        u8 y;
                     }

                     void Main()
                     {
                        u8 x = 12;
                        u8 y = 7;
                        Vec2 position = { x, y: y + 1 };
                     }
                     """;
        var expected = """
                       struct Vec2
                       {
                          u8 x;
                          u8 y;
                       }

                       void Main()
                       {
                          u8 x = 12;
                          u8 y = 7;
                          Vec2 position = { x: x, y: y + 1 };
                       }
                       """;
        AssertParse(source, expected);
    }

    [Fact]
    public void Type_alias_declaration()
    {
        var source = """
                     type ActorIndex = u8;
                     type Position = Vec2;

                     struct Vec2
                     {
                        u8 x;
                        u8 y;
                     }

                     void Main()
                     {
                        ActorIndex actor = 1;
                        Position position;
                        position.x = actor;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Const_declaration()
    {
        var source = """
                     const u8 StartX = 40;

                     void Main()
                     {
                        i16 x = StartX;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Local_const_declaration()
    {
        var source = """
                     void Main()
                     {
                        const u8 StartX = 40;
                        const u8 StartY = StartX;
                        u8 x = StartY;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Sizeof_type_expression()
    {
        var source = """
                     struct Vec2
                     {
                        u8 x;
                        u16 y;
                     }

                     void Main()
                     {
                        const u8 Vec2Size = sizeof(Vec2);
                        const u8 PointerSize = sizeof(ptr<u8>);
                        u8 bytes[sizeof(Vec2)];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Offsetof_field_expression()
    {
        var source = """
                     struct Actor
                     {
                        u8 x;
                        u16 y;
                        bool active;
                     }

                     void Main()
                     {
                        const u8 YOffset = offsetof(Actor, y);
                        u8 bytes[offsetof(Actor, active)];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Enum_declaration_and_member_access()
    {
        var source = """
                     enum Direction
                     {
                        Left = 1,
                        Right,
                        Up = 8
                     }

                     void Main()
                     {
                        Direction direction = Direction.Right;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Fixed_size_array_declaration_and_constant_index_access()
    {
        var source = """
                     void Main()
                     {
                        u8 values[4];
                        values[0] = 40;
                        values[1] = values[0];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Fixed_size_array_initializer()
    {
        var source = """
                     void Main()
                     {
                        u8 values[3] = [1, 2, 3];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Fixed_size_struct_array_initializer()
    {
        var source = """
                     struct Actor
                     {
                        u8 x;
                        u8 y;
                        bool active;
                     }

                     void Main()
                     {
                        u8 seed = 3;
                        Actor actors[2] = [{ x: 1, active: 1 }, { y: seed + 1 }];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Fixed_size_array_initializer_can_infer_length()
    {
        var source = """
                     void Main()
                     {
                        u8 values[] = [1, 2, 3];
                     }
                     """;
        var expected = """
                       void Main()
                       {
                          u8 values[3] = [1, 2, 3];
                       }
                       """;
        AssertParse(source, expected);
    }

    [Fact]
    public void Countof_fixed_size_array_expression()
    {
        var source = """
                     void Main()
                     {
                        u8 values[4];
                        const u8 Count = countof(values);
                        u8 copy[countof(values)];
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Compound_assignment()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 1;
                        x += 2;
                        x -= 1;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Bitwise_expressions_and_compound_assignment()
    {
        var source = """
                     const Solid=1;
                     const Hazard=2;
                     const Toggle=4;
                     void Main()
                     {
                        u8 flags = 0;
                        flags |= Solid;
                        flags &= ~Hazard;
                        flags ^= Toggle;
                        u8 visible = flags & Solid;
                        u8 toggled = flags ^ Toggle;
                        u8 combined = flags | Toggle;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Value_returning_helper_call_expression()
    {
        var source = """
                     u8 set_flag(u8 flags, u8 mask)
                     {
                        return flags | mask;
                     }

                     void Main()
                     {
                        u8 flags = 0;
                        flags = set_flag(flags, 1);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Explicit_cast_expression()
    {
        var source = """
                     void Main()
                     {
                        u16 wide = 1;
                        u8 narrowed = (u8)(wide | 2);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Increment_and_decrement_statements()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 1;
                        x++;
                        x--;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void For_loop_with_local_initializer_and_compound_increment()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        for (u8 i = 0; i < 3; i += 1)
                        {
                           x += i;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void For_loop_with_postfix_increment()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        for (u8 i = 0; i < 3; i++)
                        {
                           x += i;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Range_for_loop()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        for (u8 i in 0..3)
                        {
                           x += i;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Bare_loop_statement_is_rejected()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        loop
                        {
                           x++;
                           if (x == 1)
                           {
                              continue;
                           }
                           if (x == 3)
                           {
                              break;
                           }
                        }
                     }
                     """;
        new RetroSharpParser().Parse(source)
            .Should().Fail();
    }

    [Fact]
    public void Fixed_size_array_runtime_index_access()
    {
        var source = """
                     void Main()
                     {
                        u8 values[4];
                        u8 i = 1;
                        values[i] += 1;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Fixed_size_struct_array_field_access()
    {
        var source = """
                     struct Actor
                     {
                        u8 x;
                        u8 y;
                        bool active;
                     }

                     void Main()
                     {
                        Actor actors[3];
                        u8 i = 1;
                        actors[0].x = 4;
                        actors[i].y += 1;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void For_loop_with_break_and_continue()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        for (u8 i = 0; i < 4; i += 1)
                        {
                           if (i == 1)
                           {
                              continue;
                           }
                           if (i == 3)
                           {
                              break;
                           }
                           x += 1;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Logical_conditions_preserve_both_operands()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        u8 y = 1;
                        if (x != 0 && y != 0)
                        {
                           x += 1;
                        }
                        if (x != 0 || y != 0)
                        {
                           y += 1;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Range_membership_condition()
    {
        var source = """
                     void Main()
                     {
                        u8 tile = 2;
                        if (tile in 1..4)
                        {
                           tile += 1;
                        }
                     }
                     """;
        var expected = """
                       void Main()
                       {
                          u8 tile = 2;
                          if (tile >= 1 && tile < 4)
                          {
                             tile += 1;
                          }
                       }
                       """;
        AssertParse(source, expected);
    }

    [Fact]
    public void Logical_value_expressions()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        u8 y = 1;
                        u8 both = x != 0 && y != 0;
                        u8 either = x != 0 || y != 0;
                        u8 notX = !(x != 0);
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Conditional_value_expression()
    {
        var source = """
                     void Main()
                     {
                        u8 moving = 1;
                        u8 speed = moving != 0 ? 2 : 0;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Conditional_value_expression_as_binary_operand_keeps_parentheses()
    {
        var source = """
                     void Main()
                     {
                        u8 moving = 1;
                        u8 speed = (moving != 0 ? 2 : 0) + 1;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Unary_not_condition()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        if (!(x != 0))
                        {
                           x += 1;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Else_if_chain()
    {
        var source = """
                     void Main()
                     {
                        u8 x = 0;
                        if (x == 0)
                        {
                           x += 1;
                        }
                        else if (x == 1)
                        {
                           x += 2;
                        }
                        else
                        {
                           x += 3;
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Switch_statement_without_fallthrough()
    {
        var source = """
                     void Main()
                     {
                        u8 state = 1;
                        u8 value;
                        switch (state)
                        {
                           case 0
                           {
                              value = 10;
                           }
                           case 1
                           {
                              value = 20;
                           }
                           default
                           {
                              value = 30;
                           }
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Switch_case_with_multiple_values()
    {
        var source = """
                     void Main()
                     {
                        u8 state = 1;
                        u8 value;
                        switch (state)
                        {
                           case 0, 1
                           {
                              value = 10;
                           }
                           default
                           {
                              value = 30;
                           }
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Switch_case_with_half_open_range()
    {
        var source = """
                     void Main()
                     {
                        u8 state = 2;
                        u8 value;
                        switch (state)
                        {
                           case 1..4
                           {
                              value = 10;
                           }
                           default
                           {
                              value = 30;
                           }
                        }
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Const_declaration_can_omit_type_annotation()
    {
        var source = """
                     const StartX=7;
                     void Main()
                     {
                        u8 x=StartX;
                        const NextX=StartX+1;
                        x=NextX;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Hex_binary_and_separated_integer_literals()
    {
        var source = """
                     const Mask = 0b1010_0000;
                     const Tile = 0x2A;
                     void Main()
                     {
                        u8 flags = Mask | 0x0F;
                        u8 tile = Tile;
                        u16 distance = 1_024u16;
                        i8 delta = -1i8;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Immutable_let_local_binding()
    {
        var source = """
                     void Main()
                     {
                        let speed = 2;
                        u8 next = speed + 1;
                     }
                     """;
        AssertParse(source);
    }

    [Fact]
    public void Immutable_let_local_binding_is_not_parsed_as_a_user_type()
    {
        var result = new RetroSharpParser().Parse("void Main(){ let speed = 2; }");

        result.Should().Succeed();
        var function = Assert.Single(result.Value.Functions);
        var declaration = Assert.IsType<DeclarationSyntax>(Assert.Single(function.Block.Statements));
        declaration.Type.Should().Be(DeclarationSyntax.InferredTypeName);
        declaration.IsImmutable.Should().BeTrue();
    }

    [Fact]
    public void Top_level_let_binding_is_rejected()
    {
        new RetroSharpParser().Parse("let speed = 2; void Main(){}")
            .Should().Fail();
    }

    [Fact]
    public void Extern_target_intrinsic_attributes_are_preserved()
    {
        var result = new RetroSharpParser().Parse(
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void gb_vblank_wait();

            void Main() { }
            """);

        result.Should().Succeed();
        var intrinsic = result.Value.Functions.Single(function => function.Name == "gb_vblank_wait");

        intrinsic.IsExtern.Should().BeTrue();
        intrinsic.Attributes.Select(attribute => attribute.Name).Should().Equal("target", "intrinsic");
        Assert.Equal("\"gb\"", Assert.IsType<ConstantSyntax>(intrinsic.Attributes[0].Arguments.Single()).Value);
        Assert.Equal("\"vblank_wait\"", Assert.IsType<ConstantSyntax>(intrinsic.Attributes[1].Arguments.Single()).Value);
    }

    [Theory]
    [InlineData("static class Tools { [target(\"gb\")] static void Pool() { } }", "Pool", "target")]
    [InlineData("static class Tools { static [target(\"gb\")] void Pool() { } }", "Pool", "target")]
    [InlineData("struct Tools { [target(\"gb\")] inline void Hit() { } }", "Hit", "target")]
    [InlineData("struct Tools { inline [target(\"gb\")] void Hit() { } }", "Hit", "target")]
    [InlineData("[target(\"gb\")] pure u8 Stale() => 1;", "Stale", "target")]
    [InlineData("pure [target(\"gb\")] u8 Stale() => 1;", "Stale", "target")]
    [InlineData("[target(\"gb\")] inline [intrinsic(\"x\")] void Stale() { }", "Stale", "target,intrinsic")]
    public void Attributes_come_before_or_after_the_modifiers_of_a_function(string declaration, string name, string attributes)
    {
        var result = new RetroSharpParser().Parse(declaration + "\nvoid Main() { }");

        result.Should().Succeed();
        result.Value.Aggregates.SelectMany(declared => declared.InstanceMethods.Concat(declared.StaticMethods))
            .Concat(result.Value.Functions)
            .Single(function => function.Name == name).Attributes.Select(attribute => attribute.Name)
            .Should().Equal(attributes.Split(','));
    }

    // The language keeps a parameter's attributes as data and gives them no meaning of its own.
    [Fact]
    public void A_parameter_keeps_the_attributes_written_before_it()
    {
        var result = new RetroSharpParser().Parse("""
            static class Doors { static void Set(i16 x, [tile_name] i16 tile, [note("a")] [b] ref i16 count, i16 y = 0) { } }
            void Main() { }
            """);

        result.Should().Succeed();
        var parameters = result.Value.Aggregates.Single().StaticMethods.Single(function => function.Name == "Set").Parameters;
        parameters.Select(parameter => string.Join(",", parameter.Attributes.Select(attribute => attribute.Name)))
            .Should().Equal("", "tile_name", "note,b", "");
        Assert.Equal("\"a\"", Assert.IsType<ConstantSyntax>(parameters[2].Attributes[0].Arguments.Single()).Value);
        parameters.Select(parameter => parameter.IsRef).Should().Equal(false, false, true, false);
    }

    [Fact]
    public void Struct_field_with_array_size()
    {
        var result = new RetroSharpParser().Parse("""
            struct Enemy { u8 x; }
            struct State {
                u8 board[120];
                Enemy enemies[2];
            }
            void Main() { }
            """);

        result.Should().Succeed();
        var state = result.Value.Aggregates.Single(s => s.Name == "State");
        state.Fields[0].Name.Should().Be("board");
        state.Fields[0].ArrayLength.HasValue.Should().BeTrue();
        state.Fields[1].Name.Should().Be("enemies");
        state.Fields[1].ArrayLength.HasValue.Should().BeTrue();
    }

    [Fact]
    public void Countof_and_index_with_qualified_identifiers_and_ref()
    {
        var result = new RetroSharpParser().Parse("""
            struct Player { u8 x; }
            struct Game {
                Player player;
                u8 board[120];
            }
            void UpdatePlayer(ref Player p) { }
            void Main() {
                Game game;
                u8 c = countof(game.board);
                game.board[0] = 5;
                UpdatePlayer(ref game.player);
            }
            """);

        result.Should().Succeed();
    }

    [Theory]
    [InlineData("pool.slots[i].motion.Step(f);", "motion")]
    [InlineData("pool.slots[i].body.motion.Step(f);", "body.motion")]
    public void A_method_called_on_a_field_of_an_indexed_element_takes_that_field_as_its_receiver(string statement, string members)
    {
        var result = new RetroSharpParser().Parse($"void Main() {{ {statement} }}");

        result.Should().Succeed();
        var call = result.Value.Functions.Single().Block.Statements.Single()
            .Should().BeOfType<ExpressionStatementSyntax>().Subject.Expression
            .Should().BeOfType<FunctionCall>().Subject;
        call.Name.Should().Be("Step");
        call.HasExplicitReceiver.Should().BeTrue();
        call.Parameters.Should().HaveCount(2);
        var path = new List<string>();
        var receiver = call.Parameters.First();
        while (receiver is MemberAccessSyntax memberAccess)
        {
            path.Insert(0, memberAccess.Member);
            receiver = memberAccess.Target;
        }

        string.Join(".", path).Should().Be(members);
        var element = receiver.Should().BeOfType<IndexExpressionSyntax>().Subject;
        element.BaseIdentifier.Should().Be("pool.slots");
        element.Index.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("i");
    }

    [Fact]
    public void Array_parameters_in_functions_and_interfaces_parse_and_round_trip()
    {
        const string source = """
            interface IBuffer
            {
                u8 Sum(u8 data[4]);
                void Fill(ref u8 dst[4], u8 value);
            }
            void Copy<T, const N>(T src[N], ref T dst[N])
            {
                for (u8 i = 0; i < N; i += 1)
                {
                    dst[i] = src[i];
                }
            }
            """;

        var parsed = new RetroSharpParser().Parse(source);

        parsed.Should().Succeed();
        var iface = parsed.Value.Interfaces.Single();
        iface.Methods[0].Parameters[0].ArrayLength.HasValue.Should().BeTrue();
        iface.Methods[1].Parameters[0].IsRef.Should().BeTrue();
        iface.Methods[1].Parameters[0].ArrayLength.HasValue.Should().BeTrue();
        var copy = parsed.Value.Functions.Single();
        copy.Parameters[0].IsRef.Should().BeFalse();
        copy.Parameters[0].ArrayLength.HasValue.Should().BeTrue();
        copy.Parameters[1].IsRef.Should().BeTrue();
        copy.Parameters[1].ArrayLength.HasValue.Should().BeTrue();
        AssertParse(source, source.Replace("<T, const N>", "", StringComparison.Ordinal));
    }

    private static void AssertParse(string source)
    {
        AssertParse(source, source);
    }

    private static void AssertParse(string source, string expected)
    {
        var sut = new RetroSharpParser();
        var result = sut.Parse(source);

        var visitor = new PrintNodeVisitor();
        result.Should().Succeed()
            .And.Subject.Value.ToSyntaxString().Should().BeEquivalentToIgnoringWhitespace(expected);
    }
}
