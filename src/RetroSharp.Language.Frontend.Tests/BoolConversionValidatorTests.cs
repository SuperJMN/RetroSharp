using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class BoolConversionValidatorTests
{
    [Theory]
    [InlineData("void Main() { u8 x = 5; bool b = (bool)x; }", "Cannot cast 'x' to bool*")]
    [InlineData("void Main() { u8 x = 5; bool b = (bool)(x & 4); }", "Cannot cast to bool*")]
    [InlineData("void Main() { bool b = (bool)2; }", "Cannot cast to bool*")]
    public void Rejects_casting_an_integer_to_bool(string source, string expected)
    {
        var action = () => Prepare(source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
    }

    [Theory]
    [InlineData("void Main() { bool b = 5; }")]
    [InlineData("void Main() { u8 x = 5; bool b = x; }")]
    [InlineData("void Main() { u8 x = 5; bool b = false; b = x + 1; }")]
    [InlineData("void Main() { bool a = true; u8 x = 4; bool b = a & x; }")]
    [InlineData("void Main() { u8 x = 5; bool b = false; b |= x; }")]
    [InlineData("struct Flags { bool on; } void Main() { u8 x = 1; Flags f = { on: x }; }")]
    [InlineData("struct Flags { bool on; } void Main() { u8 x = 1; Flags f; f.on = x; }")]
    [InlineData("void Main() { u8 x = 1; bool seen[2]; seen[0] = x; }")]
    [InlineData("enum Mode { Off, On } void Main() { bool b = Mode.On; }")]
    [InlineData("inline void Set(bool value) { } void Main() { u8 x = 1; Set(x); }")]
    [InlineData("inline void Set(bool value) { } void Main() { u8 x = 1; Set(value: x); }")]
    [InlineData("void Set(bool value = 2) { } void Main() { Set(); }")]
    [InlineData("const bool K = 2; void Main() { bool b = K; }")]
    [InlineData("void Main() { const bool K = 2; }")]
    [InlineData("void Main() { u8 x = 5; bool d = x switch { 0 => 2, _ => 6 }; }")]
    [InlineData("void Main() { bool a = true; let s = a << 1; bool b = s; }")]
    [InlineData("inline void Set(u8 count, bool value) { } void Main() { u8 x = 1; Set(x, x); }")]
    [InlineData("struct F { bool on[2]; u8 n; } void Main() { F f; u8 x = 6; f.on[1] = x; }")]
    [InlineData("struct F { bool on[2]; } struct G { F f; } struct H { G g; } void Main() { H h; u8 x = 6; h.g.f.on[1] = x; }")]
    [InlineData("struct Q { u8 Flag; } static class Anim { const bool Flag = true; } void Main() { Q Anim; bool b = Anim.Flag; }")]
    public void Rejects_storing_an_integer_in_a_bool(string source)
    {
        var action = () => Prepare(source);

        action.Should().Throw<InvalidOperationException>().WithMessage("Cannot store an integer in *bool*");
    }

    [Theory]
    [InlineData("struct P { bool on; } void Main() { P ps[2]; ps[1].on = 5; }", "Cannot store an integer in bool 'ps[1].on'*")]
    [InlineData("struct Lamp { bool on; void Go() { u8 x = 6; on = x; } } void Main() { }", "Cannot store an integer in bool 'on'*")]
    [InlineData("void Main() { bool b = false; b += 1; }", "Cannot apply '+=' to bool 'b'*", DiagnosticCodes.BoolConversion, "b += 1")]
    [InlineData("void Main() { bool b = false; b++; }", "Cannot apply '++' to bool 'b'*")]
    [InlineData("inline bool IsSet(u8 value) { return value & 1; } void Main() { bool b = IsSet(3); }", "Cannot return an integer from bool helper 'IsSet'*")]
    [InlineData("struct Holder { u8 x; bool IsOn() { return x; } } struct Shelf { u8 x; bool IsOn() { return x; } } void Main() { }", "Cannot return an integer from bool helper 'Holder.IsOn'*")]
    [InlineData("void Main() { u8 x = 5; bool b = x > 0 ? x : false; }", "Cannot store an integer in bool 'b'*")]
    [InlineData("void Main() { u8 x = 5; bool c = true; bool b = c ? true : x; }", "Cannot store an integer in bool 'b'*")]
    [InlineData("void Main() { bool a = true; let t = ~a; }", "Cannot apply '~' to bool 'a'*")]
    [InlineData("void Main() { bool a = true; u8 t = -a; }", "Cannot apply '-' to bool 'a'*")]
    [InlineData("void Main() { u8 r = 0; for (bool b in 0..3) { r = 1; } }", "Cannot count with bool 'b' in a range for*")]
    [InlineData("struct Playing { bool on; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, bool on) { p.on = on; } void Main() { State s; u8 count = 6; switch (s) { case Playing playing { playing.Set(count); } case Paused paused { } } }", "Cannot pass an integer to 'playing.Set' as bool parameter 'on'*", DiagnosticCodes.BoolConversion, "count")]
    [InlineData("struct Playing { bool on; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, bool on) { p.on = on; } void Main() { State s; u8 count = 6; switch (s) { case Playing playing { Set(playing, count); } case Paused paused { } } }", "Cannot pass an integer to 'Set' as bool parameter 'on'*", DiagnosticCodes.BoolConversion, "count")]
    [InlineData("struct Playing { bool on; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, bool on) { p.on = on; } void Main() { State s; u8 count = 6; switch (s) { case Playing playing { playing.on = count; } case Paused paused { } } }", "Cannot store an integer in bool 'playing.on'*", DiagnosticCodes.BoolConversion, "count")]
    [InlineData("struct Playing { bool on; u8 m; } struct Paused { u8 m; } union State(Playing, Paused); u8 Get(this Playing p, bool on) { return p.m; } void Main() { State s; u8 r = s switch { Playing playing => playing.Get(playing.m), Paused paused => 0 }; }", "Cannot pass an integer to 'playing.Get' as bool parameter 'on'*", DiagnosticCodes.BoolConversion, "playing.m")]
    [InlineData("struct Playing { bool on; u8 m; } struct Paused { u8 m; } union State(Playing, Paused); u8 Get(this Playing p, bool on) { return p.m; } void Main() { State s; switch (s) { case Playing playing { let k = playing.m; bool b = k; } case Paused paused { } } }", "Cannot store an integer in bool 'b'*", DiagnosticCodes.BoolConversion, "k")]
    [InlineData("struct Playing { bool on; u8 m; } struct Paused { u8 m; } union State(Playing, Paused); u8 Get(this Playing p, bool on) { return p.m; } void Main() { State s; u8 v = s switch { Playing playing => playing.m, Paused paused => false }; }", "Switch arms mix bool and integer values*", DiagnosticCodes.InvalidSwitchExpression, "s switch { Playing playing => playing.m, Paused paused => false }")]
    [InlineData("struct Actor { bool on; } void SetOn(this Actor actor, bool value) { actor.on = value; } void Main() { Actor a; u8 x = 6; a.SetOn(x); }", "Cannot pass an integer to 'a.SetOn' as bool parameter 'value'*")]
    [InlineData("struct Actor { bool on; } void SetOn(this Actor actor, bool value) { actor.on = value; } void Main() { Actor a; u8 x = 6; SetOn(a, x); }", "Cannot pass an integer to 'SetOn' as bool parameter 'value'*")]
    [InlineData("struct Actor { bool on; } struct Other { u8 n; } union Pick(Actor, Other); void SetOn(this Actor actor, bool value) { actor.on = value; } void Main() { Actor a; u8 x = 6; a.SetOn(x); }", "Cannot pass an integer to 'a.SetOn' as bool parameter 'value'*")]
    [InlineData("struct Lamp { bool on; void Set(bool value) { on = value; } } static class K { const u8 First = 0; } void Main() { Lamp lamps[2]; u8 x = 6; lamps[K.First].Set(x); }", "Cannot pass an integer to 'lamps[K.First].Set' as bool parameter 'value'*")]
    [InlineData("struct Lamp { bool on; void Set(bool value) { on = value; } } struct Row { Lamp lamps[2]; void Go() { u8 x = 6; u8 i = 1; lamps[i].Set(x); } } void Main() { Row r; r.Go(); }", "Cannot pass an integer to 'lamps[i].Set' as bool parameter 'value'*")]
    [InlineData("struct Lamp { bool on; void Set(bool value) { on = value; } void Go() { u8 x = 6; Set(x); } } void Main() { Lamp l; l.Go(); }", "Cannot pass an integer to 'Set' as bool parameter 'value'*")]
    [InlineData("interface IKind { pure u8 Value(); } struct K : IKind { u8 v; pure u8 Value() => v; } struct Lamp { bool on; void Set(bool value, IKind kind) { on = value; } } void Main() { Lamp l; K k; u8 x = 6; l.Set(x, k); }", "Cannot pass an integer to 'l.Set' as bool parameter 'value'*")]
    [InlineData("struct Lamp { bool on; void Toggle(bool value) { on = value; } } void Main() { Lamp lamps[2]; u8 i = 1; ref Lamp w = ref lamps[i]; u8 x = 6; w.Toggle(x); }", "Cannot pass an integer to 'w.Toggle' as bool parameter 'value'*")]
    [InlineData("interface IKind { pure u8 Value(); } struct K : IKind { u8 v; pure u8 Value() => v; } struct Lamp { bool on; void Set<T>(bool value, T kind) where T : IKind { on = value; } } void Main() { Lamp l; K k; u8 x = 6; l.Set(x, k); }", "Cannot pass an integer to 'l.Set' as bool parameter 'value'*")]
    [InlineData("interface IKind { pure u8 Value(); } struct K : IKind { u8 v; pure u8 Value() => v; } struct Lamp { bool on; void Set<T>(bool value, T kind) where T : IKind { on = value; } } void Main() { Lamp lamps[2]; K k; u8 i = 1; u8 x = 6; lamps[i].Set(x, k); }", "Cannot pass an integer to 'lamps[i].Set' as bool parameter 'value'*")]
    public void Rejects_arithmetic_and_results_that_could_leave_a_bool_other_than_0_or_1(string source, string expected, string? code = null, string? located = null)
    {
        var action = () => Prepare(source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
        if (code is not null)
        {
            DiagnosticAssert.Throws(() => Prepare(source), code, source, located!);
        }
    }

    [Fact]
    public void Accepts_bools_from_bool_values_and_integers_from_bools()
    {
        const string source = """
            const Debug = true;
            struct Flags { bool on; u8 count; }
            struct Holder { bool on[2]; u8 n; }
            struct Lit { bool on; } struct Dark { u8 n; } union Lamp(Lit, Dark);
            inline bool IsSmall(u8 value) { return value < 3; }
            inline void Toggle(ref Flags flags) { flags.on = !flags.on; }
            inline bool IsOn(this Flags flags) { return flags.on; }

            void Main()
            {
                u8 x = 5;
                bool a = x != 0;
                bool b = !a;
                bool c = a & b | (x < 3) ^ Debug;
                bool d = (bool)c;
                bool h = 1;
                h = (bool)0;
                bool e = IsSmall(x) ? a : false;
                let f = a & b;
                bool g = f;
                Flags flags = { on: a, count: 2 };
                Holder holder;
                Lit lit = { on: true };
                Lamp lamp = lit;
                bool lampOn = false;
                switch (lamp) { case Lit l { lampOn = l.on; l.on = lampOn; } case Dark d { } }
                bool lampLit = lamp switch { Lit lit2 => lit2.on, Dark dark => dark.n != 0 };
                bool seen[2];
                seen[0] = flags.on;
                b &= c;
                Toggle(ref flags);
                u8 count = a;
                count = count + b;
                let shifted = a << 1;
                bool k = x switch { 0 => true, _ => false };
                bool n = flags.IsOn();
                bool fieldElement = holder.on[1];
                holder.on[0] = fieldElement;
            }
            """;

        Prepare(source);
    }

    // Two enums are both numbers, and the same member name can hold another value in each, so a value of one never
    // reaches a place the other is declared for unless cast, whichever part of the value carries it, a let given one
    // included, and whichever call takes it: a struct method, or the method an interface parameter, a type parameter or
    // a union field reaches (#2421), each named as the author wrote the call.
    [Theory]
    [InlineData("u8 Take(B b) { return 0; } void Main() { u8 n = Take(A.Y); }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum B parameter 'b' of 'Take': one enum does not convert to another, and their members can hold different values. Write B.Y.")]
    [InlineData("u8 Take(u8 n, B b) { return 0; } void Main() { u8 n = Take(1, b: A.X); }", "Cannot store 'A.X' in function 'Main', a value of enum A, in enum B parameter 'b' of 'Take'*Write a member of B, such as B.P, or, to keep its number, cast it: (B)(A.X).")]
    [InlineData("void Main() { B v = A.Y; }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum B 'v'*", DiagnosticCodes.EnumConversion, "A.Y")]
    [InlineData("void Main() { bool c = true; B v = c ? B.P : A.Y; u8 n = 1; B s = n switch { 0 => B.P, _ => A.X }; }", "Cannot store 'A.Y'*in enum B 'v'*Cannot store 'A.X'*in enum B 's'*")]
    [InlineData("void Main() { B v = A.X | A.Y; }", "Cannot store 'A.X'*in enum B 'v'*Cannot store 'A.Y'*in enum B 'v'*")]
    [InlineData("void Main() { B v = B.P; v |= A.Y; }", "Cannot store 'A.Y'*in enum B 'v'*")]
    [InlineData("B Pick() { return A.Y; } void Main() { B v = Pick(); }", "Cannot store 'A.Y'*in the enum B result of 'Pick'*")]
    [InlineData("inline pure B Pick(bool c) => c ? A.Y : B.P; void Main() { B v = Pick(true); }", "Cannot store 'A.Y'*in the enum B result of 'Pick'*", DiagnosticCodes.EnumConversion, "A.Y")]
    [InlineData("void Main() { let a = A.Y; B v = a; }", "Cannot store 'a'*a value of enum A, in enum B 'v'*")]
    [InlineData("void Main() { bool c = true; let a = c ? A.X : B.P; }", "Cannot store 'B.P' in function 'Main', a value of enum B, in enum A 'a'*cast this part: (A)(B.P).")]
    [InlineData("struct Bar { u8 v; void Set(B b) { v = b; } void Go() { Set(A.Y); } } void Main() { Bar bar; bar.Go(); }", "Cannot store 'A.Y' in function 'Go', a value of enum A, in enum B parameter 'b' of 'Set':*")]
    [InlineData("interface IKind { void Set(B b); } struct K : IKind { u8 v; void Set(B b) { v = b; } } struct Pool<T> where T : IKind { T slot; void Mark() { let a = A.Y; slot.Set(a); } void Put(B b) { slot.Set(b); } } void Main() { Pool<K> pool; let a = A.Y; pool.slot.Set(a); pool.Put(A.Y); }", "Cannot store 'a', a value of enum A, in enum B parameter 'b' of 'slot.Set':*Cannot store 'a' in function 'Main', a value of enum A, in enum B parameter 'b' of 'pool.slot.Set':*Cannot store 'A.Y' in function 'Main', a value of enum A, in enum B parameter 'b' of 'pool.Put':*Write B.Y.")]
    [InlineData("interface IKind { void Set(B b); } struct K : IKind { u8 v; void Set(B b) { v = b; } } struct J : IKind { u8 v; void Set(B b) { v = b; } } union Slot(K, J) : IKind; struct Holder { Slot s; void Go() { let a = A.Y; s.Set(a); } } void Advance(ref IKind value) { let a = A.Y; value.Set(a); } void Main() { K k; Advance(ref k); Holder h; h.Go(); }", "Cannot store 'a' in function 'Go', a value of enum A, in enum B parameter 'b' of 's.Set':*Cannot store 'a' in function 'Advance', a value of enum A, in enum B parameter 'b' of 'value.Set':*")]
    [InlineData("struct Bar { A Get() { return A.X; } } void Main() { Bar bar; B v = bar.Get(); }", "Cannot store 'bar.Get()' in function 'Main', a value of enum A, in enum B 'v':*")]
    [InlineData("struct Bar { A Get() { return A.X; } } struct Baz { A Get() { return A.Y; } } void Main() { Bar bar; B v = bar.Get(); }", "Cannot store 'bar.Get()' in function 'Main', a value of enum A, in enum B 'v':*")]
    [InlineData("struct Lamp { u8 v; A Kind() { return A.Y; } void Go() { B b = Kind(); B c = Pick(lamp); } } A Pick(Lamp l) { return A.Y; } void Main() { Lamp l; l.Go(); }", "Cannot store 'Kind()' in function 'Go', a value of enum A, in enum B 'b':*cast it: (B)(Kind()).*Cannot store 'Pick(lamp)' in function 'Go', a value of enum A, in enum B 'c':*")]
    [InlineData("struct W { u8 n; } A Kind(this W w) { return A.X; } void Main() { W w; B v = Kind(w); }", "Cannot store 'Kind(w)' in function 'Main', a value of enum A, in enum B 'v':*")]
    [InlineData("struct Playing { B b; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, B b) { p.b = b; } void Main() { State s; switch (s) { case Playing playing { playing.Set(A.Y); } case Paused paused { } } }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum B parameter 'b' of 'playing.Set':*", DiagnosticCodes.EnumConversion, "A.Y")]
    [InlineData("struct Playing { B b; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, B b) { p.b = b; } void Main() { State s; switch (s) { case Playing playing { Set(playing, A.Y); } case Paused paused { } } }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum B parameter 'b' of 'Set':*", DiagnosticCodes.EnumConversion, "A.Y")]
    [InlineData("struct Playing { B b; } struct Paused { u8 m; } union State(Playing, Paused); void Set(this Playing p, B b) { p.b = b; } void Main() { State s; A a = s switch { Playing playing => playing.b, Paused paused => A.X }; }", "Cannot store 'playing.b' in function 'Main', a value of enum B, in enum A 'a':*", DiagnosticCodes.EnumConversion, "playing.b")]
    public void Rejects_a_value_of_one_enum_where_another_is_declared(string source, string expected, string? code = null, string? located = null)
    {
        const string enums = "enum A { X, Y } enum B { P, Y } ";
        var action = () => Prepare(enums + source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
        if (code is not null)
        {
            DiagnosticAssert.Throws(() => Prepare(enums + source), code, enums + source, located!);
        }
    }

    // An enum whose values fit no byte is stored as a word, and is still that enum to the rule (#2438): a value of
    // another enum does not reach it, nor a value of it another enum, wherever it is declared.
    [Theory]
    [InlineData("void Main() { W v = A.Y; }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum W 'v':*Write W.Y.", DiagnosticCodes.EnumConversion, "A.Y")]
    [InlineData("B Pick() { return W.Y; } void Main() { B v = Pick(); }", "Cannot store 'W.Y' in function 'Pick', a value of enum W, in the enum B result of 'Pick': one enum does not convert to another, and their members can hold different values. Write B.Y.")]
    [InlineData("const A Kept = 1; void Main() { B b = Kept; }", "Cannot store 'Kept' in function 'Main', a value of enum A, in enum B 'b':*")]
    [InlineData("void Main() { u8 n = 1; B b = (W)n; }", "Cannot store '(W)n' in function 'Main', a value of enum W, in enum B 'b':*")]
    [InlineData("u8 Take(W w) { return 0; } void Main() { u8 n = Take(A.Y); }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum W parameter 'w' of 'Take':*")]
    [InlineData("W Pick() { return A.Y; } void Main() { W v = Pick(); }", "Cannot store 'A.Y'*in the enum W result of 'Pick'*")]
    [InlineData("void Main() { W w = W.P; B b = w; B c = W.Y; }", "Cannot store 'w' in function 'Main', a value of enum W, in enum B 'b':*Cannot store 'W.Y' in function 'Main', a value of enum W, in enum B 'c':*Write B.Y.", DiagnosticCodes.EnumConversion, "w")]
    [InlineData("struct S { W w; } void Main() { S s; s.w = A.Y; W v = W.P; v = A.Y; bool c = true; let a = c ? W.P : W.Y; B b = a; }", "Cannot store 'A.Y' in function 'Main', a value of enum A, in enum W 's.w':*Cannot store 'A.Y' in function 'Main', a value of enum A, in enum W 'v':*Cannot store 'a' in function 'Main', a value of enum W, in enum B 'b':*")]
    [InlineData("interface IKind { void Set(W w); } struct K : IKind { u16 v; void Set(W w) { v = w; } } struct J : IKind { u16 v; void Set(W w) { v = w; } } union Slot(K, J) : IKind; struct Holder { Slot s; void Go() { s.Set(A.Y); } } void Advance(ref IKind value) { value.Set(A.Y); } void Main() { K k; Advance(ref k); Holder h; h.Go(); }", "Cannot store 'A.Y' in function 'Go', a value of enum A, in enum W parameter 'w' of 's.Set':*Cannot store 'A.Y' in function 'Advance', a value of enum A, in enum W parameter 'w' of 'value.Set':*")]
    public void Rejects_a_value_of_another_enum_where_a_wide_enum_is_declared(string source, string expected, string? code = null, string? located = null)
    {
        const string enums = "enum A { X, Y } enum B { P, Y } enum W { P = 500, Y = 600 } ";
        var action = () => Prepare(enums + source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
        if (code is not null)
        {
            DiagnosticAssert.Throws(() => Prepare(enums + source), code, enums + source, located!);
        }
    }

    // A receiver function composition placed in a namespace is renamed, and a message quotes its call as its author wrote it.
    [Fact]
    public void Quotes_a_call_of_a_renamed_receiver_function_by_its_written_name()
    {
        var parsed = new RetroSharpParser().Parse(
            "enum A { X, Y } enum B { P, Y } struct Bat { u8 n; } A Game_Kind(this Bat bat) { return A.X; } void Main() { Bat bat; B v = bat.Kind(); }").Value;
        var program = parsed.With(declarations: [.. parsed.Declarations, new DeclarationSymbol(DeclarationKind.Function, "Game_Kind", "", "Kind", "Game")]);

        var action = () => Prepared.Of(program);

        action.Should().Throw<InvalidOperationException>().WithMessage("Cannot store 'bat.Kind()' in function 'Main', a value of enum A, in enum B 'v':*");
    }

    [Fact]
    public void Accepts_enums_from_integers_integers_from_enums_and_casts_between_enums()
    {
        const string source = """
            enum A { X, Y }
            enum B { P = 1, Q = 2 }
            enum W { P = 500, Q = 600 }
            u8 Take(B b) { return b; }
            B Pick(u8 n) { return n; }
            interface IKind { void Set(B b); }
            struct K : IKind { u8 v; void Set(B b) { v = b; } }
            struct Pool<T> where T : IKind { T slot; void Put(B b) { let kept = b; slot.Set(kept); } }

            void Main()
            {
                Pool<K> pool;
                pool.Put(B.Q);
                u8 n = B.Q;
                u8 k = A.Y;
                B fromNumber = k;
                B flags = B.P | B.Q;
                flags |= B.Q;
                B w = 1;
                B cast = (B)A.Y;
                n = Take(2) + Take(B.Q) + Take((B)A.X);
                w = Pick(n);
                let same = B.Q;
                bool c = n > 1;
                w = c ? same : B.P;
                B sum = A.Y + 1;
                let mixed = c ? A.X : 5;
                u8 asByte = mixed;
                W wide = W.P;
                W widened = 700;
                W castWide = (W)A.Y;
                let keptWide = c ? W.P : W.Q;
                wide = keptWide;
                u16 wideSum = W.Q + 1;
                i8 step = -1;
                wide += step;
                wide ^= step;
                u16 m = wide;
            }
            """;

        Prepare(source);
    }

    [Theory]
    [InlineData("inline u8 Read() { Cell kept; kept.n = 1; return kept; } void Main() { u8 r = Read(); }", "the u8 result of 'Read'")]
    [InlineData("u8 Read(Cell kept) => kept; void Main() { Cell c; c.n = 1; u8 r = Read(c); }", "the u8 result of 'Read'")]
    [InlineData("void Main() { Cell kept; kept.n = 1; u8 r = kept; }", "u8 'r'")]
    [InlineData("void Main() { Cell kept; kept.n = 1; u8 r = 0; r = kept; }", "u8 'r'")]
    [InlineData("void Main() { Cell kept; kept.n = 1; bool r = kept; }", "bool 'r'")]
    [InlineData("enum Mode { On } void Main() { Cell kept; kept.n = 1; Mode r = kept; }", "enum Mode 'r'")]
    [InlineData("inline bool Read() { Cell kept; kept.n = 1; return kept; } void Main() { bool r = Read(); }", "the bool result of 'Read'")]
    public void Rejects_storing_an_aggregate_value_where_a_scalar_is_declared(string body, string place)
    {
        var source = "struct Cell { u8 n; } " + body;

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, "kept");

        error.Message.Should().StartWith($"Cannot store 'kept', a value of type 'Cell', in {place}:");
    }

    [Fact]
    public void A_union_value_where_a_scalar_is_declared_is_told_to_select_a_case()
    {
        const string source = "struct A { u8 value; } struct B { u8 value; } union U(A, B); void Main() { U kept; u8 r = kept; }";

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, "kept");

        error.Message.Should().EndWith("Select one of its cases with a type pattern and store a field of that case instead.");
    }

    // A declaration's initializer keeps the type its author wrote, so one of another type is no value of the declared one,
    // reported before its fields are judged against the declared type's (#2796).
    [Theory]
    [InlineData("struct C { u8 x; } struct D { u8 x; } void Main() { C c = D { x: 1 }; }", "{ x: 1 }",
        "Cannot store 'D { ... }', a value of type 'D', in C 'c': only a value of type 'C' stores there. Build one, such as C { ... }, instead.")]
    [InlineData("struct P { bool on; } struct Q { u8 on; u8 z; } void Main() { bool x = true; Q q = P { on: x }; }", "{ on: x }",
        "Cannot store 'P { ... }', a value of type 'P', in Q 'q': only a value of type 'Q' stores there. Build one, such as Q { ... }, instead.")]
    [InlineData("struct P { u8 on; } struct Q { bool on; } void Main() { u8 x = 1; Q q = P { on: x }; }", "{ on: x }",
        "Cannot store 'P { ... }', a value of type 'P', in Q 'q': only a value of type 'Q' stores there. Build one, such as Q { ... }, instead.")]
    [InlineData("struct A { u8 x; } void Main() { u8 b = A { x: 1 }; }", "{ x: 1 }",
        "Cannot store 'A { ... }', a value of type 'A', in u8 'b': it converts to no number or enum. Store one of its fields instead.")]
    public void Rejects_a_declaration_whose_initializer_names_another_type(string source, string located, string message)
    {
        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, located);

        error.Message.Should().Be(message);
    }

    // The rule that judges a value stored where a scalar is declared judges it where a struct is: one error at
    // the value, whatever the store (#2831).
    [Theory]
    [InlineData("void Main() { A a; a.x = 1; B b; b = a; }", "a", "a value of type 'A', in B 'b'")]
    [InlineData("void Main() { A a; a.x = 1; H h; h.pt = a; }", "a", "a value of type 'A', in B 'h.pt'")]
    [InlineData("void Main() { A a; a.x = 1; B bs[2]; bs[1] = a; }", "a", "a value of type 'A', in B 'bs[1]'")]
    [InlineData("void Main() { A a; a.x = 1; B b = a; }", "a", "a value of type 'A', in B 'b'")]
    [InlineData("B Make() { A a; a.x = 1; return a; } void Main() { B b; b = Make(); }", "a", "a value of type 'A', in the B result of 'Make'")]
    [InlineData("void Main() { B b; b = 5; }", "5", "a value of type 'u8', in B 'b'")]
    [InlineData("void Main() { B bs[2] = [ 1, 2 ]; }", "1", "a value of type 'u8', in an element of 'bs' (B)")]
    [InlineData("void Main() { C c = C { x: 1 }; D d = D { x: 2 }; d = c; }", "c", "a value of type 'C', in D 'd'")]
    [InlineData("void Main() { A a; a.x = 1; U u = a; S s; s = u; }", "u", "a value of type 'U', in S 's'")]
    public void Rejects_storing_a_value_of_another_type_where_an_aggregate_is_declared(string body, string located, string message)
    {
        var source = "struct A { u8 x; } struct B { u8 x; } struct S { u8 x; } struct H { B pt; } struct C { u8 x; } struct D { u8 x; } union U(A, B); " + body;

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, located);

        error.Message.Should().StartWith($"Cannot store '{located}', {message}: ");
    }

    // An initializer is a value of the type it names, stored by the same rule.
    [Theory]
    [InlineData("B b; b = A { x: 1 };", "a value of type 'A', in B 'b'", "only a value of type 'B' stores there. Build one, such as B { ... }, instead.")]
    [InlineData("u8 a[2]; a[0] = A { x: 1 };", "a value of type 'A', in u8 'a[0]'", "it converts to no number or enum. Store one of its fields instead.")]
    public void Rejects_an_initializer_of_another_type_than_its_destination(string body, string message, string advice)
    {
        var source = "struct A { u8 x; } struct B { u8 x; } void Main() { " + body + " }";

        var error = DiagnosticAssert.Throws(() => Prepare(source), DiagnosticCodes.StructCopyMismatch, source, "{ x: 1 }");

        error.Message.Should().Be($"Cannot store 'A {{ ... }}', {message}: {advice}");
    }

    private static ProgramSyntax Prepare(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        parse.Should().Succeed();
        return Prepared.Of(parse.Value).Program;
    }
}
