using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A class constant or const array is the value its class declares wherever a name of it reaches it, qualified or not,
/// and a name a local gives hides it only where that local is seen.
/// </summary>
public class ClassConstantTests
{
    public static TheoryData<string, string, string> Folded => new()
    {
        // Unqualified in a static and an instance method, also beside a parameter or local named like the class.
        { "static class V { const u8 K = 4; static void F() { u8 r = K; } }", "V::F", "4" },
        { "struct B { const u8 K = 4; u8 f; void F() { u8 r = K; } }", "F", "4" },
        { "static class V { const u8 K = 4; static void F(u8 V) { u8 r = K; } }", "V::F", "4" },
        { "struct B { const u8 K = 4; u8 f; void F() { u8 B = 1; u8 r = K; } }", "F", "4" },

        // Qualified from another class and from a free function.
        { "static class V { const u8 K = 4; } static class W { static void F() { u8 r = V.K; } }", "W::F", "4" },
        { "static class V { const u8 K = 4; } void F() { u8 r = V.K; }", "F", "4" },

        // In another class constant, a global constant and a local constant.
        { "static class V { const u8 K = 4; const u8 J = K + 1; } static class W { const u8 L = V.J * 2; } void F() { u8 r = W.L; }", "F", "10" },
        { "static class V { const u8 K = 4; } const u8 G = V.K + 2; void F() { u8 r = G; }", "F", "6" },
        { "static class V { const u8 K = 4; } void F() { const u8 L = V.K + 3; u8 r = L; }", "F", "7" },

        // In the length of a local, global, struct-field and instance-field array.
        { "static class V { const u8 K = 4; } void F() { u8 a[V.K]; u8 r = countof(a); }", "F", "4" },
        { "static class V { const u8 K = 4; } u8 g[V.K]; void F() { u8 r = countof(g); }", "F", "4" },
        { "static class V { const u8 K = 4; } struct S { u8 a[V.K]; } void F() { u8 r = sizeof(S); }", "F", "4" },
        { "struct B { const u8 K = 4; u8 a[K]; } void F() { u8 r = sizeof(B); }", "F", "4" },
        { "static class V { const u8 K = 4; } struct B { u8 a[V.K]; } void F() { u8 r = sizeof(B); }", "F", "4" },

        // In an enum member's value.
        { "static class V { const u8 K = 4; } enum E { A = V.K, B } void F() { u8 r = E.B; }", "F", "5" },

        // A const array as an index base and a countof base, qualified and not.
        { "static class V { const u8 T[] = [5, 7]; } void F() { u8 r = V.T[1]; }", "F", "7" },
        { "static class V { const u8 T[] = [5, 7]; } void F() { u8 r = countof(V.T); }", "F", "2" },
        { "static class V { const u8 T[] = [5, 7]; static void F() { u8 r = T[1] + countof(T); } }", "V::F", "9" },

        // As a constant type argument.
        { "static class V { const u8 K = 4; } struct Box<const N> { u8 values[N]; } void F() { u8 r = sizeof(Box<V.K>); }", "F", "4" },

        // In a generic class, its constant sizes a field and its const array is read and counted.
        { "struct Pool<const N> { const u8 Cap = 4; const u8 Steps[] = [1, 2]; u8 items[Cap]; u8 more[N]; } void F() { u8 r = sizeof(Pool<1>) + Pool.Steps[1] + countof(Pool.Steps); }", "F", "9" },
    };

    [Theory]
    [MemberData(nameof(Folded))]
    public void A_class_constant_folds_to_its_value_wherever_a_name_reaches_it(string source, string function, string expected)
    {
        var program = Compile(source);

        Assert.Equal(expected, LanguageFrontendTests.Folded(Read(program, function)));
    }

    // A call's constant type argument, of a function, of a static method or of the method's class, is a class constant.
    [Theory]
    [InlineData("Twice<V.K>()")]
    [InlineData("M.Twice<V.K>()")]
    [InlineData("Box<V.K>.Twice()")]
    public void A_class_constant_fills_a_calls_constant_type_argument(string call)
    {
        var program = Compile($$"""
                                static class V { const u8 K = 2; }
                                static class M { static inline pure u8 Twice<const N>() => N + N; }
                                struct Box<const N> { u8 v; static inline pure u8 Twice() => N + N; }
                                inline pure u8 Twice<const N>() => N + N;
                                void F() { u8 r = {{call}}; }
                                """);

        // The call's value is a constant, so the fold gives it.
        Assert.Equal(4, LanguageFrontend.ConstantValue(Read(program, "F")));
    }

    [Fact]
    public void A_default_value_and_a_static_field_initializer_read_a_class_constant()
    {
        var program = Compile("""
                              static class V { const u8 K = 4; static u8 s = K; }
                              static class W { static u8 t = V.K; }
                              u8 Pick(u8 x = V.K) => x;
                              """);

        Assert.Equal("4", LanguageFrontendTests.Folded(program.Functions.Single(f => f.Name == "Pick").Parameters.Single().DefaultValue.Value));
        Assert.All(
            program.TopLevelDeclarations.Where(d => d.Name is "V::s" or "W::t"),
            declaration => Assert.Equal("4", LanguageFrontendTests.Folded(declaration.Initialization.Value)));
    }

    // A local named like the class, static or not, hides its constants where the local is seen and nowhere else.
    [Theory]
    [InlineData("static class Anim { const u8 K = 4; } struct Q { u8 K; }", "Q", "Anim")]
    [InlineData("struct Box { const u8 K = 4; u8 v; } struct P { u8 K; }", "P", "Box")]
    public void A_local_named_like_the_class_hides_its_constants_only_where_it_is_seen(string declarations, string type, string name)
    {
        var program = Compile($$"""
                                {{declarations}}
                                void F() { {{type}} {{name}}; {{name}}.K = 9; u8 r = {{name}}.K; }
                                void G() { u8 r = {{name}}.K; }
                                """);

        var hidden = Assert.IsType<MemberAccessSyntax>(Read(program, "F"));
        Assert.Equal(name, Assert.IsType<IdentifierSyntax>(hidden.Target).Identifier);
        Assert.Equal("4", LanguageFrontendTests.Folded(Read(program, "G")));
    }

    [Theory]
    [InlineData("static class V { const u8 A = 3; } void F() { V.A = 4; }", "V.A", "Cannot write to constant 'V.A' in function 'F': ")]
    [InlineData("const u8 G = 3; void F() { G = 4; }", "G", "Cannot write to constant 'G' in function 'F': ")]
    public void Writing_a_constant_is_refused_in_the_authors_spelling(string source, string located, string message)
    {
        var program = $"{source}\nvoid Main() {{ }}";

        var error = DiagnosticAssert.Throws(() => Compile(source), DiagnosticCodes.ConstantWrite, program, located);

        Assert.StartsWith(message, error.Message);
    }

    // A diagnostic about a class's constant, or that quotes an expression naming a class's member, spells it as written.
    [Theory]
    [InlineData("static class V { const u8 K = 4 / 0; }", DiagnosticCodes.ConstantOperandOutOfRules, "4 / 0", "'4 / 0' divides by the constant zero in constant 'V.K'.")]
    [InlineData("static class V { const u8 K = Pick(); } u8 Pick() => 1;", DiagnosticCodes.ConstantNotLiteral, "Pick()", "Constant 'V.K' ")]
    [InlineData("static class V { const u8 K = 2; } u8 Pick(u8 x) => x; void F() { u8 items[Pick(V.K)]; }", DiagnosticCodes.ConstantNotLiteral, "Pick(V.K)", "Constant 'items array length' ")]
    [InlineData("static class V { static u16 w; } void F(i16 s) { if (s + V.w > 0) { } }", DiagnosticCodes.MixedWordValues, "s + V.w", "'s + V.w' in function 'F' mixes i16 and u16 word values")]
    [InlineData("static class V { const u8 K = 1; const u8 T[] = [5, 7, 9]; } void F() { u8 i = 0; u8 r = V.T[V.T[i + V.K] + 1]; }", DiagnosticCodes.ConstArrayReadInOwnIndex, "V.T[i + V.K]", "Const array 'V.T' is read inside its own index, which the compiler cannot lower yet: store the inner element in a local first, as in 'u8 k = V.T[i + V.K];'")]
    [InlineData("static class V { static u8 s; const u8 T[] = [V.s]; } void F() { u8 i = 0; u8 r = V.T[i]; }", DiagnosticCodes.ConstArrayDeclaration, "V.s", "Const array 'V.T' has element 'V.s', which is not a constant.")]
    [InlineData("static class V { const u8 K = 1; } u8 Next(u8 x) => x; void F() { u8 a[2]; __rs_zero(a[Next(V.K)]); }", DiagnosticCodes.ZeroIndexNotStable, "Next(V.K)", "'__rs_zero(a[Next(V.K)])' reads the index 'Next(V.K)' at each store")]
    [InlineData("struct A { u8 x; } struct B { u8 y; } struct C { u8 z; } union U(A, B); static class V { static U s; } void F() { V.s = C { z: 1 }; }", DiagnosticCodes.FixedUnionConversion, "{ z: 1 }", "'V.s = C { ... }' in function 'F' is not a case initializer")]
    [InlineData("static class V { static u8 a[2]; } void F() { ref u8 r = ref V.a; r = 1; }", DiagnosticCodes.FixedAggregateRefViolation, "V.a", "The ref local 'r' aliases 'V.a', which is a whole array")]
    [InlineData("static class V { const u8 K = 1; } void F() { u8 r = countof(V.K); }", DiagnosticCodes.ConstantNotComputable, "countof(V.K)", "Cannot compute countof(V.K) for 'V.K'.")]
    [InlineData("static class V { const u8 K = 1; } enum E { A = countof(V.K) } void F() { u8 r = E.A; }", DiagnosticCodes.ConstantNotComputable, "countof(V.K)", "Cannot compute countof(V.K) for 'E.A'.")]
    public void A_diagnostic_spells_a_class_member_as_its_author_writes_it(string source, string code, string located, string message)
    {
        var error = DiagnosticAssert.Throws(() => Compile(source), code, $"{source}\nvoid Main() {{ }}", located);

        Assert.StartsWith(message, error.Message);
    }

    [Fact]
    public void A_class_const_array_read_at_run_time_reads_the_table_its_class_names()
    {
        var finalization = Finalize("static class V { const u8 T[] = [5, 7]; } void F(u8 i) { u8 r = V.T[i]; }", main: "F(1);");

        Assert.Equal(["__rs_const_V_T"], finalization.ConstArrayTables.Keys);
    }

    [Fact]
    public void Let_takes_the_type_of_a_class_constant()
    {
        var program = Compile("static class V { const i16 K = 4; } void F() { let r = V.K; }");

        Assert.Equal("i16", program.Functions.Single(f => f.Name == "F").Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "r").Type);
    }

    [Fact]
    public void A_bool_class_constant_converts_to_bool_and_a_byte_one_does_not()
    {
        Compile("static class V { const bool K = true; } void F() { bool b = V.K; }");

        const string source = "static class V { const u8 K = 4; } void F() { bool b = V.K; }";
        DiagnosticAssert.Throws(() => Compile(source), DiagnosticCodes.BoolConversion, $"{source}\nvoid Main() {{ }}", "V.K");
    }

    private static ExpressionSyntax Read(ProgramSyntax program, string function) =>
        program.Functions.Single(f => f.Name == function).Block.Statements.OfType<DeclarationSyntax>().Single(d => d.Name == "r").Initialization.Value;

    private static ProgramSyntax Compile(string source) => Finalize(source).Program;

    private static TargetProgramFinalization Finalize(string source, string main = "")
    {
        var result = new RetroSharpParser().Parse($"{source}\nvoid Main() {{ {main} }}");
        if (result.IsFailure)
        {
            Assert.Fail(result.Error.Message);
        }

        return Prepared.Finalized(result.Value);
    }
}
