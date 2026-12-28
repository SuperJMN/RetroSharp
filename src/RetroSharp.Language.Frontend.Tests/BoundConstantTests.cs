using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The bind's evaluator gives countof the program's one value (#3110), and sizeof, offsetof and an element of a const array
/// the value the fold gives them (#3109), each read through the bind's symbols, so a check at the bind reads the constants a later stage folds. A union
/// takes its tag and its largest case, by the rule its lowering lays it out by (#3127); a class its instance fields, as
/// the struct its lowering makes of it (#3130). A generic struct, class or union instance is laid out through its
/// arguments, and one the specializer refuses, because it holds itself or expands without end, has none (#3113).
/// </summary>
public sealed class BoundConstantTests
{
    private const string Declarations = """
        struct P { u8 a; u8 b; u8 c; u8 d; }
        enum Kind { Rock, Paper }
        enum Wide { Low, High = 300 }
        struct Q { u16 w; P p; Kind k; Wide e; }
        struct Pair<T> { T a; T b; }
        struct Bag { u8 items[4]; }
        class Store { static u8 arr[3]; }
        class Box<const N> { u8 slots[N]; }
        class Pool { u8 slots[2]; u8 Count() => countof(slots); }
        static class Fixed { static u8 n; }
        class Duo<T> { T a; T b; }
        class Mix { const u8 K = 1; static u8 s; u8 a; u16 b; u8 c; u8 Get() => c; }
        union Shape(Dot, Line);
        union Either<T>(T, Line);
        union Grows<T>(Grower<T>, u8);
        struct Grower<T> { Grows<Pair<T>> g; }
        struct Dot { u8 x; }
        struct Line { u8 x; u8 y; }
        struct Hold { u8 x; Pair<P> pair; }
        struct Tagged<T> { u8 n; }
        struct Marked { u8 id; Shape shape; }
        struct Holder { Pool pool; }
        interface IThing { u8 Id(); }
        const u8 Steps[] = [5, 1];
        const u8 Pad[4] = [1];
        const bool Flags[] = [false, true];
        const Kind Order[] = [Kind.Paper];
        const u8 Own[3] = [0, 0, countof(Own)];
        struct One<T> { T t; }
        struct Two<A, B> { A a; B b; }
        struct Row<const N> { u8 cells[N]; u8 tag; }
        struct Node<T> { ptr<Node<T>> next; T v; }
        struct Tg<T> { u8 n; }
        struct Cell<T> { T v; }
        struct W { Tg<Cell<W>> t; u8 z; }
        struct Wrapped<T> { One<T> o; One<Pair<T>> p; }

        """;

    public static TheoryData<string, string, object?> Values => new()
    {
        { "u8 a[3];", "countof(a)", 3 },
        { "", "countof(Steps)", 2 },
        { "", "Steps[0]", 5 },
        { "", "Pad[3]", 0 },
        { "", "Flags[1]", true },
        { "", "Order[0]", 1 },
        { "u8 counts[(u8)Kind.Paper + 1];", "countof(counts)", 2 },
        { "", "sizeof(P)", 4 },
        { "", "offsetof(P, d)", 3 },
        { "", "sizeof(Q)", 9 },
        { "", "offsetof(Q, e)", 7 },
        { "", "Own[2]", 3 },
        { "u8 a[sizeof(P)];", "countof(a)", 4 },
        { "Bag bag;", "countof(bag.items)", 4 },
        { "", "countof(Bag.items)", 4 },
        { "", "countof(Store.arr)", 3 },
        { "Box<3> box;", "countof(box.slots)", 3 },
        { "u8 a[3];", "countof(a) + Steps[1] * sizeof(u16)", 5 },
        { "", "sizeof(Shape)", 3 },
        { "", "sizeof(Either<P>)", 5 },
        { "", "sizeof(Marked)", 4 },
        { "", "offsetof(Marked, shape)", 1 },
        { "", "sizeof(Grows<Dot>)", null },
        // Each kind of type the pipeline measures has its size at the bind: a scalar, a pointer (Node), an enum (Q), a
        // struct, a union, a class, a static class, each generic one through its arguments; an interface has none.
        { "", "sizeof(u16)", 2 },
        { "", "sizeof(Pool)", 2 },
        { "", "sizeof(Holder)", 2 },
        { "", "sizeof(Store)", 0 },
        { "", "sizeof(Fixed)", 0 },
        { "", "sizeof(Mix)", 4 },
        { "", "offsetof(Mix, c)", 3 },
        { "", "sizeof(Duo<P>)", 8 },
        { "", "sizeof(Box<3>)", 3 },
        { "", "sizeof(Either<Pool>)", 3 },
        { "", "sizeof(IThing)", null },
        { "", "sizeof(Tagged<P>)", 1 },
        { "", "sizeof(Pair<P>)", 8 },
        { "", "offsetof(Pair<P>, b)", 4 },
        { "", "sizeof(Hold)", 9 },
        { "", "offsetof(Hold, pair)", 1 },
        { "", "sizeof(Pair<Pair<P>>)", 16 },
        { "", "sizeof(Two<Dot, Two<One<Dot>, Dot>>)", 3 },
        { "", "sizeof(Row<4>)", 5 },
        { "", "offsetof(Row<4>, tag)", 4 },
        { "", "sizeof(Node<Dot>)", 3 },
        { "", "sizeof(W)", 2 },
        { "", "sizeof(Wrapped<Dot>)", 3 },
    };

    [Theory]
    [InlineData("static class Limits { const Big = 300; } enum Far { Away = Limits.Big, Next = Far.Away + 1 }", "sizeof(Far)", 2)]
    [InlineData("enum Far { Away = 1000, Near = K, Target = 5 } const K = Far.Target;", "sizeof(Far)", 2)]
    [InlineData("const Big = 3; enum Far { Away = Big, Next = Far.Away + 1 } struct Holder { Far f; u8 k; }", "sizeof(Holder)", 2)]
    [InlineData("static class Limits { const Big = 300; } enum Far { Away = Limits.Big, Next = Far.Away + 1 } struct Holder { Far f; u8 k; }", "sizeof(Holder)", 3)]
    public void Enum_storage_at_the_bind_handles_class_constants_forward_references_and_struct_fields(string declarations, string expression, int expected)
    {
        var (binding, probe) = Probe($"{declarations}\nvoid Main() {{ let probe = {expression}; }}");

        Assert.Equal(expected, binding.ValueOf(probe));
    }

    [Fact]
    public void Pre_layout_enum_storage_does_not_poison_size_dependent_constants_in_the_bind()
    {
        var program = Parse("""
            struct S { u8 a; u8 b; u8 c; }
            const N = sizeof(S);
            enum Sized { Q = N * 100 }
            void Main()
            {
                let sizedBytes = sizeof(Sized);
                let nValue = N;
            }
            """);
        var binding = LanguageFrontend.Bind(program);

        ExpressionSyntax Of(string name) =>
            SyntaxNodes.Of<DeclarationSyntax>(program).Single(declaration => declaration.Name == name).Initialization.Value;

        Assert.Equal(1, binding.ValueOf(Of("sizedBytes")));
        Assert.Equal(3, binding.ValueOf(Of("nValue")));
    }

    [Fact]
    public void Pre_layout_enum_storage_resolves_type_aliases_on_constant_annotations()
    {
        var (binding, probe) = Probe("""
            type Small = byte;
            const Small A = 200;
            const Small B = A + 100;
            enum Wrapped { X = B }
            void Main() { let probe = sizeof(Wrapped); }
            """);

        Assert.Equal(1, binding.ValueOf(probe));
    }

    [Fact]
    public void Valuing_a_wide_enum_member_before_storage_is_queried_keeps_word_storage()
    {
        var program = Parse("""
            enum SelfWide { First = 300, Second = SelfWide.First + 1 }
            void Main() { let size = sizeof(SelfWide); }
            """);
        var binding = LanguageFrontend.Bind(program);
        var size = SyntaxNodes.Of<DeclarationSyntax>(program).Single(declaration => declaration.Name == "size").Initialization.Value;

        Assert.Equal(301, binding.ValueOf(program.Enums[0].Members[1]));
        Assert.Equal(2, binding.ValueOf(size));
        Prepared.Finalized(binding);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void The_bind_gives_each_form_the_value_the_fold_gives_it(string locals, string expression, object? value)
    {
        var (binding, probe) = Probe(Declarations + $"void Main() {{ {locals} let probe = {expression}; }}");

        Assert.Equal(value, binding.ValueOf(probe));
    }

    // A field named in a method of its class is the class's own; its length is read where its class declares it.
    [Fact]
    public void A_field_named_in_a_method_of_its_class_has_its_declared_length()
    {
        var program = Parse(Declarations + "void Main() { }");

        Assert.Equal(2, LanguageFrontend.Bind(program).ValueOf(Returned(program, "Count")));
    }

    // Under a substitution, a const type parameter stands for its value and a type parameter for its type, as clang
    // substitutes a template's parameters: the length of a field the class declares with it is the value its arguments
    // give, and sizeof the size of its type.
    [Fact]
    public void A_type_parameter_has_its_argument_under_a_substitution()
    {
        var program = Parse("""
            class Pool<const N> { u8 slots[N]; u8 Count() => countof(slots) + N; }
            u8 Size<T>() => sizeof(T);
            struct Pair<T> { T a; T b; }
            u8 Twice<T>() => sizeof(Pair<T>);
            void Main() { Pool<2> pool; let probe = pool; }
            """);
        var binding = LanguageFrontend.Bind(program);
        var pool = program.Classes.Single(type => type.Name == "Pool");
        var size = SyntaxNodes.Of<FunctionSyntax>(program).Single(function => function.Name == "Size");
        var count = Returned(program, "Count");
        var parameter = binding.TypeParametersOf(pool).Single();

        var underPool = binding.Under(new Dictionary<NameSymbol, ResolvedType> { [parameter] = binding.TypeOf(Initializer(program))!.Arguments.Single() });
        var underSize = binding.Under(new Dictionary<NameSymbol, ResolvedType> { [binding.TypeParametersOf(size).Single()] = new ResolvedType("u16", null) });
        var twice = SyntaxNodes.Of<FunctionSyntax>(program).Single(function => function.Name == "Twice");
        var underTwice = binding.Under(new Dictionary<NameSymbol, ResolvedType> { [binding.TypeParametersOf(twice).Single()] = new ResolvedType("u16", null) });

        Assert.Null(binding.ValueOf(count));
        Assert.Equal(4, underPool.ValueOf(count));
        Assert.Null(binding.ValueOf(Returned(program, "Size")));
        Assert.Equal(2, underSize.ValueOf(Returned(program, "Size")));
        Assert.Null(binding.ValueOf(Returned(program, "Twice")));
        Assert.Equal(4, underTwice.ValueOf(Returned(program, "Twice")));
    }

    // A length, an element or a struct's size that reads itself has no value, as a constant that reads itself has none,
    // and neither has a generic struct instance the specializer refuses because it expands without end or holds itself
    // where it is laid out: the fold reports them.
    [Theory]
    [InlineData("struct S { u8 a[countof(S.a)]; }", "", "countof(S.a)")]
    [InlineData("class C { u8 b[countof(b)]; }", "C c;", "countof(c.b)")]
    [InlineData("const u8 Self[] = [Self[0]];", "", "Self[0]")]
    [InlineData("struct A { u8 x; A inner; }", "", "sizeof(A)")]
    [InlineData("struct A { u8 x; A inner; u8 y; }", "", "offsetof(A, y)")]
    [InlineData("struct Box<T> { T v; } struct A { u8 x; Box<A> b; }", "", "sizeof(A)")]
    [InlineData("struct Dot { u8 x; } struct Pair<T> { T a; T b; } struct Wrap<T> { T v; } struct Grow<T> { T v; Wrap<Grow<Pair<T>>> w; }", "", "sizeof(Grow<Dot>)")]
    [InlineData("struct Dot { u8 x; } struct Pair<T> { T a; T b; } struct Grow<T> { T v; Grow<Pair<T>> next; }", "", "sizeof(Grow<Dot>)")]
    [InlineData("struct Dot { u8 x; } struct Pair<T> { T a; T b; } class Grow<T> { T v; Grow<Pair<T>> next; }", "", "sizeof(Grow<Dot>)")]
    [InlineData("struct Dot { u8 x; } struct Pair<T> { T a; T b; } struct L<T> { ptr<L<Pair<T>>> next; T v; }", "", "sizeof(L<Dot>)")]
    [InlineData("struct Pair<T> { T a; T b; } struct Buf<T> { u8 raw[sizeof(Buf<Pair<T>>)]; }", "", "sizeof(Buf<u8>)")]
    [InlineData("struct Tg<T> { u8 n; } struct G<T> { Tg<G<T>> t; }", "", "sizeof(G<u8>)")]
    public void A_length_an_element_or_a_size_that_reads_itself_or_expands_without_end_has_no_value(string declarations, string locals, string expression)
    {
        var (binding, probe) = Probe($"{declarations}\nvoid Main() {{ {locals} let probe = {expression}; }}");

        Assert.Null(binding.ValueOf(probe));
    }

    // An element of a const array outside its length has no value, past the elements its author wrote or not: the
    // check of the index reports it.
    [Theory]
    [InlineData("Pad[4]")]
    [InlineData("Steps[2]")]
    public void An_element_outside_its_const_array_has_no_value(string expression)
    {
        var (binding, probe) = Probe(Declarations + $"void Main() {{ let probe = {expression}; }}");

        Assert.Null(binding.ValueOf(probe));
    }

    private static (NameBinding Binding, ExpressionSyntax Probe) Probe(string source)
    {
        var program = Parse(source);
        return (LanguageFrontend.Bind(program), Initializer(program));
    }

    private static ExpressionSyntax Initializer(ProgramSyntax program) =>
        SyntaxNodes.Of<DeclarationSyntax>(program).Single(declaration => declaration.Name == "probe").Initialization.Value;

    private static ExpressionSyntax Returned(ProgramSyntax program, string function) =>
        SyntaxNodes.Of<FunctionSyntax>(program).Single(each => each.Name == function).Block.Statements.OfType<ReturnSyntax>().Single().Expression.Value;

    private static ProgramSyntax Parse(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error.Message : null);
        return parsed.Value;
    }
}
