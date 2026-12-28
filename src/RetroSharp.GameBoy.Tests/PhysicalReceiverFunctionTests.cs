namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A free receiver function that composition places in a namespace, a physical library's or a physical game's own, is a
/// member of its receiver's type under the name its author wrote: a call through a value, an element or a field path
/// reaches it, generic or not, as it does in a flat program (#2990, #2942).
/// </summary>
public sealed class PhysicalReceiverFunctionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("retrosharp-physical-receiver-");

    public void Dispose() => directory.Delete(recursive: true);

    [Fact]
    public void A_call_through_a_value_reaches_a_physical_librarys_receiver_function_generic_or_not() =>
        Run(
            Library("Boxes", """
                struct Plain { u8 value; }
                struct Coin { u8 worth; }
                struct Box<T> { T item; u8 count; }

                void Touch(this Plain plain, u8 amount) { plain.value = amount; }
                inline void Fill<T>(this Box<T> box, u8 amount) { box.count = amount; }
                void Fill(this Box<Coin> box, u8 amount) { box.count = amount + 1; }
                """),
            ["Boxes"],
            """
            import Boxes;

            void Main()
            {
                Plain plain;
                Plain plains[2];
                Box<Plain> box;
                Box<Coin> coins[2];
                plain.Touch(5);
                plains[1].Touch(6);
                box.Fill(7);
                coins[1].Fill(8);
                Touch(plains[0], 9);
                u8 done = 1; while (true) { }
            }
            """).AssertValues("plain.value=5 plains[1].value=6 box.count=7 coins[1].count=9 plains[0].value=9");

    // An argument of the wrong type, which the lowering judges, and one too few, which the bind judges, on a generic type.
    [Theory]
    [InlineData("plain.Touch(plain);", "Plain.Touch")]
    [InlineData("coins[1].Fill();", "Box.Fill")]
    public void Arguments_a_receiver_function_does_not_take_are_reported_naming_it_as_its_author_wrote_it(string call, string function)
    {
        var error = DiagnosticAssert.ThrowsCode(() => Run(
            Library("Boxes", """
                struct Plain { u8 value; }
                struct Coin { u8 worth; }
                struct Box<T> { T item; u8 count; }
                void Touch(this Plain plain, Coin coin) { plain.value = coin.worth; }
                void Fill(this Box<Coin> box, u8 amount) { box.count = amount; }
                """),
            ["Boxes"],
            $"import Boxes;\nvoid Main() {{ Plain plain; Box<Coin> coins[2]; {call} u8 done = 1; while (true) {{ }} }}\n"),
            DiagnosticCodes.CallArgumentMismatch);

        Assert.Contains($"'{function}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Boxes_", error.Message, StringComparison.Ordinal);
    }

    // Two namespaces may each declare a receiver function of one name for one type, as C# extension methods may; a call
    // through a value that reaches both is ambiguous, and the error names each with its namespace.
    [Theory]
    [InlineData("plain.Touch();", "Touch")]
    [InlineData("box.Fill();", "Fill")]
    [InlineData("Herd.plains[1].Touch();", "Touch")]
    [InlineData("Herd.boxes[0].Fill();", "Fill")]
    public void A_call_through_a_value_that_two_namespaces_answer_is_ambiguous_naming_both(string call, string method)
    {
        var shapes = Library("Shapes", "struct Plain { u8 value; }\nstruct Box<T> { T item; u8 count; }\n");
        var first = Library("First", "import Shapes;\nvoid Touch(this Plain plain) { plain.value = 1; }\ninline void Fill<T>(this Box<T> box) { box.count = 1; }\n");
        var second = Library("Second", "import Shapes;\nvoid Touch(this Plain plain) { plain.value = 2; }\ninline void Fill<T>(this Box<T> box) { box.count = 2; }\n");

        var error = DiagnosticAssert.ThrowsCode(() => Run(
            [shapes, first, second],
            ["Shapes", "First", "Second"],
            $"import Shapes;\nimport First;\nimport Second;\nstatic class Herd {{ static Plain plains[2]; static Box<Plain> boxes[2]; }}\nvoid Main() {{ Plain plain; Box<Plain> box; {call} u8 done = 1; while (true) {{ }} }}\n"),
            DiagnosticCodes.InterfaceReceiverCall);

        Assert.Equal(
            $"A call of '{method}' through a value is ambiguous between receiver methods 'First.{method}' and 'Second.{method}'; call the one you mean directly, as First.{method}(...).",
            error.Message);
    }

    // A game's own receiver function, of the global namespace, beside a library's of the same name: a direct call of either
    // tells them apart.
    [Fact]
    public void A_call_through_a_value_that_the_global_namespace_and_a_library_answer_is_ambiguous_naming_both()
    {
        var error = DiagnosticAssert.ThrowsCode(() => Run(
            Library("Boxes", "struct Plain { u8 value; }\nvoid Touch(this Plain plain) { plain.value = 1; }\n"),
            ["Boxes"],
            "import Boxes;\nvoid Touch(this Plain plain) { plain.value = 2; }\nvoid Main() { Plain plain; plain.Touch(); u8 done = 1; while (true) { } }\n"),
            DiagnosticCodes.InterfaceReceiverCall);

        Assert.Equal(
            "A call of 'Touch' through a value is ambiguous between receiver methods 'Boxes.Touch' and 'global::Touch'; call the one you mean directly, as Boxes.Touch(...).",
            error.Message);
    }

    // Two receiver templates of one name whose receiver types both close the value's type tie in a flat program too; no
    // direct call tells them apart, so the error asks for a rename or a narrower receiver type.
    [Fact]
    public void A_call_that_two_receiver_templates_of_one_name_answer_asks_to_rename_one()
    {
        var error = DiagnosticAssert.ThrowsCode(() => GameBoyCodegenRun.Run("""
            struct Coin { u8 worth; }
            struct Pair<A, B> { A first; B second; u8 count; }
            inline void Fill<T>(this Pair<T, Coin> pair) { pair.count = 1; }
            inline void Fill<T>(this Pair<Coin, T> pair) { pair.count = 2; }
            void Main() { Pair<Coin, Coin> pair; pair.Fill(); u8 done = 1; while (true) { } }
            """), DiagnosticCodes.InterfaceReceiverCall);

        Assert.Equal(
            "A call of 'Fill' through a value is ambiguous between 2 receiver methods 'Fill' whose receiver types each take its value; rename one, or write their receiver types so that only one takes it.",
            error.Message);
    }

    [Fact]
    public void Two_namespaces_may_declare_one_receiver_function_that_calls_name_directly()
    {
        var shapes = Library("Shapes", "struct Plain { u8 value; }\n");
        var first = Library("First", "import Shapes;\nvoid Touch(this Plain plain) { plain.value = 1; }\n");
        var second = Library("Second", "import Shapes;\nvoid Touch(this Plain plain) { plain.value += 2; }\n");

        Run(
            [shapes, first, second],
            ["Shapes", "First", "Second"],
            "import Shapes;\nimport First;\nimport Second;\nvoid Touch(this Plain plain) { plain.value += 4; }\nvoid Main() { Plain plain; First.Touch(plain); Second.Touch(plain); global::Touch(plain); u8 done = 1; while (true) { } }\n")
            .AssertValues("plain.value=7");
    }

    // #2942: a physical game's own receiver function, called through a value, an element and a static field, and meeting
    // an interface requirement for a struct and for a union's case.
    [Fact]
    public void A_physical_games_receiver_function_is_reached_through_a_value_and_meets_an_interface()
    {
        var source = PhysicalSource.Compose(directory.FullName, """
            interface IRest { void Rest(); }
            struct Bat : IRest { u8 hp; }
            struct Owl : IRest { u8 hp; }
            union Sleeper(Bat, Owl) : IRest;
            static class World { static Bat bats[2]; static u8 owls; }
            void Rest(this Bat b) { b.hp += 1; }
            void Rest(this Owl o) { World.owls += 1; }

            void Sleep<T>(ref T sleeper) where T : IRest { sleeper.Rest(); }
            void Wake<T>(ref T sleeper) where T : IRest { Rest(sleeper); }
            void Nap(ref IRest sleeper) { Rest(sleeper); }

            void Main()
            {
                Bat one;
                Bat herd[2];
                Owl owl;
                one.Rest();
                herd[1].Rest();
                World.bats[1].Rest();
                Sleep(ref one);
                Wake(ref herd[0]);
                Nap(ref herd[0]);
                Sleeper sleeper = owl;
                sleeper.Rest();
                u8 field = World.bats[1].hp;
                u8 owls = World.owls;
                u8 done = 1; while (true) { }
            }
            """);

        GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory.FullName))
            .AssertValues("one.hp=2 herd[0].hp=2 herd[1].hp=1 field=1 owls=1");
    }

    // A class's instance method answers a call through a value before a receiver function of its name that another
    // namespace declares, as in C#.
    [Fact]
    public void A_classs_instance_method_answers_a_call_through_a_value_before_another_namespaces_receiver_function()
    {
        var source = PhysicalSource.Compose(
            directory.FullName,
            """
            interface ITouch { void Touch(); }
            struct Plain : ITouch { u8 value; void Touch() { value += 1; } }
            struct Bird : ITouch { u8 value; void Touch() { value += 5; } }
            union Perch(Plain, Bird) : ITouch;
            struct Coin { u8 worth; }
            struct Box<T> { T item; u8 count; void Fill() { count = 1; } }
            void Poke<T>(ref T touched) where T : ITouch { touched.Touch(); }
            void Main()
            {
                Plain plain;
                plain.Touch();
                u8 seen = plain.value;
                Poke(ref plain);
                u8 poked = plain.value;
                Perch perch = plain;
                perch.Touch();
                Box<Coin> box;
                box.Fill();
                u8 filled = box.count;
                u8 done = 1; while (true) { }
            }
            """,
            ("first/touch.rcs", "void Touch(this Plain p) { p.value = 9; }\ninline void Fill<T>(this Box<T> b) { b.count = 9; }\n"));

        GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory.FullName))
            .AssertValues("seen=1 poked=2 filled=1");
    }

    // The instance method answers first only through a value: a direct call still reaches a helper of its name.
    [Fact]
    public void A_direct_call_reaches_a_helper_of_a_class_methods_name() =>
        GameBoyCodegenRun.Run("""
            struct Coin { u8 worth; }
            struct Actor { u8 x; void Move(u8 n) { x = n; } }
            static class Log { static u8 moves; }
            inline void Move<T>(T a, Coin c) { Log.moves = c.worth; }
            void Main() { Actor actor; Coin coin; coin.worth = 3; Move(actor, coin); u8 moved = Log.moves; u8 done = 1; while (true) { } }
            """).AssertValues("moved=3");

    // A union that conforms to an interface has its members generated from its cases, so a physical game's own receiver
    // function of that member for the union is refused at it, as in a flat program.
    [Fact]
    public void A_physical_games_receiver_function_that_a_union_projects_is_refused_at_it()
    {
        var source = PhysicalSource.Compose(directory.FullName, """
            interface IRest { void Rest(); }
            struct Bat : IRest { u8 hp; }
            struct Owl : IRest { u8 hp; }
            union Sleeper(Bat, Owl) : IRest;
            void Rest(this Bat b) { b.hp += 1; }
            void Rest(this Owl o) { o.hp += 1; }
            void Rest(this Sleeper s) { }
            void Main() { Sleeper sleeper; sleeper.Rest(); u8 done = 1; while (true) { } }
            """);

        var error = DiagnosticAssert.ThrowsCode(
            () => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory.FullName),
            DiagnosticCodes.UnionProjectionViolation);
        Assert.Contains("conflicts with an authored receiver method", error.Message, StringComparison.Ordinal);
    }

    // A resource handle passed to a selector parameter of a generic receiver function that a physical library declares
    // is lowered as for any function: its receiver closes the function's receiver type, a number included.
    [Fact]
    public void A_scene_handle_passed_to_a_physical_librarys_generic_receiver_function_compiles()
    {
        File.WriteAllText(
            Path.Combine(directory.FullName, "level.tmj"),
            File.ReadAllText(TestRepository.Path("samples/tile-switches/assets/maps/level.tmj")).Replace("../tilesets/switches.tsj", "switches.tsj", StringComparison.Ordinal));
        File.WriteAllText(
            Path.Combine(directory.FullName, "switches.tsj"),
            File.ReadAllText(TestRepository.Path("samples/tile-switches/assets/tilesets/switches.tsj")).Replace("../../../shared/tile-switches/tiles.png", "tiles.png", StringComparison.Ordinal));
        File.Copy(TestRepository.Path("samples/shared/tile-switches/tiles.png"), Path.Combine(directory.FullName, "tiles.png"));
        var pools = Library("Pools", """
            import RetroSharp.Portable2D;

            struct Pool<T, const N> { T items[N]; u8 count; }
            struct Gate { u8 open; void Enter(SceneAsset scene) { Scene.BeginActivate(scene); open = 1; } }

            inline void Enter<T, const N>(this Pool<T, N> pool, SceneAsset scene)
            {
                Scene.BeginActivate(scene);
                pool.count = 1;
            }
            """);

        // Another namespace's receiver function of a class method's name: the class's method answers, as for any call.
        var doors = Library("Doors", "import RetroSharp.Portable2D;\nimport Pools;\nvoid Enter(this Gate gate, SceneAsset scene) { gate.open = 2; }\n");

        Run(
            [TestRepository.Path("sdk/RetroSharp.Portable2D"), pools, doors],
            ["RetroSharp.Portable2D", "Pools", "Doors"],
            """
            import RetroSharp.Portable2D;
            import Pools;
            import Doors;

            SceneAsset Level = Scene.Load("level.tmj");

            enum TileKind { None, Switch }
            struct Enemy { u8 hp; }

            void Main()
            {
                Video.Init();
                Pool<Enemy, 4> pool;
                pool.Enter(Level);
                Gate gate;
                gate.Enter(Level);
                u8 done = 1; while (true) { Video.WaitVBlank(); }
            }
            """,
            maxInstructions: 20_000_000).AssertValues("pool.count=1 gate.open=1");
    }

    private CodegenRun<GameBoyTestCpu> Run(string library, IReadOnlyList<string> imports, string source) => Run([library], imports, source);

    private CodegenRun<GameBoyTestCpu> Run(IReadOnlyList<string> libraries, IReadOnlyList<string> imports, string source, long maxInstructions = 5_000_000) =>
        GameBoyCodegenRun.Run(
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                directory.FullName,
                sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories(libraries),
                sdkLibraryImports: imports),
            maxInstructions);

    // A library of the test's own whose namespaces are physical: its source under the namespace of its import.
    private string Library(string import, string source)
    {
        var library = Directory.CreateDirectory(Path.Combine(directory.FullName, "libraries", import)).FullName;
        Directory.CreateDirectory(Path.Combine(library, "src"));
        File.WriteAllText(Path.Combine(library, "src", "library.rcs"), source);
        File.WriteAllText(
            Path.Combine(library, "retrosharp-library.json"),
            $$"""{ "import": "{{import}}", "rootNamespace": "{{import}}", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/library.rcs"] }""");
        return library;
    }
}
