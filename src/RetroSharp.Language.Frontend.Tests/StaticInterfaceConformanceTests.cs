using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public class StaticInterfaceConformanceTests
{
    [Fact]
    public void Parses_bodyless_requirements_composition_and_explicit_conformance()
    {
        var result = Parse(
            """
            interface IMovable : IPosition
            {
                void Move(ref Delta delta);
            }

            interface IPosition
            {
                pure i16 X();
            }

            struct Delta { i16 value; }

            class Actor : IMovable
            {
                i16 x;

                void Move(ref Delta amount)
                {
                    x += amount.value;
                }

                pure i16 X() => x;
            }

            void Inspect(IMovable actor, ref IPosition position)
            {
                Delta delta;
                actor.Move(ref delta);
            }
            """);

        result.Should().Succeed();
        result.Value.Interfaces.Select(interfaceSyntax => interfaceSyntax.Name)
            .Should().Equal("IMovable", "IPosition");
        result.Value.Structs.Single(structure => structure.Name == "Actor").Conformances.Should().Equal("IMovable");

        var movable = result.Value.Interfaces[0];
        movable.ComposedInterfaces.Should().Equal("IPosition");
        movable.Methods.Single().Parameters.Single().IsRef.Should().BeTrue();
        result.Value.Interfaces[1].Methods.Single().IsPure.Should().BeTrue();
    }

    [Fact]
    public void Accepts_compatible_diamond_composition()
    {
        Parse(
                """
                interface IRoot { pure i16 Value(); }
                interface ILeft : IRoot { }
                interface IRight : IRoot { }
                interface IDiamond : ILeft, IRight { }
                class Item : IDiamond { pure i16 Value() => 1; }
                """)
            .Should().Succeed();
    }

    // An implementation meets a pure requirement by what its body does (#3415), statements included, without the keyword.
    [Fact]
    public void A_class_conforms_to_a_pure_member_without_writing_pure()
    {
        Parse(
                """
                interface IPosition { pure i16 X(); }
                class Actor : IPosition
                {
                    i16 x;
                    i16 X() { if (x < 0) { return 0; } return x; }
                }
                """)
            .Should().Succeed();
    }

    [Fact]
    public void Accepts_the_same_member_name_on_different_receiver_types()
    {
        Parse(
                """
                interface IValue { pure i16 Value(); }
                class Hero : IValue { pure i16 Value() => 1; }
                class Enemy : IValue { pure i16 Value() => 2; }
                """)
            .Should().Succeed();
    }

    [Theory]
    [InlineData(
        "interface IA : IB { } interface IB : IA { }",
        "cycle")]
    [InlineData(
        "interface IA : IB { pure u8 Value() => 1; } interface IB : IA { } class Item : IA { u8 x; }",
        "cycle")]
    [InlineData(
        "interface IValue { i16 Value(); } class Item : IValue { }",
        "does not implement")]
    [InlineData(
        "interface IValue { i16 Value(); } class Item : IValue { u8 Value() => 1; }",
        "must return 'i16'")]
    [InlineData(
        "interface IMove { void Move(ref i16 value); } class Item : IMove { void Move(i16 value) { } }",
        "parameter 1")]
    [InlineData(
        "interface IValue { pure i16 Value(); } class Item : IValue { i16 reads; i16 Value() { reads = reads + 1; return reads; } }",
        "must be pure")]
    [InlineData(
        "interface IValue { pure i16 Value(); } class Item : IValue { i16 n; i16 Value() { ref i16 r = ref n; r = r + 1; return r; } }",
        "must be pure")]
    [InlineData(
        "interface IA { i16 Value(); } interface IB { u8 Value(); } interface IC : IA, IB { }",
        "incompatible requirements")]
    public void Rejects_invalid_composition_or_conformance(string source, string expectedError)
    {
        var result = Parse(source);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain(expectedError);
    }

    [Fact]
    public void Reports_multiple_diagnostics_in_stable_source_order()
    {
        const string source = """
                              interface IChild : IMissingParent { }
                              class Concrete { }
                              class First : IMissing, IMissing, Concrete { }
                              class Second : IAlsoMissing { }
                              """;
        var expected = string.Join(
            Environment.NewLine,
            "Interface 'IChild' lists unknown interface 'IMissingParent'.",
            "Type 'First' lists unknown interface 'IMissing'.",
            "Type 'First' lists interface 'IMissing' more than once.",
            "Type 'First' cannot inherit concrete class 'Concrete': inheritance requires inherited storage and runtime type metadata; list static interfaces only.",
            "Type 'Second' lists unknown interface 'IAlsoMissing'.");

        var first = Parse(source);
        var second = Parse(source);

        first.IsFailure.Should().BeTrue();
        first.Error.Should().Be(expected);
        second.Error.Should().Be(first.Error);
    }

    [Fact]
    public void Parameter_names_do_not_participate_in_requirement_compatibility()
    {
        Parse(
                """
                interface IA { void Move(i16 x); }
                interface IB { void Move(i16 y); }
                interface IC : IA, IB { }
                class Item : IC { void Move(i16 amount) { } }
                """)
            .Should().Succeed();
    }

    [Theory]
    [InlineData(
        "struct Base { u8 x; } struct Derived : Base { u8 y; }",
        "cannot inherit concrete struct 'Base'")]
    [InlineData(
        "class Base { u8 x; } class Derived : Base { u8 y; }",
        "cannot inherit concrete class 'Base'")]
    [InlineData(
        "interface IChild : Concrete { } struct Concrete { u8 value; }",
        "cannot inherit concrete struct 'Concrete'")]
    [InlineData(
        "struct Item : IMissing { u8 value; }",
        "unknown interface 'IMissing'")]
    [InlineData(
        "interface IValue { i16 Value(); } class Item : IValue, IValue { i16 Value() => 1; }",
        "more than once")]
    [InlineData(
        "interface IValue { i16 Value(); } static class Item : IValue { static i16 Value() => 1; }",
        "has no instance receiver")]
    public void Rejects_non_interface_or_duplicate_base_lists(string source, string expectedError)
    {
        var result = Parse(source);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain(expectedError);
    }

    [Theory]
    [InlineData(
        "interface IValue { i16 Value(); } struct Box { IValue value; }",
        "field 'Box.value'")]
    [InlineData(
        "interface IValue { i16 Value(); } IValue current;",
        "global 'current'")]
    [InlineData(
        "interface IValue { i16 Value(); } IValue Read() { }",
        "may not be returned")]
    [InlineData(
        "interface IValue { i16 Value(); } void Use(IValue value) { IValue local; }",
        "local 'Use.local'")]
    [InlineData(
        "interface IValue { i16 Value(); } void Use(IValue value) { for (IValue item in 0..1) { } }",
        "range variable 'Use.item'")]
    [InlineData(
        "interface IValue { i16 Value(); } extern void Send(IValue value);",
        "no runtime ABI")]
    [InlineData(
        "interface IValue { i16 Value(); } void Use(IValue value = 0) { }",
        "cannot have a default value")]
    [InlineData(
        "interface IValue { i16 Value(); } void Use(ptr<IValue> value) { }",
        "runtime interface storage")]
    [InlineData(
        "interface IValue { } [custom(sizeof(IValue))] void Main() { }",
        "no runtime size")]
    [InlineData(
        "type Value = IValue; interface IValue { } [custom(sizeof(Value))] void Main() { }",
        "no runtime size")]
    [InlineData(
        "type Value = IValue; interface IValue { } enum Values { Current = sizeof(Value) }",
        "no runtime size")]
    public void Rejects_interface_runtime_values(string source, string expectedError)
    {
        var result = Parse(source);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain(expectedError);
    }

    [Fact]
    public void Allows_interface_types_only_as_required_helper_parameters()
    {
        Parse(
                """
                interface IValue { pure i16 Value(); }
                class Item : IValue { pure i16 Value() => 1; }
                pure i16 Sum(IValue left, ref IValue right) => left.Value() + right.Value();
                """)
            .Should().Succeed();
    }

    [Theory]
    [InlineData(
        "interface IA { pure u8 Value() => 1; }\ninterface IB { pure u8 Value() => 2; }\nclass Item : IA, IB { u8 x; }\nvoid Main() { }",
        "class Item : IA, IB { u8 x; }",
        "'IA' and 'IB'")]
    [InlineData(
        "interface IA { pure u8 Value() => 1; }\ninterface IB : IA { pure u8 Value() => 2; }\nclass Item : IB { u8 x; }\nvoid Main() { }",
        "class Item : IB { u8 x; }",
        "'IA' and 'IB'")]
    public void Rejects_two_interfaces_that_give_a_type_bodies_for_one_member(string source, string located, string named)
    {
        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StaticInterfaceViolation, source, located);

        error.Diagnostics.Single().Message.Should().Contain(named).And.Contain("'Value'");
    }

    // An enum is a type of its own, whether a byte or a word stores it (#2438).
    [Theory]
    [InlineData("enum E { P, Q }", "u8")]
    [InlineData("enum E { P = 500, Q = 600 }", "u16")]
    public void An_enum_parameter_does_not_satisfy_an_integer_one(string enumeration, string integer)
    {
        var source = $"{enumeration}\ninterface IKind {{ void Set({integer} v); }}\nclass K : IKind {{ {integer} v; void Set(E e) {{ v = e; }} }}\nvoid Main() {{ K k; k.Set(E.Q); }}";

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StaticInterfaceViolation, source, "void Set(E e) { v = e; }");

        error.Diagnostics.Single().Message.Should().Contain($"parameter 1 must be '{integer}' to satisfy 'IKind.Set', found 'E'");
    }

    [Fact]
    public void A_type_that_writes_a_member_two_interfaces_give_bodies_for_uses_its_own()
    {
        Parse(
                """
                interface IA { pure u8 Value() => 1; }
                interface IB { pure u8 Value() => 2; }
                class Item : IA, IB { pure u8 Value() => 3; }
                void Main() { Item item; u8 v = item.Value(); }
                """)
            .Should().Succeed();
    }

    // A program with no class still lowers its bodies, which call their members through the receiver.
    [Fact]
    public void A_program_whose_only_types_are_structs_takes_bodies()
    {
        Parse(
                """
                interface IValue { pure u8 Read(); pure u8 Twice() => Read() + Read(); }
                struct Hero : IValue { u8 value; }
                pure u8 Read(this Hero hero) => hero.value;
                void Main() { Hero hero; u8 two = hero.Twice(); }
                """)
            .Should().Succeed();
    }

    [Fact]
    public void A_body_reached_through_two_paths_of_a_diamond_is_one_body()
    {
        Parse(
                """
                interface IRoot { pure u8 Read(); pure u8 Twice() => Read() + Read(); }
                interface ILeft : IRoot { }
                interface IRight : IRoot { }
                class Item : ILeft, IRight { pure u8 Read() => 1; }
                void Main() { Item item; u8 v = item.Twice(); }
                """)
            .Should().Succeed();
    }

    // A conformance, or a composition, written through an alias names the alias's interface wherever a body is reached:
    // in a class method, through a value, and in a body of an interface that composes it.
    [Theory]
    [InlineData(
        "interface ICounter { pure u8 Read(); pure u8 Twice() => Read() + Read(); }\ntype Counter = ICounter;\nclass Hero : Counter { u8 value; pure u8 Read() => value; pure u8 Quad() => Twice() + Twice(); }\nvoid Main() { Hero hero; u8 q = hero.Quad(); u8 t = hero.Twice(); }")]
    [InlineData(
        "interface IRead { pure u8 Read(); pure u8 Twice() => Read() + Read(); }\ntype Reads = IRead;\ninterface ICounter : Reads { }\nclass Hero : ICounter { u8 value; pure u8 Read() => value; pure u8 Quad() => Twice() + Twice(); }\nvoid Main() { Hero hero; u8 q = hero.Quad(); }")]
    [InlineData(
        "interface IRead { pure u8 Read(); pure u8 Twice() => Read() + Read(); }\ntype Reads = IRead;\ninterface ICounter : Reads { pure u8 Quad() => Twice() + Twice(); }\nstruct Hero : ICounter { u8 value; }\npure u8 Read(this Hero hero) => hero.value;\nvoid Main() { Hero hero; u8 q = hero.Quad(); }")]
    public void A_body_is_reached_through_an_alias_of_its_interface(string source)
    {
        Parse(source).Should().Succeed();
    }

    [Fact]
    public void Rejects_inline_on_a_member_without_a_body()
    {
        const string source = "interface IValue { inline pure u8 Value(); }";

        DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StaticInterfaceViolation, source, "inline pure u8 Value();");
    }

    // The checks of a bool store and of a let's type, each meeting the body in both types.
    [Theory]
    [InlineData("bool on = Read();")]
    [InlineData("i16 a = -1; u16 b = 1; let w = a + b;")]
    public void An_error_in_a_body_that_two_types_take_is_reported_once(string statements)
    {
        var source = $$"""
                              interface IValue
                              {
                                  pure u8 Read();
                                  void Check() { {{statements}} }
                              }
                              struct Hero : IValue { u8 value; }
                              pure u8 Read(this Hero hero) => hero.value;
                              struct Enemy : IValue { u8 value; }
                              pure u8 Read(this Enemy enemy) => enemy.value;
                              void Main() { Hero hero; Enemy enemy; hero.Check(); enemy.Check(); }
                              """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Diagnostics.Should().ContainSingle();
    }

    [Fact]
    public void A_duplicate_interface_name_is_reported_when_one_declaration_has_bodies()
    {
        const string source = """
                              interface IPos { pure u8 X(); }
                              interface IPos { pure u8 X() => 1; }
                              class Hero : IPos { u8 x; }
                              void Main() { }
                              """;

        Assert.Throws<CompilerDiagnosticException>(() => Prepare(source))
            .Diagnostics.Should().Contain(diagnostic => diagnostic.Code == DiagnosticCodes.DuplicateTypeDeclaration);
    }

    private static ProgramSyntax Prepare(string source) =>
        Prepared.Of(new RetroSharpParser().Parse(source).Value).Program;

    private static Result<ProgramSyntax> Parse(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        if (parsed.IsFailure)
        {
            return Result.Failure<ProgramSyntax>(parsed.Error.Message);
        }

        try
        {
            Prepared.Of(parsed.Value);
            return LanguageFrontend.LowerClasses(LanguageFrontend.Bind(parsed.Value));
        }
        catch (InvalidOperationException exception)
        {
            return Result.Failure<ProgramSyntax>(exception.Message);
        }
    }
}
