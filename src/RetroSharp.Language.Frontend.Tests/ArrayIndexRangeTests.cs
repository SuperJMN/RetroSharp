namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// A constant index outside an array, variable or const, is an error at the index before any backend, naming the array
/// as its author writes it, the index and the length (#2849). A generic's body is judged where it is declared, and again
/// in each instantiation for what depends on its parameters; every arm is judged, as the language's other checks are. An
/// index only the fold makes constant, such as a call's value or a helper's argument, is judged by the same rule at the
/// index as written (#3135).
/// </summary>
public sealed class ArrayIndexRangeTests
{
    private const string Prelude = """
        struct Item { u8 x; }
        struct Bag { u8 items[4]; }
        struct P { u8 a; u8 b; u8 c; u8 d; }
        static class Store { static u8 arr[3]; }
        enum Slot { A, B, C, D }
        const u8 Width = 3;
        const u8 One = 1;
        const u8 Steps[] = [1, 2, 3];
        const u8 Far[] = [5, 1];
        inline void Touch(ref Item item) { item.x = 1; }
        struct Pool<const N> { u8 slots[N]; void Init() { slots[0] = 1; if (N > 1) { slots[1] = 2; } } }
        u8 Zero() => 0;
        u8 Three() => 3;
        u8 Five() => 5;
        u8 Twice(u8 value) => value * 2;
        u8 Size<T>() => sizeof(T);

        """;

    public static TheoryData<string, string, string, string> Outside => new()
    {
        { "", "u8 a[3]; a[5] = 1;", "5", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; u8 v = a[4];", "4", "Index 4 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[6] += 1;", "6", "Index 6 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[7]++;", "7", "Index 7 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[-1] = 1;", "-1", "Index -1 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[1]; a[1] = 1;", "1", "Index 1 is outside array 'a', whose one element is 0." },
        { "", "u8 a[] = [1, 2, 3]; a[9] = 1;", "9", "Index 9 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[Width * 2]; a[Width * 2] = 1;", "Width * 2", "Index 6 is outside array 'a', whose 6 elements are 0..5." },
        { "", "u8 a[3]; a[(u8)Slot.D] = 1;", "(u8)Slot.D", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[countof(a)] = 1;", "countof(a)", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[Far[0]] = 1;", "Far[0]", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[sizeof(P)] = 1;", "sizeof(P)", "Index 4 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[offsetof(P, d)] = 1;", "offsetof(P, d)", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "struct Motion { u8 x; u16 y; } struct Walker { Motion m; bool on; } union Actor(Walker, Slot, u16);\n", "u8 a[3]; a[sizeof(Actor)] = 1;", "sizeof(Actor)", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "struct C { u8 a; u8 b; u8 c; u8 d; }\n", "u8 a[3]; a[sizeof(C)] = 0;", "sizeof(C)", "Index 4 is outside array 'a', whose 3 elements are 0..2." },
        { "struct C { u8 a; u8 b; u8 c; u8 d; } union U(C, Item);\n", "u8 a[3]; a[sizeof(U)] = 0;", "sizeof(U)", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[sizeof(P)]; a[4] = 1;", "4", "Index 4 is outside array 'a', whose 4 elements are 0..3." },
        { "", "u8 a[3]; const u8 Count = countof(a); a[Count] = 1;", "Count", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "const u8 Bytes = sizeof(P);\n", "u8 a[3]; a[Bytes] = 1;", "Bytes", "Index 4 is outside array 'a', whose 3 elements are 0..2." },
        { "", "Store.arr[5] = 1;", "5", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "", "u8 v = Steps[8];", "8", "Index 8 is outside const array 'Steps', whose 3 elements are 0..2." },
        { "", "Bag bag; bag.items[4] = 1;", "4", "Index 4 is outside array 'bag.items', whose 4 elements are 0..3." },
        { "inline void Clear(ref Bag held) { held.items[9] = 0; }\n", "Bag bag; Clear(ref bag);", "9", "Index 9 is outside array 'held.items', whose 4 elements are 0..3." },
        { "", "Bag bag; ref Bag same = ref bag; same.items[8] = 1;", "8", "Index 8 is outside array 'same.items', whose 4 elements are 0..3." },
        { "", "Item items[2]; items[5].x = 1;", "5", "Index 5 is outside array 'items', whose 2 elements are 0..1." },
        { "", "Item items[2]; Touch(ref items[6]);", "6", "Index 6 is outside array 'items', whose 2 elements are 0..1." },
        { "inline void Fill<const N>() { u8 a[N]; a[N] = 1; }\n", "Fill<3>();", "N", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "struct Ring<const N> { u8 slots[N]; void Fill() { slots[N] = 1; } }\n", "Ring<2> ring; ring.Fill();", "N", "Index 2 is outside array 'slots', whose 2 elements are 0..1." },
        { "struct Box<const N> { u8 slots[N]; }\n", "Box<3> box; box.slots[7] = 1;", "7", "Index 7 is outside array 'box.slots', whose 3 elements are 0..2." },
        { "inline void Wipe<const N>() { u8 a[2]; a[5] = 1; }\n", "u8 v = 0;", "5", "Index 5 is outside array 'a', whose 2 elements are 0..1." },
        { "", "u8 a[One]; if (One > 1) { a[1] = 2; }", "1", "Index 1 is outside array 'a', whose one element is 0." },
        { "", "u8 v = One > 1 ? Steps[3] : Steps[0];", "3", "Index 3 is outside const array 'Steps', whose 3 elements are 0..2." },
        { "", "Pool<1> pool; pool.Init();", "1", "Index 1 is outside array 'slots', whose one element is 0." },
        { "struct S { u8 a; u8 b; u8 c; }\n", "u8 b[2]; b[Size<S>()] = 0;", "Size<S>()", "Index 3 is outside array 'b', whose 2 elements are 0..1." },
        { "", "u8 a[3]; u8 v = a[Three()];", "Three()", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[Three() + 1] = 1;", "Three() + 1", "Index 4 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[Twice(Three())] += 1;", "Twice(Three())", "Index 6 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[Three()]++;", "Three()", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "", "u8 a[3]; u8 v = One > 1 ? a[Five()] : 0;", "Five()", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "", "Store.arr[Three()] = 1;", "Three()", "Index 3 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "", "Item items[2]; Touch(ref items[Three()]);", "Three()", "Index 3 is outside array 'items', whose 2 elements are 0..1." },
        { "", "Bag bag; bag.items[Five()] = 1;", "Five()", "Index 5 is outside array 'bag.items', whose 4 elements are 0..3." },
        { "inline void Clear(ref Bag held) { held.items[Five()] = 0; }\n", "Bag bag; Clear(ref bag);", "Five()", "Index 5 is outside array 'held.items', whose 4 elements are 0..3." },
        { "struct Box<const N> { u8 slots[N]; }\n", "Box<3> box; box.slots[Five()] = 1;", "Five()", "Index 5 is outside array 'box.slots', whose 3 elements are 0..2." },
        { "", "u8 v = Steps[Five()];", "Five()", "Index 5 is outside const array 'Steps', whose 3 elements are 0..2." },
        { "", "u8 a[3]; a[Far[Zero()]] = 1;", "Far[Zero()]", "Index 5 is outside array 'a', whose 3 elements are 0..2." },
        { "struct Ring<const N> { u8 slots[N]; void Fill() { slots[Three()] = 1; } }\n", "Ring<2> ring; ring.Fill();", "Three()", "Index 3 is outside array 'slots', whose 2 elements are 0..1." },
        { "inline void Fill<const N>() { u8 a[N]; a[Three()] = 1; }\n", "Fill<2>();", "Three()", "Index 3 is outside array 'a', whose 2 elements are 0..1." },
        { "u8 Fill<const N>() { u8 a[N]; a[Three()] = 1; return a[0]; }\n", "u8 v = Fill<2>();", "Three()", "Index 3 is outside array 'a', whose 2 elements are 0..1." },
        { "inline u8 Bump(u8 i) { Store.arr[i] = 1; return Store.arr[0]; }\n", "u8 v = Bump(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline u8 Bump(u8 i) { Store.arr[i] = 1; return Store.arr[0]; }\n", "u8 v = Bump(5); u8 w = Bump(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "static class Words { static i16 words[3]; }\ni16 W(u8 i) => Words.words[i];\n", "i16 v = W(5);", "i", "Index 5 is outside array 'Words.words', whose 3 elements are 0..2." },
        { "", "Item items[2]; ref Item it = ref items[Three()]; it.x = 1;", "Three()", "Index 3 is outside array 'items', whose 2 elements are 0..1." },
        { "", "Item items[2]; Item other; items[Three()] = other;", "Three()", "Index 3 is outside array 'items', whose 2 elements are 0..1." },
        { "union U(Item, P);\n", "U us[2]; Item one; us[Three()] = one;", "Three()", "Index 3 is outside array 'us', whose 2 elements are 0..1." },
        { "union U(Item, P);\n", "U us[2]; U copied = us[Three()];", "Three()", "Index 3 is outside array 'us', whose 2 elements are 0..1." },
        { "union U(Item, P);\n", "U us[2]; u8 f = 0; bool b = f > 0 && (us[Three()] switch { Item i => i.x, P p => p.a }) == 0;", "Three()", "Index 3 is outside array 'us', whose 2 elements are 0..1." },
        { "inline u8 Get(ref Item it) { it.x = 1; return it.x; }\n", "Item items[2]; u8 v = Get(ref items[Three()]);", "Three()", "Index 3 is outside array 'items', whose 2 elements are 0..1." },
        { "", "u8 a[3]; a[Three()] *= 2;", "Three()", "Index 3 is outside array 'a', whose 3 elements are 0..2." },
        { "struct Ring<const N> { u8 slots[N]; void Scale() { slots[Three()] *= 2; } }\n", "Ring<4> big; big.Scale(); Ring<2> ring; ring.Scale();", "Three()", "Index 3 is outside array 'slots', whose 2 elements are 0..1." },
        { "", "Bag bag; ref u8 b = ref bag.items[Five()]; b = 1;", "Five()", "Index 5 is outside array 'bag.items', whose 4 elements are 0..3." },
        { "union U(Item, P);\n", "U us[2]; switch (us[Three()]) { case Item i { } case P p { } }", "Three()", "Index 3 is outside array 'us', whose 2 elements are 0..1." },
        { "inline void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(i: 5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "void Put(u8 i = 5) { Store.arr[i] = 1; }\n", "Put();", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(Three());", "i", "Index 3 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(Width + 2);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline void Put(u8 i) { Store.arr[i + 1] = 1; }\n", "Put(2);", "i + 1", "Index 3 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(5); Put(1);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "void Show(string s, u8 i) { if (s == \"a\") { Store.arr[i] = 1; } else { Store.arr[0] = 2; } }\n", "Show(\"a\", 5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline u8 Get(u8 i) => Steps[i];\n", "u8 v = Get(5);", "i", "Index 5 is outside const array 'Steps', whose 3 elements are 0..2." },
        { "inline u8 Get(u8 i) => Store.arr[i];\n", "u8 v = Get(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "union U(Item, P);\nstatic class G { static U values[2]; }\ninline pure u8 Read(u8 index) => G.values[index] switch { Item selected => selected.x, P other => other.a };\n", "u8 v = Read(3);", "index", "Index 3 is outside array 'G.values', whose 2 elements are 0..1." },
        { "static class Board { static u8 cells[3]; static void Mark(u8 i) { cells[i] = 1; } }\n", "Board.Mark(5);", "i", "Index 5 is outside array 'cells', whose 3 elements are 0..2." },
        { "struct Row { u8 cells[3]; void Mark(u8 i) { cells[i] = 1; } }\n", "Row row; row.Mark(5);", "i", "Index 5 is outside array 'cells', whose 3 elements are 0..2." },
        { "inline void Put<T>(u8 i) { Store.arr[i] = 1; }\n", "Put<Item>(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline void Inner(u8 j) { Store.arr[j] = 1; }\ninline void Put(u8 i) { Inner(i); }\n", "Put(5);", "j", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "inline void Put(u8 i) { Store.arr[i] = 1; }\ninline void Outer() { Put(5); }\n", "Outer();", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "static class Flags { static bool b; }\ninline void Put(u8 i) { Flags.b = i < 3 && Store.arr[i] == 1; }\n", "Put(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "static class Flags { static u8 v; }\ninline void Put(u8 i) { Flags.v = i < 3 ? Store.arr[i] : 0; }\n", "Put(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "void Put(u8 i, u8 n) { if (i < n) { Store.arr[i] = 1; } }\nvoid Outer(u8 n) { Put(5, n); }\n", "Outer(3); Outer(2);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
        { "static class Flags { static u8 n; }\ninline void Put(u8 i) { while (i >= 3 || Store.arr[i] == 0) { Flags.n = 1; break; } }\n", "Put(5);", "i", "Index 5 is outside array 'Store.arr', whose 3 elements are 0..2." },
    };

    [Theory]
    [MemberData(nameof(Outside))]
    public void A_constant_index_outside_an_array_is_an_error_at_the_index(string declarations, string statement, string located, string message)
    {
        var source = Source(declarations, statement);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Finalize(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length), diagnostic.Message)
            .Should().Be((DiagnosticCodes.ArrayIndexOutOfRange, located, message));
    }

    // An index a call's expansion makes constant is reported at the helper's index with a note at each call of each chain
    // it is judged in, whether that call passes the value or not, as clang notes each instantiation on the way (#3154).
    [Fact]
    public void An_index_a_call_makes_constant_notes_the_calls_it_is_judged_in()
    {
        var source = Source(
            "inline void Put(u8 i) { Store.arr[i] = 1; }\ninline void Outer(u8 k) { Put(k); }\ninline void Wrap() { Put(5); }\n",
            "Outer(5); Wrap();");

        var error = Assert.Throws<CompilerDiagnosticException>(() => Finalize(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length))
            .Should().Be((DiagnosticCodes.ArrayIndexOutOfRange, "i"));
        diagnostic.Notes.Select(note => (source.Substring(note.Location.Start, note.Location.Length), note.Message)).Should().Equal(
            ("Outer(5)", "In this call of 'Outer'."),
            ("Put(k)", "In this call of 'Put'."),
            ("Wrap()", "In this call of 'Wrap'."),
            ("Put(5)", "In this call of 'Put'."));
    }

    // A library helper's body is not the author's to read, so the index it is given is reported at the author's call.
    [Fact]
    public void An_index_a_call_gives_a_library_helper_is_reported_at_the_call()
    {
        var library = new SourceFile("sdk/store.rcs", "static class Lib { static u8 cells[3]; static void Mark(u8 i) { cells[i] = 1; } }") { IsLibrary = true };
        var game = new SourceFile("game.rs", "void Main() { Lib.Mark(5); }");
        var parser = new RetroSharpParser();
        var program = parser.Parse([parser.Read(library), parser.Read(game)]).Value;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepared.Finalized(program, new WholeProgram([]) { Documents = [library, game], Target = "gb" }));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, diagnostic.Location.Document, game.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length))
            .Should().Be((DiagnosticCodes.ArrayIndexOutOfRange, game, "Lib.Mark(5)"));
    }

    // Indexes inside the array compile, in non-generic code, in each instantiation of a generic and where the fold gives
    // the index.
    [Theory]
    [InlineData("", "u8 a[3]; a[2] = 1; u8 v = a[0]; Store.arr[2] = v; Item items[2]; items[1].x = Steps[2]; Bag bag; bag.items[3] = 1;")]
    [InlineData("", "u8 a[sizeof(P)]; a[offsetof(P, d)] = Far[1]; a[countof(a) - 1] = 1;")]
    [InlineData("", "Pool<2> pool; pool.Init();")]
    [InlineData("", "u8 a[3]; a[Three() - 1] = Steps[Twice(1)]; u8 v = a[Size<Item>()]; Bag bag; bag.items[Three()] = Far[Zero()];")]
    [InlineData("union U(Item, P);\n", "Item items[2]; ref Item it = ref items[Three() - 2]; it.x = 1; Item other; items[Three() - 2] = other; u8 a[3]; a[Three() - 1] *= 2; U us[2]; us[Three() - 2] = other; U copied = us[Three() - 2];")]
    [InlineData("inline void Put(u8 i) { Store.arr[i] = 1; }\n", "Put(2);")]
    [InlineData("inline void Put(u8 i) { if (i < 3) { Store.arr[i] = 1; } }\n", "Put(5);")]
    [InlineData("inline void Put(u8 i) { if (i >= 3) { return; } Store.arr[i] = 1; }\n", "Put(5);")]
    [InlineData("void Put(u8 i) { if (i >= 3) { return; } Store.arr[i] = 1; }\n", "Put(5); Put(1);")]
    [InlineData("static class Flags { static u8 n; }\ninline void Fill(u8 i) { while (Flags.n < 9) { if (i >= 3) { break; } Store.arr[i] = 1; Flags.n = Flags.n + 1; } }\n", "Fill(5);")]
    [InlineData("static class Flags { static bool f; }\ninline void Put(u8 i) { if (Flags.f) { return; } else { return; } Store.arr[i] = 1; }\n", "Put(5);")]
    [InlineData("inline void Put(u8 i) { if (i < 3 && Steps[i] == 1) { Store.arr[i] = 1; } }\n", "Put(5);")]
    [InlineData("inline void Put(u8 i) { if (i >= 3 || Steps[i] == 1) { return; } Store.arr[i] = 1; }\n", "Put(5);")]
    [InlineData("static class Flags { static u8 n; }\ninline void Put(u8 i) { while (i < 3 && Store.arr[i] == 0) { Flags.n = 1; } }\n", "Put(5);")]
    [InlineData("inline u8 Get(u8 i) => i < 3 ? Steps[i] : 0;\n", "u8 v = Get(5);")]
    [InlineData("void Show(string s, u8 i) { if (s == \"a\") { Store.arr[i] = 1; } else { Store.arr[0] = 2; } }\n", "Show(\"b\", 5);")]
    [InlineData("void Show(string s, u8 i) { if (s == \"a\") { Store.arr[i] = 1; } else { Store.arr[0] = 2; } }\nvoid Caller(string s) { Show(s, 5); }\n", "Caller(\"b\");")]
    [InlineData("inline void Put(u8 i) { i = 0; Store.arr[i] = 1; }\n", "Put(5);")]
    public void An_index_inside_the_array_compiles(string declarations, string statement)
    {
        var finalize = () => Finalize(Source(declarations, statement));

        finalize.Should().NotThrow();
    }

    // The bind does not judge a variant of a target the build is not for (the tests build for "gb"), which the SDK drops
    // before it finalizes the program.
    [Fact]
    public void A_variant_of_another_target_is_not_judged()
    {
        var source = Source("[target(\"nes\")] void Clear() { u8 a[3]; a[5] = 1; }\n", "u8 v = 0;");

        var prepare = () => Prepared.Of(Parse(source, out var whole), whole);

        prepare.Should().NotThrow();
    }

    // A non-inline function with a compile-time parameter (such as an SDK helper forwarding a compile-time operand) is
    // expanded at every call, so its calls are judged at its callers' expansions rather than standalone where the
    // compile-time parameter is unknown and cannot prune a dead arm.
    [Fact]
    public void A_non_inline_function_with_a_compile_time_parameter_is_judged_at_its_callers()
    {
        var source = Source(
            "extern void Take(u8 kind);\nvoid Put(u8 i) { Store.arr[i] = 1; }\nvoid Forward(u8 kind) { Take(kind); if (kind == 1) { Put(5); } }\n",
            "Forward(0);");
        var frontend = LanguageFrontend.WithCompileTimeParameters(function => function is { IsExtern: true, Name: "Take" } ? ["kind"] : []);
        var parsed = Parse(source, out var whole);
        var binding = LanguageFrontend.Bind(parsed, whole);
        var lowered = LanguageFrontend.LowerAggregates(binding);
        var prepared = frontend.PrepareAuthoredProgram(lowered, binding).Program;

        var finalize = () => frontend.FinalizeGeneratedProgram(prepared, binding);

        finalize.Should().NotThrow();
    }

    private static string Source(string declarations, string statement) => $"{Prelude}{declarations}void Main() {{ {statement} }}";

    private static ProgramSyntax Finalize(string source) => Prepared.Finalized(Parse(source, out var whole), whole).Program;

    private static ProgramSyntax Parse(string source, out WholeProgram whole)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        parsed.Should().Succeed();
        whole = new WholeProgram([]) { Documents = [file], Target = "gb" };
        return parsed.Value;
    }
}
