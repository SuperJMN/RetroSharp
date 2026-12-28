using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// An error of the language's own rules is a diagnostic placed on the node that causes it, with the code of its
/// kind, and an aggregate validator reports the place of each of its errors.
/// </summary>
public class FrontendDiagnosticLocationTests
{
    // Kinds that have no message test of their own to carry the placement: the other kinds are placed where the
    // tests of their messages assert it.
    [Theory]
    [InlineData("struct Foo { u8 a; }\nenum Foo { A }\nvoid Main() { }", DiagnosticCodes.DuplicateTypeDeclaration, "enum Foo { A }")]
    [InlineData(
        "interface IValue { pure u8 Read(); }\nstruct A : IValue { u8 v; }\npure u8 Read(this A item) => item.v;\nunion U(A) : IValue;\npure u8 Read(this U item) => 1;\nvoid Main() { }",
        DiagnosticCodes.UnionProjectionViolation,
        "pure u8 Read(this U item) => 1;")]
    [InlineData("void F() { F(); }\nvoid Main() { F(); }", DiagnosticCodes.RecursiveFunction, "F()")]
    [InlineData("void A(u8 x) { B(); }\nvoid B() { A(1); }\nvoid Main() { A(2); }", DiagnosticCodes.RecursiveFunction, "A(1)")]
    [InlineData("inline u8 B(u8 x = C()) => x;\ninline u8 C() => B();\nvoid Main() { u8 v = B(); }", DiagnosticCodes.RecursiveFunction, "C()")]
    [InlineData("inline u8 B(u8 x = B()) => x;\nvoid Main() { u8 v = B(); }", DiagnosticCodes.RecursiveFunction, "B()")]
    [InlineData("i16 Down(i16 n) => n == 0 ? 0 : Down(n - 1);\nvoid Main() { i16 r = Down(3); }", DiagnosticCodes.RecursiveFunction, "Down(n - 1)")]
    [InlineData("struct State { u8 value; }\nvoid Mutate(State state) { state.value = 1; }\nvoid Main() { }", DiagnosticCodes.FixedAggregateRefViolation, "state.value = 1")]
    [InlineData("struct P { u8 a; u8 b; }\nvoid Main() { P ps[200]; }", DiagnosticCodes.StructArrayTooLarge, "P ps[200];")]
    [InlineData(
        "interface IValue { pure i16 Value(); }\nstruct Other { pure i16 Value() => 2; }\npure i16 Read(IValue target) => target.Value();\ninline i16 Main() { Other other; return Read(other); }",
        DiagnosticCodes.StaticInterfaceSpecialization,
        "Read(other)")]
    [InlineData(
        "struct Counter { u8 value; }\nvoid Step(this Counter counter) { counter.value += 1; }\nvoid Step(this Counter counter) { counter.value += 2; }\nvoid Main() { Counter counter; counter.Step(); }",
        DiagnosticCodes.ReceiverMethodDeclaration,
        "void Step(this Counter counter) { counter.value += 2; }")]
    [InlineData(
        "interface IValue { pure i16 Value(); }\nstruct Item : IValue { pure i16 Value() => 1; }\nvoid Loop(IValue item) { Bounce(); }\nvoid Bounce() { Item item; Loop(item); }\nvoid Main() { Item first; Loop(first); }",
        DiagnosticCodes.RecursiveFunction,
        "Loop(item)")]
    [InlineData(
        "interface IValue { pure i16 Value(); }\nstruct Item : IValue { pure i16 Value() => 1; }\ninline i16 Loop(IValue item) => Loop(item);\ninline i16 Main() { Item first; return Loop(first); }",
        DiagnosticCodes.RecursiveFunction,
        "Loop(item)")]
    [InlineData(
        "interface IValue { pure i16 Value(); }\nstruct Item : IValue { pure i16 Value() => 1; }\nItem shared;\ni16 Loop(IValue item) => Bounce();\ni16 Bounce(i16 value = Loop(shared)) => value;\ninline i16 Main() => Loop(item: shared);",
        DiagnosticCodes.RecursiveFunction,
        "Loop(shared)")]
    public void An_error_of_the_language_rules_is_placed_on_the_node_that_causes_it(string text, string code, string located)
    {
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;

        DiagnosticAssert.Throws(
            () => Prepared.Finalized(program),
            code,
            text,
            located);
    }

    [Fact]
    public void An_aggregate_validator_places_each_of_its_errors()
    {
        var text = "void Main() { break; }\nvoid Other() { continue; }";
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Prepared.FinalizedUnprepared(program));

        thrown.Diagnostics.Select(diagnostic => text.Substring(diagnostic.Location.Start, diagnostic.Location.Length))
            .Should().Equal("break;", "continue;");
    }

    // The bind of the whole program checks the calls of one without types too. A call of a name only a struct's method
    // has, with a value of the type first, names no function either: it is not judged against that method.
    [Fact]
    public void Each_call_of_an_undeclared_function_is_placed_at_the_call()
    {
        var text = "struct Player { u8 x; void Go() { x += 1; } }\nvoid Main() { Missing(); Gone(1); Missing(); Player p; Go(p, 1); }";
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;

        var thrown = Assert.Throws<CompilerDiagnosticException>(
            () => LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(program, whole: new WholeProgram([]))));

        thrown.Diagnostics.Should().OnlyContain(diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredCall);
        thrown.Diagnostics.Select(diagnostic => text.Substring(diagnostic.Location.Start, diagnostic.Location.Length))
            .Should().Equal("Missing()", "Gone(1)", "Missing()", "Go(p, 1)");
    }
}
