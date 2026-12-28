using System.Globalization;
using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

// A lowered call, step, function or countof names the node of the bound program it stands for (#2944), which the bind answers
// about: the passes after the bind rebuild them, and each rebuilt node links to the one it was rebuilt from.
public sealed class BoundNodeTests
{
    private const string Source =
        """
        interface IKind
        {
            pure u8 Kind();
            u8 Twice() => Kind() + Kind();
        }

        struct Lamp : IKind { u8 n; pure u8 Kind() => n; }

        struct Pool<T> where T : IKind
        {
            T slot;
            T spares[2];
            static u8 Make() => 1;
            u8 Spares() => countof(spares);
            u8 Peek() => slot.Kind();
            u8 Again() => Peek();
            u8 Put(u8 v) => v;
        }

        u8 Same<T>(T value) where T : IKind => value.Kind();
        u8 Add(u8 a, u8 b) => a + b;

        void Main()
        {
            Lamp lamp;
            Pool<Lamp> pool;
            u8 a = Pool<Lamp>.Make();
            u8 c = pool.Again() + lamp.Twice() + Same<Lamp>(lamp) + pool.Spares();
            u8 d = Add(Pool<Lamp>.Make(), 1) + pool.Put(Pool<Lamp>.Make());
        }
        """;

    [Fact]
    public void A_lowered_call_or_function_names_the_node_the_author_wrote()
    {
        var parsed = new RetroSharpParser().Parse(Source).Value;
        var binding = LanguageFrontend.Bind(parsed);

        var lowered = LanguageFrontend.ExpandInterfaceBodies(LanguageFrontend.LowerAggregates(binding), binding);

        var pool = parsed.Aggregates.Single(type => type.Name == "Pool");
        var make = pool.StaticMethods.Single();
        var again = pool.InstanceMethods.Single(method => method.Name == "Again");
        var twice = parsed.Interfaces.Single().Methods.Single(method => method.Name == "Twice").Body!;
        var main = parsed.Functions.Single(function => function.Name == "Main");
        var writtenMake = SyntaxNodes.Of<QualifiedCallSyntax>(main).First(call => call.Method == "Make");
        var writtenPeek = SyntaxNodes.Of<FunctionCall>(again).Single();

        var loweredMain = lowered.Functions.Single(function => function.Name == "Main");
        binding.BoundNodeOf(loweredMain).Should().BeSameAs(main);
        var loweredMake = SyntaxNodes.Of<FunctionCall>(loweredMain).First(call => call.Name.EndsWith("Make", StringComparison.Ordinal));
        binding.BoundNodeOf(loweredMake).Should().BeSameAs(writtenMake);
        binding.FunctionOf(binding.BoundNodeOf(loweredMake)!).Should().Equal(make);

        // A call whose argument a pass rewrites is rebuilt around it, as a call on a value is.
        binding.BoundNodeOf(SyntaxNodes.Of<FunctionCall>(loweredMain).Single(call => call.Name == "Add")).Should().BeSameAs(SyntaxNodes.Of<FunctionCall>(main).Single(call => call.Name == "Add"));
        binding.BoundNodeOf(SyntaxNodes.Of<QualifiedCallSyntax>(loweredMain).Single(call => call.Method == "Put")).Should().BeSameAs(SyntaxNodes.Of<QualifiedCallSyntax>(main).Single(call => call.Method == "Put"));

        var loweredAgain = lowered.Functions.Single(function => function.Name == "Again");
        binding.BoundNodeOf(loweredAgain).Should().BeSameAs(again);
        var loweredPeek = SyntaxNodes.Of<QualifiedCallSyntax>(loweredAgain).Single();
        binding.BoundNodeOf(loweredPeek).Should().BeSameAs(writtenPeek);

        var copy = lowered.Functions.Single(function => function.Name == "Twice");
        binding.BoundNodeOf(copy).Should().BeSameAs(twice);

        // A countof whose path type lowering respells (spares as the receiver's field).
        var spares = pool.InstanceMethods.Single(method => method.Name == "Spares");
        binding.BoundNodeOf(SyntaxNodes.Of<CountOfSyntax>(lowered.Functions.Single(function => function.Name == "Spares")).Single())
            .Should().BeSameAs(SyntaxNodes.Of<CountOfSyntax>(spares).Single());
    }

    // The check after the aliases are resolved fails the preparation of a call or function the resolution rebuilt
    // without its link.
    [Fact]
    public void A_call_and_a_function_written_through_a_type_alias_prepare()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            interface IKind { pure u8 Kind(); }
            struct Lamp : IKind { u8 n; pure u8 Kind() => n; }
            type Light = Lamp;
            u8 Same<T>(T value) where T : IKind => value.Kind();
            Light Keep(Light light) => light;
            u8 total;
            void Main() { Lamp lamp; total = Same<Light>(Keep(lamp)); }
            """).Value;
        var binding = LanguageFrontend.Bind(parsed);

        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;

        prepared.Functions.Should().Contain(function => function.Name == "Main");
    }

    [Fact]
    public void Preparing_a_program_with_the_bind_of_another_program_is_an_internal_error()
    {
        var parser = new RetroSharpParser();
        var binding = LanguageFrontend.Bind(parser.Parse(Source).Value);
        var other = LanguageFrontend.Bind(parser.Parse(Source).Value);

        var error = Assert.Throws<InternalCompilerError>(() => LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), other));

        error.Message.Should().Contain("stands for no node of the bound program");
    }

    // The specializer, inline expansion of both kinds of value helper, the fold and compound writes all rebuild calls and
    // indexes after the bind (#3141); a closed generic body's nodes, and their copies, answer the instance they were closed
    // under.
    private const string Lowered =
        """
        struct S { u8 a; u8 b; u8 c; }
        u8 Size<T>() => sizeof(T);
        u8 Three() => 3;
        u8 Pick(u8 i) { u8 r = i; return r + 1; }
        u8 Twice(u8 v) => v + v;
        inline u8 Fill<const N>() { u8 slots[N]; slots[Three()] = 1; return slots[0]; }
        u8 total;
        void Mark(u8 v) { total = v; }
        void Put<T>() { total = total + (u8)sizeof(T); }
        void Main()
        {
            u8 b[8];
            b[Size<S>()] = 0;
            b[Three()]++;
            b[Pick(2)] += 1;
            Mark(b[Twice(1)]);
            Put<S>();
            total = Fill<4>() + Fill<8>() + Pick(b[1]);
        }
        """;

    [Fact]
    public void A_finalized_call_or_index_names_the_node_the_author_wrote()
    {
        var parsed = new RetroSharpParser().Parse(Lowered).Value;
        var binding = LanguageFrontend.Bind(parsed);

        var finalized = Prepared.Finalized(binding).Program;

        var main = parsed.Functions.Single(function => function.Name == "Main");
        var fill = parsed.Functions.Single(function => function.Name == "Fill");
        var finalMain = finalized.Functions.Single(function => function.Name == "Main");
        var written = SyntaxNodes.Of<FunctionCall>(main).Cast<Syntax>().Concat(SyntaxNodes.Of<IndexLValue>(main)).Concat(SyntaxNodes.Of<IndexExpressionSyntax>(main))
            .Concat(SyntaxNodes.Of<IndexLValue>(fill)).Concat(SyntaxNodes.Of<IndexExpressionSyntax>(fill)).ToList();
        var lowered = SyntaxNodes.Of<FunctionCall>(finalMain).Cast<Syntax>().Concat(SyntaxNodes.Of<IndexLValue>(finalMain)).Concat(SyntaxNodes.Of<IndexExpressionSyntax>(finalMain)).ToList();
        lowered.Select(binding.BoundNodeOf).Should().OnlyContain(node => written.Contains(node!));

        // The index the fold values from a call, and the specialized call, stand for what the author wrote.
        var sized = SyntaxNodes.Of<IndexLValue>(main).Single(index => index.Index is FunctionCall { Name: "Size" });
        lowered.Select(binding.BoundNodeOf).Should().Contain(sized);
        lowered.Select(binding.BoundNodeOf).Should().Contain(SyntaxNodes.Of<FunctionCall>(main).Single(call => call.Name == "Put"));
        lowered.Select(binding.BoundNodeOf).Should().Contain(SyntaxNodes.Of<FunctionCall>(main).Single(call => call.Name == "Mark"));

        // The fold writes b[Three()]++ as b[3] += 1, whose element, read and written, stands for the one the author wrote.
        var stepped = SyntaxNodes.Of<IndexLValue>(main).Single(index => index.Index is FunctionCall { Name: "Three" });
        lowered.Where(node => binding.BoundNodeOf(node) == stepped).Should().ContainSingle().Which.Should().BeOfType<IndexLValue>();
    }

    [Fact]
    public void A_copy_of_a_closed_generic_body_answers_the_instance_it_was_closed_under()
    {
        var parsed = new RetroSharpParser().Parse(Lowered).Value;
        var binding = LanguageFrontend.Bind(parsed);

        var finalized = Prepared.Finalized(binding).Program;

        var written = SyntaxNodes.Of<IndexLValue>(parsed.Functions.Single(function => function.Name == "Fill")).Single();
        var copies = SyntaxNodes.Of<IndexLValue>(finalized.Functions.Single(function => function.Name == "Main")).Where(node => binding.BoundNodeOf(node) == written);
        copies.Select(node => binding.InstanceOf(node)!.LengthOf(written.Base)).Should().BeEquivalentTo([4, 8]);
        binding.InstanceOf(written).Should().BeNull("the generic's own element is closed under each instance");
    }

    // Each form a prepare pass rebuilds or generates reaches the finalized program, whose check (LinkedNodes.Require)
    // fails a node that stands for nothing written and was not generated.
    [Theory]
    // StorageZeroLowerer writes each element of the array field an initializer assigned to a struct leaves out.
    [InlineData("struct Cell { u8 items[3]; u8 n; } Cell cell; u8 total; void Main() { cell = Cell { n: 2 }; total = cell.items[1] + cell.n; }")]
    // A value of no known case calls the member UnionInterfaceProjectionLowerer writes for its union.
    [InlineData(Union + "u8 total; void Main() { AB items[2]; u8 i = total; total = items[i].Kind(1); }")]
    // FixedUnionLowerer rebuilds a call that passes a value of a known case.
    [InlineData(Union + "u8 total; void Show(AB v) { total = v.Kind(0); } void Main() { A a = { v: 1 }; AB both = a; Show(both); }")]
    // RefReturnLowerer rebuilds a call whose receiver is a ref method's storage.
    [InlineData("struct Bolt { u8 x; void Bump() { x += 1; } } struct Pool { Bolt bolts[3]; ref Bolt At(u8 slot) => ref bolts[slot]; } void Main() { Pool pool; pool.At(1).Bump(); }")]
    public void A_form_a_pass_rebuilds_or_generates_finalizes(string source)
    {
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(source).Value);

        var finalize = () => Prepared.Finalized(binding);

        finalize.Should().NotThrow();
    }

    // A sizeof or an offsetof a lowering rebuilds keeps the type its author wrote (#4049), so the bind values the rebuilt
    // node: over a generic instance, which the specializer names anew, and over an alias, which the lowered program writes
    // as its target.
    [Theory]
    [InlineData("sizeof(Pair<P>)", 6)]
    [InlineData("offsetof(Pair<P>, b)", 3)]
    [InlineData("sizeof(Slot)", 3)]
    [InlineData("offsetof(Slot, b)", 1)]
    public void A_rebuilt_sizeof_or_offsetof_has_the_value_of_the_one_written(string expression, int value)
    {
        var parsed = new RetroSharpParser().Parse($"struct P {{ u8 a; u16 b; }} struct Pair<T> {{ T a; T b; }} type Slot = P; u8 held; void Main() {{ held = {expression}; }}").Value;
        var binding = LanguageFrontend.Bind(parsed);

        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;

        var written = Measures(parsed).Single();
        var rebuilt = Measures(prepared).Single();
        rebuilt.Should().NotBeSameAs(written);
        binding.ValueOf(rebuilt).Should().Be(value);

        static IEnumerable<ExpressionSyntax> Measures(ProgramSyntax program) =>
            SyntaxNodes.Of<SizeOfSyntax>(program).Cast<ExpressionSyntax>().Concat(SyntaxNodes.Of<OffsetOfSyntax>(program));
    }

    // The link is all a lowering must keep of a sizeof or an offsetof (#4049): the bind reads the type its author wrote on
    // the node of the bound program the rebuilt one stands for, whatever the lowering names the type.
    [Fact]
    public void A_sizeof_or_offsetof_rebuilt_with_its_link_alone_has_the_value_of_the_one_written()
    {
        var parsed = new RetroSharpParser().Parse("struct P { u8 a; u16 b; } u8 held; void Main() { held = sizeof(P) + offsetof(P, b); }").Value;
        var binding = LanguageFrontend.Bind(parsed);

        var size = new SizeOfSyntax("Renamed").Rebuilt(SyntaxNodes.Of<SizeOfSyntax>(parsed).Single());
        var offset = new OffsetOfSyntax("Renamed", "b").Rebuilt(SyntaxNodes.Of<OffsetOfSyntax>(parsed).Single());

        binding.ValueOf(size).Should().Be(3);
        binding.ValueOf(offset).Should().Be(1);
    }

    // A type no parameter touches has in a closed body the bytes it has outside it: an enum's are its storage type's,
    // whatever name the closed body's type reaches the bind by.
    [Theory]
    [InlineData("enum Wide { A = 1, B = 1000 }", "Wide", "2")]
    [InlineData("enum Wide { A = 1, B = 1000 } type Far = Wide;", "Far", "2")]
    [InlineData("enum Small { A = 1, B = 100 }", "Small", "1")]
    [InlineData("enum Wide { A = 1, B = 1000 } struct Holds { u8 a; Wide w; }", "Holds", "3")]
    public void A_sizeof_in_a_closed_body_of_a_type_no_parameter_names_has_that_types_bytes(string declarations, string type, string bytes)
    {
        var parsed = new RetroSharpParser().Parse($"{declarations} struct P {{ u8 a; }} u8 Size<T>() => sizeof({type}); u8 held; void Main() {{ held = Size<P>() + sizeof({type}); }}").Value;
        var binding = LanguageFrontend.Bind(parsed);

        var finalized = Prepared.Finalized(binding).Program;

        var closed = finalized.Functions.Single(function => function.Name != "Main");
        SyntaxNodes.Of<ConstantSyntax>(closed).Select(constant => constant.Value.ToString()).Should().Equal(bytes);
        binding.ValueOf(SyntaxNodes.Of<SizeOfSyntax>(parsed.Functions.Single(function => function.Name == "Main")).Single()).Should().Be(int.Parse(bytes, CultureInfo.InvariantCulture));
    }

    // An offsetof of a field the closed type does not hold says so, naming the closed type, where its body is closed.
    [Fact]
    public void An_offsetof_of_a_field_the_closed_type_lacks_is_refused_with_its_reason()
    {
        const string source = "struct P { u8 a; u16 b; } u8 Off<T>() => offsetof(T, nope); void Main() { u8 held = Off<P>(); }";
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(source).Value);

        var error = DiagnosticAssert.Throws(() => LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding), DiagnosticCodes.ConstantNotComputable, source, "offsetof(T, nope)");

        error.Message.Should().Be("Type 'P' does not contain field 'nope', so offsetof(P, nope) has no value.");
    }

    // A sizeof or an offsetof of a type the substitution closes has no written type that names the closed one, so the
    // specializer writes the value the bind gives under that substitution, as it writes a countof (#4049); also where
    // the program names its type as the template names its parameter, so the closed name is the one written.
    [Theory]
    [InlineData("P", "T")]
    [InlineData("T", "T")]
    public void A_sizeof_or_offsetof_of_a_type_parameter_is_written_as_its_value_where_its_body_is_closed(string type, string parameter)
    {
        var parsed = new RetroSharpParser().Parse($$"""
            struct {{type}} { u8 a; u16 b; }
            struct Pair<V> { V a; V b; }
            u8 Size<{{parameter}}>() => sizeof({{parameter}}) + offsetof({{parameter}}, b) + sizeof(Pair<{{parameter}}>) + offsetof(Pair<{{parameter}}>, b);
            u8 held;
            void Main() { held = Size<{{type}}>(); }
            """).Value;
        var binding = LanguageFrontend.Bind(parsed);

        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;

        var closed = prepared.Functions.Single(function => function.Name != "Main" && function.TypeParameters.Count == 0);
        SyntaxNodes.Of<SizeOfSyntax>(closed).Should().BeEmpty();
        SyntaxNodes.Of<OffsetOfSyntax>(closed).Should().BeEmpty();
        SyntaxNodes.Of<ConstantSyntax>(closed).Select(constant => constant.Value.ToString()).Should().Equal("3", "1", "6", "3");
    }

    private const string Union =
        """
        interface IKind { pure u8 Kind(u8 i); }
        struct A : IKind { u8 v; }
        struct B : IKind { u8 w; }
        inline pure u8 Kind(this A a, u8 i) => a.v + i;
        inline pure u8 Kind(this B b, u8 i) => b.w + i;
        union AB(A, B) : IKind;

        """;

    [Fact]
    public void Finalizing_a_program_with_the_bind_of_another_program_is_an_internal_error()
    {
        var parser = new RetroSharpParser();
        var binding = LanguageFrontend.Bind(parser.Parse(Lowered).Value);
        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;
        var other = LanguageFrontend.Bind(parser.Parse(Lowered).Value);

        var error = Assert.Throws<InternalCompilerError>(() => LanguageFrontend.Default.FinalizeGeneratedProgram(prepared, other));

        error.Message.Should().Contain("stands for no node of the bound program");
    }
}
