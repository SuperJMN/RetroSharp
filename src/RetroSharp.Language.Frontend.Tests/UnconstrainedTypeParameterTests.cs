namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// A type parameter without a constraint, as C#'s (#2966): a value of it is stored, passed and passed by reference, and
/// nothing else, which the bind judges in the generic's own body, whatever type argument it is later given.
/// </summary>
public sealed class UnconstrainedTypeParameterTests
{
    private const string Declarations = """
        interface IValue { }
        struct Player : IValue { u8 x; }
        struct Box<T> { T value; void Set(T item) { value = item; } void Reset(T item) { Set(item); } }
        struct Holder<T> { T value; u8 tag; }
        union Either<T>(T, Player);
        inline void Keep<Q>(ref Q item) { }
        inline void Pass<Q>(Q item) { }
        inline void Valued<Q>(ref Q item) where Q : IValue { }
        inline void Concrete(ref Player player) { }
        inline Q Same<Q>(Q item) => item;
        inline void Hold<Q>(Q item) { }
        inline void Hold(Player item) { }

        """;

    // Each form that stores, passes or returns a value of the parameter compiles and is specialized for its argument, as
    // does passing it to the one of a name's overloads that takes it (#2956).
    [Fact]
    public void A_value_of_an_unconstrained_type_parameter_is_stored_passed_and_returned()
    {
        var lowered = Prepare(Declarations + """
            inline P Run<P>(ref P player, P other)
            {
                P copy = player;
                ref P same = ref player;
                Holder<P> held = { value: other, tag: 1 };
                let alias = copy;
                P items[2];
                items[0] = alias;
                player = items[1];
                Box<P> box;
                box.value = other;
                box.Set(other);
                Keep(ref player);
                Keep(ref items[0]);
                Keep(item: ref player);
                Pass(item: other);
                Pass(Same(other));
                Same(other);
                Pass<P>(other);
                Hold(other);
                return copy;
            }

            void Main() { Player player; Player other; Run(ref player, other); }
            """);

        lowered.Functions.Should().OnlyContain(function => function.TypeParameters.Count == 0);
    }

    // Any other use is an error at the value, saying what to constrain.
    [Theory]
    [InlineData("player.x = 1;", "player")]
    [InlineData("u8 n = player.x;", "player")]
    [InlineData("other += 1;", "other")]
    [InlineData("other++;", "other")]
    [InlineData("u8 n = other + 1;", "other")]
    [InlineData("if (other == other) { }", "other")]
    [InlineData("u8 n = (u8)other;", "other")]
    [InlineData("Player p = other;", "other")]
    [InlineData("Holder<Player> held = { value: other, tag: 1 };", "other")]
    [InlineData("let copy = (P)0;", "(P)0")]
    [InlineData("other = 0;", "0")]
    [InlineData("Concrete(ref player);", "ref player")]
    [InlineData("Valued(ref player);", "ref player")]
    [InlineData("Either<P> e = other;", "other")]
    [InlineData("return other;", "other")]
    [InlineData("P n = other[0];", "other")]
    [InlineData("other[0] = other;", "other")]
    [InlineData("u8 n = countof(other);", "other")]
    public void Any_other_use_of_an_unconstrained_value_is_an_error_at_it(string statement, string located)
    {
        var source = Declarations + "inline void Run<P>(ref P player, P other) { " + statement + " }\nvoid Main() { Player player; Run(ref player, player); }";

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = thrown.Diagnostics.First();
        diagnostic.Code.Should().Be(DiagnosticCodes.GenericTypeUse);
        source.Substring(diagnostic.Location.Start, diagnostic.Location.Length).Should().Be(located);
        diagnostic.Message.Should().Contain("type parameter 'P', which has no constraint").And.Contain("'where P : I'");
    }

    // A value passed where a function the call names on some target does not take it as of a type parameter is an error,
    // saying why when it is not a type: the call names no one function, or none of its parameters takes the value; an
    // interface's member is such a function.
    [Theory]
    [InlineData("Twin(other);", "passed by reference; constrain 'P'")]
    [InlineData("Raw(other);", "passed by reference; constrain 'P'")]
    [InlineData("Tie(other);", "passed by reference, and the call names no one function here")]
    [InlineData("Pass(other, other);", "passed by reference, and no parameter of the function it names takes it here")]
    [InlineData("user.Use(other);", "passed by reference; constrain 'P'")]
    public void A_value_a_called_function_does_not_take_as_of_its_type_parameter_is_an_error(string statement, string message)
    {
        var source = Declarations + """
            [target("gb")] inline void Twin<Q>(Q item) { }
            [target("nes")] inline void Twin(Player item) { }
            inline void Tie<Q>(Q item) { }
            inline void Tie<R>(R item, u8 n = 0) { }
            inline void Raw(u8 item) { }
            interface IUser { void Use(u8 x) { } }
            struct User : IUser { u8 n; }

            """ + "inline void Run<P, U>(ref P player, P other, ref U user) where U : IUser { " + statement + " }\nvoid Main() { Player player; User user; Run(ref player, player, ref user); }";

        var diagnostic = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source)).Diagnostics.First();

        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length)).Should().Be((DiagnosticCodes.GenericTypeUse, "other"));
        diagnostic.Message.Should().Contain(message);
    }

    // A constrained parameter's members are judged in each instantiation, and an unconstrained one of a class rules its methods.
    [Fact]
    public void A_field_of_an_unconstrained_class_parameter_is_judged_in_the_class()
    {
        var source = Declarations + "struct Holder<T> { T held; u8 Read() { return held.x; } }\nvoid Main() { Holder<Player> h; u8 n = h.Read(); }";

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = thrown.Diagnostics.First();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length)).Should().Be((DiagnosticCodes.GenericTypeUse, "held"));
    }

    private static ProgramSyntax Prepare(string source)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        parsed.Should().Succeed();
        return Prepared.Of(
            parsed.Value,
            whole: new WholeProgram([]) { Documents = [file] }).Program;
    }
}
