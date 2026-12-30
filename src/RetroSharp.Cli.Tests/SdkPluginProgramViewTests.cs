namespace RetroSharp.Cli.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// The view a plugin analyzer reads of the program as its author wrote it (#2623): the bind's symbols, calls, constants,
/// stores and flow, in a physical project whose files are in namespaces, with the Portable2D SDK.
/// </summary>
public sealed class SdkPluginProgramViewTests : IDisposable
{
    private const string Screen = """
        import RetroSharp.Portable2D;
        static class Screen
        {
            static void Play(Effect effect, u8 frames) { }
        }
        """;

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-program-view-");

    public void Dispose() => workspace.Delete(recursive: true);

    // The author's own Screen.Play, in their namespace Game.Ui, is not the SDK's: an analyzer that reports at each call to
    // the SDK's reports at that call alone, where it is written. From Game, a bare Screen is the SDK's: Game.Ui is a
    // namespace inside Game, which a bare name does not see without a using.
    [Fact]
    public void An_analyzer_tells_the_sdks_call_from_the_authors_own_by_symbol_and_reports_at_it()
    {
        const string main = """
            import RetroSharp.Portable2D;
            struct Play : IGame
            {
                void Start() { }
                void Update() { Ui.Screen.Play(Effect.Flash, 8); Screen.Play(Effect.Flash, 8); }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;
        Action<SdkPluginProgramAnalysis> policy = program =>
        {
            var play = Assert.Single(program.View.Find("RetroSharp.Portable2D.Screen.Play"));
            foreach (var call in Calls(program.View).Where(call => call.Target == play))
            {
                program.Report(call.Span, "the SDK's Screen.Play");
            }
        };

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(policy, ("main.rcs", main), ("ui/screen.rcs", Screen)));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal((DiagnosticCodes.PluginSourceError, "the SDK's Screen.Play"), (diagnostic.Code, diagnostic.Message));
        Assert.Equal(Path.Combine(workspace.FullName, "main.rcs"), diagnostic.Location.Document!.Path);
        Assert.Equal(new TextPosition(4, 53), diagnostic.Location.Document.PositionOf(diagnostic.Location.Start));
    }

    // The author's declaration has the name and namespace its author wrote and no package; the SDK's has its own.
    [Fact]
    public void A_declaration_has_its_authored_name_namespace_and_package()
    {
        var view = Capture(("main.rcs", ManualMain("Ui.Screen.Play(Effect.Flash, 8);")), ("ui/screen.rcs", Screen));

        var own = Assert.Single(view.Find("Game.Ui.Screen.Play"));
        var sdk = Assert.Single(view.Find("RetroSharp.Portable2D.Screen.Play"));
        Assert.Equal(SdkPluginTypeKind.StaticClass, own.Container!.TypeKind);
        Assert.Equal(SdkPluginTypeKind.StaticClass, sdk.Container!.TypeKind);
        Assert.Equal(("Play", "Game.Ui", "Screen", null), (own.Name, own.Namespace, own.Container!.Name, own.Package));
        Assert.Equal(("RetroSharp.Portable2D", "RetroSharp.Portable2D"), (sdk.Namespace, sdk.Package));
        var call = Assert.Single(Calls(view), call => call.Target == own);
        var effect = call.Arguments[0];
        Assert.Equal((2, SdkPluginSymbolKind.EnumMember, "Flash"), (effect.Constant, effect.Symbol!.Kind, effect.Symbol.Name));
        Assert.Equal(8, call.Arguments[1].Constant);
    }

    // A type is one symbol, whether a declaration, a type or a call names it; a call through a value passes it first; a
    // conformance names the interface's.
    [Fact]
    public void A_class_is_one_symbol_and_conformances_name_their_interface()
    {
        const string main = """
            import RetroSharp.Portable2D;
            struct Hero { u8 hp; static void Heal(ref Hero hero) { hero.hp = 3; } void Hurt() { hp -= 1; } }
            struct Play : IGame
            {
                Hero hero;
                void Start() { Hero.Heal(ref hero); hero.Hurt(); }
                void Update() { }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var view = Capture(("main.rcs", main));

        var hero = Assert.Single(view.Find("Game.Hero"));
        var play = Assert.Single(view.Find("Game.Play"));
        var heal = Assert.Single(Calls(view), call => call.Target?.Name == "Heal");
        Assert.Same(hero, heal.Target!.Container);
        var hurt = Assert.Single(Calls(view), call => call.Target?.Name == "Hurt");
        Assert.Equal(["this.hero", "this.hero"], new[] { heal.Arguments[0], Assert.Single(hurt.Arguments) }.Select(argument => Text(argument.Path!)));
        Assert.Same(hero, play.Members.Single(member => member.Name == "hero").Type!.Symbol);
        Assert.Equal(SdkPluginTypeKind.Struct, hero.TypeKind);
        Assert.Equal("RetroSharp.Portable2D.IGame", Assert.Single(play.Conformances).QualifiedName);
    }

    // A member says whether it is static, one per program, and a field or a variable whether it is an array.
    [Fact]
    public void A_member_is_static_or_an_array_as_declared()
    {
        const string main = """
            struct Hero { u8 hp; u8 marks[2]; static u8 count; static u8 seen[3]; static void Heal() { } void Hurt() { hp -= 1; } }
            struct Box { u8 cells[4]; u8 lid; }
            void Main() { Hero hero; Box box; u8 row[2]; row[0] = box.lid; Hero.Heal(); hero.Hurt(); }
            """;

        var view = Capture(("main.rcs", main));

        var members = Assert.Single(view.Find("Game.Hero")).Members.Concat(Assert.Single(view.Find("Game.Box")).Members)
            .Where(member => member.Kind is SdkPluginSymbolKind.Field or SdkPluginSymbolKind.Function);
        Assert.Equal(
            ["hp: -", "marks: array", "count: static", "seen: static array", "Hurt: -", "Heal: static", "cells: array", "lid: -"],
            members.Select(member => $"{member.Name}: {string.Join(" ", new[] { member.IsStatic ? "static" : "", member.IsArray ? "array" : "" }.Where(word => word.Length > 0).DefaultIfEmpty("-"))}"));
        var entry = Assert.Single(view.Find("Game.Main"));
        Assert.True(Assert.Single(Flatten(entry.Body!), flow => flow.Write is not null).Write!.Root is { Name: "row", IsArray: true });
    }

    // Every store is a write of the place it stores in: a field of the receiver, a static field, a field of an element of
    // an array field, an element of one, and the target a ref local names, through another ref local too.
    [Fact]
    public void A_write_is_the_place_it_stores_in()
    {
        const string main = """
            import RetroSharp.Portable2D;
            static class Lives { static u8 left = 3; }
            struct Bolt { u8 hp; }
            struct Bolts { Bolt slots[4]; }
            struct Play : IGame
            {
                Bolts bolts;
                u8 frame;
                u8 marks[4];
                void Start() { }
                void Update()
                {
                    frame += 1;
                    Lives.left -= 1;
                    bolts.slots[frame].hp = 0;
                    ref Bolt shot = ref bolts.slots[1];
                    shot.hp++;
                    marks[frame] = 1;
                    ref Bolt again = ref shot;
                    again.hp = 2;
                }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var view = Capture(("main.rcs", main));

        var update = Assert.Single(view.Find("Game.Play.Update"));
        var writes = Flatten(update.Body!).Where(flow => flow.Kind == SdkPluginFlowKind.Write).Select(flow => flow.Write!).ToList();
        Assert.Equal(
            [
                "this.frame",
                "Lives.left",
                "this.bolts.slots[]",
                "this.bolts.slots[]",
                "this.marks[]",
                "this.bolts.slots[]",
            ],
            writes.Select(Text));
        Assert.True(writes[0].Root.IsReceiver);
        Assert.Same(Assert.Single(view.Find("Game.Lives.left")), writes[1].Root);
    }

    // A return whose value is a place says which: a field of the receiver, through a field of a struct too, a static
    // field, or a field of an element; one that computes its value, a call's result included, says none.
    [Fact]
    public void A_return_reads_the_place_whose_value_it_returns()
    {
        const string main = """
            static class Lives { static u8 left = 3; }
            struct Body { i16 x; i16 y; }
            struct Bat
            {
                Body body;
                bool live;
                u8 marks[4];
                pure i16 X() => body.x;
                pure bool IsActive() { return live; }
                pure u8 Left() => Lives.left;
                pure u8 Mark(u8 at) => marks[at];
                pure i16 Half() => body.x >> 1;
                pure i16 Again() => X();
                void Step() { return; }
            }
            void Main() { Bat bat; bat.Step(); u8 n = bat.Left() + bat.Mark(0); i16 at = bat.X() + bat.Half() + bat.Again(); if (bat.IsActive()) { n = 0; } }
            """;

        var view = Capture(("main.rcs", main));

        string Returned(string method)
        {
            var read = Assert.Single(Flatten(Assert.Single(view.Find("Game.Bat." + method)).Body!), flow => flow.Kind == SdkPluginFlowKind.Return).Read;
            return read is null ? "-" : Text(read);
        }

        Assert.Equal(
            ["this.body.x", "this.live", "Lives.left", "this.marks[]", "-", "-", "-"],
            new[] { "X", "IsActive", "Left", "Mark", "Half", "Again", "Step" }.Select(Returned));
    }

    // The flow of a body: its branches, loops and guards in the order it runs them, with the conditions it knows.
    [Fact]
    public void A_body_is_its_flow_in_evaluation_order()
    {
        var view = Capture(("main.rcs", ManualMain("""
            if (!Scene.IsActivating() && true) { Tick(); } else { return; }
            while (false) { break; }
            u8 n = 0;
            u8 pick = n == 0 || n == 3 ? 1 : 2;
            do { n += 1; } while (n < 3);
            for (u8 i = 0; i < 2; i++) { continue; }
            for (u8 j in 0..2) { Tick(); }
            switch (n) { case 1 { Tick(); } default { } }
            u8 k = true ? 1 : Count();
            u8 m = false ? Count() : 1;
            for (u8 z = 0; false; z++) { Skip(); }
            """) + "\nu8 Count() => 2;\nvoid Skip() { }\n"));

        var main = Assert.Single(view.Find("Game.Main"));
        var shape = Shape(main.Body!);

        Assert.Contains(
            "Sequence(Branch(Sequence(And(Sequence(Not(Sequence(Call:IsActivating))),Sequence(Constant:True))),Sequence(Call:Tick),Sequence(Return)),Loop(Sequence(Constant:False),Sequence(Break),Sequence())",
            shape);
        Assert.Contains(
            "Branch(Sequence(Or(Sequence(),Sequence())),Sequence(),Sequence()),DoLoop(Sequence(),Sequence(Write(Sequence(),Sequence())),Sequence()),Loop(Sequence(),Sequence(Continue),Sequence(Write(Sequence()))),Loop(Sequence(),Sequence(Call:Tick),Sequence()),Choice(Sequence(Call:Tick),Sequence())",
            shape);
        // The body of a loop whose condition is false never runs, nor the arm of a conditional its constant does not take;
        // a condition the bind does not know decides nothing.
        var flows = Flatten(main.Body!).ToList();
        Assert.False(Assert.Single(flows, flow => flow.Kind == SdkPluginFlowKind.Break).IsReachable);
        Assert.Equal(["Count", "Count", "Skip"], flows.Where(flow => flow is { Kind: SdkPluginFlowKind.Call, IsReachable: false }).Select(flow => flow.Call!.Target!.Name));
        Assert.Equal("z", Assert.Single(flows, flow => flow is { Kind: SdkPluginFlowKind.Write, IsReachable: false }).Write!.Root.Name);
        Assert.All(flows.Where(flow => flow.Kind is SdkPluginFlowKind.Return or SdkPluginFlowKind.Continue), flow => Assert.True(flow.IsReachable));
    }

    // The target's constants are constants of the view, on the build's target: a branch one decides keeps both arms, and
    // only the arm it takes is reachable; an argument over one, directly or through the author's constant, is folded.
    [Theory]
    [InlineData("gb", 70, 80, 29, 53, 12)]
    [InlineData("nes", 112, 128, 48, 88, 40)]
    public void A_target_constant_decides_a_branch_and_folds_an_argument_on_the_builds_target(string target, int x, int y, int width, int height, int lead)
    {
        var view = Capture(target, ("main.rcs", ManualMain("""
            if (Viewport.Height == 240) { Rig.Window(Viewport.Width / 2 - 16, 128, 48, 88); } else { Rig.Window(70, 80, 29, 53); }
            Rig.Lead(Margin);
            """) + """

            static class Rig { static void Window(i16 x, i16 y, i16 w, i16 h) { } static void Lead(i16 v) { } }
            const i16 Margin = Viewport.Height == 144 ? 12 : 40;
            """));

        var window = Assert.Single(view.Find("Game.Rig.Window"));
        var calls = Flatten(Assert.Single(view.Find("Game.Main")).Body!).Where(flow => flow.Kind == SdkPluginFlowKind.Call).ToList();
        Assert.Equal(2, calls.Count(flow => flow.Call!.Target == window));
        var reachable = Assert.Single(calls, flow => flow.Call!.Target == window && flow.IsReachable);
        Assert.Equal<object?>([x, y, width, height], reachable.Call!.Arguments.Select(argument => argument.Constant));
        var margin = Assert.Single(calls, flow => flow.Call!.Target?.Name == "Lead");
        Assert.Equal<object?>([lead, lead], [Assert.Single(margin.Call!.Arguments).Constant, Assert.Single(view.Find("Game.Margin")).Value]);
    }

    // What a resource's declaration passes its factory: a value, a constant or another resource.
    [Fact]
    public void A_resource_has_the_arguments_its_declaration_passes_its_factory()
    {
        var hero = TestRepository.File("samples/named-animations/assets/sprites/pip.aseprite").Replace('\\', '/');
        var view = Capture(("main.rcs", ManualMain("Sprite.Draw(Hero, 8, 8, Animation.Frame(Walk, 0));") + $$"""

            SpriteAsset Hero = Sprite.Asset("{{hero}}");
            const string Step = "walk";
            AnimationClip Walk = Animation.Clip(Hero, tag: Step);
            """));

        var walk = Assert.Single(view.Declarations, declaration => declaration is { Kind: SdkPluginSymbolKind.Global, Name: "Walk" });
        Assert.Equal(
            new (object?, string?)[] { (null, "Hero"), ("walk", "Step") },
            walk.Arguments.Select(argument => (argument.Constant, argument.Symbol?.Name)));
        Assert.Empty(Assert.Single(view.Find("Game.Step")).Arguments);
    }

    // A function declared for each target has the body of the build's target, and one declared for none of the build's is
    // not in the view: this build is the Game Boy's.
    [Fact]
    public void A_target_variant_has_the_body_of_the_builds_target()
    {
        var view = Capture(("main.rcs", ManualMain("Pick();") + """

            [target("gb")] void Pick() { Tick(); }
            [target("nes")] void Pick() { Tock(); }
            [target("sms")] void Pick() { Tock(); }
            [target("gg")] void Pick() { Tock(); }
            void Tock() { }
            [target("nes")] void OnlyNes() { Tock(); }
            """));

        var pick = Assert.Single(view.Find("Game.Pick"));
        Assert.Equal("Tick", Assert.Single(Flatten(pick.Body!), flow => flow.Kind == SdkPluginFlowKind.Call).Call!.Target!.Name);
        Assert.Empty(view.Find("Game.OnlyNes"));
    }

    // A call's arguments are its target's parameters in order, whichever form passes them: a receiver written before
    // the call or passed first, a type parameter's value, the receiver a bare call of a method passes; an argument that
    // names a declaration, a resource included, has its symbol. (A struct's receiver function called through a value is
    // #2942's.)
    [Fact]
    public void A_call_passes_its_targets_parameters_in_order_whichever_form_passes_them()
    {
        const string main = """
            import RetroSharp.Portable2D;
            SceneAsset Room = Scene.Load("actors.tmj");
            interface IActor { void Step(); }
            struct Hero : IActor { u8 hp; void Hurt() { hp -= 1; } void Step() { Hurt(); Heal(2); } }
            void Heal(this Hero hero, u8 by) { hero.hp += by; }
            struct Bat { u8 hp; }
            struct Ghost { u8 hp; }
            union Mode(Bat, Ghost);
            void Rest(this Bat b) { b.hp = 1; }
            void Rest(this Ghost g) { g.hp = 2; }
            void Move<T>(ref T actor) where T : IActor { actor.Step(); }
            static class World { const u8 Cap = 5; static Bat bats[2]; static Hero hero; static Hero heroes[2]; }
            const u8 Limit = 4;
            u8 Twice(u8 v) => v * 2;
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Room);
                while (true)
                {
                    World.heroes[1].Step();
                    Rest(World.bats[0]);
                    Move(ref World.hero);
                    World.hero.Step();
                    let n = Twice(Limit);
                    let m = Twice(World.Cap);
                    Video.WaitVBlank();
                }
            }
            """;

        File.WriteAllText(
            Path.Combine(workspace.FullName, "actors.tmj"),
            File.ReadAllText(TestRepository.File("samples/actor-framework/assets/maps/actors.tmj"))
                .Replace("../tilesets/ground.png", "ground.png", StringComparison.Ordinal));
        File.Copy(TestRepository.File("samples/actor-framework/assets/tilesets/ground.png"), Path.Combine(workspace.FullName, "ground.png"));
        File.Copy(TestRepository.File("samples/actor-framework/assets/sprites/actor.aseprite"), Path.Combine(workspace.FullName, "actor.aseprite"));

        var view = Capture(("main.rcs", main));

        var calls = Calls(view).ToList();
        var room = Assert.Single(view.Declarations, declaration => declaration is { Kind: SdkPluginSymbolKind.Global, Name: "Room" });
        Assert.Same(room, Assert.Single(calls, call => call.Target?.QualifiedName == "RetroSharp.Portable2D.Scene.BeginActivate").Arguments[0].Symbol);
        var rest = view.Find("Game.Rest").Single(function => function.Parameters[0].Type!.Name == "Bat");
        Assert.Equal("World.bats[]", Text(Assert.Single(calls, call => call.Target == rest).Arguments[0].Path!));
        var move = Assert.Single(view.Find("Game.Move"));
        var through = Assert.Single(calls, call => call.Target?.Container?.QualifiedName == "Game.IActor");
        Assert.Same(move.Parameters[0], through.Arguments[0].Path!.Root);
        Assert.Equal((true, true), (rest.Parameters[0].IsReceiver, move.Parameters[0].IsRef));
        Assert.Equal(["World.hero", "World.heroes[]", "this"], calls.Where(call => call.Target?.Name is "Hurt" or "Step" && call.Target.Container?.Name == "Hero")
            .Select(call => Text(call.Arguments[0].Path!)).Order(StringComparer.Ordinal));
        var heal = Assert.Single(calls, call => call.Target == Assert.Single(view.Find("Game.Heal")));
        Assert.Equal<object?>(["this", 2], [Text(heal.Arguments[0].Path!), heal.Arguments[1].Constant]);
        var twice = Assert.Single(view.Find("Game.Twice"));
        Assert.Equal(
            new (object?, string?)[] { (4, "Limit"), (5, "Cap") },
            calls.Where(call => call.Target == twice).Select(call => ((object?)call.Arguments[0].Constant, Assert.Single(call.Arguments).Symbol?.Name)));
        Assert.All(calls.Where(call => call.Target == twice), call => Assert.Same(twice.Parameters[0], call.Arguments[0].Parameter));
        var wait = Assert.Single(view.Find("RetroSharp.Portable2D.Video.WaitVBlank"));
        Assert.Contains(Flatten(wait.Body!), flow => flow.Call?.Target?.IntrinsicId == "vblank_wait");
        Assert.Equal<object?>([4, 5], [Assert.Single(view.Find("Game.Limit")).Value, Assert.Single(view.Find("Game.World.Cap")).Value]);
        Assert.Equal(["Step"], Assert.Single(view.Find("Game.IActor")).Members.Select(member => member.Name));
        Assert.Equal(["Bat", "Ghost"], Assert.Single(view.Find("Game.Mode")).Members.Select(member => member.Name));
    }

    // A generic call has its type arguments, and Main reaches a run of a generic function for each type arguments a call
    // gives it, whose calls run what the lookup finds on them: a struct's method, a struct's receiver function, each case's
    // function for a union, and a call through a field of the value, with its arguments, paths and type arguments as the
    // language binds them there. A call the bind names directly keeps its target; a run with no type arguments has the
    // calls as written, and a type argument the view did not hand out breaks the contract. (A flat project: a struct conforming through a receiver function is #2942's in a
    // physical one.)
    [Fact]
    public void A_call_in_a_generic_function_runs_what_its_callers_type_arguments_give()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface IMover { void Step(); }
            struct Vec { u8 x; }
            void Move(this Vec v, u8 dx) { }
            void Take<U>(U v) { }
            struct Bat : IMover { u8 hp; Vec pos; void Step() { hp = 1; } }
            void Nudge<T>(ref T a) where T : IMover { a.pos.Move(3); Take(a.pos); }
            struct Ghost : IMover { u8 hp; }
            struct Imp : IMover { u8 hp; }
            void Step(this Ghost g) { }
            void Step(this Imp i) { }
            union Pair(Ghost, Imp) : IMover;
            void Use(IMover a) { }
            void Hold<T>(ref T a) where T : IMover { }
            void Tick<T>(ref T a) where T : IMover { a.Step(); Use(a); Hold(ref a); }
            struct Box<T, const N> where T : IMover { T items[N]; }
            static class World { static Box<Bat, 2> box; }
            void Main()
            {
                Video.Init();
                Bat bat;
                Ghost ghost;
                Pair pair;
                while (true)
                {
                    Tick(ref bat);
                    Tick(ref ghost);
                    Tick(ref pair);
                    Nudge(ref bat);
                    Video.WaitVBlank();
                }
            }
            """;

        var view = Capture(physical: false, ("main.rcs", main));

        var calls = Calls(view).ToList();
        var tick = Assert.Single(view.Find("Tick"));
        var arguments = calls.Where(call => call.Target == tick).Select(call => Assert.Single(call.TypeArguments!)).ToList();
        Assert.Equal(["Bat", "Ghost", "Pair"], arguments.Select(argument => argument.Name));
        Assert.Equal(new[] { "Bat", "Ghost", "Pair" }.Select(name => view.Declarations.Single(declaration => declaration.Name == name)), arguments.Select(argument => argument.Symbol));
        Assert.Equal(["T"], tick.TypeParameters.Select(parameter => parameter.Name));
        var runs = Reached(view);
        var ticks = runs.Where(run => run.Function == tick).ToList();
        Assert.Equal(arguments.Select(argument => argument.Symbol), ticks.Select(run => Assert.Single(run.TypeArguments).Symbol));
        var (bat, ghost) = (RunCalls(ticks[0]), RunCalls(ticks[1]));
        Assert.Same(Assert.Single(calls, call => call.Target?.Container?.Name == "IMover").Target, RunCalls(view.Run(tick, []))[0].Target);
        var receiverFunction = (string type) => view.Find("Step").Single(function => function.Parameters[0].Type!.Name == type);
        Assert.Same(Assert.Single(view.Find("Bat.Step")), bat[0].Target);
        Assert.Same(receiverFunction("Ghost"), ghost[0].Target);
        Assert.Equal(receiverFunction("Ghost").Parameters, ghost[0].Arguments.Select(argument => argument.Parameter));
        Assert.Equal([receiverFunction("Ghost"), receiverFunction("Imp")], ticks[2].Calls[0].Runs.Select(run => run.Function));
        var use = Assert.Single(view.Find("Use"));
        Assert.Same(use, bat[1].Target);
        var holdFunction = Assert.Single(view.Find("Hold"));
        var hold = Assert.Single(calls, call => call.Target == holdFunction);
        Assert.Same(tick.TypeParameters[0], Assert.Single(hold.TypeArguments!).Symbol);
        Assert.Same(arguments[1].Symbol, Assert.Single(ghost[2].TypeArguments!).Symbol);
        Assert.Throws<SdkPluginContractException>(() => view.Run(holdFunction, [arguments[1] with { }]));
        var nudge = Assert.Single(view.Find("Nudge"));
        var inNudge = Flatten(nudge.Body!).Where(flow => flow.Kind == SdkPluginFlowKind.Call).Select(flow => flow.Call!).ToList();
        Assert.Equal(2, inNudge.Count);
        var (moving, taking) = (inNudge[0], inNudge[1]);
        var move = Assert.Single(view.Find("Move"));
        var nudged = RunCalls(Assert.Single(runs, run => run.Function == nudge));
        var moved = nudged[0];
        Assert.Null(moving.Target);
        Assert.Same(move, moved.Target);
        Assert.Equal([move], moved.Runs);
        Assert.Equal(move.Parameters, moved.Arguments.Select(argument => argument.Parameter));
        Assert.Equal((nudge.Parameters[0], "pos"), (moved.Arguments[0].Path!.Root, Assert.Single(moved.Arguments[0].Path!.Fields).Name));
        Assert.Null(taking.TypeArguments);
        Assert.Equal([Assert.Single(view.Find("Vec"))], nudged[1].TypeArguments!.Select(argument => argument.Symbol));
        Assert.Equal(["Bat", "2"], Assert.Single(view.Find("World.box")).Type!.Arguments.Select(argument => argument.Name));
        Assert.Equal("global::Box<global::Bat, 2>", Assert.Single(view.Find("World.box")).Type!.GlobalName);
        var draw = Assert.Single(view.Find("RetroSharp.Portable2D.ActorSlots.Draw"));
        Assert.Equal(["T", "N"], draw.TypeParameters.Select(parameter => parameter.Name));
        Assert.Equal(draw.TypeParameters, draw.Parameters[0].Type!.Arguments.Select(argument => argument.Symbol));
        Assert.Equal("global::RetroSharp.Portable2D.ActorSlots<T, N>", draw.Parameters[0].Type!.GlobalName);
    }

    // A parameter of an interface type is an implicit type parameter of its function, after its declared ones, as the
    // language specializes the function for the type of each argument: a call gives that type, a forwarded interface
    // parameter the caller's own, also as the receiver of an interface's body, and a call through the parameter's value
    // runs, in the run each call enters, the method of the type its own argument gives, two parameters of one interface
    // each their own; under a forwarded parameter's own type parameter, which stands for a value of its interface, it
    // runs the interface's method.
    [Fact]
    public void An_interface_parameter_is_an_implicit_type_parameter_each_call_gives_its_argument_type()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface ITick { u8 Tick(); }
            struct Quiet : ITick { u8 hp; u8 Tick() { return hp; } }
            struct Loud : ITick { u8 hp; u8 Tick() { return hp + 1; } }
            inline void Both(ITick a, ITick b) { a.Tick(); b.Tick(); }
            inline void Forward(ITick item) { Both(item, item); }
            inline void ByRef(ref ITick value) { Forward(value); }
            inline void Relay(ref ITick a, ref ITick b) { ByRef(ref a); ByRef(value: ref a); ByRef(value: ref b); }
            inline void Once(ITick a) { }
            interface IPair { u8 One(); u8 Twice() { return One() + One(); } }
            struct Calm : IPair { u8 One() { return 1; } }
            inline void Run(IPair a) { a.Twice(); }
            void Main()
            {
                Video.Init();
                Quiet quiet;
                Loud loud;
                Calm calm;
                while (true)
                {
                    Both(quiet, loud);
                    Forward(loud);
                    Once(loud);
                    Run(calm);
                    Video.WaitVBlank();
                }
            }
            """;

        var view = Capture(physical: false, ("main.rcs", main));

        var calls = Calls(view).ToList();
        var (quiet, loud) = (Assert.Single(view.Find("Quiet")), Assert.Single(view.Find("Loud")));
        var (both, forward) = (Assert.Single(view.Find("Both")), Assert.Single(view.Find("Forward")));
        Assert.Equal(
            [(SdkPluginSymbolKind.TypeParameter, "a"), (SdkPluginSymbolKind.TypeParameter, "b")],
            both.TypeParameters.Select(parameter => (parameter.Kind, parameter.Name)));
        var direct = Assert.Single(calls, call => call.Target == both && call.TypeArguments![0].Symbol == quiet);
        Assert.Equal([quiet, loud], direct.TypeArguments!.Select(argument => argument.Symbol));
        Assert.Equal([loud], Assert.Single(calls, call => call.Target == Assert.Single(view.Find("Once"))).TypeArguments!.Select(argument => argument.Symbol));
        var run = Assert.Single(view.Find("Run"));
        Assert.Equal(run.TypeParameters, Assert.Single(calls, call => call.Target == Assert.Single(view.Find("IPair.Twice"))).TypeArguments!.Select(argument => argument.Symbol));
        var forwarded = Assert.Single(calls, call => call.Target == both && call.TypeArguments![0].Symbol == forward.TypeParameters[0]);
        var runs = Reached(view);
        var underForward = Assert.Single(RunCalls(Assert.Single(runs, run => run.Function == forward)));
        Assert.Equal([both], underForward.Runs);
        Assert.Equal([loud, loud], underForward.TypeArguments!.Select(argument => argument.Symbol));
        var boths = runs.Where(run => run.Function == both).ToList();
        Assert.Equal([[quiet, loud], [loud, loud]], boths.Select(run => run.TypeArguments.Select(argument => argument.Symbol!).ToArray()));
        var (quietTick, loudTick) = (Assert.Single(view.Find("Quiet.Tick")), Assert.Single(view.Find("Loud.Tick")));
        Assert.Equal([quietTick, loudTick], RunCalls(boths[0]).Select(call => call.Target));
        Assert.Equal([loudTick, loudTick], RunCalls(boths[1]).Select(call => call.Target));
        var ticks = calls.Where(call => call.Target?.Container?.Name == "ITick").ToList();
        Assert.Equal(ticks.Select(call => call.Target), RunCalls(view.Run(both, forwarded.TypeArguments!)).Select(call => call.Target));

        var relay = view.Run(Assert.Single(view.Find("Relay")), []);
        var byRef = RunCalls(relay);
        var relayed = byRef.Select(call => Assert.Single(call.TypeArguments!)).ToArray();
        Assert.Same(relayed[0], relayed[1]);
        Assert.NotSame(relayed[0], relayed[2]);
        Assert.NotSame(relayed[0], forward.Parameters[0].Type);
        Assert.All(byRef, call => Assert.Same(forward.Parameters[0].Type, Assert.Single(call.Arguments).Type));
        var named = Assert.Single(byRef[1].Arguments);
        Assert.Equal("value: ref a", main.Substring(named.Span.Start, named.Span.Length));
        Assert.Same(relay.Function.Parameters[0], named.Path!.Root);
        foreach (var argument in relayed)
        {
            var entered = view.Run(forward, [argument]);
            Assert.Same(argument, Assert.Single(entered.TypeArguments));
            Assert.All(Assert.Single(RunCalls(entered)).TypeArguments!, given => Assert.Same(argument, given));
        }
    }

    // From Main, a call through an interface-typed parameter runs what its argument's type runs, and only that: a struct's
    // receiver function, which plays a screen effect, and the type passed's method, not another type's (#2957).
    [Fact]
    public void Main_reaches_what_an_interface_parameter_runs_for_the_type_passed_and_nothing_else()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface ICue { void Cue(); }
            struct Fader : ICue { u8 unused; }
            void Cue(this Fader fader) { Screen.Play(Effect.FadeOut, 16); }
            struct Loud : ICue { u8 n; void Cue() { Screen.Play(Effect.Flash, 8); } }
            struct Quiet : ICue { u8 n; void Cue() { } }
            inline void Ring(ICue cue) { cue.Cue(); }
            struct Play : IGame
            {
                Fader fader;
                Quiet quiet;
                void Start() { }
                void Update() { Ring(fader); Ring(quiet); }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var view = Capture(physical: false, ("main.rcs", main));

        var reached = Reached(view).Select(run => run.Function).ToHashSet();
        Assert.Contains(view.Find("Cue").Single(function => function.Parameters[0].Type!.Name == "Fader"), reached);
        Assert.Contains(Assert.Single(view.Find("RetroSharp.Portable2D.Screen.Play")), reached);
        Assert.Contains(Assert.Single(view.Find("Quiet.Cue")), reached);
        Assert.DoesNotContain(Assert.Single(view.Find("Loud.Cue")), reached);
    }

    // A run is one specialization, as the language compiles it: constant type arguments are one run by their value
    // however written; two instances of one generic struct as a union's cases are two runs, each running what its type
    // argument does; a constant type parameter decides a branch of its run; and a helper that calls itself over larger
    // type arguments, which the language refuses, ends the walk.
    [Fact]
    public void A_run_is_one_specialization_with_its_body_as_the_language_compiles_it()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface ICue { void Cue(); }
            interface IStep { void Step(); }
            void Fade() { }
            void Hush() { }
            struct Fader : ICue { u8 n; }
            struct Calm : ICue { u8 n; }
            void Cue(this Fader fader) { Fade(); }
            void Cue(this Calm calm) { Hush(); }
            struct Box<T> : IStep where T : ICue { T item; void Step() { item.Cue(); } }
            union Pair(Box<Fader>, Box<Calm>) : IStep;
            struct Slots<T, const N> { T items[N]; }
            const u8 Two = 2;
            type PairOfFaders = Slots<Fader, Two>;
            void Count<T, const N>(ref Slots<T, N> slots) { if (N > 1) { Fade(); } else { Hush(); } }
            static class World
            {
                static Pair pair;
                static Slots<Fader, 2> a;
                static Slots<Fader, 0x02> b;
                static PairOfFaders c;
                static Slots<Fader, 3> other;
            }
            void Main()
            {
                Video.Init();
                while (true)
                {
                    World.pair.Step();
                    Count(ref World.a);
                    Count(ref World.b);
                    Count(ref World.c);
                    Video.WaitVBlank();
                }
            }
            """;

        var view = Capture(physical: false, ("main.rcs", main));

        var runs = Reached(view);
        var (fade, hush) = (Assert.Single(view.Find("Fade")), Assert.Single(view.Find("Hush")));
        var steps = runs.Where(run => run.Function == Assert.Single(view.Find("Box.Step"))).ToList();
        Assert.Equal(["Fader", "Calm"], steps.Select(run => Assert.Single(run.TypeArguments).Name));
        Assert.Equal([[fade], [hush]], steps.Select(run => run.Calls.SelectMany(call => call.Runs).SelectMany(Callees).ToArray()));
        var count = Assert.Single(runs, run => run.Function == Assert.Single(view.Find("Count")));
        var slots = Assert.Single(view.Find("World.c")).Type!;
        Assert.Same(slots, Assert.Single(view.Find("World.a")).Type);
        Assert.NotSame(slots, Assert.Single(view.Find("World.other")).Type);
        Assert.Same(count, view.Run(count.Function, slots.Arguments));
        var counts = RunCalls(view.Main!).Where(call => call.Target == count.Function).ToList();
        Assert.Equal(3, counts.Count);
        foreach (var call in counts)
        {
            Assert.Same(slots, Assert.Single(call.Arguments).Type);
            Assert.Same(slots.Arguments[0], call.TypeArguments![0]);
            Assert.Same(slots.Arguments[1], call.TypeArguments[1]);
        }
        var cases = Assert.Single(view.Find("Pair")).CaseTypes;
        Assert.NotSame(cases[0], cases[1]);
        Assert.Same(slots.Arguments[0], Assert.Single(cases[0].Arguments));
        Assert.Same(slots.Arguments[0], Assert.Single(steps[0].TypeArguments));
        Assert.Equal([true, false], Flatten(count.Body!).Where(flow => flow.Call?.Target == fade || flow.Call?.Target == hush).Select(flow => flow.IsReachable));

        const string grows = """
            import RetroSharp.Portable2D;
            struct Seed { u8 n; }
            struct Wrap<T> { T inner; }
            void Grow<T>(T value) { Wrap<T> wrapped; Grow(wrapped); }
            void Main() { Video.Init(); Seed seed; Grow(seed); while (true) { Video.WaitVBlank(); } }
            """;
        IReadOnlyList<SdkPluginRun>? grown = null;
        var refused = Assert.Throws<CompilerDiagnosticException>(() => Prepare(program => grown = Reached(program.View), "gb", physical: false, ("main.rcs", grows)));
        Assert.Equal(DiagnosticCodes.GenericRecursion, Assert.Single(refused.Diagnostics).Code);
        Assert.Equal(["Seed"], Assert.Single(grown!, run => run.Function.Name == "Grow").TypeArguments.Select(argument => argument.Name));
    }

    // A default value runs where a call leaves its argument out (#3184): from Main, a call that leaves a parameter to a
    // default that plays a screen effect reaches what the default calls; one that passes the argument does not.
    [Fact]
    public void A_call_that_leaves_a_parameter_to_its_default_runs_the_defaults_calls_and_one_that_passes_it_does_not()
    {
        static string Game(string step) => $$"""
            import RetroSharp.Portable2D;
            inline u8 Fade() { Screen.Play(Effect.FadeOut, 16); return 1; }
            void Step(u8 n = Fade()) { }
            struct Play : IGame
            {
                void Start() { }
                void Update() { {{step}} }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var left = Capture(physical: false, ("main.rcs", Game("Step();")));
        var passed = Capture(physical: false, ("main.rcs", Game("Step(2);")));

        Assert.Superset(
            new[] { Assert.Single(left.Find("Fade")), Assert.Single(left.Find("RetroSharp.Portable2D.Screen.Play")) }.ToHashSet(),
            Reached(left).Select(run => run.Function).ToHashSet());
        var reached = Reached(passed).Select(run => run.Function).ToHashSet();
        Assert.DoesNotContain(Assert.Single(passed.Find("Fade")), reached);
        Assert.DoesNotContain(Assert.Single(passed.Find("RetroSharp.Portable2D.Screen.Play")), reached);
    }

    // A parameter's value is its default when the default is a constant, what a call that leaves it out passes; none when
    // the default is computed or when there is no default.
    [Fact]
    public void A_parameter_with_a_constant_default_has_it_as_its_value()
    {
        var view = Capture(physical: false, ("main.rcs", """
            const u8 Base = 3;
            inline u8 Fade() { return 1; }
            u8 Step(u8 first, u8 fixedStep = Base + 1, u8 computed = Fade()) { return first; }
            void Main() { Step(1); }
            """));

        Assert.Equal<object?>([null, 4, null], Assert.Single(view.Find("Step")).Parameters.Select(parameter => parameter.Value).ToArray());
    }

    // A default runs as the call binds it: the default of the declaration the bind chooses among a name's, under the type
    // arguments the call enters its function with, an earlier parameter it reads being the argument the call binds to it,
    // a passed one's or a default's, after a method's receiver; and only as far as the call runs (#3184).
    [Fact]
    public void A_default_runs_the_chosen_declarations_default_under_the_calls_type_arguments_and_arguments()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface IMark { }
            struct Mark : IMark { u8 v; }
            struct Bat { u8 a; u8 b; }
            u8 Count() => 1;
            u8 Zero() => 0;
            u8 Pick<T>(T k, u8 n = Zero()) where T : IMark => n;
            u8 Pick(Mark k, u8 n = Count()) => n;
            u8 Size<T>() => 1;
            void Show<T>(u8 n = Size<T>()) { }
            u8 Tint(Effect e, u8 a, u8 b) => a;
            void Paint(Effect e, u8 a, u8 b = 3, u8 n = Tint(e, a, b)) { }
            u8 Mix(u8 a) => a;
            struct Box { u8 k; void Put(u8 a, u8 n = Mix(a)) { k = a; } }
            u8 Lag() => 0;
            void Late(u8 n = Lag()) { }
            static class Tally { static u8 got; static Mark m; static Box box; }
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Tally.got = Pick(Tally.m);
                    Show<Bat>();
                    Paint(Effect.Flash, Tally.m.v);
                    Tally.box.Put(4);
                    if (Viewport.Height == 0) { Late(); }
                    Video.WaitVBlank();
                }
            }
            """;

        var view = Capture(physical: false, ("main.rcs", main));

        var runs = Reached(view);
        var functions = runs.Select(run => run.Function).ToHashSet();
        Assert.Contains(Assert.Single(view.Find("Count")), functions);
        Assert.DoesNotContain(Assert.Single(view.Find("Zero")), functions);
        Assert.Equal(["Bat"], Assert.Single(runs, run => run.Function == Assert.Single(view.Find("Size"))).TypeArguments.Select(argument => argument.Name));
        var tint = Assert.Single(runs.SelectMany(RunCalls), call => call.Target == Assert.Single(view.Find("Tint")));
        var flash = Assert.Single(runs.SelectMany(RunCalls), call => call.Target == Assert.Single(view.Find("Paint"))).Arguments[0];
        Assert.Equal((flash.Constant, flash.Symbol), (tint.Arguments[0].Constant, tint.Arguments[0].Symbol));
        Assert.Equal("Tally.m.v", Text(tint.Arguments[1].Path!));
        Assert.Equal(3, tint.Arguments[2].Constant);
        Assert.Equal(4, Assert.Single(runs.SelectMany(RunCalls), call => call.Target == Assert.Single(view.Find("Mix"))).Arguments[0].Constant);
        Assert.False(Assert.Single(runs.SelectMany(run => run.Calls), call => call.Node.Call!.Target == Assert.Single(view.Find("Lag"))).Node.IsReachable);
    }

    // A default that needs itself, which the language rejects after the analyzers run, ends the view's walk (#3184).
    [Fact]
    public void A_default_that_needs_itself_ends_the_walk()
    {
        const string main = """
            import RetroSharp.Portable2D;
            u8 Loop(u8 n = Loop()) => n;
            static class Tally { static u8 got; }
            void Main() { Video.Init(); Tally.got = Loop(); while (true) { Video.WaitVBlank(); } }
            """;
        IReadOnlyList<SdkPluginRun>? reached = null;

        Assert.Throws<CompilerDiagnosticException>(() => Prepare(program => reached = Reached(program.View), "gb", physical: false, ("main.rcs", main)));

        Assert.Contains(reached!, run => run.Function.Name == "Loop");
    }

    // Each argument binds the parameter the language binds it to, positional or named, after the value a call through a
    // value writes first or the receiver a bare call of a method passes, also through an interface; a parameter left to
    // its default has none.
    [Fact]
    public void An_argument_binds_its_parameter_whether_positional_named_or_after_a_receiver()
    {
        const string main = """
            import RetroSharp.Portable2D;
            interface IActor { void Step(u8 dt); }
            struct Hero : IActor { u8 hp; void Hit(u8 power, u8 times = 1) { hp -= power * times; } void Combo() { Hit(1, times: 2); } void Step(u8 dt) { } }
            static class World { static Hero hero; }
            void Move<T>(ref T actor) where T : IActor { actor.Step(3); }
            void Show(u8 a, u8 b = 0, u8 c = 0) { }
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Show(1, c: 3);
                    World.hero.Hit(2, times: 4);
                    World.hero.Combo();
                    Move(ref World.hero);
                    Video.WaitVBlank();
                }
            }
            """;

        var view = Capture(("main.rcs", main));

        var show = Assert.Single(view.Find("Game.Show"));
        var hit = Assert.Single(view.Find("Game.Hero.Hit"));
        var calls = Calls(view).ToList();
        Assert.Equal(["a", "c"], Assert.Single(calls, call => call.Target == show).Arguments.Select(argument => argument.Parameter!.Name));
        Assert.All(
            calls.Where(call => call.Target == hit),
            call => Assert.Equal([hit.Parameters[0], hit.Parameters[1], hit.Parameters[2]], call.Arguments.Select(argument => argument.Parameter)));
        Assert.Equal(2, calls.Count(call => call.Target == hit));
        var step = Assert.Single(view.Find("Game.IActor.Step"));
        Assert.Equal(["this", "dt"], step.Parameters.Select(parameter => parameter.Name));
        Assert.Equal(step.Parameters, Assert.Single(calls, call => call.Target == step).Arguments.Select(argument => argument.Parameter));
        Assert.Equal(["this", "power", "times"], hit.Parameters.Select(parameter => parameter.Name));
    }

    // The values an argument can take: its constant, or each constant branch of a conditional and arm of a switch
    // expression; none when a part has no constant value.
    [Fact]
    public void An_argument_has_the_constant_values_it_can_take()
    {
        var view = Capture(("main.rcs", ManualMain("""
            u8 n = 0;
            Pick(7);
            Pick(n > 0 ? 1 : n > 1 ? 2 : 3);
            Pick(n switch { 1 => 4, _ => 5 });
            Pick(n > 0 ? 1 : n);
            Pick(n);
            """) + "\nvoid Pick(u8 v) { }\n"));

        var pick = Assert.Single(view.Find("Game.Pick"));
        Assert.Equal(
            new IReadOnlyList<object>?[] { [7], [1, 2, 3], [4, 5], null, null },
            Calls(view).Where(call => call.Target == pick).Select(call => Assert.Single(call.Arguments).Values));
    }

    // An argument that is a local the function never writes names the constant the local was declared from; a local the
    // function writes, by its name or through a ref local, names none (#4656).
    [Fact]
    public void An_argument_names_the_constant_its_local_holds_only_while_the_function_never_writes_the_local()
    {
        var view = Capture(("main.rcs", ManualMain("""
            u8 kept = Limit;
            Pick(kept);
            u8 assigned = Limit;
            assigned += 1;
            Pick(assigned);
            u8 aliased = Limit;
            ref u8 other = ref aliased;
            other = 2;
            Pick(aliased);
            """) + "\nconst u8 Limit = 4;\nvoid Pick(u8 v) { }\n"));

        var pick = Assert.Single(view.Find("Game.Pick"));
        var limit = Assert.Single(view.Find("Game.Limit"));
        Assert.Equal(
            new SdkPluginSymbol?[] { limit, null, null },
            Calls(view).Where(call => call.Target == pick).Select(call => Assert.Single(call.Arguments).Symbol));
    }

    // A call that writes the local through its receiver, however the call is spelled, writes it as an assignment does
    // (#4662): the argument names no constant.
    [Fact]
    public void An_argument_names_no_constant_when_the_function_writes_its_local_through_a_receiver()
    {
        var view = Capture(("main.rcs", ManualMain("""
            u8 called = Limit;
            called.Grow();
            Pick(called);
            u8 passed = Limit;
            Grow(passed);
            Pick(passed);
            """) + "\nconst u8 Limit = 4;\nvoid Pick(u8 v) { }\nvoid Grow(this u8 v) { v = 2; }\n"));

        var pick = Assert.Single(view.Find("Game.Pick"));
        Assert.Equal(
            new SdkPluginSymbol?[] { null, null },
            Calls(view).Where(call => call.Target == pick).Select(call => Assert.Single(call.Arguments).Symbol));
    }

    // An argument has the type of its value as the bind gives it, before the conversion to its parameter's type: an enum
    // member, a local and a forwarded parameter of an enum type keep the enum, which a u8 parameter does not show; a cast
    // has the type it casts to.
    [Fact]
    public void An_argument_has_the_type_of_its_value_before_the_conversion_to_its_parameter()
    {
        var view = Capture(("main.rcs", ManualMain("""
            Mode m = Mode.A;
            u8 n = 0;
            Pick(Mode.B);
            Pick(m);
            Fire(Mode.A);
            Pick(n);
            Pick((u8)Mode.A);
            """) + "\nenum Mode { A = 0, B = 1 }\nvoid Pick(u8 v) { }\nvoid Fire(Mode e) { Pick(e); }\n"));

        var pick = Assert.Single(view.Find("Game.Pick"));
        var mode = Assert.Single(view.Find("Game.Mode"));
        var types = Reached(view).SelectMany(RunCalls).Where(call => call.Target == pick)
            .Select(call => Assert.Single(call.Arguments).Type).ToList();
        Assert.Equal(["Mode", "Mode", "u8", "u8", "Mode"], types.Select(type => type?.Name));
        Assert.All(types.Where(type => type?.Name == "Mode"), type => Assert.Same(mode, type!.Symbol));
    }

    // A call through a value names, by the language's lookup, the type's own method before the body it takes from an
    // interface (#3053), a struct's receiver function, a receiver function over a type parameter whose constraints the
    // type meets (#2956), and not a member written for another target only; it enters an interface body and a receiver
    // function over a type parameter with the type as their receiver's, so their calls through it enter the type's own
    // functions (#3057). A call names the function the bind chooses
    // for the build's target with that overload's parameters and type arguments; a call on a union runs each case's
    // function for that target.
    [Theory]
    [InlineData("gb", "IHit.Hit", "Mark", "u8", "IStep.Step, Bat.Step")]
    [InlineData("nes", "Elsewhere.Hit", "", "i16", "Ghost.Step, Bat.Step")]
    public void A_method_by_name_is_the_one_a_call_through_a_value_of_the_type_runs(string target, string hit, string typeArguments, string offset, string runs)
    {
        var view = Capture(target, ("main.rcs", ManualMain("Use();") + """

            interface IHit { void Place(); void Hit() { Place(); } }
            struct Own : IHit { void Place() { } void Hit() { } }
            struct Taken : IHit { void Place() { } }
            struct Elsewhere : IHit { void Place() { } [target("nes")] void Hit() { } }
            struct Plain { u8 v; }
            void Hit(this Plain plain) { }
            void Poke<T>(this T self) where T : IHit { }
            interface IMark { }
            struct Mark : IMark { u8 v; }
            T Q<T>(T k, u8 b) where T : IMark => k;
            u8 Q(Mark k, u8 b) => b;
            [target("gb")] T Mix<T>(T v) => v;
            [target("nes")] Mark Mix(Mark v) => v;
            u8 Show<T>(T v) where T : IMark => 2;
            [target("nes")] u8 Show(Mark k) => 1;
            interface IStep { void Step() { } }
            struct Ghost : IStep { u8 v; }
            [target("nes")] void Step(this Ghost g) { }
            struct Bat : IStep { u8 v; }
            void Step(this Bat b) { }
            union Either(Ghost, Bat) : IStep;
            void Walk(ref Either either) { either.Step(); }
            static class Screen
            {
                static [target("gb")] void Scroll(u8 x) { }
                static [target("nes")] void Scroll(i16 x) { }
            }
            void Use() { Mark m; Q(m, 1); Mix(m); Show(m); Screen.Scroll(1); Elsewhere e; e.Hit(); Either either; Walk(ref either); }
            """));
        string Named(IEnumerable<SdkPluginSymbol> methods) => string.Join(", ", methods.Select(method => (method.Container?.Name ?? method.Parameters[0].Type!.Name) + "." + method.Name));
        IReadOnlyList<SdkPluginRun> RunsOf(string type, string name) => view.RunsNamed(Assert.Single(view.Find("Game." + type)), name);
        string Found(string type, string name) => Named(RunsOf(type, name).Select(run => run.Function));
        string Entered(string type, string name) => Named(RunsOf(type, name).SelectMany(run => run.Calls).SelectMany(call => call.Runs).Select(run => run.Function));
        string Through(string type, string name) => string.Join(", ", RunsOf(type, name).SelectMany(run => run.TypeArguments).Select(argument => argument.Symbol!.Name));
        SdkPluginCall CallOf(string name) => Assert.Single(Calls(view), call => call.Target?.QualifiedName == "Game." + name);
        string TypeArgumentsOf(string name) => string.Join(", ", CallOf(name).TypeArguments!.Select(argument => argument.Symbol!.Name));

        Assert.Equal(
            ["Own.Hit", "IHit.Hit", hit, "Plain.Hit", "", "T.Poke", ""],
            [Found("Own", "Hit"), Found("Taken", "Hit"), Found("Elsewhere", "Hit"), Found("Plain", "Hit"), Found("Taken", "Miss"), Found("Own", "Poke"), Found("Plain", "Poke")]);
        Assert.Equal(
            ["Taken", "Own", "", "Taken.Place"],
            [Through("Taken", "Hit"), Through("Own", "Poke"), Through("Own", "Hit"), Entered("Taken", "Hit")]);
        var concrete = Assert.Single(view.Find("Game.Q"), function => function.Parameters[0].Type!.Name == "Mark");
        Assert.Same(concrete, CallOf("Q").Target);
        Assert.Same(concrete, Assert.Single(CallOf("Q").Runs));
        Assert.Equal(concrete.Parameters, CallOf("Q").Arguments.Select(argument => argument.Parameter));
        Assert.Empty(TypeArgumentsOf("Q"));
        Assert.Equal(typeArguments, TypeArgumentsOf("Mix"));
        Assert.Equal(typeArguments, TypeArgumentsOf("Show"));
        Assert.Equal(CallOf("Show").Target!.Parameters, CallOf("Show").Arguments.Select(argument => argument.Parameter));
        Assert.Equal(offset, Assert.Single(CallOf("Screen.Scroll").Target!.Parameters).Type!.Name);
        Assert.Equal(runs, Named(CallOf("IStep.Step").Runs));
        CallOf(hit);
    }

    // Generated trigger and spawn calls enter the same specialization as calls through the corresponding value.
    [Fact]
    public void Generic_handlers_take_the_same_receiver_type_through_lookup_calls_and_explicit_runs()
    {
        var source = ManualMain("Use();") + """

            struct Player { u8 hp; }
            interface IPlaced { void Place(); void Spawn(i16 x, i16 y) { Place(); } }
            struct Door : IPlaced { u8 n; void Place() { n += 1; } }
            void OnEnter<T>(this T self, ref Player player) where T : IPlaced { self.Place(); }
            void Use() { Door door; Player player; door.OnEnter(ref player); door.Spawn(1, 2); }
            """;
        var view = Capture(("main.rcs", source));
        var place = Assert.Single(view.Find("Game.Door.Place"));
        var door = place.Parameters[0].Type!;
        var use = view.Run(Assert.Single(view.Find("Game.Use")), []);
        Assert.Equal(["OnEnter", "Spawn"], RunCalls(use).Select(call => call.Target!.Name));
        foreach (var call in use.Calls)
        {
            var handler = Assert.Single(view.RunsNamed(door.Symbol!, call.Node.Call!.Target!.Name));
            Assert.Same(door, Assert.Single(handler.TypeArguments));
            Assert.Same(door, Assert.Single(call.Node.Call.TypeArguments!));
            Assert.Same(handler, Assert.Single(call.Runs));
            Assert.Same(handler, view.Run(handler.Function, [door]));
            Assert.Same(place, Assert.Single(Callees(handler)));
        }

        var other = Capture(("main.rcs", source));
        var foreign = Assert.Single(other.Find("Game.Door.Place")).Parameters[0].Type!;
        Assert.Throws<SdkPluginContractException>(() => view.Run(Assert.Single(view.Find("Game.OnEnter")), [foreign]));
    }

    // A body a type takes from an interface runs once per conforming type, its receiver of that type: its receiver is an
    // implicit type parameter that a call gives the type of the value it calls it through, a union's call each case's,
    // and a bare call in the type's own method the type's. A call on the receiver runs that type's member, and in the
    // body's own flow the interface's member, before a receiver template the interface meets (#3183).
    [Fact]
    public void A_body_a_type_takes_from_an_interface_runs_once_per_conforming_type_with_its_receiver_of_that_type()
    {
        var view = Capture(("main.rcs", ManualMain("Use();") + """

            interface IWaiter { void Count(); void Rest() { Count(); } void Hold() { Rest(); } }
            struct Waiter : IWaiter { u8 n; void Count() { n += 1; } void Wait() { Hold(); } }
            struct Pause : IWaiter { u8 n; void Count() { n = 0; } }
            struct Sleep : IWaiter { u8 n; void Count() { n = 2; } }
            union Either(Pause, Sleep) : IWaiter;
            void Count<T>(this T self) where T : IWaiter { }
            void Use() { Waiter waiter; Either either; waiter.Wait(); either.Hold(); }
            """));

        var (hold, rest) = (Assert.Single(view.Find("Game.IWaiter.Hold")), Assert.Single(view.Find("Game.IWaiter.Rest")));
        var receiver = Assert.Single(hold.TypeParameters);
        Assert.Equal([receiver], Assert.Single(RunCalls(view.Run(hold, []))).TypeArguments!.Select(argument => argument.Symbol));
        Assert.Equal(Assert.Single(view.Find("Game.IWaiter.Count")), Assert.Single(RunCalls(view.Run(rest, []))).Target);
        var runs = Reached(view);
        string[] types = ["Waiter", "Pause", "Sleep"];
        Assert.Equal(types, runs.Where(run => run.Function == hold).Select(run => Assert.Single(run.TypeArguments).Name));
        var rests = runs.Where(run => run.Function == rest).ToList();
        Assert.Equal(types, rests.Select(run => Assert.Single(run.TypeArguments).Name));
        var counts = types.Select(type => Assert.Single(view.Find($"Game.{type}.Count"))).ToList();
        Assert.Equal(counts, rests.Select(run => Assert.Single(RunCalls(run)).Target));
        Assert.Equal(counts, rests.Select(run => Assert.Single(Callees(run))));
    }

    // A type that writes a member for another target only takes the interface's body on the others, which a bare call in
    // its own method runs there, and the program builds on each (#3194).
    [Theory]
    [InlineData("gb", "IWaiter.Hold", "Elsewhere", "Elsewhere.Count")]
    [InlineData("nes", "Elsewhere.Hold", null, null)]
    public void A_bare_call_to_a_member_written_for_another_target_runs_the_body_the_type_takes(string target, string runs, string? receiver, string? counts)
    {
        var view = Capture(target, ("main.rcs", ManualMain("Use();") + """

            interface IWaiter { void Count(); void Hold() { Count(); } }
            struct Elsewhere : IWaiter { u8 n; void Count() { } void Wait() { Hold(); } [target("nes")] void Hold() { n = 0; } }
            void Use() { Elsewhere elsewhere; elsewhere.Wait(); }
            """));

        var wait = Assert.Single(Reached(view), run => run.Function == Assert.Single(view.Find("Game.Elsewhere.Wait")));
        var call = Assert.Single(wait.Calls);
        var hold = Assert.Single(call.Runs);
        Assert.Equal((Assert.Single(view.Find("Game." + runs)), hold.Function), (call.Node.Call!.Target, call.Node.Call!.Target));
        Assert.Equal(receiver, hold.TypeArguments.SingleOrDefault()?.Name);
        Assert.Equal(counts is null ? [] : [Assert.Single(view.Find("Game." + counts))], Callees(hold));
    }

    // The managed game's analyzer sees a frame wait in a body a type takes from an interface as in the type's own method.
    [Theory]
    [InlineData("struct Waiter { u8 n; void Hold() { n += 1; Video.WaitVBlank(); } }")]
    [InlineData("interface IWaiter { void Count(); void Hold() { Count(); Video.WaitVBlank(); } }\nstruct Waiter : IWaiter { u8 n; void Count() { n += 1; } }")]
    public void The_managed_games_analyzer_sees_a_frame_wait_in_a_body_a_type_takes(string waiter)
    {
        var main = $$"""
            import RetroSharp.Portable2D;
            {{waiter}}
            struct Play : IGame
            {
                Waiter waiter;
                void Start() { }
                void Update() { waiter.Hold(); }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(_ => { }, ("main.rcs", main)));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.PluginSourceError, diagnostic.Code);
        Assert.Contains("manual Video.WaitVBlank is incompatible", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("Video.WaitVBlank()", main.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
    }

    // Game.Run starts the screen itself, so a managed game that starts it too is refused at its call.
    [Fact]
    public void A_managed_game_that_starts_the_screen_itself_is_refused_at_video_init()
    {
        const string main = """
            import RetroSharp.Portable2D;
            struct Play : IGame
            {
                void Start() { Video.Init(); }
                void Update() { }
                void Draw() { }
            }
            void Main() { Play game; Game.Run(ref game); }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(_ => { }, ("main.rcs", main)));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Contains("manual Video.Init is incompatible", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("Video.Init()", main.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
    }

    // A manual game: Main runs its own loop, calling a statement of the test's before each frame.
    private static string ManualMain(string statement) => $$"""
        import RetroSharp.Portable2D;
        void Tick() { }
        void Main()
        {
            Video.Init();
            while (true)
            {
                {{statement}}
                Video.WaitVBlank();
            }
        }
        """;

    private SdkPluginProgramView Capture(params (string Path, string Text)[] files) => Capture(physical: true, files);

    private SdkPluginProgramView Capture(bool physical, params (string Path, string Text)[] files) => Capture("gb", physical, files);

    private SdkPluginProgramView Capture(string target, params (string Path, string Text)[] files) => Capture(target, physical: true, files);

    private SdkPluginProgramView Capture(string target, bool physical, params (string Path, string Text)[] files)
    {
        SdkPluginProgramView? view = null;
        Prepare(program => view = program.View, target, physical, files);
        return view!;
    }

    private PreparedTargetProgram Prepare(Action<SdkPluginProgramAnalysis> analyze, params (string Path, string Text)[] files) => Prepare(analyze, "gb", physical: true, files);

    private static readonly Dictionary<string, (TargetIntrinsicCatalog Intrinsics, Target2DCapabilities Capabilities)> Targets = new()
    {
        ["gb"] = (GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities),
        ["nes"] = (NesTarget.Intrinsics, NesTarget.Capabilities),
    };

    private PreparedTargetProgram Prepare(Action<SdkPluginProgramAnalysis> analyze, string target, bool physical, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(workspace.FullName, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        var sources = string.Join(", ", files.Select(file => $"\"{file.Path}\""));
        File.WriteAllText(
            Path.Combine(workspace.FullName, "game.retrosharp.json"),
            $$"""{ "targets": ["{{target}}"], "libraries": ["RetroSharp.Portable2D"], "sources": [{{sources}}]{{(physical ? ", \"namespaceMode\": \"physical\", \"rootNamespace\": \"Game\", \"sourceRoot\": \".\"" : "")}} }""");
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(
            Path.Combine(workspace.FullName, "game.retrosharp.json"), null, null, null, null, [], [])));
        var tests = new SdkPluginDescriptor("Tests.View", "1", SdkPluginDescriptor.StaticCompilerAbi,
            new("Tests.View", ""), [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified, ProgramAnalyzers: [new SdkPluginProgramAnalyzer("Tests.View.Capture", analyze)]);
        return TargetFrontendPreparation.Prepare(
            new FrontendRequest(
                input.Sources,
                Targets[target].Intrinsics,
                Targets[target].Capabilities)
            {
                BaseDirectory = input.BaseDirectory,
                BaseLibraryRegistry = SdkRegistryResolver.ResolveLibraries(input.LibraryPaths, includeHostDefault: true),
                LibraryImports = input.LibraryImports,
                PluginRegistry = new SdkPluginRegistry([.. SdkRegistryResolver.ResolvePlugins(input.PluginPaths, includeHostPortable2D: true).Plugins, tests]),
                AssetImports = input.AssetImports,
                ProjectImmutableData = input.ProjectImmutableData,
            });
    }

    private static IEnumerable<SdkPluginCall> Calls(SdkPluginProgramView view) =>
        view.Declarations.Concat(view.Declarations.SelectMany(declaration => declaration.Members))
            .Where(symbol => symbol.Body is not null)
            .SelectMany(symbol => Flatten(symbol.Body!))
            .Where(flow => flow.Kind == SdkPluginFlowKind.Call)
            .Select(flow => flow.Call!);

    private static IEnumerable<SdkPluginFlow> Flatten(SdkPluginFlow flow) => flow.Children.SelectMany(Flatten).Prepend(flow);

    // The runs Main reaches, each once, in the order a depth-first walk of each run's calls meets them.
    private static IReadOnlyList<SdkPluginRun> Reached(SdkPluginProgramView view)
    {
        var reached = new List<SdkPluginRun>();
        void Enter(SdkPluginRun run)
        {
            if (reached.Contains(run)) return;
            reached.Add(run);
            foreach (var callee in run.Calls.SelectMany(call => call.Runs)) Enter(callee);
        }

        Enter(view.Main!);
        return reached;
    }

    // A run's calls, in evaluation order, as the language binds them under its type arguments.
    private static IReadOnlyList<SdkPluginCall> RunCalls(SdkPluginRun run) => run.Calls.Select(call => call.Node.Call!).ToList();

    // The functions a run's calls enter.
    private static IEnumerable<SdkPluginSymbol> Callees(SdkPluginRun run) => run.Calls.SelectMany(call => call.Runs).Select(callee => callee.Function);

    private static string Shape(SdkPluginFlow flow) => flow.Kind switch
    {
        SdkPluginFlowKind.Call => "Call:" + flow.Call!.Target?.Name,
        SdkPluginFlowKind.Constant => "Constant:" + flow.Constant,
        _ => $"{flow.Kind}" + (flow.Children.Count == 0 && flow.Kind != SdkPluginFlowKind.Sequence ? "" : $"({string.Join(",", flow.Children.Select(Shape))})"),
    };

    private static string Text(SdkPluginFieldPath path) =>
        string.Join(".", path.Fields.Select(field => field.Name).Prepend(path.Root.IsReceiver ? "this" : path.Root.Container is { } owner ? owner.Name + "." + path.Root.Name : path.Root.Name))
        + (path.Indexed ? "[]" : "");
}
