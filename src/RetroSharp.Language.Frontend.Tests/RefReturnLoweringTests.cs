using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// What a ref method may return and where a call's result is storage (#3039): each error says why and what to write,
/// where the author wrote the cause.
/// </summary>
public sealed class RefReturnLoweringTests
{
    private const string Declarations = """
        struct Bolt { u8 x; u8 items[3]; }
        struct Pool
        {
            Bolt bolts[3];
            u8 counts[3];
            ref Bolt At(u8 slot) => ref bolts[slot];
            ref u8 First() => ref counts[Start];
        }
        const u8 Start = 1;
        Bolt Make() { Bolt made; made.x = 4; return made; }
        void Nudge(ref Bolt bolt) { bolt.x += 1; }

        """;

    [Theory]
    // 'return ref' only in a method declared 'ref T', and a ref method's body is its storage alone.
    [InlineData("struct Box { u8 x; u8 Get() => ref x; }", DiagnosticCodes.RefReturnTarget, "x")]
    [InlineData("struct Box { u8 x; ref u8 Get() => x; }", DiagnosticCodes.RefReturnTarget, "ref u8 Get() => x;")]
    // The storage is writable and of exactly the method's type: not a parameter taken by value, nor a field of another type.
    [InlineData("ref u8 Pick(Bolt bolt) => ref bolt.x;", DiagnosticCodes.RefReturnTarget, "bolt.x")]
    [InlineData("struct Box { u16 w; ref u8 W() => ref w; }", DiagnosticCodes.RefReturnTarget, "w")]
    // A method whose storage is its own.
    [InlineData("ref u8 A(ref Bolt bolt) => ref B(ref bolt);\nref u8 B(ref Bolt bolt) => ref A(ref bolt);", DiagnosticCodes.RefReturnTarget, "ref u8 A(ref Bolt bolt) => ref B(ref bolt);")]
    // A value is no storage: it cannot be written, passed by ref or aliased.
    [InlineData("void Main() { Make().x = 1; }", DiagnosticCodes.CallResultNotStorage, "Make()")]
    [InlineData("void Main() { Make().x *= 2; }", DiagnosticCodes.CallResultNotStorage, "Make()")]
    [InlineData("void Main() { Nudge(ref Make()); }", DiagnosticCodes.CallResultNotStorage, "Make()")]
    [InlineData("void Main() { ref Bolt mine = ref Make(); mine.x = 1; }", DiagnosticCodes.RefLocalNotAlias, "Make()")]
    // A global the storage names would be a local of the caller where the call is written.
    [InlineData("void Main() { Pool pool; u8 Start = 2; pool.First() = 5; }", DiagnosticCodes.RefReturnTarget, "pool.First()")]
    // The receiver's array is indexed through the receiver, which must be a variable or a field.
    [InlineData("void Main() { Pool pools[2]; u8 i = 1; pools[i].First() = 5; }", DiagnosticCodes.RefReturnTarget, "pools[i].First()")]
    // Where 'op=' is an expression, no part of its target is stored first: a ref call's argument with effects is an error.
    [InlineData("void Main() { Pool pool; for (u8 k = 0; k < 1; pool.At(Make().x).x *= 2) { } }", DiagnosticCodes.CompoundTargetHasEffects, "pool.At(Make().x).x")]
    public void A_ref_method_or_a_call_that_names_no_storage_is_reported_where_it_is_written(string code, string expected, string located)
    {
        var source = Declarations + code;

        DiagnosticAssert.Throws(() => Prepare(source), expected, source, located);
    }

    [Fact]
    public void A_union_does_not_return_a_ref_requirement_its_cases_answer_with_storage_of_their_own()
    {
        const string source = """
            struct Body { u8 x; }
            interface IHas { ref Body Get(); }
            struct A : IHas { Body body; ref Body Get() => ref body; }
            struct B : IHas { u8 pad; Body body; ref Body Get() => ref body; }
            union Either(A, B) : IHas;
            void Main() { A a; Either either = a; either.Get().x = 1; }
            """;

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.RefReturnTarget, source, "either.Get()");

        error.Message.Should().Contain("Switch on the case");
    }

    [Fact]
    public void A_type_answers_a_ref_requirement_only_with_a_ref_method()
    {
        const string source = """
            struct Body { u8 x; }
            interface IHas { ref Body Get(); }
            struct A : IHas { Body body; Body Get() => body; }
            void Main() { A a; }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Message.Should().Contain("must return 'ref Body'");
    }

    [Fact]
    public void A_call_result_is_not_indexed_and_the_syntax_error_says_what_to_write()
    {
        var parsed = new RetroSharpParser().Parse(Declarations + "void Main() { Pool pool; pool.At(0).items[1] = 2; }");

        parsed.Should().Fail();
        parsed.Error.Message.Should().Contain("bind it to a ref local first");
    }

    [Fact]
    public void Interfaces_composed_into_one_member_agree_on_its_ref()
    {
        const string source = """
            struct Body { u8 x; }
            interface IA { Body Get(); }
            interface IB : IA { ref Body Get(); }
            struct A : IB { Body body; ref Body Get() => ref body; }
            void Main() { A a; }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        error.Message.Should().Contain("returns 'ref Body'");
    }

    private static ProgramSyntax Prepare(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value).Program;
    }
}
