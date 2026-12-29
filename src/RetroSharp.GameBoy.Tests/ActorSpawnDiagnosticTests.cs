namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestSupport;
using RetroSharp.Core;
using Xunit;

/// <summary>
/// A Tiled object that does not fit the game's actor types stops the build with a message that
/// names the map, the layer and the object, instead of being dropped: a kind that is no case of the
/// pool, a property that is no field of its case, a value its field cannot hold, and a 'remembered' mark that is no
/// bool or past the 64 a program keeps. The SDK keeps
/// one spawn state per pool type, so it finds the one pool each type's calls fill, through ref
/// parameters too, and reports one it cannot tell, a copy or a second pool of the type. So are an
/// activation in a game that Game.Run does not run while a pool is filled from Tiled, a pool Game.Run
/// cannot reach, and a pool.Retire of a type with no zero value.
/// </summary>
public sealed class ActorSpawnDiagnosticTests
{
    private const string Spawn = """arena.enemies.SpawnLayer(Stage, "enemies", camera, 0);""";

    public static TheoryData<string, object, string> Objects => new()
    {
        {
            "an unknown kind",
            ActorSpawnProgram.Spawn(7, "Ghost", 40, 20),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 has kind 'Ghost', which is not a case of the pool's union (Walker, Bat)."
        },
        {
            "a property that is not a field",
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("power", 3)),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 sets 'power', which is not a field of Walker."
        },
        {
            "a property of the other case",
            ActorSpawnProgram.Spawn(7, "Bat", 40, 20, ("hp", 3)),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 sets 'hp', which is not a field of Bat."
        },
        {
            "a value past the field's type",
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("hp", 300)),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 property 'hp' is 300; field 'hp' (u8) holds 0 to 255."
        },
        {
            "a negative value for a signed byte",
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("speed", -129)),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 property 'speed' is -129; field 'speed' (i8) holds -128 to 127."
        },
        {
            "a number for a bool",
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("armored", 5)),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 property 'armored' is '5'; field 'armored' is a bool."
        },
        {
            "a word for the remembered mark",
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("remembered", "yes")),
            "Tiled map 'spawns.tmj' layer 'enemies' object 7 has a 'remembered' property that is not a bool; make it a bool property, true on a spawn that stays defeated when its scene is activated again."
        },
    };

    [Fact]
    public void More_spawns_marked_remembered_than_a_program_keeps_stop_the_build()
    {
        // 4 + 61 marks, one bit each of the scenes' memory, past the 64 it keeps.
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RememberedSpawnTests.Source, RememberedSpawnTests.Directory(moreMarked: 61)));

        Assert.Contains("the scenes' maps mark 65 spawns 'remembered', and a program remembers at most 64, one bit each of the RAM its globals share; mark fewer spawns 'remembered' in Tiled.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Objects))]
    public void An_object_that_does_not_fit_the_pool_stops_the_build(string what, object spawn, string message)
    {
        var exception = Assert.ThrowsAny<Exception>(() => Compile(ActorSpawnProgram.ProgramWith(Spawn), spawn));

        Assert.True(exception.Message.Contains(message, StringComparison.Ordinal), $"{what}: {exception.Message}");
    }

    [Fact]
    public void Objects_that_fit_build()
    {
        // The control for the cases above: the same program and object builds when it fits.
        Assert.NotEmpty(Compile(ActorSpawnProgram.ProgramWith(Spawn), ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("hp", 255), ("speed", -128), ("armored", true))).Rom);
    }

    [Fact]
    public void A_case_with_no_spawn_written_or_taken_stops_the_build()
    {
        var source = ActorSpawnProgram.ProgramWith(Spawn, declarations: ActorSpawnProgram.WalkerPlaces(ActorSpawnProgram.Declarations));

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, ActorSpawnProgram.Spawn(7, "Walker", 40, 20)), DiagnosticCodes.PluginSourceError);

        Assert.Contains("Tiled spawns call Walker.Spawn(x, y) last, with the object's world position; declare 'void Spawn(i16 x, i16 y)' in Walker.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_case_that_takes_spawn_bodies_from_two_interfaces_is_reported_by_the_language()
    {
        // The language's own error says which interfaces give the bodies, where a plugin message would ask for a Spawn.
        var declarations = ActorSpawnProgram.Replaced(
            ActorSpawnProgram.InterfaceSpawnDeclarations,
            "struct Walker : ISpawnedActor",
            "interface IPlaced { void Place(i16 px, i16 py); void Spawn(i16 spawnX, i16 spawnY) { Place(spawnX, spawnY); } }\nstruct Walker : ISpawnedActor, IPlaced");
        var source = ActorSpawnProgram.ProgramWith(Spawn, declarations: declarations);

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, ActorSpawnProgram.Spawn(7, "Walker", 40, 20)), DiagnosticCodes.StaticInterfaceViolation);

        Assert.Contains("Type 'Walker' takes bodies for member 'Spawn' from interfaces 'ISpawnedActor' and 'IPlaced'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_map_that_is_not_valid_JSON_is_reported_in_the_map_file_through_the_plugin()
    {
        var directory = ActorSpawnProgram.MapDirectory("{ \"layers\": [");

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorSpawnProgram.ProgramWith(Spawn), directory));

        var diagnostic = exception.Diagnostics[0];
        Assert.Equal(DiagnosticCodes.ResourceFileInvalid, diagnostic.Code);
        Assert.Equal(Path.Combine(directory, ActorSpawnProgram.MapFileName), diagnostic.Location.Document!.Path);
        // With a note at the scene that names the map (#2584).
        Assert.Equal("resource 'Stage' declared here", Assert.Single(diagnostic.Notes).Message);
    }

    [Fact]
    public void A_map_that_does_not_exist_is_reported_as_a_resource_file_through_the_plugin()
    {
        var directory = ActorSpawnProgram.MapDirectory("{}");
        File.Delete(Path.Combine(directory, ActorSpawnProgram.MapFileName));

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorSpawnProgram.ProgramWith(Spawn), directory));

        Assert.Equal(DiagnosticCodes.ResourceFileInvalid, exception.Diagnostics[0].Code);
        Assert.Equal(Path.Combine(directory, ActorSpawnProgram.MapFileName), exception.Diagnostics[0].Location.Document!.Path);
    }

    [Fact]
    public void A_layer_property_named_like_a_former_pool_field_takes_the_actor_types_field()
    {
        // vx was a byte field of every actor of the removed V1 pool; an ActorSlots type declares its
        // own, here a signed one, and the map's -1 fits it.
        Assert.NotEmpty(Compile(ActorSpawnProgram.ProgramWith(Spawn), ActorSpawnProgram.Spawn(7, "Walker", 40, 20, ("vx", -1))).Rom);
    }

    [Fact]
    public void A_game_type_named_like_the_spawn_layer_interface_leaves_the_spawns_to_the_sdk_s()
    {
        // The generated layer types name the SDK's interface from the SDK's namespace, where the game's type is not seen.
        var source = ActorSpawnProgram.ProgramWith(Spawn, "interface IActorSpawnLayer { }");

        Assert.NotEmpty(Compile(source, ActorSpawnProgram.Spawn(7, "Walker", 40, 20)).Rom);
    }

    [Fact]
    public void A_pool_of_a_named_constant_capacity_is_filled()
    {
        // The capacity reaches the document as the constant's name: the spawns are the pool type's only when the
        // specialization binds for that name, or the pool stays empty.
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            ActorSpawnProgram.ProgramWith(
                """
                Crowd crowd;
                crowd.pool.SpawnLayer(Stage, "enemies", camera, 0);
                for (u8 slot in 0..countof(crowd.pool.slots)) { if (crowd.pool.slots[slot].IsActive()) { active += 1; } }
                done = 1;
                """,
                "static class Sizes { const u8 Slots = 2; } struct Crowd { ActorSlots<EnemySlot, Sizes.Slots> pool; } static class Seen { static u8 done; static u8 active; }")
                .Replace("done = 1;", "Seen.done = 1;", StringComparison.Ordinal)
                .Replace("active += 1;", "Seen.active += 1;", StringComparison.Ordinal),
            ActorSpawnProgram.MapDirectory(ActorSpawnProgram.Map(ActorSpawnProgram.Spawn(7, "Walker", 40, 20))));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables.Single(variable => variable.Key.EndsWith("Seen::done", StringComparison.Ordinal)).Value, 1);

        Assert.Equal(1, cpu.Wram(variables.Single(variable => variable.Key.EndsWith("Seen::active", StringComparison.Ordinal)).Value));
    }

    [Fact]
    public void A_trigger_handler_fills_the_pool_of_the_player_it_takes_by_ref()
    {
        // The handler's player is the one Triggers.Update passes, so its pool is the hero's. The spawn objects
        // of the layer the handler reads are no triggers and draw no warning.
        var map = JsonNode.Parse(ActorSpawnProgram.Map(ActorSpawnProgram.Spawn(7, "Walker", 40, 20)))!;
        map["layers"]!.AsArray().Add(new JsonObject
        {
            ["name"] = "triggers",
            ["type"] = "objectgroup",
            ["objects"] = new JsonArray(new JsonObject { ["id"] = 20, ["type"] = "Gate", ["x"] = 0, ["y"] = 0, ["width"] = 32, ["height"] = 16 }),
        });
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            ActorSpawnProgram.ProgramWith(
                """
                Hero hero;
                Triggers.Update(ref hero, hero, interact: true);
                for (u8 slot in 0..countof(hero.enemies.slots)) { if (hero.enemies.slots[slot].IsActive()) { Seen.active += 1; } }
                Seen.done = 1;
                """,
                """
                struct Hero : IHitBox
                {
                    ActorSlots<EnemySlot, 3> enemies;
                    pure i16 HitLeft() => 0;
                    pure i16 HitTop() => 0;
                    pure i16 HitWidth() => 8;
                    pure i16 HitHeight() => 8;
                }
                struct Gate : ITrigger { void OnInteract(ref Hero hero) { hero.enemies.SpawnLayer(Stage, "enemies", 0, 0); } }
                static class Seen { static u8 done; static u8 active; }
                """),
            ActorSpawnProgram.MapDirectory(map.ToJsonString()));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables.Single(variable => variable.Key.EndsWith("Seen::done", StringComparison.Ordinal)).Value, 1);

        Assert.Equal(1, cpu.Wram(variables.Single(variable => variable.Key.EndsWith("Seen::active", StringComparison.Ordinal)).Value));
        Assert.DoesNotContain(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.PluginWarning);
    }

    [Fact]
    public void A_spawn_that_polls_input_under_game_run_is_reported_through_its_route()
    {
        // The walk enters each case's Spawn at the call that fills the pool, as the generated document runs it.
        var source = ActorSpawnProgram.ManagedReactivationSource().Replace("hpAtSpawn = hp;", "hpAtSpawn = hp; Input.Poll();", StringComparison.Ordinal);

        var error = DiagnosticAssert.Throws(
            () => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, ActorSpawnProgram.WorldDirectory()),
            DiagnosticCodes.PluginSourceError, source, "Input.Poll()");

        Assert.Contains("Walker.Spawn -> Input.Poll", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("__rs_", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pool_passed_by_ref_through_a_function_is_accepted()
    {
        Assert.NotEmpty(Compile(
            ActorSpawnProgram.ProgramWith(
                "Fill(ref arena.enemies, camera);",
                """void Fill(ref ActorSlots<EnemySlot, 3> pool, i16 cameraX) { pool.SpawnLayer(Stage, "enemies", cameraX, 0); }"""),
            ActorSpawnProgram.Spawn(7, "Walker", 40, 20)).Rom);
    }

    public static TheoryData<string, string, string, string> PoolsTheSdkCannotTell => new()
    {
        {
            "a pool passed by value",
            "Fill(arena, camera);",
            """void Fill(Arena copy, i16 cameraX) { copy.enemies.SpawnLayer(Stage, "enemies", cameraX, 0); }""",
            "the pool reaches this call through 'copy', a parameter passed by value, so the call would fill a copy of it; pass it by ref."
        },
        {
            "two pools of one type",
            """Arena other; arena.enemies.SpawnLayer(Stage, "enemies", camera, 0); other.enemies.SpawnLayer(Stage, "enemies", camera, 0);""",
            "",
            "this call fills the pool 'other.enemies', but another call fills 'arena.enemies', a pool of the same type ActorSlots<EnemySlot, 3>"
        },
        {
            "an element of an array of pools",
            """Arena arenas[2]; arenas[1].enemies.SpawnLayer(Stage, "enemies", camera, 0);""",
            "",
            "this call fills a pool held in an element of an array; the SDK keeps one spawn state per pool type"
        },
    };

    [Theory]
    [MemberData(nameof(PoolsTheSdkCannotTell))]
    public void A_pool_the_sdk_cannot_tell_is_reported(string what, string statement, string functions, string message)
    {
        var exception = DiagnosticAssert.ThrowsCode(
            () => Compile(ActorSpawnProgram.ProgramWith(statement, functions), ActorSpawnProgram.Spawn(7, "Walker", 40, 20)),
            DiagnosticCodes.PluginSourceError);

        Assert.True(exception.Message.Contains("Portable2D actor spawns: " + message, StringComparison.Ordinal), $"{what}: {exception.Message}");
    }

    [Theory]
    [InlineData("Restart();", "Scene.BeginActivate(Stage);")]
    [InlineData("Restart();", "Scene.Activate(Stage);")]
    public void An_activation_in_a_game_that_game_run_does_not_run_is_reported_when_a_pool_is_filled_from_tiled(string main, string restart)
    {
        // Only Game.Run empties the pools Tiled spawns fill, and arms their spawns again, when a
        // scene activates: in a game's own loop the activation is refused where the author makes it,
        // by either call.
        var source = ActorSpawnProgram.ProgramWith(
            """arena.enemies.SpawnLayer(Stage, "enemies", camera, 0); """ + main,
            ActorSpawnProgram.WorldDeclaration + ActorSpawnProgram.Scout + "void Restart()\n{\n    " + restart + "\n}\n");
        var exception = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source, ActorSpawnProgram.WorldDirectory(ActorSpawnProgram.WorldMap(ActorSpawnProgram.Spawn(7, "Walker", 40, 20)))),
            DiagnosticCodes.PluginSourceError, restart.TrimEnd(';'));

        Assert.Contains("Portable2D actor spawns: a scene activation empties the ActorSlots pools that SpawnLayer and SpawnWindow fill, and arms their spawns again, only in a game that Game.Run runs; run the game with Game.Run(ref game), hold the pools in fields of the game and request the scene with Scene.Activate.", exception.Message, StringComparison.Ordinal);
    }

    // Game.Run empties the pools through the fields of the game it runs: a local of a method is none, and neither is a
    // field beside the game in the value that holds it. The pool's fill, Main's start and the pool the error names.
    [Theory]
    [InlineData("ActorSlots<EnemySlot, 3> local; local.SpawnLayer(Stage, \"enemies\", 0, 0);", "LocalGame game; Game.Run(ref game);", "local")]
    [InlineData("", "Holder holder; holder.spare.SpawnLayer(Stage, \"enemies\", 0, 0); Game.Run(ref holder.game);", "holder.spare")]
    public void A_pool_game_run_cannot_reach_is_reported(string fill, string main, string pool)
    {
        var source = ActorSpawnProgram.ProgramWith("").Replace(
            "void Main() {",
            ActorSpawnProgram.WorldDeclaration + $$"""
            struct LocalGame : IGame
            {
                void Start() { }
                void Update() { {{fill}} Scene.Activate(Stage); }
                void Draw() { }
            }

            struct Holder { LocalGame game; ActorSlots<EnemySlot, 3> spare; }

            void Main() { {{main}}
            """,
            StringComparison.Ordinal);

        var exception = Assert.ThrowsAny<Exception>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, ActorSpawnProgram.WorldDirectory(ActorSpawnProgram.WorldMap(ActorSpawnProgram.Spawn(7, "Walker", 40, 20)))));

        Assert.Contains($"Game.Run cannot reach the ActorSlots pool '{pool}' from the game it runs", exception.Message, StringComparison.Ordinal);
    }

    // Declarations and Main's body that run the game Game.Run cannot empty the pool through, and the error: a union's
    // value has no field of a case, and an element of an array of games holds a pool of an array element.
    public static TheoryData<string, string, string> GamesWhosePoolsGameRunCannotEmpty => new()
    {
        { "struct Rest : IGame { void Start() { } void Update() { } void Draw() { } } union Mode(SpawnGame, Rest) : IGame;", "Mode game; Game.Run(ref game);", "Game.Run runs 'Mode', a union, so it cannot empty the ActorSlots pool 'game.foes'" },
        { "", "SpawnGame games[2]; Game.Run(ref games[1]);", "this call fills a pool held in an element of an array" },
    };

    [Theory]
    [MemberData(nameof(GamesWhosePoolsGameRunCannotEmpty))]
    public void A_pool_of_a_game_game_run_cannot_empty_it_through_is_reported_at_the_spawn_call(string declarations, string main, string message)
    {
        var source = ActorSpawnProgram.ManagedReactivationSource()
            .Replace("void Main()", declarations + "\nvoid Main()", StringComparison.Ordinal)
            .Replace("SpawnGame game;\n    Game.Run(ref game);", main, StringComparison.Ordinal);
        Assert.Contains(main, source);

        var exception = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, ActorSpawnProgram.WorldDirectory()),
            DiagnosticCodes.PluginSourceError, "foes.SpawnWindow(Stage, \"enemies\", 0, 0, 0, 128)");

        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Retire_on_a_pool_and_on_a_game_type_of_one_name_calls_each_its_own()
    {
        // b.shot is a Walker, whose own Retire() takes no argument, beside a pool named shot too.
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RetireProgram(
            "struct A { ActorSlots<Walker, 3> shot; } struct B { Walker shot; }",
            "A a; B b; a.shot.slots[0].on = true; b.shot.on = true; b.shot.Retire(); a.shot.Retire(0); " +
            "if (!a.shot.slots[0].IsActive() && !b.shot.on) { retired = 1; }"));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(1, cpu.Wram(variables["retired"]));
    }

    [Fact]
    public void Retire_clears_a_union_field_of_the_pools_type()
    {
        // The mount holds a Bat, the union's second case; the zero value is its first, a Walker of zero fields.
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RetireProgram(
            "union Flyer(Walker, Bat) : IActor; " +
            "struct Rider : IActor { bool on; Flyer mount; u8 hp; pure bool IsActive() => on; pure i16 X() => 0; pure i16 Y() => 0; void Draw(i16 sx, i16 sy) { } } " +
            "struct A { ActorSlots<Rider, 2> riders; } " +
            "inline pure u8 KindOf(Flyer f) => f switch { Walker w => 1, Bat b => 2 }; " +
            "inline pure i16 XOf(Flyer f) => f switch { Walker w => w.x, Bat b => b.x };",
            "A a; Bat bat; bat.on = true; bat.x = -300; a.riders.slots[0].hp = 5; " +
            "a.riders.slots[1].on = true; a.riders.slots[1].hp = 7; a.riders.slots[1].mount = bat; " +
            "u8 before = KindOf(a.riders.slots[1].mount); a.riders.Retire(1); " +
            "if (before == 2 && KindOf(a.riders.slots[1].mount) == 1 && XOf(a.riders.slots[1].mount) == 0 " +
            "&& !a.riders.slots[1].on && a.riders.slots[1].hp == 0 && a.riders.slots[0].hp == 5) { retired = 1; }"));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(1, cpu.Wram(variables["retired"]));
    }

    [Fact]
    public void Retire_through_a_generic_function_clears_the_slot_to_its_type_s_zero_value()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RetireProgram(
            "inline void Free<T, const N>(ref ActorSlots<T, N> pool, u8 s) where T : IActor { pool.Retire(s); } struct A { ActorSlots<Walker, 3> enemies; }",
            "A a; a.enemies.slots[1].on = true; a.enemies.slots[1].x = 9; Free(ref a.enemies, 1); " +
            "if (!a.enemies.slots[1].on && a.enemies.slots[1].x == 0) { retired = 1; }"));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(1, cpu.Wram(variables["retired"]));
    }

    [Fact]
    public void Retiring_a_slot_with_an_array_field_reports_the_field_in_the_actor()
    {
        var source = RetireProgram(
            "struct Trail : IActor { bool on; u8 marks[2]; pure bool IsActive() => on; pure i16 X() => 0; pure i16 Y() => 0; void Draw(i16 sx, i16 sy) { } } struct A { ActorSlots<Trail, 2> trails; }",
            "A a; a.trails.Retire(0);");

        DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source), "RS1152", "marks");
    }

    public static TheoryData<string, string, string, string> RetireErrors => new()
    {
        {
            "a field of a type with no zero value",
            "struct Pointer : IActor { bool on; ptr<u8> at; pure bool IsActive() => on; pure i16 X() => 0; pure i16 Y() => 0; void Draw(i16 sx, i16 sy) { } } struct A { ActorSlots<Pointer, 2> pointers; }",
            "A a; a.pointers.Retire(0);",
            "Field 'at' of 'Pointer' has type 'ptr<u8>', which cannot be cleared to zero"
        },
    };

    [Theory]
    [MemberData(nameof(RetireErrors))]
    public void A_retire_the_sdk_cannot_write_is_reported(string what, string declarations, string main, string message)
    {
        var exception = Assert.ThrowsAny<Exception>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RetireProgram(declarations, main)));

        Assert.True(exception.Message.Contains(message, StringComparison.Ordinal), $"{what}: {exception.Message}");
        Assert.False(exception.Message.Contains("__rs_zero", StringComparison.Ordinal), $"{what} names the compiler's internal zero form: {exception.Message}");
    }

    private static string RetireProgram(string declarations, string main) => $$"""
        import RetroSharp.Portable2D;
        struct Walker : IActor
        {
            bool on; i16 x;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => 0;
            void Draw(i16 sx, i16 sy) { }
            void Retire() { on = false; }
        }
        struct Bat : IActor
        {
            bool on; i16 x;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => 0;
            void Draw(i16 sx, i16 sy) { }
        }
        struct Queue { u8 n; void Retire(u8 s) { n = s; } }
        {{declarations}}
        void Main() {
            u8 done = 0;
            u8 retired = 0;
            {{main}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private static GameBoyRomBuildResult Compile(string source, object spawn) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, ActorSpawnProgram.MapDirectory(ActorSpawnProgram.Map(spawn)));
}
