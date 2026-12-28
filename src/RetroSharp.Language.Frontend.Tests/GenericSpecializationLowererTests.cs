using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class GenericSpecializationLowererTests
{
    [Fact]
    public void Parses_closed_generic_declarations_constraints_and_explicit_helper_arguments()
    {
        var result = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            interface IReset { void Reset(); }
            struct Pair<T, U> where T : IValue, IReset where U : IValue
            {
                T left;
                U right;
            }
            pure u8 Read<T>(T value) where T : IValue => value.Value();
            inline u8 Main()
            {
                Pair<Hero, Enemy> pair;
                return Read<Hero>(pair.left);
            }
            """);

        result.Should().Succeed();
        var pair = result.Value.Classes.Single();
        pair.TypeParameters.Select(parameter => parameter.Name).Should().Equal("T", "U");
        pair.TypeParameters[0].Constraints.Should().Equal("IValue", "IReset");
        pair.TypeParameters[1].Constraints.Should().Equal("IValue");
        pair.Fields.Select(field => field.Type).Should().Equal("T", "U");

        var read = result.Value.Functions.Single(function => function.Name == "Read");
        read.TypeParameters.Single().Constraints.Should().Equal("IValue");
        var call = result.Value.Functions.Single(function => function.Name == "Main")
            .Block.Statements.OfType<ReturnSyntax>().Single().Expression.Value
            .Should().BeOfType<FunctionCall>().Subject;
        call.WrittenTypeArguments.Select(argument => argument.Type!.Text).Should().Equal("Hero");
    }

    [Fact]
    public void Parses_nested_closers_and_separates_generic_owner_from_method_arguments()
    {
        var result = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct Hero : IValue { }
            struct Enemy : IValue { }
            struct Node<T> where T : IValue { ptr<Node<T>> next; }
            struct Box<T> where T : IValue
            {
                static void Make<U>(T left, U right) where U : IValue { }
            }
            void Main()
            {
                Hero hero;
                Enemy enemy;
                Box<Hero>.Make<Enemy>(hero, enemy);
                u8 shifted = 16 >> 1;
            }
            """);

        result.Should().Succeed();
        var program = LanguageFrontend.LowerClasses(LanguageFrontend.Bind(result.Value));
        program.Structs.Single(structure => structure.Name == "Node").Fields.Single().Type
            .Should().Be("ptr<Node<T>>");
        var call = result.Value.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>().Single().Expression.Should().BeOfType<QualifiedCallSyntax>().Subject;
        call.WrittenOwnerTypeArguments.Select(argument => argument.Type!.Text).Should().Equal("Hero");
        call.WrittenTypeArguments.Select(argument => argument.Type!.Text).Should().Equal("Enemy");
    }

    [Fact]
    public void Generic_alias_declarations_remain_syntax_errors()
    {
        new RetroSharpParser().Parse("type Cell<T> = T;").Should().Fail();
    }

    [Fact]
    public void Closes_one_and_multi_parameter_helpers_by_explicit_arguments_and_unique_inference()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            struct Hero : IValue { u8 value; pure u8 Value() => value; }
            struct Enemy : IValue { u8 value; }
            pure u8 Value(this Enemy enemy) => enemy.value;

            inline pure u8 Read<T>(T item) where T : IValue => item.Value();
            inline pure u8 Add<T, U>(T left, U right) where T : IValue where U : IValue =>
                Read(left) + Read<U>(right);

            inline u8 Main()
            {
                Hero hero;
                Enemy enemy;
                return Add<Hero, Enemy>(hero, enemy) + Add(hero, enemy);
            }
            """).Value;

        var lowered = Prepare(parsed);

        lowered.Functions.Should().NotContain(function => function.TypeParameters.Count != 0);
        lowered.Functions.Should().NotContain(function => function.Name == "Read" || function.Name == "Add");
        var add = lowered.Functions.Single(function =>
            function.Parameters.Select(parameter => parameter.Type).SequenceEqual(["Hero", "Enemy"]));
        add.Parameters.Select(parameter => parameter.Type).Should().Equal("Hero", "Enemy");
        add.IsInline.Should().BeTrue();
        add.IsPure.Should().BeTrue();
        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Where(call => call.Name == add.Name)
            .Should().HaveCount(2);
    }

    // Of the helpers of one name, generic or not, a call takes the one its arguments apply to, an implementation for an
    // interface parameter as well, and one that takes them as they are before one that converts one; a helper whose
    // inferred type argument breaks its constraints does not take the call.
    [Theory]
    [InlineData("F(m, x)", "i16")]
    [InlineData("F(m, o)", "Other")]
    [InlineData("H(m, x)", "u8")]
    [InlineData("G(m, m)", "Mark")]
    [InlineData("C(m, x)", "i16")]
    [InlineData("S(m, x)", "u8")]
    [InlineData("S(x, m)", "Mark")]
    [InlineData("P(m, o)", "Other")]
    public void A_generic_helper_call_takes_the_overload_its_arguments_apply_to_best(string call, string parameterType)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
              interface IKind { pure u8 Kind(); }
              interface IOther { pure u8 Other(); }
              struct Mark : IKind { u8 n; pure u8 Kind() => n; }
              struct Other { u8 a; }
              void F<T>(T k, i16 w) where T : IKind { }
              void F<T>(T k, Other o) where T : IKind { }
              void H<T>(T k, u8 b) where T : IKind { }
              void H<T>(T k, i16 w) where T : IKind { }
              void G<T>(T k, IKind other) where T : IKind { }
              void G<T>(T k, Other o) where T : IKind { }
              void C<T>(T k, u8 b) where T : IOther { }
              void C<T>(T k, i16 w) where T : IKind { }
              void S<T>(T k, u8 b) where T : IKind { }
              void S<T>(u8 b, T k) where T : IKind { }
              void P(Mark k, Other o) { }
              void P<T>(T k, u8 b) where T : IOther { }
              void Main() { Mark m; Other o; u8 x = 2; {{call}}; }
              """).Value;

        var lowered = Prepare(parsed);

        var called = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Single();
        lowered.Functions.Single(function => function.Name == called.Name).Parameters[1].Type.Should().Be(parameterType);
    }

    // A helper that is not generic beats a generic one that takes the call's arguments as well, as in C#.
    [Fact]
    public void A_call_takes_the_helper_that_is_not_generic_beside_a_generic_one_that_takes_it_as_well()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IKind { pure u8 Kind(); }
            struct Mark : IKind { u8 n; pure u8 Kind() => n; }
            void Q(Mark k, u8 b) { }
            void Q<T>(T k, u8 b) where T : IKind { }
            void Main() { Mark m; u8 x = 2; Q(m, x); }
            """).Value;

        var lowered = Prepare(parsed);

        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Single().Name.Should().Be("Q");
    }

    [Fact]
    public void Closes_nested_aggregate_fields_arrays_locals_parameters_results_and_inherited_methods()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            interface IReadable { u8 Read(); }
            struct Hero : IValue { u8 value; pure u8 Value() => value; }
            struct Enemy : IValue { u8 value; }
            pure u8 Value(this Enemy enemy) => enemy.value;

            struct Slot<T> : IReadable where T : IValue
            {
                T value;
                u8 Read() => value.Value();
            }
            struct Pair<T, U> where T : IValue where U : IValue
            {
                Slot<T> left;
                Slot<U> right;
            }
            inline Pair<T, U> Echo<T, U>(Pair<T, U> value)
                where T : IValue where U : IValue => value;

            inline u8 Main()
            {
                Pair<Hero, Enemy> pairs[2];
                Slot<Hero> heroSlot;
                Pair<Hero, Enemy> pair = Echo(pairs[0]);
                return heroSlot.Read();
            }
            """).Value;

        var lowered = Prepare(parsed);

        lowered.Structs.Should().HaveCount(5);
        lowered.Structs.Should().OnlyContain(structure => structure.TypeParameters.Count == 0);
        var pair = lowered.Structs.Single(structure => structure.Fields.Count == 2);
        pair.Fields.Should().OnlyContain(field => lowered.Structs.Any(structure =>
            structure.Name == field.Type && structure.DeclarationKind == AggregateDeclarationKind.Struct));
        var main = lowered.Functions.Single(function => function.Name == "Main");
        main.Block.Statements.OfType<DeclarationSyntax>().First().Type.Should().Be(pair.Name);
        var echo = lowered.Functions.Single(function =>
            function.Parameters.Count == 1
            && function.Parameters[0].Type == pair.Name);
        echo.Type.Should().Be(pair.Name);
        lowered.Functions.Should().OnlyContain(function => function.TypeParameters.Count == 0);
    }

    [Theory]
    [InlineData(
        "interface IValue { } struct Concrete { } struct Box<T> where T : Concrete { T value; }",
        "non-interface constraint 'Concrete'")]
    [InlineData(
        "struct Box<T> where T : IMissing { T value; }",
        "unknown constraint 'IMissing'")]
    [InlineData(
        "interface IValue { } struct Box<T> where T : IValue, IValue { T value; }",
        "constraint 'IValue' more than once")]
    [InlineData(
        "interface IValue { } struct Box<T> where U : IValue { T value; }",
        "Unknown type parameter 'U'")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Box<T> where T : IValue { T value; } void Main() { Box value; }",
        "Illegal open use")]
    [InlineData(
        "interface IValue { } struct Node<T> where T : IValue { T value; } void Main() { u8 size = sizeof(ptr<Node>); }",
        "Illegal open use")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } void Main() { Missing<Hero> value; }",
        "Generic aggregate type 'Missing'")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } void Main() { Hero hero; Missing<Hero>(hero); }",
        "Generic helper 'Missing' is unknown")]
    [InlineData(
        "interface IValue { } struct Box<T> where T : IValue { U value; }",
        "Unknown type parameter 'U'")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Box<T> where T : IValue { T value; } void Main() { Box<Hero, Hero> value; }",
        "expects 1 type argument")]
    [InlineData(
        "interface IValue { } struct Mark : IValue { } u8 Bump(Mark m) => 1; void Main() { Mark m; Bump<Mark>(m); }",
        "Generic helper 'Bump' is unknown")]
    [InlineData(
        "interface IKind { } struct Mark : IKind { } struct Box<U> where U : IKind { U item; } u8 Q<U>(U x, u8 y) where U : IKind => 1; u8 Q<U>(Box<U> b, u8 y) where U : IKind => 2; u8 Tick<T>(T a) where T : IKind => Q<T>(a, a); void Main() { Mark m; Tick(m); }",
        "Call 'Q' does not match any of the 2 declarations of 'Q'")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } inline void Add<T,U>(T a,U b) where T:IValue where U:IValue { } void Main(){ Hero hero; Add<Hero>(hero,hero); }",
        "complete list must contain 2")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Enemy : IValue { } inline void Same<T>(T a,T b) where T:IValue { } void Main(){ Hero hero; Enemy enemy; Same(hero,enemy); }",
        "Cannot infer a unique complete generic type vector")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } inline T Make<T>() where T:IValue { T value; return value; } void Main(){ Hero hero = Make(); }",
        "inference does not use the result type")]
    [InlineData(
        "interface IA { } interface IB { } struct Hero : IA, IB { } inline void Use<T>(T value) where T:IA { } inline void Use<U>(U value) where U:IB { } void Main(){ Hero hero; Use(hero); }",
        "ambiguous between 2 applicable declarations")]
    [InlineData(
        "interface IKind { } struct Mark : IKind { u8 n; } struct Sign : IKind { u8 n; } void Put<T>(this T self, T other) where T : IKind { } void Main() { Mark m; Sign s; m.Put<Sign>(s); }",
        "Call 'Put' does not match receiver method 'Mark.Put': parameter 'self' of type 'Sign' does not take an argument of type 'Mark'")]
    [InlineData(
        "interface IKind { } struct Mark : IKind { u8 n; } struct Sign : IKind { u8 n; } void Put<T>(this T self, T other) where T : IKind { } void Put(this Mark self, Sign other) { } void Main() { Mark m; Sign s; m.Put<Sign>(s); }",
        "Call 'Put' does not match receiver method 'Mark.Put': parameter 'self' of type 'Sign' does not take an argument of type 'Mark'")]
    [InlineData(
        "interface IKind { } struct Lamp { u8 n; } void Bump<T>(this T self, u8 x) where T : IKind { } void Main() { Lamp lamps[2]; Lamp lamp; lamp.Bump(1); }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IKind { } struct Lamp { u8 n; } void Bump<T>(this T self, u8 x) where T : IKind { } void Main() { Lamp lamps[2]; Lamp lamp; lamps[0].Bump(1); }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IKind { } struct Lamp { u8 n; } void Bump<T>(this T self, u8 x) where T : IKind { } void Main() { Lamp lamps[2]; Lamp lamp; Bump(lamp, 1); }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IKind { u8 Kind(); } struct Body { u8 x; } u8 Tag<T>(this T v) where T : IKind => v.Kind() + 1; interface IThing { ref Body Core(); u8 Marked() => Core().Tag(); } struct Rock : IThing { Body body; } ref Body Core(this Rock r) => ref r.body; void Main() { Rock rock; u8 seen = rock.Marked(); }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IValue { } struct Box<T> where T:IValue { T value; } void Main(){ Box<u8> value; }",
        "must be a concrete closed class, struct, or named closed union")]
    [InlineData(
        "interface IValue { } struct A { } struct B { } union Slot(A, B); struct Box<T> where T:IValue { T value; } void Main(){ Box<Slot> value; }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IValue { } struct Hero { } struct Box<T> where T:IValue { T value; } void Main(){ Box<Hero> value; }",
        "does not satisfy the full transitive constraint set")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Node<T> where T:IValue { Node<T> next; } void Main(){ Node<Hero> value; }",
        "recursive or infinite aggregate construction")]
    [InlineData(
        "struct Dot { u8 x; } struct Pair<T> { T a; T b; } struct Grow<T> { T v; Grow<Pair<T>> next; } void Main(){ Grow<Dot> value; }",
        "Unsupported recursive or infinite aggregate construction 'Grow<Pair<Dot>>' in field 'Grow.next'.")]
    [InlineData(
        "struct Dot { u8 x; } struct Pair<T> { T a; T b; } struct Wrap<T> { T v; } union U<T>(Dot, Wrap<U<Pair<T>>>); void Main(){ U<Dot> value; }",
        "Unsupported recursive or infinite union construction 'U<Pair<Dot>>'")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Box<T> where T:IValue { Missing value; } void Main(){ Box<Hero> value; }",
        "otherwise unrepresentable")]
    [InlineData(
        "interface IKind { } struct Lamp { u8 n; } static class Pool { static void Bump<T>(T t) where T : IKind { } } void Main() { Lamp lamp; Pool.Bump(lamp); }",
        "Type argument 'Lamp' for 'T' in helper 'Pool.Bump' does not satisfy")]
    [InlineData(
        "struct Lamp { u8 n; } static class Pool { static u8 Take<T>(T t, u8 n) => n; } u8 Main() { Lamp lamp; return Pool.Take(lamp, lamp); }",
        "Call 'Pool.Take' does not match static method 'Pool.Take': parameter 'n' of type 'u8' does not take an argument of type 'Lamp'")]
    [InlineData(
        "struct Box<T> { T v; static u8 Make() => 1; } void Main() { u8 a = Box<u8>.Make(); }",
        "Type argument 'u8' for 'T' in generic aggregate 'Box' must be a concrete closed class, struct, or named closed union")]
    [InlineData(
        "interface IKind { } struct Rock { u8 v; } struct Box<T> where T : IKind { T v; static u8 Make() => 1; } void Main() { u8 a = Box<Rock>.Make(); }",
        "Type argument 'Rock' for 'T' in generic aggregate 'Box' does not satisfy the full transitive constraint set: IKind.")]
    [InlineData(
        "interface IValue { } static class Bag<T> where T:IValue { }",
        "only fixed-layout restricted classes and structs may be generic")]
    public void Reports_deterministic_actionable_generic_diagnostics(string source, string expected)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        Action lower = () => Prepare(parsed.Value);

        lower.Should().Throw<InvalidOperationException>().WithMessage($"*{expected}*");
    }

    [Theory]
    [InlineData(
        "interface IValue { } struct Box<T> where T : IValue { u8 ok; U value; } void Main() { }",
        DiagnosticCodes.GenericTypeUse,
        "U value;")]
    [InlineData(
        "interface IValue { } struct Node<T> where T : IValue { T value; } void Main() { u8 size = sizeof(ptr<Node>); }",
        DiagnosticCodes.GenericTypeUse,
        "sizeof(ptr<Node>)")]
    [InlineData(
        "interface IValue { } struct Hero { } struct Box<T> where T : IValue { T value; } void Main() { Box<Hero> value; }",
        DiagnosticCodes.GenericTypeArgument,
        "Box<Hero> value;")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Enemy : IValue { } inline void Same<T>(T a, T b) where T : IValue { } void Main() { Hero hero; Enemy enemy; Same(hero, enemy); }",
        DiagnosticCodes.GenericCall,
        "Same(hero, enemy)")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } struct Box<T> : IValue where T : IValue { T value; } inline void Grow<T>(T value) where T : IValue { Box<T> box; Grow(box); } void Main() { Hero hero; Grow(hero); }",
        DiagnosticCodes.GenericRecursion,
        "Grow(box)")]
    [InlineData(
        "struct Box<T> { T v; static u8 Make() => 1; } void Main() { u8 a = Box<u8>.Make(); }",
        DiagnosticCodes.GenericTypeArgument,
        "Box<u8>.Make()")]
    [InlineData(
        "struct Box<T> { T v; static u8 Make() => 1; } type B = Box<u8>; void Main() { u8 a = B.Make(); }",
        DiagnosticCodes.GenericTypeArgument,
        "B.Make()")]
    [InlineData(
        "interface IKind { } struct Rock { u8 v; } struct Box<T> where T : IKind { T v; static u8 Make() => 1; } void Main() { u8 a = Box<Rock>.Make(); }",
        DiagnosticCodes.GenericTypeArgument,
        "Box<Rock>.Make()")]
    public void Locates_each_generic_error_at_the_node_that_causes_it(string source, string code, string located)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        DiagnosticAssert.Throws(() => Prepare(parsed.Value), code, source, located);
    }

    // A struct template and a union template numbered alike in their own lists are two templates: neither is being closed
    // when the other is, nor grows from it.
    [Theory]
    [InlineData("struct S<T> { T v; } struct Dot { u8 x; } union U<T>(Dot, S<T>); void Main(){ U<Dot> u; }")]
    [InlineData("struct S<T> { T v; } struct Dot { u8 x; } struct Pair<T> { T a; T b; } union U<T>(Dot, S<Pair<T>>); void Main(){ U<Dot> u; }")]
    public void A_struct_and_a_union_template_numbered_alike_close_apart(string source)
    {
        var parsed = new RetroSharpParser().Parse(source).Value;

        Action lower = () => Prepare(parsed);

        lower.Should().NotThrow();
    }

    [Fact]
    public void Rejects_recursive_specialization_that_expands_the_type_vector_indefinitely()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct Hero : IValue { }
            struct Box<T> : IValue where T : IValue { T value; }
            inline void Grow<T>(T value) where T : IValue
            {
                Box<T> box;
                Grow(box);
            }
            void Main() { Hero hero; Grow(hero); }
            """).Value;

        var lower = () => Prepare(parsed);

        lower.Should().Throw<InvalidOperationException>().WithMessage("*expands indefinitely*");
    }

    [Fact]
    public void Closes_aliases_to_generic_constructions_without_generic_alias_metadata()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct Hero : IValue { }
            struct Cell<T> where T : IValue { T value; }
            type HeroCell = Cell<Hero>;
            void Main() { HeroCell cell; }
            """).Value;

        var lowered = Prepare(parsed);

        lowered.TypeAliases.Should().BeEmpty();
        var cell = lowered.Structs.Single(structure => structure.Name != "Hero");
        lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>().Single().Type.Should().Be(cell.Name);
    }

    [Fact]
    public void Closes_generic_static_owner_and_method_vectors_independently()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            struct Hero : IValue { pure u8 Value() => 1; }
            struct Enemy : IValue { pure u8 Value() => 2; }
            struct Box<T> where T : IValue
            {
                static inline pure u8 Add<U>(T left, U right) where U : IValue => left.Value() + right.Value();
            }
            inline u8 Main()
            {
                Hero hero;
                Enemy enemy;
                return Box<Hero>.Add<Enemy>(hero, enemy);
            }
            """).Value;

        var lowered = Prepare(parsed);

        var add = lowered.Functions.Single(function => function.Name != "Main" && function.Parameters.Count == 2);
        add.Parameters.Select(parameter => parameter.Type).Should().Equal("Hero", "Enemy");
        add.IsInline.Should().BeTrue();
        add.IsPure.Should().BeTrue();
        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Should().ContainSingle(call => call.Name == add.Name);
    }

    [Fact]
    public void Does_not_infer_a_generic_static_owner_from_method_arguments()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct Hero : IValue { }
            struct Box<T> where T : IValue { static void Put(T value) { } }
            void Main() { Hero hero; Box.Put(hero); }
            """).Value;

        var lower = () => Prepare(parsed);

        lower.Should().Throw<InvalidOperationException>().WithMessage("*Illegal open use of generic owner*");
    }

    [Fact]
    public void Reports_generic_static_owner_arity_separately_from_method_arity()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct Hero : IValue { }
            struct Box<T> where T : IValue { static void Put(T value) { } }
            void Main() { Hero hero; Box<Hero, Hero>.Put(hero); }
            """).Value;

        var lower = () => Prepare(parsed);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*generic owner*supplies 2 type argument(s); expected 1*");
    }

    [Fact]
    public void Preserves_named_default_ref_read_only_pure_inline_and_capture_avoiding_behavior()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IMutable { pure u8 Value(); void Set(u8 amount); }
            struct Counter : IMutable
            {
                u8 value;
                pure u8 Value() => value;
                void Set(u8 amount) { value = amount; }
            }
            inline void Apply<T>(ref T target, u8 amount = target.Value()) where T : IMutable
            {
                u8 supplied = amount;
                target.Set(supplied);
            }
            inline pure u8 Read<T>(T target) where T : IMutable => target.Value();
            void Main()
            {
                Counter counter;
                u8 supplied = 3;
                Apply(amount: supplied, target: ref counter);
                Apply(ref counter);
                u8 observed = Read(counter);
            }
            """).Value;

        var lowered = Prepare(parsed);
        var apply = lowered.Functions.Single(function =>
            function.Parameters.Count == 2 && function.Parameters[0].IsRef);
        apply.IsInline.Should().BeTrue();
        apply.Parameters[0].IsRef.Should().BeTrue();
        apply.Parameters[0].Type.Should().Be("Counter");
        apply.Parameters[1].DefaultValue.HasValue.Should().BeTrue();
        lowered.Functions.Single(function =>
                function.Parameters.Count == 1
                && !function.Parameters[0].IsRef
                && !function.Parameters[0].IsReceiver)
            .IsPure.Should().BeTrue();

        var calls = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Expression)
            .OfType<FunctionCall>()
            .Where(call => call.Name == apply.Name)
            .ToList();
        calls.Should().HaveCount(2);
        var supplied = calls[0].Parameters.ToList();
        supplied[0].Should().BeOfType<NamedArgumentSyntax>().Which.Name.Should().Be("amount");
        supplied[1].Should().BeOfType<NamedArgumentSyntax>().Which.Should().Match<NamedArgumentSyntax>(
            named => named.Name == "target" && named.Expression is RefArgumentSyntax);

        var substituted = LanguageFrontend.ExpandStatementHelper(apply, calls[0], LanguageFrontend.FunctionsByName(lowered));
        var local = substituted.Statements.OfType<DeclarationSyntax>().Single();
        local.Name.Should().NotBe("supplied");
        local.Initialization.Value.Should().BeOfType<IdentifierSyntax>()
            .Which.Identifier.Should().Be("supplied");
    }

    [Fact]
    public void Specialized_non_ref_helper_retains_transitive_read_only_mutation_diagnostic()
    {
        const string source =
            """
            interface IMutable { void Touch(); }
            struct State : IMutable
            {
                u8 value;
                void Touch() { value++; }
            }
            void Forward<T>(T state) where T : IMutable { state.Touch(); }
            void Main() { State state; Forward(state); }
            """;
        var parsed = new RetroSharpParser().Parse(source).Value;
        var error = DiagnosticAssert.Throws(() => Prepare(parsed), DiagnosticCodes.FixedAggregateRefViolation, source, "state.Touch()");

        Assert.Contains("parameter 'state' is read-only", error.Message, StringComparison.Ordinal);
        Assert.Contains("mutating receiver call 'Touch'", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("declare 'ref State state' and pass 'ref state'.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("generic", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("interface", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Accepts_transitive_constraints_and_reuses_equal_closed_constructions()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IBase { pure u8 Value(); }
            interface IDerived : IBase { }
            struct Hero : IDerived { pure u8 Value() => 1; }
            struct Enemy : IBase { pure u8 Value() => 2; }
            struct Cell<T> where T : IBase { T value; }
            inline pure u8 Read<T>(T value) where T : IBase => value.Value();
            inline u8 Main()
            {
                Cell<Hero> first;
                Cell<Hero> second;
                Cell<Enemy> third;
                Hero hero;
                Enemy enemy;
                return Read(hero) + Read<Hero>(hero) + Read(enemy);
            }
            """).Value;

        var lowered = Prepare(parsed);
        var repeated = Prepare(parsed);

        var constructions = lowered.Structs.Where(structure => structure.Name is not "Hero" and not "Enemy").ToList();
        constructions.Should().HaveCount(2);
        constructions.Select(structure => structure.Fields.Single().Type).Should().BeEquivalentTo("Hero", "Enemy");
        constructions.Select(structure => structure.Name).Should().OnlyHaveUniqueItems();
        repeated.Structs.Where(structure => structure.Name is not "Hero" and not "Enemy")
            .Select(structure => structure.Name).Should().Equal(constructions.Select(structure => structure.Name));
        lowered.Functions.Count(function => function.IsInline
            && function.Parameters.Count == 1
            && !function.Parameters[0].IsReceiver).Should().Be(2);
        lowered.Interfaces.Should().BeEmpty();
        lowered.Structs.Should().OnlyContain(structure => structure.Conformances.Count == 0);
    }

    private const string ConstantPoolDeclarations = """
        interface IActor { pure u8 Value(); void Update(); }
        struct Crawler : IActor { u8 value; pure u8 Value() => value; void Update() { value += 1; } }
        struct Pool<T, const N> where T : IActor
        {
            T slots[N];
            void UpdateAll()
            {
                for (u8 i in 0..N)
                {
                    slots[i].Update();
                }
            }
        }
        """;

    [Fact]
    public void Parses_constant_parameters_and_integer_or_named_arguments()
    {
        var result = new RetroSharpParser().Parse(
            ConstantPoolDeclarations + """
            const u8 Capacity = 4;
            static class Limits { const u8 Few = 2; }
            Pool<Crawler, 4> literal;
            Pool<Crawler, Capacity> named;
            Pool<Crawler, Limits.Few> qualified;
            """);

        result.Should().Succeed();
        var program = LanguageFrontend.LowerClasses(LanguageFrontend.Bind(result.Value));
        var pool = program.Structs.Single(structure => structure.Name == "Pool");
        pool.TypeParameters.Select(parameter => (parameter.Name, parameter.IsConst)).Should().Equal(("T", false), ("N", true));
        pool.TypeParameters[1].Constraints.Should().BeEmpty();
        program.TopLevelDeclarations.Select(declaration => declaration.Type)
            .Should().Equal("Pool<Crawler,4>", "Pool<Crawler,4>", "Pool<Crawler,2>");
    }

    [Fact]
    public void Constant_parameters_close_distinct_layouts_and_reuse_equal_values()
    {
        var parsed = new RetroSharpParser().Parse(
            ConstantPoolDeclarations + """
            const u8 Capacity = 4;
            static class Limits { const u8 Few = 2; }
            Pool<Crawler, 4> first;
            Pool<Crawler, 0x04> hex;
            Pool<Crawler, Capacity> named;
            Pool<Crawler, Limits.Few> few;
            const u8 Steps[3] = [1, 2, 3];
            const u8 Counted = countof(Steps);
            Pool<Crawler, Counted> counted;
            type Squad = Pool<Crawler, Counted>;
            Squad aliased;
            const u8 Few = 3;
            Pool<Crawler, Few> shadowed;
            static class Inner { const u8 Few = 2; static Pool<Crawler, Few> own; }
            void Main()
            {
                first.UpdateAll();
                few.UpdateAll();
                counted.UpdateAll();
                u8 big = sizeof(Pool<Crawler, Capacity>);
                u8 small = sizeof(Pool<Crawler, 2>);
            }
            """).Value;

        var lowered = Prepare(parsed);

        var pools = lowered.Structs.Where(structure => structure.Name is not "Crawler" and not "Limits" and not "Inner").ToList();
        pools.Should().HaveCount(3);
        pools.Select(pool => ArrayLength(pool.Fields.Single())).Should().BeEquivalentTo([4, 2, 3]);
        pools.Should().OnlyContain(pool => pool.Fields.Single().Type == "Crawler");
        var declarations = lowered.TopLevelDeclarations.ToDictionary(declaration => declaration.Name, declaration => declaration.Type);
        declarations["hex"].Should().Be(declarations["first"]);
        declarations["named"].Should().Be(declarations["first"]);
        declarations["few"].Should().NotBe(declarations["first"]);
        declarations["shadowed"].Should().Be(declarations["counted"]);
        declarations["aliased"].Should().Be(declarations["counted"]);
        declarations[StaticMemberName.Of("Inner", "own")].Should().Be(declarations["few"]);
        var main = lowered.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<DeclarationSyntax>().ToDictionary(declaration => declaration.Name, declaration => declaration.Initialization.Value);
        main["big"].Should().BeOfType<SizeOfSyntax>().Which.Type.Should().Be(declarations["first"]);
        main["small"].Should().BeOfType<SizeOfSyntax>().Which.Type.Should().Be(declarations["few"]);
        lowered.Functions.Should().NotContain(function => function.TypeParameters.Count != 0);
        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().NotContain(parameter => parameter.Type.Contains('<'));
        var loops = lowered.Functions.SelectMany(function => function.Block.Statements.OfType<RangeForSyntax>()).ToList();
        loops.Select(loop => loop.End).Should().AllBeOfType<ConstantSyntax>();
        loops.Select(loop => ((ConstantSyntax)loop.End).Value).Should().BeEquivalentTo(["4", "2", "3"]);
    }

    // A helper infers its type argument from an element of a generic field's array, here
    // Crawler from game.pool.slots[i], where the field belongs to a class.
    [Fact]
    public void Helpers_infer_from_an_element_of_a_generic_field_of_a_class()
    {
        var parsed = new RetroSharpParser().Parse(
            ConstantPoolDeclarations + """
            inline pure u8 ValueOf<T>(T item) where T : IActor => item.Value();
            struct Game
            {
                Pool<Crawler, 2> pool;
                u8 total;
                void Step(u8 index)
                {
                    total = ValueOf(pool.slots[index]);
                }
            }
            Game game;
            void Main()
            {
                game.Step(1);
            }
            """).Value;

        var lowered = Prepare(parsed);

        lowered.Functions.Should().NotContain(function => function.TypeParameters.Count != 0);
        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().Contain(parameter => parameter.Name == "item" && parameter.Type == "Crawler");
    }

    [Fact]
    public void Helpers_infer_or_receive_constant_arguments()
    {
        var parsed = new RetroSharpParser().Parse(
            ConstantPoolDeclarations + """
            inline pure u8 Capacity<T, const N>(Pool<T, N> pool) where T : IActor => N;
            inline pure u8 Twice<const N>() => N + N;
            inline u8 Main()
            {
                Pool<Crawler, 3> pool;
                return Capacity(pool) + Twice<5>() + Twice<0x05>();
            }
            """).Value;

        var lowered = Prepare(parsed);

        var helpers = lowered.Functions.Where(function => function.Parameters.All(parameter => !parameter.IsReceiver)
                                                          && function.Name is not "Main").ToList();
        helpers.Should().HaveCount(2);
        helpers.Select(helper => helper.Block.Statements.OfType<ReturnSyntax>().Single().Expression.Value)
            .Should().ContainSingle(value => value is ConstantSyntax && ((ConstantSyntax)value).Value.Equals("3"));
        lowered.Functions.Should().NotContain(function => function.TypeParameters.Count != 0);
    }

    [Theory]
    [InlineData("Pool<Crawler> pool;", "expects 2 type argument(s), but received 1")]
    [InlineData("Pool<Crawler, 0> pool;", "is 0; a constant parameter takes a value from 1 to 255")]
    [InlineData("Pool<Crawler, 256> pool;", "is 256; a constant parameter takes a value from 1 to 255")]
    [InlineData("Pool<Crawler, Crawler> pool;", "a type cannot fill a constant parameter")]
    [InlineData("Pool<Crawler, Missing> pool;", "a type cannot fill a constant parameter")]
    [InlineData("Pool<4, 4> pool;", "Constant argument '4' cannot fill type parameter 'T'")]
    [InlineData("const u8 Few = 2; Pool<Few, 4> pool;", "Constant argument 'Few' cannot fill type parameter 'T' in generic aggregate 'Pool'")]
    [InlineData("const u16 Big = 300; Pool<Crawler, Big> pool;", "Constant argument 'Big' for 'N' in generic aggregate 'Pool' is 300")]
    [InlineData("const u16 Big = 300; u8 Count<const N>() => N; u8 Main() => Count<Big>();", "Constant argument 'Big' for 'N' in helper 'Count' is 300")]
    [InlineData("struct Wrap<T> { T v; } struct Holder<const N> { Wrap<N> w; } Holder<2> holder;", "Constant argument 'N' cannot fill type parameter 'T' in generic aggregate 'Wrap'")]
    public void Reports_constant_parameter_argument_diagnostics(string declaration, string expected)
    {
        var parsed = new RetroSharpParser().Parse(ConstantPoolDeclarations + declaration);
        parsed.Should().Succeed();

        Action lower = () => Prepare(parsed.Value);

        lower.Should().Throw<InvalidOperationException>().WithMessage($"*{expected}*");
    }

    [Theory]
    [InlineData(
        "interface IValue { } struct Box<const N> where N : IValue { u8 values[N]; } Box<2> box;",
        "Constant parameter 'N' of generic struct 'Box' cannot have a 'where' constraint")]
    [InlineData(
        "struct Box<const N> { N value; } Box<2> box;",
        "Constant parameter 'N' in generic struct 'Box' is a value and cannot be used as a type")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } union Either<const N>(Hero) : IValue;",
        "cannot declare constant parameter 'N'")]
    public void Reports_constant_parameter_declaration_diagnostics(string source, string expected)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        Action lower = () => Prepare(parsed.Value);

        lower.Should().Throw<InvalidOperationException>().WithMessage($"*{expected}*");
    }

    private static int ArrayLength(StructFieldSyntax field) =>
        int.Parse(((ConstantSyntax)field.ArrayLength.Value).Value.ToString()!, System.Globalization.CultureInfo.InvariantCulture);

    // Every call the syntax holds, at any depth.
    private static IEnumerable<FunctionCall> CallsIn(ISyntax syntax)
    {
        var calls = new List<FunctionCall>();
        new CallCollector(calls).Visit(syntax);
        return calls;
    }

    private sealed class CallCollector(List<FunctionCall> calls) : SyntaxWalker
    {
        protected override void VisitFunctionCall(FunctionCall node)
        {
            calls.Add(node);
            base.VisitFunctionCall(node);
        }
    }

    [Fact]
    public void A_function_specialization_rewrites_stays_where_the_author_wrote_it()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { }
            struct A : IValue { u8 value; }
            struct Box<T> where T : IValue { T item; u8 count; }
            void Main()
            {
                Box<A> box;
                u8 total = 0;
                if (box.count == 0)
                {
                    total = 1;
                }
            }
            """);
        parsed.Should().Succeed();

        var main = Prepare(parsed.Value).Functions.Single(function => function.Name == "Main");

        main.Block.Statements.Select(statement => statement.SourceText()).Should().Equal(
            "Box<A> box;",
            "u8 total = 0;",
            "if (box.count == 0)\n    {\n        total = 1;\n    }");
        var branch = main.Block.Statements.OfType<IfElseSyntax>().Single();
        branch.ThenBlock.Statements.Single().SourceText().Should().Be("total = 1;");
    }

    // A receiver call names the methods of its receiver's type: of a generic class, the specialization for that type,
    // whichever was made last; otherwise the method that type declares, whichever type declared one of its name last.
    // So a helper takes its type argument from that method's result.
    [Theory]
    [InlineData(
        "struct Box<T> where T : IValue { T item; T Get() => item; }",
        "Box<Enemy> enemies; Box<Hero> heroes; return Read(enemies.Get());",
        "Enemy")]
    [InlineData(
        "struct Squad { Hero hero; Hero Get() => hero; } struct Gang { Enemy enemy; Enemy Get() => enemy; }",
        "Squad squads[2]; return Read(squads[0].Get());",
        "Hero")]
    public void A_receiver_call_types_a_helper_argument_by_the_method_of_its_receiver(string declarations, string body, string expected)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IValue { pure u8 Value(); }
            struct Hero : IValue { u8 n; pure u8 Value() => n; }
            struct Enemy : IValue { u8 m; pure u8 Value() => m; }
            {{declarations}}
            inline pure u8 Read<T>(T value) where T : IValue => value.Value();
            inline u8 Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().ContainSingle(parameter => parameter.Name == "value")
            .Which.Type.Should().Be(expected);
    }

    // A receiver method of a generic class is specialized while a helper's result type closes that class; a call to the
    // helper in that method, made before the helper's signature exists, is left untyped as any call of unknown type.
    [Fact]
    public void A_call_to_a_specialization_whose_signature_is_being_closed_compiles()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            struct Hero : IValue { u8 n; pure u8 Value() => n; }
            inline pure u8 Take<T>(T self, Box<Hero> b) where T : IValue => 1;
            struct Box<T> where T : IValue { T item; u8 Peek() => Take(item, Wrap(item)); }
            inline Box<T> Wrap<T>(T v) where T : IValue { Box<T> b; return b; }
            void Main() { Hero h; Wrap(h); }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().ContainSingle(parameter => parameter.Name == "self")
            .Which.Type.Should().Be("Hero");
    }

    // A union case designation is a local of its case type, and a field path is a value of its field's type, so a generic
    // receiver method called on either binds as on a local.
    [Theory]
    [InlineData("State s; K k; u8 r = s switch { Playing playing => playing.n, Paused paused => paused.Pick(k) };")]
    [InlineData("State s; K k; u8 r = s switch { Playing playing => playing.n, Paused paused => paused.Pick<K>(k) };")]
    [InlineData("Game game; K k; u8 r = game.paused.Pick(k);")]
    public void A_generic_receiver_method_on_a_designation_or_a_field_path_binds_as_on_a_local(string body)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IKind { pure u8 Kind(); }
            struct K : IKind { u8 n; pure u8 Kind() => n; }
            struct Playing { u8 n; } struct Paused { u8 m; } union State(Playing, Paused);
            struct Game { Paused paused; }
            inline pure u8 Pick<T>(this Paused p, T x) where T : IKind => p.m + x.Kind();
            void Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().ContainSingle(parameter => parameter.Name == "x")
            .Which.Type.Should().Be("K");
    }

    // A constant argument applies as it is to a parameter whose range holds it, so on a tie the function that is not
    // generic wins, as for any argument both take as it is.
    [Theory]
    [InlineData(
        "inline void Bump<T>(this T self, u8 x) where T : IKind { } inline void Bump(this Lamp self, i16 x) { }",
        "Lamp lamp; lamp.Bump(1);")]
    [InlineData(
        "inline u8 Put<T>(T a, u8 x) where T : IKind => x; inline u8 Put(Lamp a, i16 x) => 2;",
        "Lamp lamp; u8 r = Put(lamp, 5);")]
    public void A_constant_argument_binds_the_function_that_is_not_generic_on_a_tie(string declarations, string body)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IKind { pure u8 Kind(); }
            struct Lamp : IKind { u8 n; pure u8 Kind() => n; }
            {{declarations}}
            void Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().ContainSingle(parameter => parameter.Name == "x")
            .Which.Type.Should().Be("i16");
    }

    // A let has no type until let types exist, after this pass, so a let argument a parameter does not infer from is
    // left to the later checks, as its typed form would be (#2439).
    [Theory]
    [InlineData("Pool<K> pool; let a = A.Y; pool.Put(a);")]
    [InlineData("Pool<K> pools[2]; let a = A.Y; pools[1].Put(a);")]
    public void A_let_argument_to_a_method_of_a_generic_class_instance_compiles_as_its_typed_form(string body)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IKind { pure u8 Kind(); }
            struct K : IKind { u8 n; pure u8 Kind() => n; }
            enum A { X, Y }
            struct Pool<T> where T : IKind { T slot; void Put(A a) { } }
            void Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().ContainSingle(parameter => parameter.Name == "a")
            .Which.Type.Should().Be("A");
    }

    // A call in a generic body takes, for each instantiation, the type arguments the bind gives it under that
    // instantiation's substitution: through a let the body declares, or through a field of a value of a type parameter.
    [Theory]
    [InlineData("let b = a; return Helper(b);", "Bat", "Mob")]
    [InlineData("return Helper(a.pos);", "Spot", "Mark")]
    public void A_call_in_a_generic_body_takes_the_type_arguments_the_bind_gives_each_instantiation(string body, string first, string second)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IKind { pure u8 Kind(); }
            struct Spot : IKind { u8 x; pure u8 Kind() => x; }
            struct Mark : IKind { u8 y; pure u8 Kind() => y; }
            struct Bat : IKind { Spot pos; pure u8 Kind() => 1; }
            struct Mob : IKind { Mark pos; pure u8 Kind() => 2; }
            inline pure u8 Helper<U>(U v) where U : IKind => v.Kind();
            inline u8 Tick<T>(T a) where T : IKind { {{body}} }
            u8 Main() { Bat bat; Mob mob; return Tick(bat) + Tick(mob); }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Functions.SelectMany(function => function.Parameters).Where(parameter => parameter.Name == "v")
            .Select(parameter => parameter.Type).Should().BeEquivalentTo(first, second);
    }

    // Templates of one name are told apart by the declaration each call names, not by their name.
    [Fact]
    public void Each_call_goes_to_the_specialization_of_the_declaration_it_names()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IKind { pure u8 Kind(); }
            struct Bat : IKind { u8 n; pure u8 Kind() => n; }
            struct Box<T> where T : IKind { T item; }
            inline pure u8 Q<T>(T one) where T : IKind => 1;
            inline pure u8 Q<T>(Box<T> boxed) where T : IKind => 2;
            u8 Main() { Bat bat; Box<Bat> box; return Q(bat) + Q(box); }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var box = lowered.Declarations.Single(symbol => symbol is { Kind: DeclarationKind.Specialization, Owner: "Box" }).Lowered;
        var main = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Select(call => call.Name).ToList();
        lowered.Functions.Where(function => main.Contains(function.Name)).SelectMany(function => function.Parameters)
            .Select(parameter => (parameter.Name, parameter.Type)).Should().Contain([("one", "Bat"), ("boxed", box)]);
    }

    // A type's receiver methods of one name are kept apart by their parameters (#2766): the specializations of two
    // generic receiver methods for one receiver, two of one generic receiver method for one receiver, and a receiver
    // method that is not generic beside them each run the calls the bind chose them for, in every form of call. A bare
    // call in a method reaches the receiver functions written for its class (Pick), not those of a type parameter (Put),
    // as C# reaches no extension method so.
    private const string ReceiverOverloads = """
        interface IKind { pure u8 Kind(); }
        struct A : IKind { u8 n; pure u8 Kind() => n; }
        struct B : IKind { u8 n; pure u8 Kind() => n; }
        void Put<T>(this T self, A first) where T : IKind { }
        void Put<T>(this T self, B second) where T : IKind { }
        void Pick<T>(this Mark self, T kind) where T : IKind { }
        void Pick<T>(this Mark self, B last, T kind) where T : IKind { }
        void Put(this Mark self, Mark third) { }
        """;

    [Theory]
    [InlineData("", "Mark m; A a; B b; m.Put(a); m.Put(b); m.Pick(a); m.Pick(b); m.Pick(b, a); m.Put(m);")]
    [InlineData("", "Mark ms[2]; u8 i = 1; A a; B b; ms[i].Put(a); ms[i].Put(b); ms[i].Pick(a); ms[i].Pick(b); ms[i].Pick(b, a); ms[i].Put(ms[0]);")]
    [InlineData("void Go(Mark other, A x, B y) { other.Put(x); other.Put(y); Pick(x); Pick(y); Pick(y, x); Put(other); }", "Mark m; A a; B b; m.Go(m, a, b);")]
    [InlineData("", "Mark m; A a; B b; Put(m, a); Put(m, b); Pick(m, a); Pick(m, b); Pick(m, b, a); Put(m, m);")]
    public void Receiver_methods_of_one_name_on_one_type_each_run_the_calls_bound_to_them(string method, string body)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            {{ReceiverOverloads}}
            struct Mark : IKind { u8 n; pure u8 Kind() => n; {{method}} }
            void Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var functions = lowered.Functions.ToDictionary(function => function.Name);
        lowered.Functions.SelectMany(function => CallsIn(function.Block))
            .Select(call => functions.GetValueOrDefault(call.Name)?.Parameters.Skip(1).FirstOrDefault())
            .Where(parameter => parameter?.Name is "first" or "second" or "kind" or "last" or "third")
            .Select(parameter => (parameter!.Name, parameter.Type))
            .Should().Equal(("first", "A"), ("second", "B"), ("kind", "A"), ("kind", "B"), ("last", "B"), ("third", "Mark"));
    }

    // A call of a receiver template in a generic body that the static interfaces specialize again, for a parameter of an
    // interface type, runs the specialization closed with the type arguments the generic body's instance gives it: an
    // interface is no type argument, so that specialization does not change them.
    [Theory]
    [InlineData("void Use<U>(IKind k, Mark m, U u) where U : IKind { m.Pick(u); u8 z = k.Kind(); }", "Mark m; A a; Use(m, m, a);")]
    [InlineData("struct Box<U> where U : IKind { U item; void Go(IKind k, Mark m) { m.Pick(item); u8 z = k.Kind(); } }", "Mark m; Box<A> b; b.Go(m, m);")]
    public void A_receiver_template_called_in_a_generic_body_with_an_interface_parameter_runs_its_specialization(string declarations, string body)
    {
        var parsed = new RetroSharpParser().Parse(
            $$"""
            interface IKind { pure u8 Kind(); }
            struct A : IKind { u8 n; pure u8 Kind() => n; }
            struct Mark : IKind { u8 n; pure u8 Kind() => n; }
            void Pick<T>(this Mark self, T kind) where T : IKind { u8 x = kind.Kind(); }
            {{declarations}}
            void Main() { {{body}} }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        var functions = lowered.Functions.ToDictionary(function => function.Name);
        lowered.Functions.SelectMany(function => CallsIn(function.Block))
            .Select(call => functions.GetValueOrDefault(call.Name)?.Parameters.Skip(1).FirstOrDefault())
            .Where(parameter => parameter?.Name == "kind")
            .Select(parameter => parameter!.Type)
            .Should().Equal("A");
    }

    // An interface's body that two generic types take is copied to each; the copies compile.
    [Fact]
    public void Copies_of_one_interface_body_on_two_generic_types_compile()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IKind { pure u8 Kind(); }
            interface ITwice { u8 Id(); u8 Twice() => Id() + Id(); }
            struct Bat : IKind { u8 n; pure u8 Kind() => n; }
            struct Pool<T> : ITwice where T : IKind { T slot; u8 Id() => 1; }
            struct Grid<T> : ITwice where T : IKind { T cell; u8 Id() => 2; }
            u8 Main() { Pool<Bat> pool; Grid<Bat> grid; return pool.Twice() + grid.Twice(); }
            """);
        parsed.Should().Succeed();

        var lowered = Prepare(parsed.Value);

        lowered.Declarations.Where(symbol => symbol is { Kind: DeclarationKind.Specialization, Owner: "Pool" or "Grid" }).Should().HaveCount(2);
    }

    // A target constant is its value on the build's target, written in a type or as a call's argument, so a call fills
    // one constant parameter with it and with a literal of that value.
    [Fact]
    public void A_target_constant_is_its_value_on_the_builds_target()
    {
        var file = new SourceFile("game.rs", """
            struct Box<const N> { u8 v; }
            inline Box<N> Make<const N>() { Box<N> b; b.v = N; return b; }
            inline u8 Pair<const N>(Box<N> a, Box<N> b) => a.v + b.v;
            Box<Viewport.Height> written;
            Box<144> literal;
            u8 Main() { let a = Make<Viewport.Height>(); let b = Make<144>(); return Pair(a, b); }
            """);
        var height = new DeclarationSymbol(DeclarationKind.Constant, StaticMemberName.Of("Viewport", "Height"), "Viewport", "Height");
        var definition = new ConstDeclarationSyntax("u8", height.Lowered, new ConstantSyntax("144"));
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(file).Value, new WholeProgram([]) { Documents = [file] }, [height], [definition]);
        var lowered = LanguageFrontend.LowerClasses(binding);

        var program = LanguageFrontend.Default.PrepareAuthoredProgram(lowered.With(constants: [.. lowered.Constants, definition]), binding).Program;

        var declarations = program.TopLevelDeclarations.ToDictionary(declaration => declaration.Name, declaration => declaration.Type);
        declarations["written"].Should().Be(declarations["literal"]);
        program.Declarations.Where(symbol => symbol is { Kind: DeclarationKind.Specialization, Owner: "Make" }).Should().ContainSingle();
    }

    private const string ActorPrelude = """
        interface IActor { }
        struct Inner { u8 x; }
        struct Crawler : IActor { const u8 K = 3; u8 value; Inner inner; }
        struct Drake : IActor { u8 zz; }
        struct Holder<T> { T item; }
        union Slot<T>(T, Inner);

        """;

    // A member written after a value whose type is a type parameter's, or a type over one, is a field of the type argument:
    // each instantiation judges its generic's body, every method of a closed class included, at the member access, with
    // the bind's error and message, naming the function and the type as their author writes them (#2852).
    [Theory]
    [InlineData("void F<T>(T t) where T : IActor { t.zz = 1; }", "Crawler g; F(g);", "t.zz", "'F': 't' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("struct Pool<T, const N> where T : IActor { T slots[N]; void Touch() { slots[0].value = 1; slots[0].zz = 1; } }", "Pool<Crawler, 2> p; p.Touch();", "slots[0].zz", "'Pool.Touch': 'slots[0]' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("struct Pool<T> where T : IActor { T one; u8 Get() => one.zz; }", "Pool<Crawler> p;", "one.zz", "'Pool.Get': 'one' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(T t) where T : IActor { T all[2]; return all[1].zz; }", "Crawler g; u8 v = F(g);", "all[1].zz", "'F': 'all[1]' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(T t) where T : IActor => t.inner.zz;", "Crawler g; u8 v = F(g);", "t.inner.zz", "'F': 't.inner' is a 'Inner', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(T t) where T : IActor { Holder<T> h; return h.item.zz; }", "Crawler g; u8 v = F(g);", "h.item.zz", "'F': 'h.item' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>() where T : IActor { T made; return made.zz; }", "u8 v = F<Crawler>();", "made.zz", "'F': 'made' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("T Same<T>(T t) where T : IActor => t; u8 F<T>(T t) where T : IActor => Same(t).zz;", "Crawler g; u8 v = F(g);", "Same(t).zz", "'F': 'Same(t)' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("struct Pool<T> where T : IActor { T slots[2]; ref T At(u8 i) => ref slots[i]; u8 Get() => At(0).zz; }", "Pool<Crawler> p; u8 v = p.Get();", "At(0).zz", "'Pool.Get': 'At(0)' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(T t, u8 k = t.zz) where T : IActor => k;", "Crawler g; u8 v = F(g);", "t.zz", "'F': 't' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(Slot<T> s) where T : IActor => s switch { T v => v.zz, Inner i => i.x };", "Slot<Crawler> s; u8 v = F(s);", "v.zz", "'F': 'v' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("struct Bag<T> where T : IActor { Slot<T> s; u8 Get() => s switch { T v => v.zz, Inner i => i.x }; }", "Bag<Crawler> b; u8 v = b.Get();", "v.zz", "'Bag.Get': 'v' is a 'Crawler', which declares no field 'zz'.")]
    [InlineData("u8 F<T>(T t) where T : IActor => t.K;", "Crawler g; u8 v = F(g);", "t.K", "'F': 't' is a 'Crawler', which declares no field 'K'.")]
    [InlineData("u8 F<T>(T Crawler) where T : IActor => Crawler.K;", "Crawler g; u8 v = F(g);", "Crawler.K", "'F': 'Crawler' is a 'Crawler', which declares no field 'K'.")]
    [InlineData("u8 F<T>(T t) where T : IActor => t.zz;", "Drake k; Crawler g; u8 v = F(k) + F(g);", "t.zz", "'F': 't' is a 'Crawler', which declares no field 'zz'.")]
    public void A_member_a_type_arguments_value_does_not_declare_is_an_error_at_the_member_access(string declarations, string body, string located, string message)
    {
        var source = $"{ActorPrelude}{declarations}\nvoid Main() {{ {body} }}";

        var error = Assert.Throws<CompilerDiagnosticException>(() => PrepareWhole(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length), diagnostic.Message)
            .Should().Be((DiagnosticCodes.UndeclaredVariable, located, $"Use of undeclared field '{located[(located.LastIndexOf('.') + 1)..]}' in {message}"));
    }

    // A member the type argument declares compiles, and so does a value named like its own type, which names the type's
    // member, inside an instantiated generic. Each instantiation judges its own body: a static or generic method of a
    // closed class that nothing calls is not instantiated, though it shares the class's type parameters.
    [Fact]
    public void A_member_the_type_argument_declares_compiles_in_each_instantiation()
    {
        var source = $$"""
            {{ActorPrelude}}struct Store { const u8 K = 3; u8 x; }
            struct Pool<T> where T : IActor { T one; u8 Get() => one.value; static u8 Peek(T t) => t.zz; u8 Cmp<U>(U u) => one.zz; }
            u8 F<T>(T Crawler) where T : IActor { Store Store; return Store.K + Crawler.value + Crawler.inner.x; }
            void Main() { Crawler g; Pool<Crawler> p; u8 v = F(g) + p.Get(); }
            """;

        var prepare = () => PrepareWhole(source);

        prepare.Should().NotThrow();
    }

    // A value of a type parameter is looked up where it is instantiated, since a function of its argument's type that the
    // constraint does not require is a member there: a call through it that names no member of the argument's type is the
    // bind's error for that instantiation, at the call, as on any other value (#3535).
    [Fact]
    public void A_call_through_a_type_parameters_value_naming_no_member_of_its_argument_is_unknown_where_instantiated()
    {
        const string source = """
                              interface IMark { void Touch(); }
                              struct Mark : IMark { u8 v; void Touch() { } }
                              void Use<T>(T m) where T : IMark { m.Missing(); }
                              void Main() { Mark m; Use(m); }
                              """;

        var error = DiagnosticAssert.Throws(() => PrepareWhole(source), DiagnosticCodes.UnresolvedStaticCall, source, "m.Missing()");

        error.Message.Should().Be("Unknown static or receiver method 'm.Missing'.");
    }

    // An extern has no body to specialize: each type a call gives it is an extern of its own, which the target lowers for
    // that type, with the intrinsic it declares and the storage the helpers handed it by value or by ref.
    [Fact]
    public void An_extern_with_a_type_parameter_is_one_extern_for_each_type_its_calls_give_it()
    {
        var program = PrepareWhole("""
            struct Hero { u8 hearts; }
            struct Chest { u16 gems; bool open; }
            [intrinsic("keep")] extern void keep<T>(u16 at, T storage);
            [intrinsic("take")] extern void take<T>(u16 at, ref T storage);
            void Store<T>(T value) { keep(0, value); }
            void Load<T>(ref T value) { take(0, ref value); }
            void Main() { Hero hero; Chest chest; Store(hero); Store(chest); Load(ref hero); }
            """);

        var externs = program.Functions.Where(function => function.IsExtern).ToArray();
        externs.Should().OnlyContain(function => function.TypeParameters.Count == 0);
        externs.Select(function => $"{((ConstantSyntax)function.Attributes.Single().Arguments.Single()).StringValue} {function.Parameters[1].Type} {function.Parameters[1].IsRef}")
            .Should().BeEquivalentTo("keep Hero False", "keep Chest False", "take Hero True");
        var called = CallsIn(program).Select(call => call.Name).ToHashSet(StringComparer.Ordinal);
        externs.Should().OnlyContain(function => called.Contains(function.Name));
    }

    // A local constant of a generic body has the value each instantiation gives it, read where it is named and as a local
    // array's length, from a type parameter's size and from a const parameter's value alike.
    [Fact]
    public void A_local_constant_of_a_generic_body_has_each_instantiations_value()
    {
        var parsed = new RetroSharpParser().Parse("""
            struct One { u8 a; }
            struct Pair { u8 a; u8 b; }
            u8 Size<T>() { const Bytes = sizeof(T); u8 buf[Bytes]; buf[0] = Bytes; return buf[0]; }
            u8 Twice<const N>() { const M = N + N; u8 buf[M]; buf[0] = M; return buf[0]; }
            u8 Main() => Size<Pair>() + Size<One>() + Twice<2>() + Twice<3>();
            """).Value;

        var program = Prepared.Finalized(parsed).Program;

        program.Functions.Where(function => function.TypeParameters.Count == 0 && function.Name != "Main")
            .Select(function => (
                Length: ((ConstantSyntax)SyntaxNodes.Of<DeclarationSyntax>(function).Single(local => local.ArrayLength.HasValue).ArrayLength.Value).Value.ToString(),
                Stored: ((ConstantSyntax)SyntaxNodes.Of<AssignmentSyntax>(function).Single(store => store.Left is IndexLValue).Right).Value.ToString()))
            .Distinct()
            .Should().BeEquivalentTo([("2", "2"), ("1", "1"), ("4", "4"), ("6", "6")]);
    }

    private static ProgramSyntax PrepareWhole(string source)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value, new WholeProgram([]) { Documents = [file], Target = "gb" }).Program;
    }

    private static ProgramSyntax Prepare(ProgramSyntax program) =>
        Prepared.Of(program).Program;

}
