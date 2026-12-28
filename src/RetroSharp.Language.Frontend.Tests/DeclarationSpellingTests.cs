using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A message names a type or a static method as its author wrote it. The lowering that gives the name <c>Type::Method</c>
/// records what each name is, so that the spelling reads that record and never splits the name (#2620).
/// </summary>
public sealed class DeclarationSpellingTests
{
    [Fact]
    public void Two_classes_with_a_static_method_of_the_same_name_are_each_spelled_by_their_own_class()
    {
        var spell = Spelling("static class A { static void Reset() { } } static class B { static void Reset() { } }");

        spell("A::Reset").Should().Be("A.Reset");
        spell("B::Reset").Should().Be("B.Reset");
    }

    [Fact]
    public void A_class_whose_name_has_an_underscore_is_spelled_whole_and_not_cut_at_the_underscore()
    {
        var spell = Spelling("static class Big_Pool { static void Make() { } } static class Big { static void Pool() { } }");

        spell("Big_Pool::Make").Should().Be("Big_Pool.Make");
    }

    [Fact]
    public void Two_types_with_the_same_authored_name_after_composition_are_spelled_with_their_namespace()
    {
        DeclarationSymbol[] authored =
        [
            new(DeclarationKind.Type, "Game_Effect", "", "Effect", "Game"),
            new(DeclarationKind.Type, "Sdk_Effect", "", "Effect", "RetroSharp.Sdk"),
        ];
        var spell = Spelling("static class Game_Effect { static void Play() { } } static class Sdk_Effect { static void Play() { } }", authored);

        spell("Game_Effect::Play").Should().Be("Game.Effect.Play");
        spell("Sdk_Effect::Play").Should().Be("RetroSharp.Sdk.Effect.Play");
    }

    [Fact]
    public void A_type_whose_authored_name_is_unique_loses_its_namespace_prefix()
    {
        DeclarationSymbol[] authored = [new(DeclarationKind.Type, "Game_Effect", "", "Effect", "Game")];
        var spell = Spelling("static class Game_Effect { static void Play() { } }", authored);

        spell("Game_Effect::Play").Should().Be("Effect.Play");
    }

    [Fact]
    public void A_specialization_of_a_function_a_namespace_renamed_is_spelled_as_its_author_wrote_it()
    {
        DeclarationSymbol[] declared =
        [
            new(DeclarationKind.Function, "Game_Put", "", "Put", "Game"),
            DeclarationSymbol.Specialization("Game_Put_Mark", "Game_Put"),
            DeclarationSymbol.Specialization("Game_Put_Mark_Coin", "Game_Put_Mark"),
        ];
        var spell = Spelling("u8 Game_Put(u8 a) { return a; } u8 Game_Put_Mark(u8 a) { return a; } u8 Game_Put_Mark_Coin(u8 a) { return a; }", declared);

        spell("Game_Put_Mark").Should().Be("Put");
        spell("Game_Put_Mark_Coin").Should().Be("Put");
    }

    private const string Marks = "struct Mark { u8 v; } struct Sign { u8 w; } struct Box<T> { T item; } ";

    private const string IndexedRef =
        "requires a writable fixed array for indexed ref; 'marks' is read-only.";

    // A specialization is named as its author writes the declaration it closes: a type with its arguments, each spelled so,
    // a function as its template. The specializers record what each generated name closes, and the spelling reads that
    // record (#2706).
    public static TheoryData<string, string> SpecializationCases => new()
    {
        {
            "static class Engine { static inline u8 Read<T>(ref T s) { return 1; } } " +
            "void Check(Mark marks[2]) { u8 i = 0; u8 seen = Engine.Read(ref marks[i]); } void Main() { Mark marks[2]; Check(marks); }",
            $"Helper 'Engine.Read' parameter 's' {IndexedRef}"
        },
        {
            "struct Holder<T> { T item; inline u8 Read(ref Mark m) { return 1; } } " +
            "void Check(Mark marks[2]) { Holder<Mark> b; Holder<Sign> c; u8 i = 0; u8 seen = b.Read(ref marks[i]); } void Main() { Mark marks[2]; Check(marks); }",
            $"Helper 'Holder<Mark>.Read' parameter 'm' {IndexedRef}"
        },
        {
            "static class Engine { static u8 Peek(Box<Mark> b) { return b.item.v; } } void Main() { Box<Sign> box; u8 seen = Engine.Peek(box); }",
            "Call 'Engine.Peek' does not match static method 'Engine.Peek': parameter 'b' of type 'Box<Mark>' does not take an argument of type 'Box<Sign>'."
        },
        {
            "struct Pair<A, B> { A a; B b; } void Main() { Box<Pair<Mark, Mark>> a; Box<Pair<Mark, Sign>> b; a = b; }",
            "Cannot store 'b', a value of type 'Box<Pair<Mark, Sign>>', in Box<Pair<Mark, Mark>> 'a': only a value of type 'Box<Pair<Mark, Mark>>' stores there."
        },
        {
            "struct Buf<const N> { u8 cells[N]; } void Main() { Buf<2> a; Buf<3> b; a = b; }",
            "Cannot store 'b', a value of type 'Buf<3>', in Buf<2> 'a': only a value of type 'Buf<2>' stores there."
        },
        {
            "union Opt<T>(Mark, T); void Main() { Opt<Mark> a; }",
            "Fixed union 'Opt<Mark>' declares duplicate or equivalent case type 'Mark'; case-to-union conversion would be ambiguous."
        },
        {
            "void Main() { Box<Mark> a; a = Box<Sign> { }; }",
            "Cannot store 'Box<Sign> { ... }', a value of type 'Box<Sign>', in Box<Mark> 'a': only a value of type 'Box<Mark>' stores there. Build one, such as Box<Mark> { ... }, instead."
        },
        {
            "struct Big<T> { T a; u8 b; } void Main() { Big<Mark> a; Big<Mark> b; a = b; }",
            "'a = b' copies a whole 'Big<Mark>', whose field 'a' is a nested 'Mark'"
        },
        {
            "void Main() { u8 x = 4 / (sizeof(Box<Mark>) - 1); }",
            "'4 / (sizeof(Box<Mark>) - 1)' divides by the constant zero in function 'Main'."
        },
        {
            "static class Engine { static u8 Div<T>(ref T s) { const u8 z = 0; return 4 / z; } } " +
            "void Main() { Mark mark; u8 seen = Engine.Div(ref mark); }",
            "'4 / z' divides by the constant zero in function 'Engine.Div'."
        },
        {
            "interface IItem { u8 Value(); } struct Coin : IItem { u8 v; u8 Value() { return v; } } " +
            "static class Engine { static inline u8 Read(ref IItem s) { return s.Value(); } } " +
            "void Check(Coin marks[2]) { u8 i = 0; u8 seen = Engine.Read(ref marks[i]); } void Main() { Coin coins[2]; Check(coins); }",
            $"Helper 'Engine.Read' parameter 's' {IndexedRef}"
        },
        {
            // The helper closed over its interface parameter closes the one closed over T in turn.
            "interface IItem { u8 Value(); } struct Coin : IItem { u8 v; u8 Value() { return v; } } " +
            "static class Engine { static u8 Put<T>(ref T s, ref IItem item) { Mark m; m = Mark { z: 1 }; return item.Value(); } } " +
            "void Main() { Mark mark; Coin coin; u8 seen = Engine.Put(ref mark, ref coin); }",
            "The initializer in 'm = Mark { ... }' in function 'Engine.Put' has no field named 'z'"
        },
    };

    [Theory]
    [MemberData(nameof(SpecializationCases))]
    public void A_message_names_a_specialization_as_its_author_wrote_it(string source, string message)
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile("game.rcs", Marks + source));
        parsed.Should().Succeed();

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepared.Finalized(parsed.Value));

        error.Message.Should().Contain(message);
    }

    [Fact]
    public void A_costly_copy_warning_names_a_specialized_type_as_its_author_wrote_it()
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile(
            "game.rcs",
            "struct Big<const N> { u8 a; u8 b; u8 c; u8 d; u8 e; u8 f; u8 g; u8 h; u8 i; u8 j; u8 k; u8 l; u8 m; u8 n; u8 o; u8 p; u8 q; } " +
            "void Main() { Big<2> a; Big<2> b; b.a = 3; a = b; b.b = a.a; }"));
        parsed.Should().Succeed();

        var warning = Assert.Single(Prepared.Of(parsed.Value).Warnings);

        warning.Message.Should().Contain("'a = b' in function 'Main' copies 17 bytes of 'Big<2>'");
    }

    private static Func<string, string> Spelling(string source, IReadOnlyList<DeclarationSymbol>? declared = null)
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile("game.rcs", source + " void Main() { }"));
        parsed.Should().Succeed();
        var program = LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(declared is null ? parsed.Value : parsed.Value.With(declarations: declared)));
        return LanguageFrontend.FunctionSpelling(program.Functions, program.Structs, program.Declarations);
    }
}
