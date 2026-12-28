namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// A static field of a class is one variable for the whole program, at a fixed address the compiler reserves,
/// starting at zero or at the constant it is declared with (#2618). Each target project derives a sealed class that
/// names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class StaticFieldTests
{
    internal abstract ITargetUnderTest Target { get; }

    // Main and helpers name the fields qualified; the class's own methods name them unqualified. Write is a routine
    // where the target emits one (it runs twice), and Check calls the helper that reads what Write wrote.
    internal const string Program = """
        enum Mode { Idle, Run, Jump }
        struct Vec { u8 x; u8 y; }
        struct Playing { u8 value; }
        struct Complete { u8 bonus; }
        union Phase(Playing, Complete);
        static class Tuning { const u8 Start = 5; }
        struct Bag { u8 items[3]; }
        struct Counter { u8 count; void Inc() { count++; } }
        struct Crew { Counter members[2]; }
        interface IActor { pure u8 Value(); void Update(); }
        struct Crawler : IActor { u8 value; pure u8 Value() => value; void Update() { value += 1; } }
        struct Pool<T, const N> where T : IActor { T slots[N]; void UpdateAll() { for (u8 i in 0..N) { slots[i].Update(); } } }

        // A static field holds what a local holds, and a path or a call goes on through it.
        struct Store
        {
            static Bag bag;
            static Counter counter;
            static Crew crew;
            static Pool<Crawler, 2> pool;
            static u8 size;

            static void Fill()
            {
                bag.items[2] = 6;
                size = countof(bag.items);
                counter.Inc();
                crew.members[0].Inc();
                pool.UpdateAll();
            }
        }

        struct Score
        {
            const u8 Bonus = 3;
            static u8 points = Tuning.Start + Bonus;
            static u16 total = 1000;
            static bool flagged;
            static Mode mode = Mode.Run;
            static Mode before;
            static Vec pos;
            static Vec start = { x: 1, y: 2 };
            static u8 history[4];
            static u8 steps[2] = [4, 6];
            static Phase phase;
            u8 level;

            static void Add(u8 amount) { points += amount; total += amount; }
            void Promote() { level = points; before = mode; flagged = true; mode = Mode.Jump; }
        }

        static class Probe
        {
            static u8 seen;
            static u8 slots;
            static u8 bonus;
            static void Record()
            {
                let read = Score.points;
                seen = read;
                slots = countof(Score.history);
                bonus = Score.phase switch { Playing playing => playing.value, Complete complete => complete.bonus };
            }
        }

        void Write()
        {
            Score.pos.x += 1;
            Score.history[Score.pos.x] = Score.pos.x + 10;
            Score.points |= 0x40;
        }

        void Bump(ref Vec value) { value.y--; }

        void Check() { Probe.Record(); }

        void Main()
        {
            Score.Add(2);
            Write();
            Write();
            Score.points++;
            Score.total--;
            Bump(ref Score.pos);
            Complete complete = { bonus: 7 };
            Score.phase = complete;
            Score score;
            score.Promote();
            Check();
            Store.Fill();
            Store.bag.items[1] = 5;
            Store.bag.items[0] = Store.bag.items[1] + Store.bag.items[2];
            u8 counted = countof(Store.bag.items);
            Store.counter.Inc();
            Store.crew.members[1].Inc();
            Store.pool.slots[1].Update();
            Store.pool.UpdateAll();
            u8 slot = Store.pool.slots[1].Value();
            u8 started = Score.start.y + Score.steps[1];
            u8 done = 1;
            while (true) { }
        }
        """;

    [Fact]
    public void A_static_field_is_one_variable_that_every_function_reads_and_writes()
    {
        var run = Target.RunToDone(Program);

        run.AssertValues(
            "Score::points=75 Score::total=1001 Score::pos.x=2 Score::pos.y=255 Score::history[0]=0 Score::history[1]=11 " +
            "Score::history[2]=12 Score::start.y=2 Score::steps[1]=6 started=8 Score::flagged=1 Score::before=1 Score::mode=2 score.level=75 Probe::seen=75 Probe::slots=4 Probe::bonus=7 " +
            "Store::bag.items[0]=11 Store::bag.items[2]=6 Store::size=3 counted=3 Store::counter.count=2 " +
            "Store::crew.members[0].count=1 Store::crew.members[1].count=1 Store::pool.slots[0].value=2 slot=3");
    }

    // A local named like the class hides it, as in C#: in Main, 'Holder.n' is the local's field, and the functions
    // that see no such local reach the static field. The two are different variables.
    [Fact]
    public void A_local_named_like_the_class_keeps_its_own_fields_apart_from_the_static_field()
    {
        var run = Target.RunToDone("""
            struct Box { u8 n; }
            struct Holder { static u8 n = 7; }
            void Bump() { Holder.n++; }
            u8 Read() => Holder.n;
            void Main()
            {
                Box Holder;
                Holder.n = 2;
                Bump();
                u8 seen = Read();
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("Holder.n=2 Holder::n=8 seen=8");
    }

    // Where a local named like the class hides it, 'A.n' names a field of that local, as it does with no static field.
    [Fact]
    public void A_local_named_like_the_class_hides_its_static_field()
    {
        const string main = "void Main() { u8 A = 2; A.n = 1; while (true) { } }";

        var hidden = DiagnosticAssert.ThrowsCode(() => Target.Compile("struct A { static u8 n; } " + main), DiagnosticCodes.UndeclaredVariable);
        var plain = DiagnosticAssert.ThrowsCode(() => Target.Compile(main), DiagnosticCodes.UndeclaredVariable);

        Assert.Equal(plain.Diagnostics.Single().Message, hidden.Diagnostics.Single().Message);
    }

    // A message names a static field as its author reads it, Class.field, never by the storage the compiler gives it.
    [Theory]
    [InlineData("A.n = 300;", DiagnosticCodes.ConstantOutOfRange, "A.n")]
    [InlineData("A.b = 2;", DiagnosticCodes.BoolConversion, "A.b")]
    public void A_message_names_a_static_field_as_its_author_writes_it(string statement, string code, string field)
    {
        var error = DiagnosticAssert.ThrowsCode(
            () => Target.Compile($"struct A {{ static u8 n; static bool b; }} void Main() {{ {statement} while (true) {{ }} }}"),
            code);

        Assert.Contains($"'{field}'", error.Diagnostics.Single().Message);
        Assert.DoesNotContain("::", error.Diagnostics.Single().Message);
    }

    // A library's static fields take storage only in a program whose compiled code names them (#2878): one that imports
    // the library and never calls into it builds as if the fields were not declared.
    [Fact]
    public void A_library_static_field_the_program_never_names_takes_no_storage_or_code()
    {
        const string fields = """
            struct Vec { u8 x; u8 y; }
            struct Tracker
            {
                static u8 history[8];
                static u16 total = 500;
                static Vec start = { x: 1, y: 2 };
                static bool seen;
                static void Record(u8 x) { history[0] = x; total += x; start.x = x; bool was = seen; if (was) { seen = false; } }
            }
            """;
        const string program = "import Test.Tracker; void Main() { u8 done = 1; while (true) { } }";

        var with = Target.Build(program, libraries: Library("Test.Tracker", fields));
        var without = Target.Build(program, libraries: Library("Test.Tracker", "struct Vec { u8 x; u8 y; } struct Tracker { }"));

        Assert.Equal(without.Variables, with.Variables);
        Assert.Equal(without.CodeBytes, with.CodeBytes);
    }

    // Code a constant condition removes is not compiled, so a field only it names takes no storage (#2878).
    [Fact]
    public void A_static_field_named_only_in_code_a_constant_condition_removes_takes_no_storage()
    {
        var directory = SpriteClippingScenario.AssetDirectory();
        var build = Target.Build("""
            import RetroSharp.Portable2D;
            SpriteAsset Box = Sprite.Asset("box.png", 16, 16);
            struct Vec { u8 x; u8 y; }
            static class Tuning { const bool Debug = false; }
            struct Log
            {
                static u8 lines[16];
                static u8 count;
                static u8 x;
                static bool flag;
                static bool mirrored;
                static Vec at = { x: 3, y: 4 };
                static u8 drained;
                static void Drain() { drained = count; }
            }
            void Note(u8 value)
            {
                if (Tuning.Debug)
                {
                    Log.lines[Log.count] = value;
                    Log.count++;
                    bool raised = Log.flag;
                    Log.at.y = value;
                    Sprite.Draw(Box, Log.x + 1, 24, 0, Log.flag && Log.mirrored);
                    Log.Drain();
                }
            }
            void Main()
            {
                Video.Init();
                Note(1);
                u8 seen = Tuning.Debug ? Log.count : 3;
                while (false) { Log.x = 2; }
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """, directory);

        Assert.DoesNotContain(build.Variables, variable => variable.Name.StartsWith("Log::", StringComparison.Ordinal));
        var run = Target.RunToDone(build);
        run.AssertValues("seen=3");
    }

    // A target substitutes an omitted default at the call, so a field the default names is compiled there.
    [Fact]
    public void A_static_field_named_in_an_omitted_parameter_default_is_kept()
    {
        var run = Target.RunToDone("""
            struct Log { static u8 count = 4; }
            u8 Report(u8 value = Log.count) => value + 1;
            void Main() { u8 seen = Report(); u8 done = 1; while (true) { } }
            """);

        run.AssertValues("Log::count=4 seen=5");
    }

    // Every function reads a static field's type, Main's or not, called or not (#2878).
    [Fact]
    public void A_static_bool_read_into_bool_storage_outside_main_compiles()
    {
        const string library = "struct Gate { static bool open = true; static void Unused() { bool was = open; if (was) { open = false; } } }";
        var run = Target.RunToDone(Target.Build(
            "import Test.Gate; inline bool Read() { bool now = Gate.open; return now; } void Main() { bool seen = Read(); u8 done = 1; while (true) { } }",
            libraries: Library("Test.Gate", library)));

        run.AssertValues("seen=1");
    }

    private static SdkLibraryRegistry Library(string name, string source)
    {
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]);
        Assert.True(registry.TryResolve("RetroSharp.Portable2D", out var portable));
        return new SdkLibraryRegistry([portable!, new SdkLibrary(name, _ => source)]);
    }
}
