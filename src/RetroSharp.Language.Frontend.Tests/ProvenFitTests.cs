using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// An integer value stored where a type that does not hold every value of its own is declared converts without a cast
/// only when what the reader sees at the store, in the same function, proves it fits (#3025): a constant, a loop
/// variable over a constant range, a mask or a modulo by a constant, or a range check in an enclosing if.
/// </summary>
public sealed class ProvenFitTests
{
    private const string Sink = "void Use(u8 value) { } ";

    [Theory]
    [InlineData("void Main() { u8 b = 1; i16 w = b; i8 s = -1; i16 v = s; u8 c = b; }")]
    [InlineData("void Main() { i16 w = 300; u8 y = (u8)w; }")]
    [InlineData("void Main() { i16 w = 300; u8 y = w & 0xFF; }")]
    [InlineData("void Main() { u8 b = 200; i8 s = b & 0x7F; i8 t = 0x7F & b; }")]
    [InlineData("void Main() { u8 b = 200; u8 m = b & 0x1FF; }")]
    [InlineData("void Main() { u16 w = 300; u8 r = w % 8; }")]
    [InlineData("void Main() { for (i8 slot in 0..3) { Use(slot); } }")]
    [InlineData("void Main() { for (i16 step = 0; step < 200; step += 2) { u8 s = step; } }")]
    [InlineData("void Pick(i16 x) { if (x >= 0 && x < 256) { Use(x); } } void Main() { Pick(5); }")]
    [InlineData("void Pick(i16 x) { if (0 <= x) { if (x < 256) { Use(x); } } } void Main() { Pick(5); }")]
    [InlineData("void Pick(i16 x, bool on) { if (on && x == 7) { Use(x); } } void Main() { Pick(5, true); }")]
    [InlineData("void Pick(bool c, i16 w) { u8 y = c ? w & 15 : 0; } void Main() { Pick(true, 5); }")]
    [InlineData("void Pick(u8 k, i16 w) { u8 y = k switch { 1 => w & 15, _ => 0 }; } void Main() { Pick(1, 5); }")]
    [InlineData("void Main() { u8 x = 0; u8 d = 1; x += d; x -= d; x |= d; }")]
    [InlineData("enum Far { Away = 1000, Near = 5 } void Main() { u8 x = Far.Near; }")]
    [InlineData("enum Far { Away = 1000, Near = 5 } void Pick(Far f) { if (f < 200) { Use(f); } } void Main() { Pick(Far.Near); }")]
    [InlineData("enum Far { Away = 1000, Near = 5 } void Main() { for (Far step = 5; step < 10; step += 1) { Use(step); } }")]
    [InlineData("const u8 Steps[2] = [1, 2]; void Main() { i8 x = Steps[1]; }")]
    [InlineData("const u8 Steps[4] = [1, 200]; void Main() { i8 x = Steps[3]; }")]
    [InlineData("const L = Steps[0]; const K = Steps[1]; const u8 Steps[2] = [K, 3]; void Main() { i8 x = L; }")]
    [InlineData("const K = E.B; enum E { A = K, B = 5 } void Main() { i8 x = (u8)E.A; }")]
    [InlineData("const i16 N = 300; void Main() { i16 N = 5; if (N >= 0 && N < 10) { u8 x = N; } }")]
    [InlineData("const i16 Friction = 1; void Main() { u8 speed = 5; speed -= Friction; }")]
    [InlineData("const Hazard = 2; void Main() { u8 flags = 3; flags &= ~Hazard; }")]
    [InlineData("void Main() { u8 x = 200; x += -100; }")]
    [InlineData("void Main() { u8 x = 1; i16 w = 2; x <<= w; }")]
    [InlineData("const A = -5; const B = 40000; void Pick(u16 x) { if (x < A + B) { Use((u8)x); } } void Main() { Pick(5); }")]
    [InlineData("void Pick(u16 w) { if (w < 100i16) { u8 y = w; } } void Main() { Pick(5); }")]
    [InlineData("void Pick(i16 x) { if (x >= 0 && x < 100u16) { Use(x); } } void Main() { Pick(5); }")]
    public void Accepts_a_store_whose_fit_the_function_shows(string program)
    {
        Finalize(Sink + program);
    }

    [Fact]
    public void Accepts_a_loop_over_the_count_of_a_class_field()
    {
        const string source = """
                              struct Pool { u8 items[3]; }
                              struct Game
                              {
                                 Pool pool;
                                 void Step() { for (i8 slot in 0..countof(pool.items)) { Use(slot); } }
                              }
                              void Use(u8 value) { }
                              void Main() { Game game; game.Step(); }
                              """;

        Finalize(source);
    }

    [Theory]
    [InlineData("void Main() { i16 w = 300; u8 y = w; }", "w")]
    [InlineData("void Main() { i8 s = -1; u8 y = s; }", "s")]
    [InlineData("void Main() { u8 b = 200; i8 s = b; }", "b")]
    [InlineData("void Main() { i16 w = 1; u8 y = (i16)w; }", "(i16)w")]
    [InlineData("void Main() { u8 x = 0; i16 w = 1; x += w; }", "w")]
    [InlineData("void Main() { u8 x = 1; i16 w = 2; x *= w; }", "w")]
    [InlineData("void Main() { i16 w = 300; for (u8 i in w..10) { } }", "w")]
    [InlineData("void Main() { i16 w = 300; Use(w); }", "w")]
    [InlineData("enum Far { Away = 1000 } void Main() { i16 s = -1; Far f = s; }", "s")]
    [InlineData("enum Far { Away = 1000, Near = 5 } void Pick(Far f) { Use(f); } void Main() { Pick(Far.Near); }", "f")]
    [InlineData("enum Far { Away = 1000 } struct S { Far f; } void Main() { S s; s.f = Far.Away; Use(s.f); }", "s.f")]
    [InlineData("u8 Low(i16 w) { return w; } void Main() { Low(1); }", "w")]
    [InlineData("void Main() { i8 e = -1; i8 y = e & 0xF0; }", "e & 0xF0")]
    [InlineData("void Main() { i16 w = -9; u8 r = w % 8; }", "w % 8")]
    [InlineData("void Main() { for (i8 slot in 0..3) { slot += 1; u8 s = slot; } }", "slot")]
    [InlineData("void Main() { for (i8 step = 0; step < 127; step += 2) { u8 s = step; } }", "step")]
    [InlineData("void Main() { for (i8 slot in 0..3) { i16 slot = 300; u8 s = slot; } }", "slot")]
    [InlineData("void Pick(i16 x) { if (x >= 0 && x < 10) { x = 300; u8 y = x; } } void Main() { Pick(5); }", "x")]
    [InlineData("void Pick(i16 x) { if (x >= 0 && x < 10) { i16 x = 300; u8 y = x; } } void Main() { Pick(5); }", "x")]
    [InlineData("void Pick(i16 x) { if (x >= 0 && x < 10 && (x = 300) > 0) { u8 y = x; } } void Main() { Pick(5); }", "x")]
    [InlineData("struct P { i16 x; } void Main() { P p; ref i16 r = ref p.x; if (r >= 0 && r < 10) { p.x = 300; u8 y = r; } }", "r")]
    [InlineData("void Main() { i16 x = 5; ref i16 r = ref x; if (x >= 0 && x < 10) { r = 300; u8 y = x; } }", "x")]
    [InlineData("void Pick(i8 s) { if (s == 200) { u8 y = s; } } void Main() { Pick(5); }", "s")]
    [InlineData("void Pick(i16 x) { if (x < 10 || x > 20) { u8 y = x; } } void Main() { Pick(5); }", "x")]
    [InlineData("void Pick(bool c, i16 w) { u8 y = c ? 0 : w; } void Main() { Pick(true, 5); }", "w")]
    [InlineData("void Pick(u8 k, i16 w) { u8 y = k switch { 1 => w, _ => 0 }; } void Main() { Pick(1, 5); }", "w")]
    [InlineData("const u8 Steps[2] = [1, 2]; void Main() { u8 Steps[2]; Steps[1] = 200; i8 x = Steps[1]; }", "Steps[1]")]
    [InlineData("const i16 N = 5; void Main() { i16 N = 300; u8 x = N; }", "N")]
    [InlineData("void Pick(u8 k, i16 w) { u8 y = k switch { 1 => 0, _ => w }; } void Main() { Pick(1, 5); }", "w")]
    // #4656: a call writes the name through the receiver of a function that writes it, however the call is spelled.
    [InlineData("void Grow(this i16 v) { v = 1000; } void Main() { i16 x = 5; if (x >= 0 && x < 256) { x.Grow(); Use(x); } }", "x")]
    [InlineData("void Grow(this i16 v) { v = 1000; } void Main() { i16 x = 5; if (x >= 0 && x < 256) { Grow(x); Use(x); } }", "x")]
    [InlineData("void Grow(this i16 v) { v = 1000; } void Main() { for (i16 i = 0; i < 4; i += 1) { i.Grow(); Use(i); } }", "i")]
    public void Rejects_a_store_whose_fit_nothing_shows(string program, string located)
    {
        var source = Sink + program;

        DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ValueMayNotFit, source, located);
    }

    [Fact]
    public void Rejects_a_global_checked_in_an_if()
    {
        const string source = """
                              static class State { static i16 level; }
                              void Raise() { State.level = 300; }
                              void Main() { if (State.level >= 0 && State.level < 10) { Raise(); u8 y = State.level; } }
                              """;

        DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ValueMayNotFit, source, "State.level");
    }

    [Fact]
    public void Says_why_the_value_may_not_fit_and_what_to_write()
    {
        var store = () => Finalize("void Main() { i16 w = 300; u8 y = w + 1; }");
        var argument = () => Finalize(Sink + "void Main() { i8 s = -1; Use(s); }");
        var compound = () => Finalize("void Main() { u8 x = 0; i16 w = 1; x += w; }");

        store.Should().Throw<CompilerDiagnosticException>().WithMessage(
            "Cannot store 'w + 1', a value of type i16 (-32768..32767), in u8 'y' (0..255): nothing in function 'Main' proves it fits. Write (u8)(w + 1) to keep the bits u8 holds, check its range in an enclosing if, or store it in a wider type.");
        argument.Should().Throw<CompilerDiagnosticException>().WithMessage(
            "Cannot store 's', a value of type i8 (-128..127), in u8 parameter 'value' of 'Use' (0..255): nothing in function 'Main' proves it fits. Write (u8)s to keep the bits u8 holds, or check its range in an enclosing if.");
        compound.Should().Throw<CompilerDiagnosticException>().WithMessage(
            "Cannot store 'w', a value of type i16 (-32768..32767), in u8 'x' (0..255): nothing in function 'Main' proves it fits. Write (u8)w to keep the bits u8 holds, check its range in an enclosing if, or store it in a wider type.");
    }

    [Theory]
    [InlineData("void Main() { u8 big[300]; u8 last = countof(big) - 1; }", "countof(big) - 1")]
    [InlineData("enum Far { Away = 1000 } void Main() { u8 x = Far.Away; }", "Far.Away")]
    [InlineData("enum Far { Away = 1000 } const u8 Half = 200; const Far K = Half + Half; void Main() { u8 x = K; }", "K")]
    [InlineData("const u8 Steps[2] = [1, 200]; void Main() { i8 x = Steps[1]; }", "Steps[1]")]
    [InlineData("const L = Steps[0]; const K = Steps[1]; const u8 Steps[2] = [K, 200]; void Main() { i8 x = L; }", "L")]
    [InlineData("void Main() { u8 x = 0; x += 300; }", "300")]
    [InlineData("struct S { u8 a; u8 b; u8 c; } void Main() { u8 x = sizeof(S) * 100; }", "sizeof(S) * 100")]
    [InlineData("struct Dot { u8 x; u8 y; } struct Line { u8 a; u8 b; u8 c; } union Shape(Dot, Line); void Main() { u8 x = sizeof(Shape) * 100; }", "sizeof(Shape) * 100")]
    [InlineData("struct S { u8 a; u8 b; u8 c; } const K = offsetof(S, c); void Main() { u8 x = K * 200; }", "K * 200")]
    public void Judges_a_constant_a_reader_sees_by_its_value(string source, string located)
    {
        var error = DiagnosticAssert.Throws(() => Finalize(source), DiagnosticCodes.ConstantOutOfRange, source, located);

        Assert.Single(error.Diagnostics);
    }

    [Theory]
    [InlineData("enum E { Bad = 1 / 0 } void Main() { i8 x = (u8)E.Bad; }")]
    [InlineData("static class Limits { const i16 Bad = 1 / 0; } void Main() { u8 x = Limits.Bad; }")]
    [InlineData("void Main() { const i16 Bad = 1 / 0; u8 x = Bad; }")]
    public void Leaves_an_uncomputable_constant_to_constant_validation_rather_than_reporting_unproven_fit(string source)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Finalize(source));

        error.Diagnostics.Should().NotContain(diagnostic => diagnostic.Code == DiagnosticCodes.ValueMayNotFit);
        error.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == DiagnosticCodes.ConstantOperandOutOfRules);
    }

    private static ProgramSyntax Finalize(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        parse.Should().Succeed();
        return Prepared.Finalized(parse.Value).Program;
    }
}
