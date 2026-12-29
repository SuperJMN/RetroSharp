namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;
using GbCompiler = ExplicitPortable2DTestHost.GameBoy;

/// <summary>
/// Asset selectors (#1445): a field, static field, local or parameter of a resource declaration type holds one of
/// the program's top-level declared handles of that type. The language lowers it before any other
/// pass to a u8 index and, where a call takes a handle, to a compare chain whose branches name each
/// handle as a constant; a program that declares no selector is left exactly as it was. Every other
/// use is reported, on every target alike.
/// </summary>
[LongRunning]
public sealed class CrossTargetAssetSelectorTests
{
    private const string Declarations = """
        SceneAsset RoomA = Scene.Load("tiled-triggers/room-a.tmj");
        SceneAsset RoomB = Scene.Load("tiled-triggers/room-b.tmj");
        MusicAsset Theme = Music.Asset("managed-audio/theme.vgz");
        """;

    private static readonly SdkResourceDeclarationRegistry Registry =
        SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create());

    [Fact]
    public void A_program_without_selectors_is_left_as_it_was()
    {
        // Naming a handle where a call takes it is today's form; with no selector storage the pass
        // returns the very program it was given, so its lowering cannot change.
        var (program, binding) = Bound($$"""
            {{Declarations}}
            struct Game { u8 room; }
            void Main() { Game game; Scene.BeginActivate(RoomB); if (game.room == 1) { Music.Play(Theme); } }
            """);

        Assert.Same(program, SdkResourceSelectorLowering.Lower(program, Registry, binding));
    }

    [Fact]
    public void A_static_selector_is_never_one_of_the_handles_it_can_hold()
    {
        const string source = "static class Data { static SceneAsset Level = Scene.Load(\"level.tmj\"); } void Main() { }";

        var error = DiagnosticAssert.ThrowsCode(() => Lower(source), DiagnosticCodes.ResourceSymbolUse);

        Assert.Equal("The SceneAsset static field 'Data.Level' takes one of the program's top-level SceneAsset declarations, but the program declares none.", error.Message);
    }

    [Fact]
    public void A_selector_stores_an_index_and_a_call_on_it_names_each_handle_as_a_constant()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Door { SceneAsset target; }
            void Main()
            {
                Door door;
                door.target = RoomB;
                Scene.BeginActivate(door.target);
                Scene.BeginActivate(RoomA);
            }
            """);

        Assert.Equal("u8", lowered.Structs.Single(structure => structure.Name == "Door").Fields.Single().Type);
        var statements = lowered.Functions.Single(function => function.Name == "Main").Block.Statements;
        var assignment = Assert.IsType<AssignmentSyntax>(Assert.IsType<ExpressionStatementSyntax>(statements[1]).Expression);
        Assert.Equal("1", Assert.IsType<ConstantSyntax>(assignment.Right).Value);

        // if (door.target == 0) { Scene.BeginActivate(RoomA); } else { Scene.BeginActivate(RoomB); }
        var chain = Assert.IsType<IfElseSyntax>(statements[2]);
        var condition = Assert.IsType<BinaryExpressionSyntax>(chain.Condition);
        Assert.Equal("==", condition.Operator.Symbol);
        Assert.Equal("0", Assert.IsType<ConstantSyntax>(condition.Right).Value);
        Assert.Equal("RoomA", ActivatedWorld(chain.ThenBlock));
        Assert.Equal("RoomB", ActivatedWorld(chain.ElseBlock.Value));

        // A statement that names its handle stays the node it was.
        Assert.IsType<ExpressionStatementSyntax>(statements[3]);
        Assert.Equal("RoomA", ActivatedWorld(new BlockSyntax([statements[3]])));
    }

    // A field written through an alias of an alias declared after it, which names a resource type, is a selector as the
    // resource type is (#3069).
    [Fact]
    public void A_selector_written_through_an_alias_chain_stores_an_index()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            type Exit = Room;
            type Room = SceneAsset;
            struct Door { Exit target; }
            void Main()
            {
                Door door;
                door.target = RoomB;
                Scene.BeginActivate(door.target);
            }
            """);

        Assert.Equal("u8", lowered.Structs.Single(structure => structure.Name == "Door").Fields.Single().Type);
        var chain = Assert.IsType<IfElseSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[2]);
        Assert.Equal("RoomA", ActivatedWorld(chain.ThenBlock));
        Assert.Equal("RoomB", ActivatedWorld(chain.ElseBlock.Value));
    }

    // A static field stores a handle's index as an instance field does, from the constant it starts at on; it is selector
    // storage of its own, in a program that holds no other.
    [Fact]
    public void A_static_selector_field_stores_an_index_and_a_call_on_it_names_each_handle_as_a_constant()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            static class Hall { static SceneAsset current = RoomB; }
            void Main()
            {
                Hall.current = RoomA;
                Scene.BeginActivate(Hall.current);
            }
            """);

        var current = Assert.Single(lowered.TopLevelDeclarations, declaration => lowered.IsStaticField(declaration.Name));
        Assert.Equal("u8", current.Type);
        Assert.Equal("1", Assert.IsType<ConstantSyntax>(current.Initialization.Value).Value);

        var statements = lowered.Functions.Single(function => function.Name == "Main").Block.Statements;
        var assignment = Assert.IsType<AssignmentSyntax>(Assert.IsType<ExpressionStatementSyntax>(statements[0]).Expression);
        Assert.Equal("0", Assert.IsType<ConstantSyntax>(assignment.Right).Value);
        var chain = Assert.IsType<IfElseSyntax>(statements[1]);
        Assert.Equal("RoomA", ActivatedWorld(chain.ThenBlock));
        Assert.Equal("RoomB", ActivatedWorld(chain.ElseBlock.Value));
    }

    // A selector in a hole of the text a call passes, as an icon in a print (#3376), stands as the chain too: each branch
    // makes the call with the handle in that hole, the rest of the text as written.
    [Fact]
    public void A_selector_in_a_hole_of_text_names_each_handle_in_the_hole()
    {
        var lowered = Lower("""
            FontAsset Ui = Font.Asset("font.png", "AB");
            IconAsset Happy = Icon.Asset("happy.png");
            IconAsset Sad = Icon.Asset("sad.png");
            void Main()
            {
                u8 lives = 3;
                IconAsset face = Sad;
                if (lives == 0) { face = Happy; }
                Hud.Print(Ui, 1, 0, $"A{face}{lives}");
            }
            """);

        var chain = Assert.IsType<IfElseSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[3]);
        Assert.Equal(["A", "Happy", "lives"], PrintedParts(chain.ThenBlock));
        Assert.Equal(["A", "Sad", "lives"], PrintedParts(chain.ElseBlock.Value));
    }

    // A conditional of two declared handles where a call takes one (#3957) is the if/else an author writes: each branch
    // makes the call with its handle, in a program that holds no selector storage too.
    [Fact]
    public void A_conditional_of_handles_where_a_call_takes_one_makes_the_call_with_each_handle()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Game { u8 room; }
            void Main() { Game game; Scene.BeginActivate(game.room == 1 ? RoomB : RoomA); }
            """);

        var chain = Assert.IsType<IfElseSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[1]);
        Assert.IsType<BinaryExpressionSyntax>(chain.Condition);
        Assert.Equal("RoomB", ActivatedWorld(chain.ThenBlock));
        Assert.Equal("RoomA", ActivatedWorld(chain.ElseBlock.Value));
    }

    // In a value, the conditional is the ?: of the call with each handle; its branches may be handles its block declares.
    [Fact]
    public void A_conditional_of_handles_in_a_value_is_the_conditional_of_the_call_with_each_handle()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            void Main()
            {
                u8 room = 0;
                SceneAsset Side = Scene.Load("side.tmj");
                SceneAsset Back = Scene.Load("back.tmj");
                bool on = Scene.IsActive(room == 1 ? Side : Back);
            }
            """);

        var declaration = Assert.IsType<DeclarationSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[3]);
        var value = Assert.IsType<ConditionalExpressionSyntax>(declaration.Initialization.Value);
        Assert.Equal("Side", QueriedWorld(value.WhenTrue));
        Assert.Equal("Back", QueriedWorld(value.WhenFalse));
    }

    // A condition that compares a selector is lowered as any comparison of one, in a value too.
    [Fact]
    public void A_conditional_in_a_value_lowers_the_selector_its_condition_compares()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Door { SceneAsset target; }
            void Main() { Door door; bool on = Scene.IsActive(door.target == RoomA ? RoomB : RoomA); }
            """);

        var declaration = Assert.IsType<DeclarationSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[1]);
        var value = Assert.IsType<ConditionalExpressionSyntax>(declaration.Initialization.Value);
        AssertComparesIndex(value.Condition);
        Assert.Equal("RoomB", QueriedWorld(value.WhenTrue));
        Assert.Equal("RoomA", QueriedWorld(value.WhenFalse));
    }

    // A branch of another asset type, or one that is no asset, is reported where that branch is written.
    [Theory]
    [InlineData("Sfx.Play(c ? DieSfx : ThemeA);", "ThemeA", "Both branches of '?:' must be assets of one type: 'DieSfx' is a SfxAsset, but 'ThemeA' is a MusicAsset.")]
    [InlineData("Sfx.Play(c ? 3 : HurtSfx);", "3", "Both branches of '?:' must be assets of one type: '3' is no asset, but 'HurtSfx' is a SfxAsset.")]
    public void A_conditional_branch_that_is_no_asset_of_the_other_branch_type_is_reported_at_it(string statement, string branch, string expected)
    {
        var error = DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(ConditionalProgram(statement), SharedAssets), DiagnosticCodes.ResourceSymbolUse).Diagnostics[0];

        Assert.Equal(expected, error.Message);
        Assert.Equal(branch, error.Location.Document!.Text.Substring(error.Location.Start, error.Location.Length));
    }

    // A branch that is a selector stands as the selector's chain in its branch of the if.
    [Fact]
    public void A_conditional_of_a_handle_and_a_selector_makes_the_selector_chain_in_its_branch()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Door { SceneAsset target; u8 entry; }
            void Main() { Door door; Scene.BeginActivate(door.target == RoomA ? RoomB : door.target); }
            """);

        var chain = Assert.IsType<IfElseSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[1]);
        AssertComparesIndex(chain.Condition);
        Assert.Equal("RoomB", ActivatedWorld(chain.ThenBlock));
        var selected = Assert.IsType<IfElseSyntax>(Assert.Single(chain.ElseBlock.Value.Statements));
        Assert.Equal("RoomA", ActivatedWorld(selected.ThenBlock));
        Assert.Equal("RoomB", ActivatedWorld(selected.ElseBlock.Value));
    }

    // A conditional of handles in a hole of text a call passes makes the call with each handle in the hole.
    [Fact]
    public void A_conditional_of_handles_in_a_hole_of_text_names_each_handle_in_the_hole()
    {
        var lowered = Lower("""
            FontAsset Ui = Font.Asset("font.png", "AB");
            IconAsset Happy = Icon.Asset("happy.png");
            IconAsset Sad = Icon.Asset("sad.png");
            void Main()
            {
                u8 lives = 3;
                Hud.Print(Ui, 1, 0, $"A{(lives == 0 ? Happy : Sad)}{lives}");
            }
            """);

        var chain = Assert.IsType<IfElseSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[1]);
        Assert.Equal(["A", "Happy", "lives"], PrintedParts(chain.ThenBlock));
        Assert.Equal(["A", "Sad", "lives"], PrintedParts(chain.ElseBlock.Value));
    }

    // A selector that takes a conditional of handles stores the conditional of their indices.
    [Fact]
    public void A_selector_that_takes_a_conditional_of_handles_stores_the_conditional_of_their_indices()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Door { SceneAsset target; }
            void Main() { Door door; SceneAsset next = door.target == RoomA ? RoomB : RoomA; Scene.BeginActivate(next); }
            """);

        var declaration = Assert.IsType<DeclarationSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements[1]);
        var stored = Assert.IsType<ConditionalExpressionSyntax>(declaration.Initialization.Value);
        AssertComparesIndex(stored.Condition);
        Assert.Equal("1", Assert.IsType<ConstantSyntax>(stored.WhenTrue).Value);
        Assert.Equal("0", Assert.IsType<ConstantSyntax>(stored.WhenFalse).Value);
    }

    // A selector local holds the handle it was declared with wherever nothing after its declaration writes it: the call
    // it is passed to names that handle.
    [Fact]
    public void A_selector_local_nothing_writes_holds_its_declared_handle()
    {
        var activation = LoweredActivation(string.Empty);

        Assert.Equal("RoomA", ActivatedWorld(Assert.IsType<BlockSyntax>(activation)));
    }

    // A call that writes the local through its receiver, however the call is spelled, writes it as an assignment does
    // (#4662): the call it is passed to takes the chain.
    [Theory]
    [InlineData("next = RoomB;")]
    [InlineData("next.Swap();")]
    [InlineData("Swap(next);")]
    public void A_selector_local_written_after_its_declaration_is_passed_through_the_chain(string write)
    {
        var chain = Assert.IsType<IfElseSyntax>(LoweredActivation(write));

        Assert.Equal("RoomA", ActivatedWorld(chain.ThenBlock));
        Assert.Equal("RoomB", ActivatedWorld(chain.ElseBlock.Value));
    }

    // A class's method that takes a selector receives the selector a call on an instance passes it: the instance takes
    // the method's receiver, and the first argument its first parameter after it (#4662).
    [Fact]
    public void A_method_that_takes_a_selector_receives_it_from_a_call_on_an_instance()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            struct Room { u8 visits; void Enter(SceneAsset world) { visits += 1; Scene.BeginActivate(world); } }
            void Main() { Room room; SceneAsset next = RoomA; next = RoomB; room.Enter(next); }
            """);

        var call = Assert.IsType<ExpressionStatementSyntax>(lowered.Functions.Single(function => function.Name == "Main").Block.Statements.Last());
        Assert.Equal("next", Assert.IsType<IdentifierSyntax>(Assert.Single(Assert.IsType<QualifiedCallSyntax>(call.Expression).Parameters)).Identifier);
    }

    // The last statement of Main, which activates the scene a selector local holds after the given write.
    private static StatementSyntax LoweredActivation(string write) => Lower($$"""
        {{Declarations}}
        void Swap(this SceneAsset room) { room = RoomB; }
        void Main() { SceneAsset next = RoomA; {{write}} Scene.BeginActivate(next); }
        """).Functions.Single(function => function.Name == "Main").Block.Statements.Last();

    private const string ConditionalDeclarations = """
        SfxAsset HurtSfx = Sfx.Asset("platformer-assets/sfx/pull.vgm");
        SfxAsset DieSfx = Sfx.Asset("platformer-assets/sfx/jump.vgm");
        MusicAsset ThemeA = Music.Asset("managed-audio/theme.vgz");
        MusicAsset ThemeB = Music.Asset("platformer-assets/music/runner.vgz");
        SpriteAsset HeroA = Sprite.Asset("managed-audio/hero.png");
        SpriteAsset HeroB = Sprite.Asset("managed-world/hero.png");
        SceneAsset RoomA = Scene.Load("tiled-triggers/room-a.tmj");
        SceneAsset RoomB = Scene.Load("tiled-triggers/room-b.tmj");
        """;

    // The forms of the issue, and a nested conditional with a selector branch.
    public static TheoryData<string> ConditionalForms => new()
    {
        "Sfx.Play(c ? DieSfx : HurtSfx);",
        "Music.Play(c ? ThemeA : ThemeB);",
        "Sprite.Draw(c ? HeroA : HeroB, 8, 8, 0);",
        "Scene.BeginActivate(c ? RoomA : RoomB);",
        "SfxAsset pick = c ? DieSfx : HurtSfx; Sfx.Play(pick);",
        "PlayIt(c ? DieSfx : HurtSfx);",
        "if (Scene.IsActive(c ? RoomA : RoomB)) { hp = 2; }",
        "SfxAsset held = HurtSfx; if (hp == 3) { held = DieSfx; } Sfx.Play(c ? held : (hp == 1 ? DieSfx : HurtSfx));",
    };

    [Theory]
    [MemberData(nameof(ConditionalForms))]
    public void A_conditional_of_assets_builds_where_that_asset_type_is_taken(string statement)
    {
        var source = ConditionalProgram(statement);

        Assert.NotEmpty(GbCompiler.CompileSource(source, SharedAssets));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, SharedAssets));
    }

    [Fact]
    public void A_conditional_of_handles_builds_the_rom_of_its_if_else()
    {
        var conditional = ConditionalProgram("Sfx.Play(c ? DieSfx : HurtSfx);");
        var branches = ConditionalProgram("if (c) { Sfx.Play(DieSfx); } else { Sfx.Play(HurtSfx); }");

        Assert.Equal(GbCompiler.CompileSource(branches, SharedAssets), GbCompiler.CompileSource(conditional, SharedAssets));
        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(branches, SharedAssets), ExplicitPortable2DTestHost.Nes.CompileSource(conditional, SharedAssets));
    }

    private static string ConditionalProgram(string statement) => $$"""
        import RetroSharp.Portable2D;
        {{ConditionalDeclarations}}
        struct Player { u8 hp; }
        void PlayIt(SfxAsset s) { Sfx.Play(s); }
        void Main()
        {
            Video.Init();
            Audio.Init();
            Player player;
            while (true)
            {
                u8 hp = player.hp;
                bool c = hp == 0;
                {{statement}}
                player.hp = hp + 1;
                Video.WaitVBlank();
                Audio.Update();
            }
        }
        """;

    public static TheoryData<string, string> RejectedForms => new()
    {
        {
            "Scene.BeginActivate(door.target == RoomA ? RoomB : Theme);",
            "Both branches of '?:' must be assets of one type: 'RoomB' is a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            "door.target = door.target == RoomA ? RoomB : 2;",
            "Both branches of '?:' must be assets of one type: 'RoomB' is a SceneAsset, but '2' is no asset."
        },
        {
            "let pick = door.target == RoomA ? RoomB : RoomA;",
            "'pick' takes '(door.target == RoomA) ? RoomB : RoomA', which holds a SceneAsset: declare it as SceneAsset pick, since let infers no SceneAsset."
        },
        {
            "i16 value = door.target;",
            "'door.target' holds a SceneAsset: pass it where a call takes a SceneAsset, assign it to another SceneAsset, or compare it with == or !=; it has no other value."
        },
        {
            "door.target = Theme;",
            "The assignment to 'door.target' takes a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            "door.target = 2;",
            "The assignment to 'door.target' takes a SceneAsset: a declared SceneAsset, such as RoomA, or another SceneAsset field, local or parameter."
        },
        {
            "door.target += 1;",
            "'door.target' holds a SceneAsset, so it takes only '=' with a declared SceneAsset or another SceneAsset, not '+='."
        },
        {
            "let copy = door.target;",
            "'copy' takes 'door.target', which holds a SceneAsset: declare it as SceneAsset copy, since let infers no SceneAsset."
        },
        {
            "MusicAsset music = door.target;",
            "The MusicAsset local 'music' takes a MusicAsset, but 'door.target' holds a SceneAsset."
        },
        {
            "Go(Theme);",
            "SceneAsset parameter 'Go.world' takes a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            // A method called through a field path takes its selector parameters as a function does.
            "Hall hall; hall.front.Enter(Theme);",
            "SceneAsset parameter 'Door.Enter.world' takes a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            "SfxAsset sound = door.target;",
            "The SfxAsset local 'sound' holds one of the program's top-level SfxAsset declarations, but the program declares none."
        },
        {
            // A field of a type the program declares no handle of builds; storing into it is reported.
            "door.sound = door.sound;",
            "The assignment to 'door.sound' takes one of the program's top-level SfxAsset declarations, but the program declares none."
        },
    };

    [Theory]
    [MemberData(nameof(RejectedForms))]
    public void A_selector_used_any_other_way_is_reported_on_every_target(string statement, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            struct Door { SceneAsset target; SfxAsset sound; void Enter(SceneAsset world) { Scene.BeginActivate(world); } }
            struct Hall { Door front; }
            void Go(SceneAsset world) { Scene.BeginActivate(world); }
            void Main() { Video.Init(); Door door; {{statement}} while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    // A static field holds a selector as an instance field does, and a message spells it as every message spells a static
    // field, through its class, in a method of that class too.
    public static TheoryData<string, string, string> RejectedFormsOfStaticFields => new()
    {
        {
            "void Bump() { current += 1; }",
            "",
            "'Hall.current' holds a SceneAsset, so it takes only '=' with a declared SceneAsset or another SceneAsset, not '+='."
        },
        {
            "",
            "Hall.spare.target += 1;",
            "'Hall.spare.target' holds a SceneAsset, so it takes only '=' with a declared SceneAsset or another SceneAsset, not '+='."
        },
        {
            "",
            "i16 value = Hall.current;",
            "'Hall.current' holds a SceneAsset: pass it where a call takes a SceneAsset, assign it to another SceneAsset, or compare it with == or !=; it has no other value."
        },
        {
            "void Bump() { spare.target = Theme; }",
            "",
            "The assignment to 'Hall.spare.target' takes a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            "static SceneAsset first = Theme;",
            "",
            "The SceneAsset static field 'Hall.first' takes a SceneAsset, but 'Theme' is a MusicAsset."
        },
        {
            // An array of selectors is no selector storage, in a static field as in a field.
            "static SceneAsset rooms[2];",
            "",
            "Resource type 'SceneAsset' is compile-time only and cannot be stored in static field 'Hall.rooms'."
        },
    };

    [Theory]
    [MemberData(nameof(RejectedFormsOfStaticFields))]
    public void A_static_selector_field_used_any_other_way_is_reported(string members, string statement, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            struct Door { SceneAsset target; }
            struct Hall { static SceneAsset current; static Door spare; {{members}} }
            void Main() { Video.Init(); {{statement}} while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    // A method names its own fields without the receiver the frontend gives it, so a message quotes them that way.
    public static TheoryData<string, string> RejectedFormsInMethods => new()
    {
        {
            "doors[0].target += 1;",
            "'doors[0].target' holds a SceneAsset, so it takes only '=' with a declared SceneAsset or another SceneAsset, not '+='."
        },
        {
            "i16 value = doors[0].target;",
            "'doors[0].target' holds a SceneAsset: pass it where a call takes a SceneAsset, assign it to another SceneAsset, or compare it with == or !=; it has no other value."
        },
    };

    [Theory]
    [MemberData(nameof(RejectedFormsInMethods))]
    public void A_selector_a_method_names_is_quoted_as_the_method_writes_it(string statement, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            struct Door { SceneAsset target; }
            struct Hall { Door doors[2]; void Bump() { {{statement}} } }
            void Main() { Video.Init(); Hall hall; hall.Bump(); while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    // A selector field takes its one byte from the bind on, so a check by the size of a struct that holds one
    // runs before any backend (#3130).
    [Fact]
    public void A_selector_field_takes_its_one_byte_at_the_bind()
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            struct Door { SceneAsset target; u8 entry; }
            struct Hall { Door door; MusicAsset theme; }
            void Main() { Video.Init(); u8 a[3]; a[sizeof(Hall)] = 0; while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(
            "Index 3 is outside array 'a', whose 3 elements are 0..2.",
            DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ArrayIndexOutOfRange).Message);
    }

    [Fact]
    public void A_selector_parameter_by_ref_is_reported()
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            void Bounce(ref SceneAsset world) { }
            void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(
            "SceneAsset parameter 'Bounce.world' is passed by ref, which only structs are; hold the SceneAsset in a field of one and pass that by ref.",
            DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    [Fact]
    public void The_accepted_forms_build_on_every_target()
    {
        // Fields, static fields and fields of static aggregates, locals, parameters with defaults, aggregates holding a
        // selector passed by ref, struct initializers, copies, comparisons, and handle positions in statements and in
        // values. A field of
        // a type the program declares no handle of, which it never uses, builds too, and so does a function that
        // passes a parameter of such a type where a handle goes, positionally or by name, which no call can enter (#3750).
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            struct Door { SceneAsset target; u8 entry; SfxAsset sound; }
            void Ring(SfxAsset sound) { Sfx.Play(sound); }
            void Chime(SfxAsset sound) { Sfx.Play(sound: sound); }
            void Go(SceneAsset world = RoomA) { Scene.BeginActivate(world); }
            void Swap(ref Door door) { if (door.target == RoomA) { door.target = RoomB; } else { door.target = RoomA; } }
            struct Hall
            {
                static SceneAsset current = RoomB;
                static Door spare = { target: RoomA, entry: 1 };
                static void Enter() { if (current != spare.target) { current = spare.target; } Go(current); }
            }
            void Main()
            {
                Video.Init();
                Door door = { target: RoomB, entry: 2 };
                Swap(ref door);
                SceneAsset next = door.target;
                Go(next);
                Go();
                Hall.spare.target = next;
                Hall.Enter();
                Swap(ref Hall.spare);
                bool active = Scene.IsActive(next);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, SharedAssets));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, SharedAssets));
    }

    // An interface member's body is a method of each type that takes it, so its selectors are lowered there too.
    [Fact]
    public void A_selector_in_an_interface_member_body_builds_on_the_game_boy_and_the_nes()
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            interface ILeaver
            {
                pure u8 Entry();
                void Leave()
                {
                    SceneAsset next = RoomB;
                    if (Entry() == 0) { next = RoomA; }
                    Scene.BeginActivate(next);
                }
            }
            struct Door : ILeaver { u8 entry; pure u8 Entry() => entry; }
            void Main()
            {
                Video.Init();
                Door door;
                door.Leave();
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, SharedAssets));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, SharedAssets));
    }

    // An interface method taking a selector parameter lowers to u8, and calls through an interface parameter or a union
    // pass the selector index directly without expanding a handle chain (#4301).
    [Fact]
    public void An_interface_method_selector_parameter_lowers_and_calls_through_interface_or_union_pass_indices()
    {
        var lowered = Lower($$"""
            {{Declarations}}
            interface IFoe { void Step(SceneAsset room); }
            struct Slime : IFoe { u8 hits; void Step(SceneAsset room) { if (room == RoomB) { hits = 1; } } }
            union Foe(Slime) : IFoe;
            void Tick(IFoe foe, SceneAsset room) { foe.Step(room); foe.Step(RoomB); }
            void Main()
            {
                Foe foe = Slime { hits: 0 };
                SceneAsset current = RoomA;
                if (current == RoomA) { current = RoomB; }
                foe.Step(current);
                foe.Step(RoomB);
            }
            """);

        var interfaceParam = Assert.Single(lowered.Interfaces.Single(contract => contract.Name == "IFoe").Methods.Single().Parameters);
        Assert.Equal("u8", interfaceParam.Type);

        var tickStatements = lowered.Functions.Single(function => function.Name == "Tick").Block.Statements;
        var passSelector = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(tickStatements[0]).Expression);
        Assert.Equal("room", Assert.IsType<IdentifierSyntax>(Assert.Single(passSelector.Parameters)).Identifier);
        var passHandle = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(tickStatements[1]).Expression);
        Assert.Equal("1", Assert.IsType<ConstantSyntax>(Assert.Single(passHandle.Parameters)).Value);

        var mainStatements = lowered.Functions.Single(function => function.Name == "Main").Block.Statements;
        var unionSelector = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(mainStatements[3]).Expression);
        Assert.Equal("current", Assert.IsType<IdentifierSyntax>(Assert.Single(unionSelector.Parameters)).Identifier);
        var unionHandle = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(mainStatements[4]).Expression);
        Assert.Equal("1", Assert.IsType<ConstantSyntax>(Assert.Single(unionHandle.Parameters)).Value);

        // A program whose only selector parameter is on an interface method still runs the lowering.
        var interfaceOnly = Lower("""
            interface IOnly { void Step(SceneAsset room); }
            void Main() { }
            """);
        Assert.Equal("u8", Assert.Single(interfaceOnly.Interfaces.Single(contract => contract.Name == "IOnly").Methods.Single().Parameters).Type);
    }

    // Interface methods taking selector parameters build across structs, composed interfaces, default bodies,
    // aliases, interface parameters, generic constraints, unions, generic pools of unions, named arguments, pure calls
    // and asset conditionals (#4301).
    [Fact]
    public void Interface_methods_taking_selector_parameters_build_on_every_target()
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            type Room = SceneAsset;
            interface IBase { void Step(Room room); pure bool InRoom(SceneAsset room); }
            interface IFoe : IBase
            {
                void Visit(SceneAsset room) { Step(room); }
            }
            struct Slime : IFoe
            {
                u8 hits;
                void Step(SceneAsset room) { if (room == RoomB) { hits += 1; } }
                pure bool InRoom(Room room) => room == RoomB;
            }
            struct Bat : IFoe { u8 hits; }
            void Step(this Bat bat, SceneAsset room) { if (room == RoomA) { bat.hits += 1; } }
            pure bool InRoom(this Bat bat, SceneAsset room) => room == RoomA;
            union Foe(Slime, Bat) : IFoe;
            struct Pool<T, const N> { T slots[N]; }
            struct Box<T> : IFoe
            {
                T item;
                u8 hits;
                void Step(SceneAsset room) { if (room == RoomA) { hits += 1; } }
                pure bool InRoom(SceneAsset room) => room == RoomA;
            }
            static class S { static Slime slime; static SceneAsset room; }
            void Tick(ref IFoe foe, SceneAsset room) { foe.Step(room: room); foe.Visit(RoomA); }
            void TickGeneric<T>(ref T foe, SceneAsset room) where T : IFoe { if (foe.InRoom(room)) { foe.Step(room); } }
            void Main()
            {
                Video.Init();
                S.room = RoomA;
                S.slime.Step(S.room);
                S.slime.Visit(S.room);
                Tick(ref S.slime, S.room);
                TickGeneric(ref S.slime, RoomB);
                Bat bat;
                bat.Step(RoomA);
                Step(bat, RoomB);
                Box<Bat> boxed;
                boxed.Step(S.room);
                Pool<Foe, 2> foes;
                foes.slots[0] = Slime { hits: 0 };
                foes.slots[1] = Bat { hits: 0 };
                foes.slots[0].Step(S.room);
                foes.slots[1].Step(S.room == RoomA ? RoomB : RoomA);
                if (foes.slots[0].InRoom(S.room)) { foes.slots[0].Visit(RoomB); }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, SharedAssets));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, SharedAssets));
    }

    [Fact]
    public void An_interface_selector_parameter_by_ref_is_reported()
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            interface IFoe { void Step(ref SceneAsset room); }
            void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(
            "SceneAsset parameter 'IFoe.Step.room' is passed by ref, which only structs are; hold the SceneAsset in a field of one and pass that by ref.",
            DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    [Theory]
    [InlineData("void Tick(IFoe foe) { foe.Step(Theme); }", "Tick(s);")]
    [InlineData("union Foe(Slime) : IFoe;", "Foe f = Slime { hits: 0 }; f.Step(Theme);")]
    public void Passing_the_wrong_asset_type_through_an_interface_or_union_is_reported(string declarations, string call)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            interface IFoe { void Step(SceneAsset room); }
            struct Slime : IFoe { u8 hits; void Step(SceneAsset room) { if (room == RoomB) { hits = 1; } } }
            {{declarations}}
            void Main() { Video.Init(); Slime s; {{call}} while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(
            "SceneAsset parameter 'IFoe.Step.room' takes a SceneAsset, but 'Theme' is a MusicAsset.",
            DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.ResourceSymbolUse).Message);
    }

    public static TheoryData<string, string> InterfaceSelectorConformanceMismatches => new()
    {
        {
            "interface IFoe { void Step(SceneAsset room); }\nstruct Slime : IFoe { void Step(u8 room) { } }",
            "Type 'Slime' member 'Step' parameter 1 must be 'SceneAsset' to satisfy 'IFoe.Step', found 'u8'."
        },
        {
            "interface IFoe { void Step(u8 room); }\nstruct Slime : IFoe { void Step(SceneAsset room) { } }",
            "Type 'Slime' member 'Step' parameter 1 must be 'u8' to satisfy 'IFoe.Step', found 'SceneAsset'."
        },
        {
            "interface IFoe { void Step(SceneAsset room); }\nstruct Slime : IFoe { void Step(MusicAsset room) { } }",
            "Type 'Slime' member 'Step' parameter 1 must be 'SceneAsset' to satisfy 'IFoe.Step', found 'MusicAsset'."
        },
        {
            "interface IA { void Step(SceneAsset room); }\ninterface IB { void Step(MusicAsset room); }\ninterface IC : IA, IB { }",
            "Interface 'IC' inherits incompatible requirements for 'Step': parameter 1 is 'SceneAsset' in 'IA.Step' but 'MusicAsset' in 'IB.Step'."
        },
        {
            "interface IFoe { void Step(SceneAsset room); void Step(MusicAsset song); }\nstruct Slime : IFoe { void Step(SceneAsset room) { } }",
            "Interface 'IFoe' inherits incompatible requirements for 'Step': parameter 1 is 'SceneAsset' in 'IFoe.Step' but 'MusicAsset' in 'IFoe.Step'."
        },
        {
            "interface IFoe { void Step(SceneAsset room); }\nstruct Marker { u8 v; }\nstruct Box<T> : IFoe { T item; void Step(u8 room) { } }\nvoid Touch(Box<Marker> b) { }",
            "Type 'Box<Marker>' member 'Step' parameter 1 must be 'SceneAsset' to satisfy 'IFoe.Step', found 'u8'."
        },
        {
            "interface IFoe { void Step(SceneAsset room); }\nstruct Slime : IFoe { u8 hits; }",
            "Type 'Slime' does not implement required member 'void IFoe.Step(SceneAsset room)'."
        },
    };

    [Theory]
    [MemberData(nameof(InterfaceSelectorConformanceMismatches))]
    public void Interface_selector_conformance_mismatches_are_reported_with_resource_types(string declarations, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Declarations}}
            {{declarations}}
            void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }
            """;

        Assert.Equal(expected, DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source, SharedAssets), DiagnosticCodes.StaticInterfaceViolation).Message);
    }

    private static string ActivatedWorld(BlockSyntax block)
    {
        var call = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(block.Statements)).Expression);
        Assert.Equal("BeginActivate", call.Method);
        return Assert.IsType<IdentifierSyntax>(Assert.Single(call.Parameters)).Identifier;
    }

    // A condition that compares a selector with a handle, lowered as any comparison is: the handle stands as its index.
    private static void AssertComparesIndex(ExpressionSyntax condition)
    {
        var comparison = Assert.IsType<BinaryExpressionSyntax>(condition);
        Assert.IsType<ConstantSyntax>(comparison.Right);
    }

    private static string QueriedWorld(ExpressionSyntax value)
    {
        var call = Assert.IsType<QualifiedCallSyntax>(value);
        Assert.Equal("IsActive", call.Method);
        return Assert.IsType<IdentifierSyntax>(Assert.Single(call.Parameters)).Identifier;
    }

    // The parts of the text the block's one print passes: each segment's text, and each hole's name.
    private static IEnumerable<string> PrintedParts(BlockSyntax block)
    {
        var call = Assert.IsType<QualifiedCallSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(block.Statements)).Expression);
        var text = Assert.IsType<InterpolatedStringSyntax>(call.Parameters.Last());
        return text.Parts.Select(part => part.Text ?? Assert.IsType<IdentifierSyntax>(part.Hole).Identifier);
    }

    // The program the pass meets, with its classes lowered, selectors lowered with the program's bind.
    private static ProgramSyntax Lower(string source)
    {
        var (program, binding) = Bound(source);
        return SdkResourceSelectorLowering.Lower(program, Registry, binding);
    }

    private static (ProgramSyntax Program, NameBinding Binding) Bound(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        Assert.True(parse.IsSuccess, parse.IsFailure ? parse.Error.Message : "");
        var binding = LanguageFrontend.Bind(parse.Value);
        return (LanguageFrontend.LowerAggregates(binding), binding);
    }

    private static string SharedAssets => TestRepository.Directory("samples/shared");
}
