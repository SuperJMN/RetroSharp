using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class UnionProjectedStaticInterfaceTests
{
    [Fact]
    public void Parses_and_preserves_union_conformances_through_alias_and_generic_specialization()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { pure u8 Value(); }
            struct None : IValue { pure u8 Value() => 0; }
            struct Some : IValue { u8 value; pure u8 Value() => value; }
            type ValueContract = IValue;
            union Option<T>(None, T) : ValueContract where T : IValue;
            Option<Some> current;
            """);
        parsed.Should().Succeed();

        var sourceUnion = Assert.Single(parsed.Value.Unions);
        sourceUnion.Conformances.Should().Equal("ValueContract");

        var lowered = Prepared.Of(parsed.Value).Program;
        var closed = Assert.Single(lowered.Structs, structure =>
            structure.Name.StartsWith("__rs_gen_union_", StringComparison.Ordinal));
        closed.Conformances.Should().BeEmpty();
        closed.TypeParameters.Should().BeEmpty();
    }

    [Fact]
    public void Rejects_a_case_that_does_not_satisfy_each_projected_requirement()
    {
        const string source =
            """
            interface IActor { pure u8 Value(); void Add(u8 amount); }
            struct Good : IActor
            {
                u8 value;
                pure u8 Value() => value;
                void Add(u8 amount) { value += amount; }
            }
            struct Bad { u8 value; }
            union Slot(Good, Bad) : IActor;
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(
            () => Prepared.Of(parsed.Value), DiagnosticCodes.StaticInterfaceViolation, source, "union Slot(Good, Bad) : IActor;");

        error.Message.Should().Contain("Union 'Slot' case 'Bad'")
            .And.Contain("projected interface member")
            .And.Contain("IActor");
    }

    [Theory]
    [InlineData(
        """
        interface IAction { void Apply(ref u8 amount); }
        struct Good : IAction { void Apply(ref u8 amount) { } }
        struct Incompatible : IAction { void Apply(u8 amount) { } }
        union Slot(Good, Incompatible) : IAction;
        """,
        "Incompatible",
        "Apply",
        "no compatible implementation",
        DiagnosticCodes.StaticInterfaceViolation,
        "void Apply(u8 amount) { }")]
    [InlineData(
        """
        interface IValue { pure u8 Read(); }
        struct Good : IValue { pure u8 Read() => 1; }
        struct Impure : IValue { u8 reads; u8 Read() { reads = reads + 1; return reads; } }
        union Slot(Good, Impure) : IValue;
        """,
        "Impure",
        "Read",
        "must be pure",
        DiagnosticCodes.StaticInterfaceViolation,
        "u8 Read() { reads = reads + 1; return reads; }")]
    [InlineData(
        """
        interface IValue { pure u8 Read(); }
        struct Good : IValue { pure u8 Read() => 1; }
        struct Ambiguous : IValue { u8 value; }
        pure u8 Read(this Ambiguous item) => item.value;
        pure u8 Read(this Ambiguous item) => item.value + 1;
        union Slot(Good, Ambiguous) : IValue;
        """,
        "Ambiguous",
        "Read",
        "ambiguous implementations",
        DiagnosticCodes.StaticInterfaceViolation,
        "pure u8 Read(this Ambiguous item) => item.value + 1;")]
    public void Invalid_projected_case_contracts_name_the_union_case_and_member(
        string source,
        string caseType,
        string member,
        string reason,
        string code,
        string located)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(
            () => Prepared.Of(parsed.Value), code, source, located);

        error.Message.Should().Contain("Union 'Slot'")
            .And.Contain($"case '{caseType}'")
            .And.Contain(member)
            .And.Contain(reason);
    }

    [Fact]
    public void Compatible_members_from_two_interfaces_project_once_with_the_strictest_purity()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IValue { u8 Value(); }
            interface IPureValue { pure u8 Value(); }
            struct Small : IValue, IPureValue { u8 value; pure u8 Value() => value; }
            struct Wide : IValue, IPureValue { u16 padding; u8 value; pure u8 Value() => value; }
            union Slot(Small, Wide) : IValue, IPureValue;
            pure u8 Read(Slot slot) => slot.Value();
            """);
        parsed.Should().Succeed();

        var lowered = Prepared.Of(parsed.Value).Program;
        var projection = Assert.Single(lowered.Functions.Where(function =>
            function.IsCompilerGenerated
            && function.Type == "u8"
            && function.Parameters.FirstOrDefault()?.Type == "Slot"));

        projection.IsPure.Should().BeTrue();
        lowered.Interfaces.Should().BeEmpty();
        lowered.Unions.Should().BeEmpty();
        lowered.Functions.Should().ContainSingle(function => function.Name == "Read" && function.IsPure);
    }

    [Fact]
    public void Conflicting_members_from_two_interfaces_name_every_union_case_and_the_signature_difference()
    {
        const string source =
            """
            interface IMutable { void Apply(ref u8 amount); }
            interface IReadOnly { void Apply(u8 amount); }
            struct Small : IMutable { void Apply(ref u8 amount) { amount += 1; } }
            struct Wide : IReadOnly { void Apply(u8 amount) { } }
            union Slot(Small, Wide) : IMutable, IReadOnly;
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(
            () => Prepared.Of(parsed.Value), DiagnosticCodes.StaticInterfaceViolation, source, "union Slot(Small, Wide) : IMutable, IReadOnly;");

        error.Message.Should().Contain("Union 'Slot' case 'Small'")
            .And.Contain("Union 'Slot' case 'Wide'")
            .And.Contain("member 'Apply'")
            .And.Contain("parameter 1 is 'ref u8' in 'IMutable.Apply'")
            .And.Contain("but 'u8' in 'IReadOnly.Apply'");
    }

    [Fact]
    public void Lowers_indexed_query_and_mutation_to_closed_tag_dispatch_and_erases_interfaces()
    {
        var lowered = Lower(
            """
            interface IActor { pure u8 Value(); void Add(u8 amount); }
            struct Small : IActor
            {
                u8 value;
                pure u8 Value() => value;
                void Add(u8 amount) { value += amount; }
            }
            struct Wide : IActor
            {
                u16 padding;
                u8 value;
                pure u8 Value() => value;
                void Add(u8 amount) { value += amount; }
            }
            union Slot(Small, Wide) : IActor;

            inline u8 Main()
            {
                Slot slots[2];
                Small small = { value: 3 };
                Wide wide = { padding: 0x1234, value: 7 };
                slots[0] = small;
                slots[1] = wide;
                u8 index = 1;
                slots[index].Add(2);
                return slots[index].Value();
            }
            """);

        lowered.Interfaces.Should().BeEmpty();
        lowered.Unions.Should().BeEmpty();
        lowered.Structs.Should().OnlyContain(structure => structure.Conformances.Count == 0);
        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().NotContain(parameter => parameter.Type == "IActor");
        lowered.Functions.Should().Contain(function => function.Name == "Main");
    }

    [Fact]
    public void A_projected_union_satisfies_a_closed_generic_constraint()
    {
        var lowered = Lower(
            """
            interface IValue { pure u8 Value(); }
            struct Small : IValue { u8 value; pure u8 Value() => value; }
            struct Wide : IValue { u16 padding; u8 value; pure u8 Value() => value; }
            union Slot(Small, Wide) : IValue;
            pure u8 Read<T>(T value) where T : IValue => value.Value();
            inline u8 Main()
            {
                Slot slot;
                Small small = { value: 9 };
                slot = small;
                return Read<Slot>(slot);
            }
            """);

        lowered.Interfaces.Should().BeEmpty();
        lowered.Unions.Should().BeEmpty();
        lowered.Functions.Should().Contain(function =>
            function.Name.StartsWith("__rs_gen_fn_", StringComparison.Ordinal)
            && function.Parameters.Single().Type == "Slot");
    }


    [Fact]
    public void Interface_storage_diagnostic_recommends_a_named_closed_union()
    {
        const string source =
            """
            interface IActor { void Update(); }
            void Main() { IActor actors[4]; }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();

        var error = DiagnosticAssert.Throws(
            () => Prepared.Of(parsed.Value), DiagnosticCodes.StaticInterfaceViolation, source, "IActor actors[4];");

        error.Message.Should().Contain("runtime interface storage")
            .And.Contain("named closed union");
    }

    [Fact]
    public void Projected_requirements_preserve_ref_parameters_and_read_only_receiver_rules()
    {
        const string source = """
            interface IShift { void Shift(ref u8 amount); }
            struct Left : IShift { u8 value; void Shift(ref u8 amount) { value += amount; } }
            struct Right : IShift { u16 padding; u8 value; void Shift(ref u8 amount) { value += amount; } }
            union Slot(Left, Right) : IShift;
            void ReadOnly(Slot item)
            {
                u8 amount = 1;
                item.Shift(ref amount);
            }
            """;
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        Action validate = () => Prepared.Of(parsed.Value);

        validate.Should().Throw<InvalidOperationException>()
            .WithMessage("*read-only at mutating receiver call*");
    }

    private static ProgramSyntax Lower(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value).Program;
    }
}
