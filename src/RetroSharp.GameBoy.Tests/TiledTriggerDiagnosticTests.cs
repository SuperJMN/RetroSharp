namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// One Triggers.Update per player runs the objects of the active scene whose Tiled class names a trigger
/// type (#1445, #3020). An object that does not fit its type stops the build with a message that names
/// the map, the layer and the object: a property that is no field of its type, a field it leaves out, a
/// world or other asset that the game does not declare or declares with another type, a value its field
/// cannot hold, and an object with no box. An object whose class names no trigger type, in a layer no
/// spawn call reads, does nothing and is warned about. A handler of the wrong shape and one that takes a
/// player no call passes are reported too. A TriggerTarget field takes the object its property names,
/// written map/object, or by its Name alone in the trigger's own map (#2323): a name that no object bears
/// or that two bear, a map that no single SceneAsset loads and a malformed value are reported alike.
/// Handlers run from the call, so the rules of where a scene is activated hold in them (#2626).
/// </summary>
public sealed class TiledTriggerDiagnosticTests
{
    private const string MapFileName = "triggers.tmj";

    private const string Program = """
        import RetroSharp.Portable2D;

        SceneAsset RoomA = Scene.Load("triggers.tmj");
        SceneAsset RoomB = Scene.Load("triggers.tmj");
        MusicAsset Theme = Music.Asset("theme.vgz");

        struct Player : IHitBox
        {
            pure i16 HitLeft() => x;
            pure i16 HitTop() => y;
            pure i16 HitWidth() => 16;
            pure i16 HitHeight() => 16;

            i16 x;
            i16 y;
            SceneAsset next;
            u8 entry;
            u8 message;
        }

        struct Door : ITrigger
        {
            SceneAsset target;
            u8 entry;
            void OnInteract(ref Player player) { player.next = target; player.entry = entry; }
        }

        struct Sign : ITrigger
        {
            u8 message;
            void OnEnter(ref Player player) { player.message = message; }
        }

        void Main()
        {
            Player player;
            while (true)
            {
                Video.WaitVBlank();
                Input.Poll();
                Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
            }
        }
        """;

    // The program with RoomB on a map of its own, cave.tmj, so the call's map is RoomA's alone, and an
    // Exit whose TriggerTarget field names an object.
    private static readonly string References = Program
        .Replace("SceneAsset RoomB = Scene.Load(\"triggers.tmj\");", "SceneAsset RoomB = Scene.Load(\"cave.tmj\");", StringComparison.Ordinal)
        .Replace("struct Sign : ITrigger", """
            struct Exit : ITrigger
            {
                TriggerTarget to;
                void OnEnter(ref Player player) { player.x = to.x; player.y = to.y; player.next = to.scene; }
            }

            struct Sign : ITrigger
            """, StringComparison.Ordinal);

    private static readonly object Sign = Trigger(2, "Sign", 64, 16, 16, 16, ("message", 1));

    public static TheoryData<string, string, object, string> Objects => new()
    {
        {
            "a property that is not a field",
            Program,
            Trigger(7, "Door", 8, 8, 16, 16, ("tagret", "RoomB"), ("target", "RoomB"), ("entry", 2)),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 sets 'tagret', which is not a field of Door (target, entry)."
        },
        {
            "a field left out",
            Program,
            Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB")),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 does not set 'entry', a field of Door; give the object a property for each field of its type (target, entry)."
        },
        {
            "a scene the game does not declare",
            Program,
            Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomC"), ("entry", 2)),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'target' is 'RoomC', which is not a declared SceneAsset; field 'target' takes one of RoomA, RoomB."
        },
        {
            "an asset of another type",
            Program,
            Trigger(7, "Door", 8, 8, 16, 16, ("target", "Theme"), ("entry", 2)),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'target' is 'Theme', a MusicAsset; field 'target' is a SceneAsset (RoomA, RoomB)."
        },
        {
            "a value past the field's type",
            Program,
            Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 300)),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'entry' is 300; field 'entry' (u8) holds 0 to 255."
        },
        {
            "a rotated rectangle",
            Program,
            Rotated(Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), 90),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 is rotated by 90 degrees; a trigger's box is an unrotated rectangle, so clear its rotation in Tiled."
        },
        {
            "a point with no box",
            Program,
            Trigger(7, "Door", 8, 8, 0, 0, ("target", "RoomB"), ("entry", 2)),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 has no size; draw a trigger as a rectangle in Tiled, whose box the player enters."
        },
        {
            "an object no map has",
            References,
            Exit("cave/outer"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'cave/outer', but Tiled map 'cave.tmj' has no object named 'outer'; set the Name field of the object in Tiled (its named objects: inner, twin, high)."
        },
        {
            "an object the trigger's own map does not have",
            References,
            Exit("inner"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'inner', but Tiled map 'triggers.tmj' has no object named 'inner'; set the Name field of the object in Tiled (its named objects: spot)."
        },
        {
            "a name two objects bear",
            References,
            Exit("cave/twin"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'cave/twin', but Tiled map 'cave.tmj' has 2 objects named 'twin' (layer 'places' object 6, layer 'places' object 7); give each object a Name of its own."
        },
        {
            "an object above the scene",
            References,
            Exit("cave/high"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'cave/high', the object at (32, -8) of layer 'places' of 'cave.tmj'; a target lies within world pixels 0 to 32767."
        },
        {
            "a map no SceneAsset loads",
            References,
            Exit("mine/inner"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'mine/inner', but no SceneAsset of the game loads a map named 'mine'; the maps are triggers, cave."
        },
        {
            "a map two WorldAssets load",
            References.Replace("SceneAsset RoomB = Scene.Load(\"cave.tmj\");", "SceneAsset RoomB = Scene.Load(\"cave.tmj\"); SceneAsset Again = Scene.Load(\"cave.tmj\");", StringComparison.Ordinal),
            Exit("cave/inner"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'cave/inner', but 2 WorldAssets load a map named 'cave' (RoomB: cave.tmj, Again: cave.tmj); give the maps different file names."
        },
        {
            "an empty part",
            References,
            Exit("cave/"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'cave/', which does not name an object; write <map>/<object>"
        },
        {
            "more than one slash",
            References,
            Exit("a/b/c"),
            "Tiled map 'triggers.tmj' layer 'triggers' object 7 property 'to' is 'a/b/c', which does not name an object; write <map>/<object>"
        },
    };

    [Theory]
    [MemberData(nameof(Objects))]
    public void An_object_that_does_not_fit_its_trigger_type_stops_the_build(string what, string source, object trigger, string message)
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(source, trigger, Sign));

        Assert.True(exception.Message.Contains(message, StringComparison.Ordinal), $"{what}: {exception.Message}");
    }

    [Fact]
    public void Objects_that_fit_build()
    {
        // The control for the cases above: the same program and objects build when they fit.
        Assert.NotEmpty(Compile(Program, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign).Rom);
    }

    [Fact]
    public void A_static_or_array_field_of_a_trigger_type_is_the_games_not_a_tiled_property()
    {
        // The objects set only Sign's message: what Sign keeps in a static field or an array is the game's, which a
        // handler may change.
        var source = Program.Replace(
            "void OnEnter(ref Player player) { player.message = message; }",
            "static u8 seen; u8 marks[2]; void OnEnter(ref Player player) { player.message = message; seen += 1; }",
            StringComparison.Ordinal);

        Assert.NotEmpty(Compile(source, Sign).Rom);
    }

    [Fact]
    public void A_scene_past_the_rom_table_size_is_reported()
    {
        // Each column of a scene's triggers is a ROM table of at most 255 bytes, one per object with handlers.
        var signs = Enumerable.Range(1, 256).Select(id => Trigger(id, "Sign", id % 140, id % 120, 16, 16, ("message", 1))).ToArray();

        var exception = Assert.ThrowsAny<Exception>(() => Compile(Program, signs));

        Assert.Contains("Tiled map 'triggers.tmj' holds 256 trigger objects for Player; a scene takes at most 255, since each of its columns is a ROM table of at most 255 bytes.", exception.Message, StringComparison.Ordinal);
        Assert.NotEmpty(Compile(Program, signs[..255]).Rom);
    }

    // The SDK builds the object from its Tiled properties for each call, so the change would be lost: a class's handler,
    // and a struct's receiver function its handler reaches (#3057), are reported alike.
    [Theory]
    [InlineData("struct Sign : ITrigger { u8 message; void OnEnter(ref Player player) { player.message = message; message += 1; } }", "Sign.OnEnter")]
    [InlineData("struct Sign : ITrigger { u8 message; } void Mark(this Sign sign) { sign.message += 1; } void OnEnter(this Sign sign, ref Player player) { player.message = sign.message; sign.Mark(); }", "Sign.Mark")]
    public void A_handler_that_assigns_a_field_of_its_trigger_type_is_reported(string sign, string method)
    {
        var source = Program.Replace("""
            struct Sign : ITrigger
            {
                u8 message;
                void OnEnter(ref Player player) { player.message = message; }
            }
            """, sign, StringComparison.Ordinal);
        Assert.Contains(sign, source, StringComparison.Ordinal);

        var exception = Assert.ThrowsAny<Exception>(() => Compile(source, Sign));

        Assert.Contains($"{method} assigns 'message', a field of the trigger type Sign; a trigger's fields hold its Tiled properties, which the SDK sets again each time it calls a handler, so they are read-only. Keep what a handler changes in the player (ref Player player) or the game.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_asset_field_through_a_type_alias_builds()
    {
        var source = Program
            .Replace("struct Door : ITrigger", "type Exit = SceneAsset; struct Door : ITrigger", StringComparison.Ordinal)
            .Replace("    SceneAsset target;", "    Exit target;", StringComparison.Ordinal);
        Assert.Contains("Exit target;", source, StringComparison.Ordinal);

        Assert.NotEmpty(Compile(source, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign).Rom);
    }

    // A type conforms to ITrigger through an interface of the game's that composes it, as the language counts conformance;
    // that interface is no trigger type of its own.
    [Fact]
    public void A_type_that_conforms_through_an_interface_of_its_own_is_a_trigger_type()
    {
        var source = Program.Replace("struct Door : ITrigger", "interface IDoor : ITrigger { } struct Door : IDoor", StringComparison.Ordinal);
        Assert.Contains("struct Door : IDoor", source, StringComparison.Ordinal);

        Assert.NotEmpty(Compile(source, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign).Rom);
        Assert.Contains("has class 'IDoor', which is no trigger type of the game (Door, Sign)", Assert.Single(Warnings(Compile(source, Trigger(7, "IDoor", 8, 8, 16, 16)))), StringComparison.Ordinal);
    }

    // Tiled writes a tile object's y at its bottom edge: a 16 px sign drawn as a tile at y 24 spans 8 to
    // 24, which the player's 16 px box at y 8 overlaps, so the sign shows its message.
    [Fact]
    public void A_tile_object_box_ends_at_its_y()
    {
        var build = Compile(
            Program.Replace(
                "Player player;",
                "Player player; player.x = 64; player.y = 8; Scene.BeginActivate(RoomA); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                StringComparison.Ordinal),
            Tile(Trigger(2, "Sign", 64, 24, 16, 16, ("message", 3))));
        var message = build.Report.UserVariables.Single(variable => variable.Name == "player.message").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal(3, cpu.Wram(message));
    }

    // A door puts the player at the top-left corner of the object it names, in the world whose map holds
    // it: cave's tile object "inner" ends at y 80, and the point "spot" lies in the call's own map. The
    // player starts on the Exit with next at RoomB, whose handle is 1; RoomA's is 0.
    [Theory]
    [InlineData("cave/inner", 120, 64, 1)]
    [InlineData("spot", 40, 16, 0)]
    public void A_target_field_takes_the_world_and_the_corner_of_the_object_it_names(string to, int x, int y, int world)
    {
        var build = Compile(
            References.Replace(
                "Player player;",
                "Player player; player.x = 8; player.y = 8; player.next = RoomB; Scene.BeginActivate(RoomA); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }",
                StringComparison.Ordinal),
            Exit(to));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        int Word(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);

        cpu.RunFrames(60);

        Assert.Equal((x, y, world), (Word("player.x"), Word("player.y"), (int)cpu.Wram(variables["player.next"])));
    }

    [Fact]
    public void A_game_type_named_like_the_trigger_target_the_fields_need_is_reported_at_its_declaration()
    {
        // The game's own type wins over the library's, so the error names it and asks for another name.
        var source = References.Replace("struct Player", "struct TriggerTarget { SceneAsset scene; i16 x; i16 y; }\n\nstruct Player", StringComparison.Ordinal);

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, Exit("spot"), Sign), DiagnosticCodes.PluginSourceError);

        Assert.Contains("Portable2D triggers: Cannot declare 'struct TriggerTarget': RetroSharp.Portable2D declares 'TriggerTarget', which trigger field Exit.to needs; choose another name.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_that_does_not_take_the_player_by_reference_is_reported()
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(
            Program.Replace("void OnEnter(ref Player player)", "void OnEnter(Player player)", StringComparison.Ordinal),
            Sign));

        Assert.Contains("Sign.OnEnter is a trigger handler, declared as void OnEnter(ref Player player)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_that_takes_another_player_than_the_call_passes_is_reported()
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(
            Program
                .Replace("void OnEnter(ref Player player) { player.message = message; }", "void OnEnter(ref Guest guest) { }", StringComparison.Ordinal)
                .Replace("struct Door", "struct Guest { u8 seen; } struct Door", StringComparison.Ordinal),
            Sign));

        Assert.Contains("Sign.OnEnter takes a Guest, but no Triggers.Update passes one; the calls pass Player.", exception.Message, StringComparison.Ordinal);
    }

    // Two calls of one player type share whether the player is inside each object, so a sign's OnEnter runs
    // once when the player enters it, however many of those calls a frame makes. RoomB loads the same map,
    // so it has the same sign, which does not run while RoomB is not active.
    [Fact]
    public void Calls_of_one_player_enter_an_object_of_the_active_scene_once()
    {
        var build = Compile(
            Entering(Program)
                .Replace(
                    "Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));",
                    "Triggers.Update(ref player, player, interact: false); Triggers.Update(ref player, player, interact: false);",
                    StringComparison.Ordinal),
            Sign);
        var entered = build.Report.UserVariables.Single(variable => variable.Name == "player.entered").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal(1, cpu.Wram(entered));
    }

    // The call runs the triggers of every object layer of the scene: the player stands in a sign of each of
    // two layers, and both run. A place with no class, named like a trigger type, is no trigger and no
    // warning.
    [Fact]
    public void A_call_runs_the_triggers_of_every_layer_of_the_scene()
    {
        var build = Compile(
            Entering(Program),
            [Sign],
            [Trigger(9, "Sign", 64, 16, 16, 16, ("message", 2)), Place(10, "Sign", 64, 16, 16, 16)]);
        var entered = build.Report.UserVariables.Single(variable => variable.Name == "player.entered").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal(2, cpu.Wram(entered));
        Assert.Empty(Warnings(build));
    }

    // A trigger type takes a handler from an interface it conforms to, as a call through a value of the type would
    // (#3057): the sign's OnEnter is the interface's body, which reads the sign's Tiled property through the sign.
    [Fact]
    public void A_handler_a_trigger_type_takes_from_its_interface_runs()
    {
        var build = Compile(
            Entering(Program)
                .Replace("struct Sign : ITrigger", "interface ISign : ITrigger { u8 Message(); void OnEnter(ref Player player) { player.message = Message(); player.entered += 1; } }\nstruct Sign : ISign", StringComparison.Ordinal)
                .Replace("void OnEnter(ref Player player) { player.entered += 1; }", "u8 Message() => message;", StringComparison.Ordinal),
            Sign);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal((1, 1), (cpu.Wram(variables["player.entered"]), cpu.Wram(variables["player.message"])));
    }

    // Each call runs the objects whose type's handlers take the player it passes: the player and a guest stand
    // in a Sign and a Bell, and each enters only its own.
    [Fact]
    public void A_call_runs_the_triggers_of_the_player_it_passes()
    {
        var build = Compile(
            Entering(Program.Replace("Player player;", "Guest guest; guest.rung = 0; Player player;", StringComparison.Ordinal))
                .Replace("struct Door", """
                    struct Guest : IHitBox
                    {
                        u8 rung;
                        pure i16 HitLeft() => 64;
                        pure i16 HitTop() => 16;
                        pure i16 HitWidth() => 16;
                        pure i16 HitHeight() => 16;
                    }

                    struct Bell : ITrigger { void OnEnter(ref Guest guest) { guest.rung += 1; } }

                    struct Door
                    """, StringComparison.Ordinal)
                .Replace(
                    "Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));",
                    "Triggers.Update(ref player, player, interact: false); Triggers.Update(ref guest, guest, interact: false);",
                    StringComparison.Ordinal),
            Sign, Trigger(3, "Bell", 64, 16, 16, 16));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal((1, 1), (cpu.Wram(variables["player.entered"]), cpu.Wram(variables["guest.rung"])));
    }

    // A player who walks from left of the map across a row of ten signs enters and leaves each once (#3756): the
    // signs past the eighth keep whether the player is inside in a second byte, and the first is entered only once
    // the player's right edge, negative until then, passes its left edge at 0.
    [Fact]
    public void A_player_who_walks_across_a_row_of_signs_from_left_of_the_map_enters_and_leaves_each_once()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("triggers.tmj");

            struct Player : IHitBox
            {
                pure i16 HitLeft() => x;
                pure i16 HitTop() => y;
                pure i16 HitWidth() => 16;
                pure i16 HitHeight() => 16;

                i16 x;
                i16 y;
                i16 at;
                u8 entered;
                u8 exited;
            }

            struct Sign : ITrigger
            {
                u8 message;
                void OnEnter(ref Player player) { if (player.entered == 0) { player.at = player.x; } player.entered += 1; }
                void OnExit(ref Player player) { player.exited += 1; }
            }

            void Main()
            {
                Player player; player.x = -40; player.y = 16; player.at = 0; player.entered = 0; player.exited = 0;
                Scene.BeginActivate(RoomA);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true)
                {
                    Video.WaitVBlank();
                    Triggers.Update(ref player, player, interact: false);
                    if (player.x < 200) { player.x += 2; }
                }
            }
            """;
        var build = Compile(source, [.. Enumerable.Range(0, 10).Select(sign => Trigger(20 + sign, "Sign", sign * 16, 16, 8, 16, ("message", sign)))]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(240);

        Assert.Equal(
            (10, 10, -14),
            (cpu.Wram(variables["player.entered"]), cpu.Wram(variables["player.exited"]), (int)(short)(cpu.Wram(variables["player.at"]) | cpu.Wram((ushort)(variables["player.at"] + 1)) << 8)));
    }

    // A player who comes back to a scene starts outside every object of it (#3756): the sign the player stands in
    // is entered again once its scene is active again, after a door of the scene asked for the scene itself, and
    // after the game went to another scene and back, though no call ran while either activation was pending.
    [Theory]
    [InlineData("door")]
    [InlineData("game")]
    public void A_player_who_comes_back_to_a_scene_enters_the_object_it_stands_in_again(string activation)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("triggers.tmj");
            SceneAsset RoomB = Scene.Load("cave.tmj");

            struct Player : IHitBox
            {
                pure i16 HitLeft() => x;
                pure i16 HitTop() => y;
                pure i16 HitWidth() => 16;
                pure i16 HitHeight() => 16;

                i16 x;
                i16 y;
                u8 entered;
                u8 asked;
            }

            struct Sign : ITrigger
            {
                u8 message;
                void OnEnter(ref Player player) { player.entered += 1; }
            }

            struct Door : ITrigger
            {
                SceneAsset target;
                void OnInteract(ref Player player) { player.asked += 1; Scene.BeginActivate(target); }
            }

            void Activate(SceneAsset scene)
            {
                Scene.BeginActivate(scene);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            }

            void Run(ref Player player)
            {
                for (u8 frame = 0; frame < 10; frame++)
                {
                    Video.WaitVBlank();
                    Triggers.Update(ref player, player, interact: player.asked == 0);
                    while (Scene.IsActivating() && !Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                }
            }

            void Main()
            {
                Player player; player.x = 64; player.y = 16; player.entered = 0; player.asked = {{(activation == "door" ? 0 : 1)}};
                Activate(RoomA);
                Run(ref player);
                {{(activation == "game" ? "Activate(RoomB); Run(ref player); Activate(RoomA); Run(ref player);" : "")}}
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = Compile(source, Sign, Trigger(7, "Door", 64, 16, 16, 16, ("target", "RoomA")));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(240);

        Assert.Equal(2, cpu.Wram(variables["player.entered"]));
    }

    // An object whose class names no trigger type, in a layer no spawn call reads, does nothing, so the build
    // warns: a typo, or a type that forgets ': ITrigger', would otherwise leave a door that never opens. A union of
    // trigger types is none, since no object says which of its cases it is (#3057).
    [Theory]
    [InlineData("Dor")]
    [InlineData("Player")]
    [InlineData("Either")]
    public void An_object_whose_class_names_no_trigger_type_is_warned_about(string type)
    {
        var build = Compile(Program + "\nunion Either(Door, Sign) : ITrigger;\n", Trigger(7, type, 8, 8, 16, 16), Sign);

        Assert.Equal(
            $"Portable2D triggers: Tiled map 'triggers.tmj' layer 'triggers' object 7 has class '{type}', which is no trigger type of the game (Door, Sign), and no SpawnLayer or SpawnWindow reads its layer, so it does nothing; a trigger type is a class or struct that conforms to ITrigger.",
            Assert.Single(Warnings(build)));
    }

    [Fact]
    public void A_trigger_type_whose_handlers_take_different_players_is_reported()
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(
            Program
                .Replace("void OnEnter(ref Player player) { player.message = message; }", "void OnEnter(ref Player player) { player.message = message; } void OnExit(ref Guest guest) { }", StringComparison.Ordinal)
                .Replace("struct Door", "struct Guest { u8 seen; } struct Door", StringComparison.Ordinal),
            Sign));

        Assert.Contains("Sign.OnExit takes a Guest, but Sign.OnEnter takes a Player; the handlers of a trigger type take one player.", exception.Message, StringComparison.Ordinal);
    }

    // Once a door asks for a scene, the objects after it, in Tiled object id order, wait: the sign the player
    // also stands in, written before the door in the map but with a later id, does not run while the
    // activation the door began is pending.
    [Fact]
    public void The_triggers_after_a_door_that_requests_a_scene_wait()
    {
        var build = Compile(
            Entering(Program)
                .Replace("player.next = target; player.entry = entry;", "Scene.BeginActivate(target);", StringComparison.Ordinal)
                .Replace("Input.WasPressed(Button.Up)", "true", StringComparison.Ordinal),
            Trigger(8, "Sign", 64, 16, 16, 16, ("message", 1)), Trigger(7, "Door", 64, 16, 16, 16, ("target", "RoomB"), ("entry", 2)));
        var entered = build.Report.UserVariables.Single(variable => variable.Name == "player.entered").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(60);

        Assert.Equal(0, cpu.Wram(entered));
    }

    // The program with the player at the sign once RoomA is active, counting the sign's OnEnter in player.entered.
    private static string Entering(string program) => program
        .Replace("u8 message;\n}\n\nstruct Door", "u8 message;\n    u8 entered;\n}\n\nstruct Door", StringComparison.Ordinal)
        .Replace("void OnEnter(ref Player player) { player.message = message; }", "void OnEnter(ref Player player) { player.entered += 1; }", StringComparison.Ordinal)
        .Replace("Player player;", "Player player; player.x = 64; player.y = 16; player.entered = 0; Scene.BeginActivate(RoomA); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }", StringComparison.Ordinal);

    // A handler runs from the call that dispatches to it, so a game of its own loop cannot activate a scene
    // in one.
    [Fact]
    public void A_door_of_a_game_with_its_own_loop_cannot_activate_a_scene()
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(
            Program.Replace("player.next = target; player.entry = entry;", "Scene.Activate(target);", StringComparison.Ordinal),
            Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign));

        Assert.Contains(Portable2DManualActivateError, exception.Message, StringComparison.Ordinal);
    }

    // In a game Game.Run runs, what depends on the active scene after a door's request is refused, in the
    // handler and after the call in the game's Update.
    [Theory]
    [InlineData("Scene.Activate(target); Sprite.DrawWorld(Hero, player.x, player.y, 0);", "")]
    [InlineData("Scene.Activate(target);", "Sprite.DrawWorld(Hero, player.x, player.y, 0);")]
    public void What_depends_on_the_scene_after_a_door_requests_one_is_refused(string door, string after) =>
        AssertRefusedAfterActivation(Managed(Program.Replace("player.next = target; player.entry = entry;", door, StringComparison.Ordinal), after));

    // A door whose OnInteract is its interface's body requests the scene through a method of the door the body calls
    // on its receiver, which the rules see as they see the door's own (#3057).
    [Fact]
    public void A_door_that_takes_its_handler_from_its_interface_requests_a_scene_as_one_that_writes_it()
    {
        var source = Program
            .Replace("struct Door : ITrigger", "interface IDoor : ITrigger { void Go(ref Player player); void OnInteract(ref Player player) { Go(ref player); } }\nstruct Door : IDoor", StringComparison.Ordinal)
            .Replace("void OnInteract(ref Player player) { player.next = target; player.entry = entry; }", "void Go(ref Player player) { Scene.Activate(target); }", StringComparison.Ordinal);
        Assert.Contains("void Go(ref Player player) { Scene.Activate(target); }", source, StringComparison.Ordinal);

        AssertRefusedAfterActivation(Managed(source, "Sprite.DrawWorld(Hero, player.x, player.y, 0);"));
    }

    private static void AssertRefusedAfterActivation(string source)
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(source, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign));

        Assert.Contains("Portable2D managed game: Sprite.DrawWorld depends on the active scene after Scene.Activate.", exception.Message, StringComparison.Ordinal);
    }

    // The program as a game Game.Run runs, whose Update calls Triggers.Update and then runs the statements after.
    private static string Managed(string program, string after)
    {
        var source = program.Replace("""
            void Main()
            {
                Player player;
                while (true)
                {
                    Video.WaitVBlank();
                    Input.Poll();
                    Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
                }
            }
            """, $$"""
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);

            struct DoorsGame : IGame
            {
                Player player;
                void Start() { Scene.Activate(RoomA); }
                void Update()
                {
                    Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
                    {{after}}
                }
                void Draw() { }
            }

            void Main() { DoorsGame game; Game.Run(ref game); }
            """, StringComparison.Ordinal);
        Assert.Contains("Game.Run(ref game)", source, StringComparison.Ordinal);
        return source;
    }

    // A game may ask for a scene before its Triggers.Update call: the triggers then wait, so a sign that reads the
    // scene is no error.
    [Fact]
    public void A_handler_that_reads_the_scene_builds_when_the_game_requests_one_before_the_call()
    {
        var source = Program
            .Replace("void OnEnter(ref Player player) { player.message = message; }",
                "void OnEnter(ref Player player) { if (Scene.AabbTiles(player.x, player.y, 16, 16, 1)) { player.message = message; } }",
                StringComparison.Ordinal)
            .Replace("player.next = target; player.entry = entry;", "Scene.Activate(target);", StringComparison.Ordinal)
            .Replace("""
                void Main()
                {
                    Player player;
                    while (true)
                    {
                        Video.WaitVBlank();
                        Input.Poll();
                        Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
                    }
                }
                """, """
                struct DoorsGame : IGame
                {
                    Player player;
                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        if (Input.WasPressed(Button.A)) { Scene.Activate(RoomB); }
                        Triggers.Update(ref player, player, interact: Input.WasPressed(Button.Up));
                    }
                    void Draw() { }
                }

                void Main() { DoorsGame game; Game.Run(ref game); }
                """, StringComparison.Ordinal);
        Assert.Contains("Game.Run(ref game)", source, StringComparison.Ordinal);
        Assert.Contains("Scene.AabbTiles", source, StringComparison.Ordinal);

        Assert.NotEmpty(Compile(source, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomB"), ("entry", 2)), Sign).Rom);
    }

    // A managed game whose only scene request is a door's still gets Game.Run's activation, which the request
    // completes in.
    [Fact]
    public void The_scene_a_door_of_a_managed_game_requests_loads()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("triggers.tmj");

            struct Player : IHitBox { i16 x; i16 y; u8 asked; u8 done; pure i16 HitLeft() => x; pure i16 HitTop() => y; pure i16 HitWidth() => 16; pure i16 HitHeight() => 16; }

            struct Door : ITrigger
            {
                SceneAsset target;
                u8 entry;
                void OnInteract(ref Player player) { player.asked = 1; Scene.Activate(target); }
            }

            struct DoorGame : IGame
            {
                Player player;
                void Start() { player.x = 8; player.y = 8; player.asked = 0; player.done = 0; }
                void Update()
                {
                    Triggers.Update(ref player, player, interact: player.asked == 0);
                    if (player.asked == 1 && !Scene.IsActivating()) { player.done = 1; }
                }
                void Draw() { }
            }

            void Main() { DoorGame game; Game.Run(ref game); }
            """;
        var build = Compile(source, Trigger(7, "Door", 8, 8, 16, 16, ("target", "RoomA"), ("entry", 2)));
        var done = build.Report.UserVariables.Single(variable => variable.Name.EndsWith("player.done", StringComparison.Ordinal)).Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(120);

        Assert.Equal(1, cpu.Wram(done));
    }

    // A Triggers.Update the game makes in OnSceneLoaded, which Game.Run calls through the game analyzer's document, is
    // read like one of Update: the object the player stands in once the scene has loaded is entered.
    [Fact]
    public void A_triggers_update_in_the_games_on_scene_loaded_enters_its_objects()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("triggers.tmj");

            struct Player : IHitBox { i16 x; i16 y; u8 message; pure i16 HitLeft() => x; pure i16 HitTop() => y; pure i16 HitWidth() => 16; pure i16 HitHeight() => 16; }

            struct Sign : ITrigger
            {
                u8 message;
                void OnEnter(ref Player player) { player.message = message; }
            }

            struct SignGame : IGame, ISceneLoaded
            {
                Player player;
                void Start() { player.x = 8; player.y = 8; Scene.Activate(RoomA); }
                void OnSceneLoaded() { Triggers.Update(ref player, player, interact: false); }
                void Update() { }
                void Draw() { }
            }

            void Main() { SignGame game; Game.Run(ref game); }
            """;
        var build = Compile(source, Trigger(7, "Sign", 8, 8, 16, 16, ("message", 5)));
        var message = build.Report.UserVariables.Single(variable => variable.Name.EndsWith("player.message", StringComparison.Ordinal)).Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunFrames(120);

        Assert.Equal(5, cpu.Wram(message));
    }

    private const string Portable2DManualActivateError = "Scene.Activate requires managed Game.Run; use Scene.BeginActivate and Scene.AdvanceActivation in manual programs.";

    private static string[] Warnings(GameBoyRomBuildResult build) =>
        [.. build.Report.Warnings.Where(warning => warning.Code == DiagnosticCodes.PluginWarning).Select(warning => warning.Message)];

    private static GameBoyRomBuildResult Compile(string source, params object[] triggers) =>
        Compile(source, triggers, [Place(5, "spot", 40, 16, 0, 0)]);

    private static GameBoyRomBuildResult Compile(string source, object[] triggers, object[] places)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tiled-triggers", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        // The objects a TriggerTarget names: a point in the call's map (in places), and in cave.tmj a tile object,
        // two objects of one name and a tile object whose top lies above the world.
        File.WriteAllText(Path.Combine(directory, MapFileName), Map(triggers, places));
        File.WriteAllText(Path.Combine(directory, "cave.tmj"), Map([],
            Tile(Place(5, "inner", 120, 80, 16, 16)), Place(6, "twin", 8, 8, 16, 16), Place(7, "twin", 8, 40, 16, 16), Tile(Place(8, "high", 32, 8, 16, 16))));
        foreach (var variant in new[] { "theme.gb.vgz", "theme.nes.vgz" })
        {
            File.Copy(TestRepository.File($"samples/shared/managed-audio/{variant}"), Path.Combine(directory, variant));
        }

        File.Copy(TestRepository.File("samples/shared/platformer-assets/tilesets/stage1.png"), Path.Combine(directory, "tiles.png"));
        File.Copy(TestRepository.File("samples/shared/managed-audio/hero.png"), Path.Combine(directory, "hero.png"));

        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
    }

    // A one-screen map whose 'triggers' layer holds the given objects (Trigger) and whose 'places' layer
    // holds the places (Place).
    private static string Map(object[] objects, params object[] places) => JsonSerializer.Serialize(new
    {
        type = "map",
        orientation = "orthogonal",
        infinite = false,
        width = 10,
        height = 9,
        tilewidth = 16,
        tileheight = 16,
        properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
        tilesets = new[] { new { firstgid = 1, name = "tiles", tilewidth = 16, tileheight = 16, tilecount = 121, columns = 11, image = "tiles.png", imagewidth = 176, imageheight = 176 } },
        layers = new object[]
        {
            new { name = "scene", type = "tilelayer", width = 10, height = 9, data = Enumerable.Repeat(2, 10 * 9).ToArray() },
            new { name = "triggers", type = "objectgroup", objects },
            new { name = "places", type = "objectgroup", objects = places },
        },
    });

    // A rectangle object of the given type with integer or string custom properties.
    private static object Trigger(int id, string type, int x, int y, int width, int height, params (string Name, object Value)[] properties) => new
    {
        id,
        type,
        x,
        y,
        width,
        height,
        properties = properties.Select(property => new
        {
            name = property.Name,
            type = property.Value is string ? "string" : "int",
            value = property.Value,
        }).ToArray(),
    };

    // An Exit whose TriggerTarget field names the object 'to' does.
    private static object Exit(string to) => Trigger(7, "Exit", 8, 8, 16, 16, ("to", to));

    // An object of no type that a TriggerTarget names by its Name.
    private static object Place(int id, string name, int x, int y, int width, int height) =>
        With(Trigger(id, "", x, y, width, height), "name", name);

    // The object as a tile object of the tileset's first tile, whose y Tiled writes at its bottom edge.
    private static object Tile(object trigger) => With(trigger, "gid", 1);

    private static object Rotated(object trigger, int degrees) => With(trigger, "rotation", degrees);

    private static object With(object trigger, string name, JsonNode value)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(trigger))!;
        node[name] = value;
        return node;
    }
}
