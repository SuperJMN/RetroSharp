namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Managed games (<c>Game.Run</c> over an <c>IGame</c>) on one target, the same on every target
/// (#1395): the game state lives in one fixed object whose callbacks run once a frame over one input
/// snapshot, the world fixture moves in full words, collides and is followed by the camera, and the
/// managed contract rejects authored code that advances the frame, polls input or borrows the
/// generated services itself, wherever it hides that. The fixtures are under
/// validation/fixtures/portable2d-managed-game-v1 (<see cref="ManagedGameFixture"/>). Each target
/// project derives a sealed class that names its <see cref="ITargetUnderTest"/>; palettes, which each
/// target shows its own way, stay in that class.
/// </summary>
[LongRunning]
public abstract class ManagedGameTests
{
    internal abstract ITargetUnderTest Target { get; }

    private const string WorldDraw = "Sprite.DrawWorld(Hero, player.x, player.y, 0);";

    // A helper of another library that calls an extension point of Portable2D, by each spelling, and the call the error is at.
    public static TheoryData<string, string> PointCallingHelpers => new()
    {
        { "static class Tools { static void Tick() { __rs_game_Poll(); } }", "__rs_game_Poll()" },
        { "static class Tools { static void Tick() { RetroSharp_Portable2D___rs_game_Poll(); } }", "RetroSharp_Portable2D___rs_game_Poll()" },
        { "static class Tools { static void Tick() { global::RetroSharp.Portable2D.__rs_game_Poll(); } }", "global::RetroSharp.Portable2D.__rs_game_Poll()" },
    };

    public static TheoryData<string, string> UnreachableSameNamedMethods => new()
    {
        { "static class Good { static void Tick() { } } static class Bad { static void Tick() { Input.Poll(); } }", "Good.Tick();" },
        { "struct Good { void Tick() { } } struct Bad { void Tick() { Input.Poll(); } }", "Good helper; helper.Tick();" },
        { "interface ITick { void Tick(); } struct Good : ITick { u8 n; void Tick() { } } struct Bad : ITick { u8 n; void Tick() { Input.Poll(); } } inline void Invoke(ITick item) { item.Tick(); }", "Good helper; Invoke(helper);" },
    };

    // Helpers that reach Input.Poll, the statement in Update that calls them, the route the diagnostic names and the call
    // it is at, the last one the author wrote.
    public static TheoryData<string, string, string, string> HiddenManualPolls => new()
    {
        { "struct Leaf { void Tick() { Input.Poll(); } } struct Branch { Leaf leaf; }", "Branch helper; helper.leaf.Tick();", "Leaf.Tick", "Input.Poll()" },
        { "interface ITick { void Tick(); } struct Leaf : ITick { void Tick() { Input.Poll(); } } inline void Invoke(ITick item) { item.Tick(); }", "Leaf helper; Invoke(helper);", "Leaf.Tick", "Input.Poll()" },
        { "interface ITick { void Tick(); } struct Leaf : ITick { void Tick() { Input.Poll(); } } inline void Invoke(ITick item) { item.Tick(); } inline void Forward(ITick item) { Invoke(item); }", "Leaf helper; Forward(helper);", "Leaf.Tick", "Input.Poll()" },
        { "[intrinsic(\"pad_read\")] extern u8 Hidden();", "Hidden();", "MyGame.Update", "Hidden()" },
        { "inline bool Manual() { Input.Poll(); return true; }", "bool trigger = Manual();", "Manual", "Input.Poll()" },
        { "struct Leaf { u8 value; } inline void Tick(this Leaf item) { Input.Poll(); }", "Leaf helper; helper.Tick();", "Leaf.Tick", "Input.Poll()" },
        { "interface ITick { void Tick(); } struct Quiet : ITick { u8 n; void Tick() { } } struct Poller : ITick { u8 n; void Tick() { Input.Poll(); } } inline void Both(ITick a, ITick b) { a.Tick(); b.Tick(); }", "Quiet quiet; Poller poller; Both(quiet, poller);", "Poller.Tick", "Input.Poll()" },
    };

    // Whether the external library declares physical namespaces.
    public static TheoryData<bool> LibraryNamespaceModes => new() { false, true };

    // A statement that calls an extension point of Portable2D, the call the error is at and the point's name.
    public static TheoryData<string, string, string> AuthoredPointCalls => new()
    {
        { "__rs_game_Wait();", "__rs_game_Wait()", "__rs_game_Wait" },
        { "RetroSharp_Portable2D___rs_game_Wait();", "RetroSharp_Portable2D___rs_game_Wait()", "__rs_game_Wait" },
        { "global::RetroSharp.Portable2D.__rs_game_Wait();", "global::RetroSharp.Portable2D.__rs_game_Wait()", "__rs_game_Wait" },
        { "i16 x = __rs_follow_X();", "__rs_follow_X()", "__rs_follow_X" },
    };

    // A statement of Start, the operation the route ends in and the call the error is at: the follow's registration settles
    // the camera through the frames it waits, which are the library's own, and a call of the code it waits in is not.
    public static TheoryData<string, string, string> OtherStartStatements => new()
    {
        { "__rs_follow_Camera.Present();", "Video.WaitVBlank", "__rs_follow_Camera.Present()" },
        { "Input.Poll();", "Input.Poll", "Input.Poll()" },
        { "bool ready = Scene.AdvanceActivation();", "Scene.AdvanceActivation", "Scene.AdvanceActivation()" },
    };

    // Main's body, the functions after Main, the call the error is at and its message: Game.Run's loop is the program's
    // only one, so it is called once, as a statement of Main's own body, whether a function nothing calls holds another.
    public static TheoryData<string, string, string, string> MisplacedRuns => new()
    {
        { "MyGame game; MyGame other; Game.Run(ref game); Game.Run(ref other);", "", "Game.Run(ref other)", "exactly one" },
        { "MyGame game; Game.Run(ref game);", "void Spare() { MyGame spare; Game.Run(ref spare); }", "Game.Run(ref spare)", "exactly one" },
        { "MyGame game;", "void Spare() { MyGame spare; Game.Run(ref spare); }", "Game.Run(ref spare)", "unconditional" },
        { "MyGame game; while (true) { Game.Run(ref game); }", "", "Game.Run(ref game)", "unconditional" },
        { "MyGame game; if (Input.IsDown(Button.A)) { Game.Run(ref game); }", "", "Game.Run(ref game)", "unconditional" },
        { "MyGame game; Go(ref game);", "void Go(ref MyGame played) { Game.Run(ref played); }", "Game.Run(ref played)", "unconditional" },
        { "MyGame game; Go(ref game);", "inline void Go<T>(ref T played) where T : IGame { Game.Run(ref played); }", "Game.Run(ref played)", "unconditional" },
    };

    // A game Game.Run cannot run, and the language's error, which the call's constraint and the game's conformance give:
    // its code, the text it is at and what it names.
    public static TheoryData<string, string, string, string> InvalidGames => new()
    {
        { "struct MyGame { void Start() { } void Update() { } void Draw() { } }", DiagnosticCodes.GenericTypeArgument, "Game.Run(ref game)", "constraint set: IGame." },
        { "struct MyGame : IGame { void Start() { } void Draw() { } }", DiagnosticCodes.StaticInterfaceViolation, "struct MyGame : IGame { void Start() { } void Draw() { } }", "'void IGame.Update()'" },
        { "interface IGame { void Start(); void Update(); void Draw(); } struct MyGame : IGame { void Start() { } void Update() { } void Draw() { } }", DiagnosticCodes.GenericTypeArgument, "Game.Run(ref game)", "constraint set: RetroSharp.Portable2D.IGame." },
    };

    // A fixture scene and file, run with the literal canaries it moves.
    public static TheoryData<string, string> LiteralCanaries => new()
    {
        { "screen", "main.rcs" },
        { "screen", "manual.rcs" },
        { "world", "main.rcs" },
    };

    // A frame service, its name in the diagnostic, and whether Update reaches it through a helper: library code that waits
    // through one of Game.Run's services is followed past it, as only Game.Run's own frame steps are its.
    public static TheoryData<string, string, bool> ManualAdvancements => new()
    {
        { "__rs_follow_Camera.Present();", "Video.WaitVBlank", false },
        { "__rs_follow_Camera.Present();", "Video.WaitVBlank", true },
        { "Input.Poll();", "Input.Poll", false },
        { "Input.Poll();", "Input.Poll", true },
        { "Video.WaitVBlank();", "Video.WaitVBlank", false },
        { "Video.WaitVBlank();", "Video.WaitVBlank", true },
        { "Audio.Update();", "Audio.Update", false },
        { "Audio.Update();", "Audio.Update", true },
    };

    public static TheoryData<string> OutOfRangeArrayLengths => new() { "0", "256" };

    /// <summary>Right moves the player across full words to the solid wall at 336, and down drops it to the floor at 272.</summary>
    [Fact]
    public void World_fixture_moves_across_full_word_coordinates_and_stops_at_solid_wall()
    {
        var run = RunWorld();
        run.RunFrames(90);
        Assert.Equal(72, run.Word("game.player.x"));
        run.Held.Add("right");
        run.RunFrames(330);
        Assert.InRange(run.Word("game.player.x"), 256, 336);
        run.RunFrames(450);
        Assert.Equal(336, run.Word("game.player.x"));
        run.Held.Clear();
        run.Held.Add("down");
        run.RunFrames(760);
        Assert.Equal(272, run.Word("game.player.y"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    /// <summary>Right and down together carry both word axes past 255 and stop at solid tiles on each.</summary>
    [Fact]
    public void World_fixture_diagonal_input_crosses_both_word_axes_and_stops_at_solid_tiles()
    {
        var run = RunWorld();
        run.RunFrames(90);
        run.Held.UnionWith(["right", "down"]);
        run.RunFrames(390);
        Assert.InRange(run.Word("game.player.x"), 256, 336);
        Assert.InRange(run.Word("game.player.y"), 256, 272);
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    /// <summary>A camera set by hand stays put while the player walks, until the game resumes following.</summary>
    [Fact]
    public void Managed_camera_manual_position_holds_until_follow_resumes()
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = WorldSource()
            .Replace("Camera.Follow(player);", "Camera.Follow(player); Camera.SetLookahead(20, 0);", StringComparison.Ordinal)
            .Replace("Player player;", "Player player; i16 steps;", StringComparison.Ordinal)
            .Replace("i16 nextX = player.x;", "steps += 1;\n        if (steps == 2) { Camera.SetPosition(0, 0); }\n        if (steps == 300) { Camera.ResumeFollow(); }\n        i16 nextX = player.x;", StringComparison.Ordinal);
        var run = Target.Run(source, directory);
        run.RunFrames(90);
        run.Held.Add("right");
        run.RunFrames(250);
        Assert.Equal(0, run.ShownScrollX);
        run.RunFrames(400);
        Assert.True(run.ShownScrollX > 0);
        Assert.Equal(0, run.Resets);
    }

    /// <summary><c>Sprite.DrawWorld</c> takes only a sprite, and draws far outside the screen on either side without unsafe writes.</summary>
    [Fact]
    public void Draw_world_rejects_non_sprite_resources_and_safely_clips_offscreen_words()
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = WorldSource();
        var wrong = source.Replace(WorldDraw, "Sprite.DrawWorld(Room, player.x, player.y, 0);", StringComparison.Ordinal);
        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(wrong, directory), DiagnosticCodes.ResourceSymbolUse);
        Assert.Contains("SpriteAsset", error.Message);
        var clipped = source.Replace(WorldDraw, "Sprite.DrawWorld(Hero, -40, -40, 0); Sprite.DrawWorld(Hero, 3000, 3000, 0);", StringComparison.Ordinal);
        var run = Target.Run(clipped, directory);
        run.RunFrames(90);
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    /// <summary>
    /// A 16x16 sprite drawn across the left or the right edge of the screen shows the pieces still on it
    /// and hides those past it, whether its position is a world coordinate or a signed screen word,
    /// whose low byte alone would show x 300 at x 44 and y 300 at y 44 (#1185, #1189).
    /// </summary>
    [Theory]
    [InlineData("Sprite.DrawWorld(Hero, -1, 40, 0); Sprite.DrawWorld(Hero, RIGHT, 64, 0);")]
    [InlineData("i16 left = -1; i16 right = RIGHT; i16 far = 300; i16 top = 40; Sprite.Draw(Hero, left, top, 0); Sprite.Draw(Hero, right, 64, 0); Sprite.Draw(Hero, far, 80, 0); Sprite.Draw(Hero, 40, far, 0);")]
    public void A_sprite_across_either_horizontal_edge_shows_only_its_pieces_on_the_screen(string draws)
    {
        var right = Target.ScreenWidth - 6;
        var source = WorldSource().Replace(WorldDraw, draws.Replace("RIGHT", $"{right}", StringComparison.Ordinal), StringComparison.Ordinal);
        var run = Target.Run(source, ManagedGameFixture.DirectoryPath("world"));
        run.RunFrames(90);

        // The fixture also draws the hero at 8, 8.
        (int X, int Y)[] pieces = [.. new[] { (X: -1, Y: 40), (X: right, Y: 64), (X: 8, Y: 8) }
            .SelectMany(draw => new[] { (0, 0), (8, 0), (0, 8), (8, 8) }.Select(offset => (X: draw.X + offset.Item1, Y: draw.Y + offset.Item2)))
            .Where(piece => piece.X >= Target.LeftmostSpriteX && piece.X < Target.ScreenWidth)];
        Assert.Equal(pieces.Order(), run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    /// <summary><c>Scene.AabbHitTop</c> returns the full-word top of a solid tile under a box, and -1 for a free box, one left of the world and one past its end.</summary>
    [Fact]
    public void World_hit_top_returns_signed_full_word_contact_and_negative_sentinel()
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = File.ReadAllText(Path.Combine(directory, "hit-top.rcs"))
            .Replace("Player player;", "Player player; i16 contact; i16 free; i16 outside; i16 far;", StringComparison.Ordinal)
            .Replace("Camera.Follow(player);", "Camera.Follow(player); contact = Scene.AabbHitTop(320, 280, 16, 16, Terrain.Solid); free = Scene.AabbHitTop(300, 260, 16, 16, Terrain.Solid); outside = Scene.AabbHitTop(-40, 260, 16, 16, Terrain.Solid); far = Scene.AabbHitTop(2368, 280, 16, 16, Terrain.Solid);", StringComparison.Ordinal);
        var run = Target.Run(source, directory);
        run.RunFrames(90);
        Assert.Equal(288, run.Word("game.contact"));
        Assert.Equal(0xFFFF, run.Word("game.free"));
        Assert.Equal(0xFFFF, run.Word("game.outside"));
        Assert.Equal(0xFFFF, run.Word("game.far"));
        Assert.Equal(0, run.Resets);
    }

    [Theory]
    [MemberData(nameof(PointCallingHelpers))]
    public void External_source_cannot_call_the_extension_points_of_portable2d(string helper, string located)
    {
        var registry = SdkLibraryRegistry.FromDirectories([Portable2DLibrary()]);
        // A source package supplied by the host has the same trust boundary as a file package.
        var text = "import RetroSharp.Portable2D; " + helper;
        var extension = new SdkLibrary("Test.Tools", _ => text);
        Assert.True(registry.TryResolve("RetroSharp.Portable2D", out var portable));
        registry = new SdkLibraryRegistry([portable!, extension]);
        var error = DiagnosticAssert.Throws(() => Target.Compile(InputSourceCallingTools(), libraries: registry), DiagnosticCodes.PluginSourceError, text, located);
        Assert.StartsWith("'__rs_game_Poll' is an extension point of RetroSharp.Portable2D", error.Message, StringComparison.Ordinal);
    }

    // A function of another library named like one of Game.Run's services is that library's own: the loop still calls
    // its own service, which polls the input.
    [Fact]
    public void A_function_of_another_library_named_like_a_service_is_its_own()
    {
        var registry = SdkLibraryRegistry.FromDirectories([Portable2DLibrary()]);
        Assert.True(registry.TryResolve("RetroSharp.Portable2D", out var portable));
        registry = new SdkLibraryRegistry([portable!, new SdkLibrary("Test.Tools", _ => "import RetroSharp.Portable2D; inline void __rs_game_Poll() { } static class Tools { static void Tick() { } }")]);

        var run = Target.Run(InputSourceCallingTools(), libraries: registry);
        run.Held.Add("a");
        run.RunFrames(20);

        Assert.Equal(1, run.Byte("game.down"));
    }

    // A file of the plugin's own library is SDK source, as Game.Run is (game.rcs): it calls the library's extension points,
    // which no other source calls. One that polls would be the author's poll (A_poll_in_the_plugins_own_library_is_reported_at_the_authors_call).
    [Fact]
    public void The_plugins_own_library_calls_its_extension_points()
    {
        var registry = WithPortable2DFile("static class Tools { static void Tick() { __rs_game_Effect(); } }");
        var source = ManagedGameFixture.InputSource.Replace("down = Input.IsDown", "Tools.Tick(); down = Input.IsDown", StringComparison.Ordinal);

        Assert.NotEmpty(Target.Compile(source, libraries: registry));
    }

    // A helper of the plugin's own library that polls is reported at the author's call of it, the last one the author wrote.
    [Fact]
    public void A_poll_in_the_plugins_own_library_is_reported_at_the_authors_call()
    {
        var registry = WithPortable2DFile("static class Tools { static void Tick() { Input.Poll(); } }");
        var source = ManagedGameFixture.InputSource.Replace("down = Input.IsDown", "Tools.Tick(); down = Input.IsDown", StringComparison.Ordinal);

        var error = DiagnosticAssert.Throws(() => Target.Compile(source, libraries: registry), DiagnosticCodes.PluginSourceError, source, "Tools.Tick()");

        Assert.Contains("MyGame.Update -> Input.Poll)", error.Message);
    }

    [Theory]
    [MemberData(nameof(UnreachableSameNamedMethods))]
    public void Unreachable_same_named_methods_do_not_enter_managed_call_graph(string helpers, string statement) =>
        Assert.NotEmpty(Target.Compile(InputSourceWith(helpers, statement)));

    [Theory]
    [MemberData(nameof(HiddenManualPolls))]
    public void Resolved_nested_interface_and_raw_intrinsic_calls_cannot_hide_manual_maintenance(string helpers, string statement, string route, string located)
    {
        var source = InputSourceWith(helpers, statement);
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, located);
        Assert.Contains(route + " -> Input.Poll", error.Message);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    /// <summary>A library helper that polls is rejected where the game is managed, at its line, and builds in a game that runs its own loop.</summary>
    [Theory]
    [MemberData(nameof(LibraryNamespaceModes))]
    public void External_helper_manual_polling_is_rejected_only_in_managed_mode(bool physical)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-managed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "retrosharp-library.json"), physical
                ? """{"import":"Test.Tools","sources":["api.rcs"],"rootNamespace":"Test.Tools","sourceRoot":".","namespaceMode":"physical"}"""
                : """{"import":"Test.Tools","sources":["api.rcs"]}""");
            const string api = "import RetroSharp.Portable2D;\nstatic class Tools { static void Tick() { Input.Poll(); } }";
            File.WriteAllText(Path.Combine(directory, "api.rcs"), api);
            var registry = SdkLibraryRegistry.FromDirectories([Portable2DLibrary(), directory]);
            var source = InputSourceCallingTools();
            var error = DiagnosticAssert.Throws(() => Target.Compile(source, libraries: registry), DiagnosticCodes.PluginSourceError, api, "Input.Poll()");
            Assert.Equal(Path.Combine(directory, "api.rcs"), error.Diagnostics[0].Location.Document!.Path);
            Assert.Contains("MyGame.Update -> Tools.Tick -> Input.Poll", error.Message);
            Assert.DoesNotContain("__rs_", error.Message);
            var manual = source.Replace("Game.Run(ref game);", "Video.Init(); game.Start(); while (true) { Video.WaitVBlank(); game.Draw(); Input.Poll(); game.Update(); }", StringComparison.Ordinal);
            Assert.NotEmpty(Target.Compile(manual, libraries: registry));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [MemberData(nameof(AuthoredPointCalls))]
    public void Authored_code_cannot_borrow_generated_services(string statement, string located, string point)
    {
        var source = ManagedGameFixture.InputSource.Replace("down = Input.IsDown", statement + " down = Input.IsDown", StringComparison.Ordinal);
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, located);
        Assert.StartsWith($"'{point}' is an extension point of RetroSharp.Portable2D", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OtherStartStatements))]
    public void Camera_registration_does_not_exempt_other_start_statements(string statement, string operation, string located)
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = WorldSource().Replace("Camera.Follow(player);", "Camera.Follow(player); " + statement, StringComparison.Ordinal);
        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source, directory), DiagnosticCodes.PluginSourceError, located);
        Assert.Contains("WorldGame.Start -> " + operation, error.Message);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    /// <summary>A game that runs its own loop cannot activate a scene with Scene.Activate, which only Game.Run's loop completes: the error is at the call.</summary>
    [Fact]
    public void A_game_with_its_own_loop_cannot_activate_a_scene_with_scene_activate()
    {
        const string source = """
            import RetroSharp.Portable2D;
            SceneAsset Room = Scene.Load("assets/room.tmx");
            void Restart() { Scene.Activate(Room); }
            void Main()
            {
                Video.Init();
                Restart();
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var error = DiagnosticAssert.Throws(() => Target.Compile(source, ManagedGameFixture.DirectoryPath("world")), DiagnosticCodes.PluginSourceError, source, "Scene.Activate(Room)");

        Assert.Contains("Scene.Activate requires managed Game.Run", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A library sprite PNG with more colors than a palette holds builds in a managed game and in a manual one.</summary>
    [Fact]
    public void External_library_sprite_png_builds_in_managed_and_manual_games()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-managed-png-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "retrosharp-library.json"), """{"import":"Test.Tools","sources":["api.rcs"]}""");
            File.WriteAllText(Path.Combine(directory, "api.rcs"), "import RetroSharp.Portable2D;\nSpriteAsset Extra = Sprite.Asset(\"assets/hero-too-many-colors.png\", 16, 16);");
            var fixture = ManagedGameFixture.DirectoryPath("screen");
            var registry = SdkLibraryRegistry.FromDirectories([Portable2DLibrary(), directory]);
            foreach (var file in new[] { "main.rcs", "manual.rcs" })
            {
                var source = File.ReadAllText(Path.Combine(fixture, file))
                    .Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D; import Test.Tools;", StringComparison.Ordinal);
                Assert.NotEmpty(Target.Compile(source, fixture, libraries: registry));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    // A fixture of the screen scene, the text written in place of another, the declaration the error is at and its kind
    // and slot: a palette slot has one explicit declaration, a top-level declaration or a setup call, in a managed or a
    // manual program.
    public static TheoryData<string, string, string, string, string> DuplicatePaletteSlots => new()
    {
        { "override.rcs", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);\nSpritePalette Other = Palette.Sprite(0, 0, 3, 2, 1);", "Palette.Sprite(0, 0, 3, 2, 1)", "Sprite declaration for slot 0" },
        { "manual.rcs", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);\nSpritePalette Other = Palette.Sprite(0, 0, 3, 2, 1);", "Palette.Sprite(0, 0, 3, 2, 1)", "Sprite declaration for slot 0" },
        { "override.rcs", "void Start() { x = 72; }", "void Start() { x = 72; Palette.Sprite(0, 0, 3, 2, 1); }", "Palette.Sprite(0, 0, 3, 2, 1)", "Sprite declaration for slot 0" },
        { "override.rcs", "void Start() { x = 72; }", "void Start() { x = 72; Palette.Sprite(1, 0, 1, 2, 3); Palette.Sprite(1, 0, 3, 2, 1); }", "Palette.Sprite(1, 0, 3, 2, 1)", "Sprite declaration for slot 1" },
        { "manual.rcs", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);", "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);\nSpritePalette Same = Palette.Sprite(0, 0, 0, 1, 3);", "Palette.Sprite(0, 0, 0, 1, 3)", "Sprite declaration for slot 0" },
        { "override.rcs", "void Start() { x = 72; }", "void Shade(i16 tone) { Palette.Sprite(1, 0, tone, 2, 3); } void Start() { x = 72; Shade(1); Shade(3); }", "Palette.Sprite(1, 0, tone, 2, 3)", "Sprite declaration for slot 1" },
    };

    [Theory]
    [MemberData(nameof(DuplicatePaletteSlots))]
    public void A_second_declaration_of_a_palette_slot_is_reported_at_it(string file, string written, string replacement, string located, string diagnostic)
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, file)).Replace(written, replacement, StringComparison.Ordinal);
        Assert.Contains(replacement, source);

        var error = DiagnosticAssert.Throws(() => Target.Compile(source, directory), DiagnosticCodes.ResourceDeclaration, source, located);

        Assert.Contains("duplicate Palette." + diagnostic, error.Message);
    }

    // A helper that sets a slot's colors is one declaration however many times it is called, while the colors are the same.
    [Fact]
    public void A_palette_helper_called_twice_with_the_same_colors_builds()
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, "override.rcs")).Replace(
            "void Start() { x = 72; }", "void Shade() { Palette.Sprite(1, 0, 1, 2, 3); } void Start() { x = 72; Shade(); Shade(); }", StringComparison.Ordinal);
        Assert.Contains("Shade(); Shade();", source);

        Assert.NotEmpty(Target.Compile(source, directory));
    }

    /// <summary>Start runs once, and each frame Draw shows the state before that frame's Update.</summary>
    [Fact]
    public void Managed_callbacks_mutate_one_fixed_game_and_present_before_update()
    {
        var run = Target.Run("""
            import RetroSharp.Portable2D;
            struct MyGame : IGame
            {
                i16 x;
                i16 shown;
                u8 starts;
                u8 ticks;
                void Start() { x = 72; starts += 1; }
                void Update() { x += 1; ticks += 1; }
                void Draw() { shown = x; }
            }
            void Main() { MyGame game; Game.Run(ref game); }
            """);
        run.RunFrames(12);
        Assert.Equal(1, run.Byte("game.starts"));
        Assert.InRange(run.Byte("game.ticks"), 8, 12);
        Assert.Equal(run.Byte("game.shown") + 1, run.Byte("game.x"));
        Assert.Equal(0, run.Resets);
    }

    /// <summary>
    /// Each tick takes one input snapshot, so a repeated <c>WasPressed</c>, <c>WasReleased</c> or
    /// <c>HoldTicks</c> in it reads the same edge or count.
    /// </summary>
    [Fact]
    public void One_snapshot_per_tick_preserves_repeated_edges_and_hold_queries()
    {
        var run = Target.Run(ManagedGameFixture.InputSource);
        int Read(string name) => run.Byte("game." + name);
        run.RunFrames(20);
        var ticks = Read("ticks");
        var snapshots = run.Writes(RuntimeByte.InputPrevious);
        Assert.Equal(0, Read("presses"));
        run.Held.Add("a");
        run.RunFrames(21);
        Assert.Equal(1, Read("pressed"));
        Assert.Equal(Read("pressed"), Read("repeatedPressed"));
        run.RunFrames(35);
        Assert.Equal(1, Read("down"));
        Assert.Equal(1, Read("presses"));
        Assert.Equal(0, Read("pressed"));
        Assert.InRange(Read("held"), 14, 16);
        Assert.Equal(Read("held"), Read("repeatedHeld"));
        run.Held.Clear();
        run.RunFrames(36);
        Assert.Equal(1, Read("released"));
        Assert.Equal(Read("released"), Read("repeatedReleased"));
        run.RunFrames(45);
        Assert.Equal(0, Read("down"));
        Assert.Equal(0, Read("held"));
        Assert.Equal(1, Read("releases"));
        Assert.Equal(Read("ticks") - ticks, run.Writes(RuntimeByte.InputPrevious) - snapshots);
    }

    [Fact]
    public void Ordinary_nested_local_receivers_preserve_full_signed_words()
    {
        var run = Target.Run("""
            struct Point
            {
                i16 x;
                i16 y;
                void Move() { x += 1; y -= 1; }
            }
            struct Body { Point position; }
            struct State
            {
                Body body;
                void Step() { body.position.Move(); }
            }
            void Main()
            {
                State state;
                state.body.position.x = 300;
                state.body.position.y = -3;
                state.Step();
                u8 done = 1;
                while (true) { }
            }
            """);
        run.RunFrames(5);
        Assert.Equal(301, run.Signed("state.body.position.x"));
        Assert.Equal(-4, run.Signed("state.body.position.y"));
        Assert.Equal(1, run.Byte("done"));
    }

    /// <summary>While the camera settles on a far start, Start has run once and no Update, Draw or input snapshot has; after it, one of each per frame.</summary>
    [Fact]
    public void Initial_camera_settling_does_not_repeat_callbacks_or_input_snapshots()
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = WorldSource()
            .Replace("Player player;", "Player player; u8 starts; u8 updates; u8 draws;", StringComparison.Ordinal)
            .Replace("player.x = 72;", "starts += 1; player.x = 400;", StringComparison.Ordinal)
            .Replace("player.y = 64;", "player.y = 280;", StringComparison.Ordinal)
            .Replace("i16 nextX = player.x;", "updates += 1; i16 nextX = player.x;", StringComparison.Ordinal)
            .Replace("Sprite.DrawWorld(Hero,", "draws += 1; Sprite.DrawWorld(Hero,", StringComparison.Ordinal);
        var run = Target.Run(source, directory);
        int Read(string name) => run.Byte("game." + name);
        // The settle runs with the display off and is short (#2370): it is observed in the frame Start has run in.
        var frame = 0;
        while (Read("starts") == 0)
        {
            Assert.True(++frame < 60, "Start had not run after 60 frames.");
            run.RunFrames(frame);
        }

        Assert.Equal(0, Read("draws"));
        Assert.Equal(0, Read("updates"));
        var snapshotsBeforeCallbacks = run.Writes(RuntimeByte.InputPrevious);
        run.RunFrames(230);
        Assert.Equal(1, Read("starts"));
        Assert.InRange(Read("updates"), 1, 229);
        // A frame observation may land between Draw, Poll and Update.
        Assert.InRange(Read("draws") - Read("updates"), 0, 1);
        var snapshotsWithCallbacks = run.Writes(RuntimeByte.InputPrevious) - snapshotsBeforeCallbacks;
        Assert.InRange(snapshotsWithCallbacks - Read("updates"), 0, 1);
        Assert.InRange(Read("draws") - snapshotsWithCallbacks, 0, 1);
    }

    [Fact]
    public void Missing_product_composition_rejects_managed_contract_before_rom()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Target.CompileWithoutSdkPlugins(
            ManagedGameFixture.InputSource,
            SdkLibraryRegistry.FromDirectories([Portable2DLibrary()]),
            ["RetroSharp.Portable2D"]));
        // Without the plugins, the resource types they give (IconAsset) are undeclared too, and reported beside the call.
        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredCall
            && diagnostic.Message.StartsWith("Function '__rs_game_Init' called in function 'Game.Run' is not declared", StringComparison.Ordinal));
    }

    [Fact]
    public void Expression_bodied_helpers_cannot_hide_manual_polling()
    {
        var source = ManagedGameFixture.InputSource
            .Replace("struct MyGame", "void Manual() => Input.Poll(); struct MyGame", StringComparison.Ordinal)
            .Replace("down = Input.IsDown", "Manual(); down = Input.IsDown", StringComparison.Ordinal);
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, "Input.Poll()");
        Assert.Contains("MyGame.Update -> Manual -> Input.Poll", error.Message);
    }

    [Theory]
    [MemberData(nameof(MisplacedRuns))]
    public void A_misplaced_game_run_is_reported_at_the_call(string main, string functions, string located, string diagnostic)
    {
        var source = "import RetroSharp.Portable2D; struct MyGame : IGame { void Start() { } void Update() { } void Draw() { } } void Main() { " + main + " } " + functions;
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, located);
        Assert.Contains(diagnostic, error.Message);
    }

    // Game.Run takes the game by reference, as the language checks, and the message names it as its author writes it.
    [Fact]
    public void Game_run_without_ref_is_the_languages_ref_error()
    {
        var source = "import RetroSharp.Portable2D; struct MyGame : IGame { void Start() { } void Update() { } void Draw() { } } void Main() { MyGame game; Game.Run(game); }";
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.FixedAggregateRefViolation, source, "game");
        Assert.Contains("Helper 'Game.Run' parameter 'game' requires argument 'ref game'.", error.Message);
    }

    // A plain block holds no condition, so a Game.Run in one is a statement of Main's body.
    [Fact]
    public void Game_run_in_a_plain_block_of_main_runs_the_game()
    {
        var source = "import RetroSharp.Portable2D; struct MyGame : IGame { u8 frames; void Start() { } void Update() { frames += 1; } void Draw() { } } void Main() { { MyGame game; Game.Run(ref game); } }";
        var run = Target.Run(source);
        run.RunFrames(30);
        Assert.True(run.Byte("game.frames") > 20);
    }

    [Theory]
    [MemberData(nameof(InvalidGames))]
    public void A_game_the_constraint_refuses_is_the_languages_error(string game, string code, string located, string diagnostic)
    {
        var source = "import RetroSharp.Portable2D; " + game + " void Main() { MyGame game; Game.Run(ref game); }";
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), code, source, located);
        Assert.Contains(diagnostic, error.Message);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    /// <summary>Right moves the canary from 72 and it stays where it stopped once released; in the world it walks past a screen.</summary>
    [Theory]
    [MemberData(nameof(LiteralCanaries))]
    public void Literal_canaries_move_and_release_using_stable_state(string scene, string file)
    {
        var directory = ManagedGameFixture.DirectoryPath(scene);
        var run = Target.Run(File.ReadAllText(Path.Combine(directory, file)), directory);
        var x = scene == "world" ? "game.player.x" : "game.x";
        run.RunFrames(30);
        Assert.Equal(72, run.Word(x));
        run.Held.Add("right");
        run.RunFrames(70);
        Assert.InRange(run.Word(x), scene == "world" ? 90 : 110, 112);
        run.Held.Clear();
        run.RunFrames(75);
        var released = run.Word(x);
        run.RunFrames(90);
        Assert.Equal(released, run.Word(x));
        if (scene == "world")
        {
            run.Held.Add("right");
            run.Held.Add("down");
            run.RunFrames(330);
            Assert.True(run.Word("game.player.x") > 255);
        }

        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Theory]
    [MemberData(nameof(ManualAdvancements))]
    public void Rejects_manual_advancement_in_user_source(string statement, string operation, bool indirect)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            void Manual() { {{statement}} }
            struct MyGame : IGame
            {
                void Start() { }
                void Update() { {{(indirect ? "Manual();" : statement)}} }
                void Draw() { }
            }
            void Main() { MyGame game; Game.Run(ref game); }
            """;
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, statement.TrimEnd(';'));
        Assert.Contains("MyGame.Update -> " + (indirect ? "Manual -> " : "") + operation, error.Message);
        Assert.Equal(indirect ? 1 : 5, error.Diagnostics[0].Location.Document!.PositionOf(error.Diagnostics[0].Location.Start).Line);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    // Main's own call of library code that waits for a frame is the author's wait, as one in the game's callbacks is.
    [Fact]
    public void A_library_wait_called_from_main_is_reported_at_mains_call()
    {
        const string source = """
            import RetroSharp.Portable2D;
            struct MyGame : IGame { void Start() { } void Update() { } void Draw() { } }
            void Main() { MyGame game; __rs_follow_Camera.Present(); Game.Run(ref game); }
            """;
        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, "__rs_follow_Camera.Present()");
        Assert.Contains("(route: Main -> Video.WaitVBlank)", error.Message);
    }

    /// <summary>Game state holds a fixed byte array, a struct array passed by reference and an ActorSlots pool that updates and draws.</summary>
    [Fact]
    public void Managed_game_state_supports_fixed_arrays_and_an_actor_slots_pool()
    {
        var run = Target.Run("""
            import RetroSharp.Portable2D;
            SpriteAsset DummySprite = Sprite.Asset("hero.png", 16, 16);

            struct Player
            {
                u8 x;
                u8 y;
            }

            struct Enemy
            {
                u8 x;
                u8 y;
                u8 hp;
            }

            void UpdatePlayer(ref Player p)
            {
                p.x += 2;
            }

            void UpdateEnemy(ref Enemy enemy)
            {
                enemy.x += 1;
            }

            struct Dummy : IActor
            {
                i16 x;
                u8 steps;
                pure bool IsActive() => true;
                pure i16 X() => x;
                pure i16 Y() => 40;
                void Step() { steps += 1; }
                void Draw(i16 screenX, i16 screenY) { Sprite.Draw(DummySprite, screenX, screenY, 0); }
            }

            struct MyGame : IGame
            {
                Player player;
                u8 board[12];
                Enemy enemies[2];
                ActorSlots<Dummy, 2> enemyActors;

                void Start()
                {
                    player.x = 20;
                    board[0] = 42;
                    enemies[0].hp = 10;
                    enemies[0].x = 5;
                    enemyActors.slots[1].x = 60;
                }

                void Update()
                {
                    UpdatePlayer(ref player);
                    UpdateEnemy(ref enemies[0]);
                    enemyActors.slots[1].Step();
                }

                void Draw()
                {
                    enemyActors.Draw(0, 0);
                }
            }

            struct Other { Enemy enemies[50]; }

            void Main()
            {
                MyGame game;
                Game.Run(ref game);
            }
            """, TestRepository.Path("samples/shared/managed-world"));
        run.RunFrames(10);
        Assert.Equal(42, run.Byte("game.board[0]"));
        Assert.Equal(10, run.Byte("game.enemies[0].hp"));
        Assert.True(run.Byte("game.player.x") > 20);
        Assert.True(run.Byte("game.enemies[0].x") > 5);
        Assert.True(run.Byte("game.enemyActors.slots[1].steps") > 0);
        Assert.Equal(0, run.Resets);
    }

    [Theory]
    [MemberData(nameof(OutOfRangeArrayLengths))]
    public void Managed_fixed_array_rejects_out_of_range_length(string length)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            struct MyGame : IGame
            {
                u8 board[{{length}}];
                void Start() { }
                void Update() { }
                void Draw() { }
            }
            void Main() { MyGame game; Game.Run(ref game); }
            """;
        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.SdkArgumentOutOfRange);
        Assert.Contains("array length", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Audio_initialization_in_start_remains_owned_by_the_managed_cycle(bool helper)
    {
        var directory = ManagedGameFixture.DirectoryPath("audio");
        var source = File.ReadAllText(Path.Combine(directory, "main.rcs"))
            .Replace("struct AudioGame", "void Manual() { Audio.Init(); } struct AudioGame", StringComparison.Ordinal)
            .Replace("void Start() {", "void Start() { " + (helper ? "Manual();" : "Audio.Init();"), StringComparison.Ordinal);
        var error = DiagnosticAssert.Throws(() => Target.Compile(source, directory), DiagnosticCodes.PluginSourceError, source, "Audio.Init()");
        Assert.Contains("AudioGame.Start -> " + (helper ? "Manual -> " : "") + "Audio.Init", error.Message);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    private ProgramRun RunWorld() =>
        Target.Run(WorldSource(), ManagedGameFixture.DirectoryPath("world"));

    private static string WorldSource() =>
        File.ReadAllText(Path.Combine(ManagedGameFixture.DirectoryPath("world"), "main.rcs"));

    // The input fixture with helpers declared before the game and a statement before Update's first query.
    private static string InputSourceWith(string helpers, string statement) =>
        ManagedGameFixture.InputSource.Replace("struct MyGame", helpers + " struct MyGame", StringComparison.Ordinal)
            .Replace("down = Input.IsDown", statement + " down = Input.IsDown", StringComparison.Ordinal);

    // The input fixture importing Test.Tools and calling Tools.Tick in Update.
    private static string InputSourceCallingTools() =>
        ManagedGameFixture.InputSource.Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D; import Test.Tools;", StringComparison.Ordinal)
            .Replace("down = Input.IsDown", "Tools.Tick(); down = Input.IsDown", StringComparison.Ordinal);

    private static string Portable2DLibrary() => TestRepository.Path("sdk/RetroSharp.Portable2D");

    // The Portable2D library with one more file, outside its source root, so in its root namespace.
    private static SdkLibraryRegistry WithPortable2DFile(string text)
    {
        Assert.True(SdkLibraryRegistry.FromDirectories([Portable2DLibrary()]).TryResolve("RetroSharp.Portable2D", out var portable));
        return new SdkLibraryRegistry([new SdkLibrary("RetroSharp.Portable2D", catalog =>
        {
            var source = portable!.SourceSetForTarget(catalog);
            return source with { Files = [.. source.Files, new PhysicalNamespaceSourceFile(Path.Combine(Path.GetTempPath(), "tools.rcs"), text)] };
        })]);
    }
}
