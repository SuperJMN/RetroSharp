using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public sealed class IntegerConstantStoreTests
{
    [Theory]
    [InlineData(
        "void Main(){ u8 value = 5u16; }",
        "Integer literal 5u16 has suffix 'u16' but is stored in u8 'value'. Write 5 or 5u8.")]
    [InlineData(
        "const u8 Value = 5u16; void Main(){ }",
        "Integer literal 5u16 has suffix 'u16' but is stored in u8 constant 'Value'. Write 5 or 5u8.")]
    [InlineData(
        "void Main(){ i8 value = 5u8; }",
        "Integer literal 5u8 has suffix 'u8' but is stored in i8 'value'. Write 5 or 5i8.")]
    [InlineData(
        "void Main(){ u8 s = 2; let value = s + 70000; }",
        "Cannot infer type of let 'value' from the constant 70000, which fits no integer type (allowed -32768..65535); use a constant in that range.",
        DiagnosticCodes.ConstantOutOfRange,
        "s + 70000")]
    [InlineData(
        "void Main(){ let value = missing; }",
        "Cannot infer type of let 'value' safely from unknown symbol 'missing'; add an explicit cast.",
        DiagnosticCodes.CannotInferLetType,
        "missing")]
    [InlineData(
        "void Main(){ u8 value = (u8)256; }",
        "Constant 256 does not fit a cast to u8 (allowed -128..255). Use a value in that range.")]
    [InlineData(
        "void Main(){ i16 value = (i16)-32769; }",
        "Constant -32769 does not fit a cast to i16 (allowed -32768..65535). Use a value in that range.")]
    [InlineData(
        "enum Mixed { Low = -1, High = 40000 } void Main(){ }",
        "Enum 'Mixed' has values from -1 to 40000, which no integer type holds: an enum is stored in u8 when its values fit 0..255, otherwise in u16 when they fit 0..65535 or in i16 when they fit -32768..32767. Give its members values in one of these ranges.")]
    [InlineData(
        "enum Past { Top = 2147483647, Next } void Main(){ }",
        "Enum 'Past' numbers 'Past.Next' after 'Past.Top', whose value 2147483647 is the largest a constant holds, so no integer type holds 'Past.Next': an enum is stored in u8 when its values fit 0..255, otherwise in u16 when they fit 0..65535 or in i16 when they fit -32768..32767. Give its members values in one of these ranges.",
        DiagnosticCodes.EnumValueRange,
        "Next")]
    [InlineData(
        "enum Twice { Once, Again, Once } void Main(){ }",
        "Enum member 'Twice.Once' is already declared.")]
    [InlineData(
        "struct S { u8 a; u8 b; u8 c; } enum Sized { Q = sizeof(S) * 100 } void Main(){ }",
        "Enum 'Sized' gives 'Sized.Q' the value 300, which fits no byte, but 'Sized' is stored in a byte: the compiler chooses an enum's storage before sizeof, offsetof, countof and const array elements are known, and one of its members uses them. Give its members values that fold from literals and constants alone, so it is stored in u16 or i16, or keep them within 0..255.")]
    public void Rejects_invalid_literal_conversions(string source, string expected, string? code = null, string? located = null)
    {
        var action = () => Finalize(source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
        if (code is not null)
        {
            DiagnosticAssert.Throws(() => Finalize(source), code, source, located!);
        }
    }

    [Fact]
    public void Accepts_a_cast_constant_that_fits()
    {
        Finalize("void Main() { u8 fromCast = (u16)5; }");
    }

    [Theory]
    [InlineData("void Helper(u8 value = 5u16) { } void Main() { }", "u8 parameter 'value' of 'Helper'")]
    [InlineData("void Main() { u8 values[1] = [5u16]; }", "an element of 'values' (u8)")]
    [InlineData("struct Data { u8 value; } void Main() { Data data = { value: 5u16 }; }", "u8 'data.value'")]
    public void Rejects_mismatched_literal_suffixes_in_declared_storage_initializers(string source, string place)
    {
        var action = () => Finalize(source);

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"Integer literal 5u16 has suffix 'u16' but is stored in {place}. Write 5 or 5u8.");
    }

    [Theory]
    [InlineData("void Helper(u8 value = 256) { } void Main() { }", "u8 parameter 'value' of 'Helper'", "")]
    [InlineData("void Main() { u8 values[1] = [256]; }", "an element of 'values' (u8)", "wider")]
    [InlineData("struct Data { u8 value; } void Main() { Data data = { value: 256 }; }", "u8 'data.value'", "wider")]
    public void Rejects_out_of_range_literals_in_declared_storage_initializers(string source, string place, string wider)
    {
        var action = () => Finalize(source);

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"Constant 256 does not fit {place} (allowed 0..255). Use a value in that range{(wider.Length == 0 ? "" : ", or store it in a wider type")}.");
    }

    [Theory]
    [InlineData("void Main(){ u8 a = 0; a = 300; }",
        "Constant 300 does not fit u8 'a' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct Point { u8 X; } void Main(){ Point p; p.X = 300; }",
        "Constant 300 does not fit u8 'p.X' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct Point { u8 X; } void Main(){ Point p; p = Point { X: 300 }; }",
        "Constant 300 does not fit u8 'p.X' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct Pos { u8 X; } struct Point { Pos Pos; } void Main(){ Point p; p.Pos.X = 300; }",
        "Constant 300 does not fit u8 'p.Pos.X' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 a[2]; a[1] = 300; }",
        "Constant 300 does not fit u8 'a[1]' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 a = 0; a = 5u16; }",
        "Integer literal 5u16 has suffix 'u16' but is stored in u8 'a'. Write 5 or 5u8.")]
    [InlineData("void Main(){ i8 a = 0; a = -5i16; }",
        "Integer literal -5i16 has suffix 'i16' but is stored in i8 'a'. Write -5 or -5i8.")]
    [InlineData("struct Point { u8 Y; } void Main(){ Point p; p = Point { Y: 3u16 }; }",
        "Integer literal 3u16 has suffix 'u16' but is stored in u8 'p.Y'. Write 3 or 3u8.")]
    [InlineData("void F(u8 x) { } void Main(){ F(300); }",
        "Constant 300 does not fit u8 parameter 'x' of 'F' (allowed 0..255). Use a value in that range.")]
    [InlineData("struct A { u8 v; } void Set(this A a, u8 x) { } void Main(){ A a; a.Set(300); }",
        "Constant 300 does not fit u8 parameter 'x' of 'a.Set' (allowed 0..255). Use a value in that range.")]
    [InlineData("interface IKind { pure u8 Value(); } struct K : IKind { u8 v; pure u8 Value() => v; } struct Lamp { u8 n; void Set<T>(u8 x, T kind) where T : IKind { n = x; } } void Main(){ Lamp lamps[2]; K k; u8 i = 1; lamps[i].Set(300, k); }",
        "Constant 300 does not fit u8 parameter 'x' of 'lamps[i].Set' (allowed 0..255). Use a value in that range.")]
    [InlineData("u8 F() { return 300; } void Main(){ }",
        "Constant 300 does not fit the u8 result of 'F' (allowed 0..255). Use a value in that range.")]
    [InlineData("static class Geometry { static void Move(u8 x) { } } void Main(){ Geometry.Move(300); }",
        "Constant 300 does not fit u8 parameter 'x' of 'Geometry.Move' (allowed 0..255). Use a value in that range.")]
    [InlineData("static class Geometry { static u8 Size() { return 300; } } void Main(){ }",
        "Constant 300 does not fit the u8 result of 'Geometry.Size' (allowed 0..255). Use a value in that range.")]
    [InlineData("struct P { u8 X; } void Main(){ P ps[2]; ps[1].X = 300; }",
        "Constant 300 does not fit u8 'ps[1].X' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct P { u8 X; } void Main(){ P ps[2]; ps[0] = P { X: 300 }; }",
        "Constant 300 does not fit u8 'ps[0].X' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct P { u8 X; } void Main(){ P ps[1] = [P { X: 300 }]; }",
        "Constant 300 does not fit u8 field 'X' of an element of 'ps' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct P { u8 X; } void Main(){ P ps[1] = [{ X: 300 }]; }",
        "Constant 300 does not fit u8 field 'X' of an element of 'ps' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u16 w = 0; w = 70000; }",
        "Constant 70000 does not fit u16 'w' (allowed 0..65535). Use a value in that range.")]
    [InlineData("struct Counter { u8 v; void Reset() { v = 300; } } void Main(){ }",
        "Constant 300 does not fit u8 'v' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct Counter { u8 v; void Set(u8 x) { v = x; } void Reset() { Set(300); } } void Main(){ }",
        "Constant 300 does not fit u8 parameter 'x' of 'Set' (allowed 0..255). Use a value in that range.")]
    [InlineData("struct P { u8 xs[2]; } void Main(){ P p; p.xs[1] = 300; }",
        "Constant 300 does not fit u8 'p.xs[1]' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    public void Rejects_constants_stored_by_assignment_argument_or_return(string source, string expected)
    {
        var action = () => Finalize(source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
    }

    [Fact]
    public void Accepts_in_range_stores_and_arithmetic_on_compound_assignment()
    {
        const string source = """
            struct Point { u8 X; }
            void F(u8 x) { }
            u8 G() { return 255; }

            void Main()
            {
                u8 a = 0;
                u8 values[2];
                Point p;
                a = 255;
                a = 128;
                a += 1;
                values[1] = 200;
                p.X = 7;
                p = Point { X: 9 };
                F(255);
            }
            """;

        Finalize(source);
    }

    [Fact]
    public void Accepts_matching_literals_boundaries_inference_and_runtime_casts()
    {
        const string source = """
            type Byte = u8;
            const Wide = 300u16;

            void Main()
            {
                Byte exact = 5u8;
                u16 widenedLiteral = 5;
                u16 word = Wide;
                u8 narrowedRuntime = (u8)word;
                u8 castLiteral = (u8)5u16;
                i8 bytePattern = (i8)200;
                u8 byteHigh = (u8)255;
                u8 byteLow = (u8)-128;
                u8 byteNegativePattern = (u8)-128;
                i8 signedByteHighPattern = (i8)255;
                u16 wordHigh = (u16)65535;
                i16 wordLow = (i16)-32768;
                u16 wordNegativePattern = (u16)-32768;
                i16 signedWordHighPattern = (i16)65535;
                let inferredWord = word;
            }
            """;

        Finalize(source);
    }

    [Theory]
    [InlineData("void Main(){ u8 x = 256; }", "Constant 256 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 x = -1; }", "Constant -1 does not fit u8 'x' (allowed 0..255). Write (u8)-1 to store its bit pattern, or store it in a wider type.")]
    [InlineData("void Main(){ i8 m = 0xFF; }", "Constant 0xFF does not fit i8 'm' (allowed -128..127). Write (i8)0xFF to store its bit pattern, or store it in a wider type.")]
    [InlineData("void Main(){ i8 m = -129; }", "Constant -129 does not fit i8 'm' (allowed -128..127). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u16 w = -1; }", "Constant -1 does not fit u16 'w' (allowed 0..65535). Write (u16)-1 to store its bit pattern.")]
    [InlineData("void Main(){ i16 a = 40000; }", "Constant 40000 does not fit i16 'a' (allowed -32768..32767). Write (i16)40000 to store its bit pattern.")]
    [InlineData("enum Tile { Sky, Brick } void Main(){ Tile t = 300; }", "Constant 300 does not fit enum Tile 't' (allowed 0..255). Use a value in that range.")]
    [InlineData("enum Tile { Sky, Brick } void Put(Tile t) { } void Main(){ Put(-1); }", "Constant -1 does not fit enum Tile parameter 't' of 'Put' (allowed 0..255). Write (u8)-1 to store its bit pattern.")]
    [InlineData("enum Far { Near, Last = 600 } void Main(){ Far f = 70000; }", "Constant 70000 does not fit enum Far 'f' (allowed 0..65535). Use a value in that range.")]
    [InlineData("const Big = 300u16; void Main(){ u8 x = Big; }", "Constant Big (300) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const Mask = 0xFF; void Main(){ i8 x = Mask; }", "Constant Mask (255) does not fit i8 'x' (allowed -128..127). Write (i8)Mask to store its bit pattern, or store it in a wider type.")]
    [InlineData("static class Limits { const Big = 300; } void Main(){ u8 x = Limits.Big; }", "Constant Limits.Big (300) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const Big = 300; void Main(){ const Local = Big + 1; u8 x = Local; }", "Constant Local (301) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const Big = 300; void Main(){ u8 x = 0; x = Big - 1; }", "Constant Big - 1 (299) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 x = 0; bool c = x == 0; x = c ? 300 : 0; }", "Constant 300 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 x = 0; bool c = x == 0; x = c ? 0 : 300; }", "Constant 300 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 x = 0; x = x switch { 0 => 300, _ => 1 }; }", "Constant 300 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("void Main(){ u8 x = 0; x = x switch { 0 => 1, _ => 300 }; }", "Constant 300 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const On = true; void Main(){ u8 x = On ? 300 : 0; }", "Constant On ? 300 : 0 (300) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const Big = 300; void Main(){ u8 x = (u8)Big; }", "Constant Big (300) does not fit a cast to u8 (allowed -128..255). Use a value in that range.")]
    [InlineData("const i8 Mask = (i8)0xFF; void Main(){ u8 x = Mask; }", "Constant Mask (-1) does not fit u8 'x' (allowed 0..255). Write (u8)Mask to store its bit pattern, or store it in a wider type.")]
    [InlineData("void F(i16 x) { } void Main(){ F(32768); }", "Constant 32768 does not fit i16 parameter 'x' of 'F' (allowed -32768..32767). Write (i16)32768 to store its bit pattern.")]
    [InlineData("void Main(){ let d = 300u8; }", "Cannot store 300u8 in u8 'd': integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ u8 a = 0; bool b = a == 255i8; }", "Integer literal 255i8 does not fit i8 (allowed -128..127). Write (i8)255 for its bit pattern.")]
    [InlineData("void Main(){ u8 a = 0; bool b = a == 300u8; }", "Integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("enum E { A = 300u8 } void Main(){ }", "Integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("struct S { u8 a[300u8]; } void Main(){ }", "Integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("enum E { A = -1u8, B = 2 } void Main(){ E e = E.A; }", "Integer literal -1u8 does not fit u8 (allowed 0..255). Write (u8)-1 for its bit pattern.")]
    [InlineData("void Main(){ u8 x = -1u8; }", "Cannot store -1u8 in u8 'x': integer literal -1u8 does not fit u8 (allowed 0..255). Write (u8)-1 for its bit pattern.")]
    [InlineData("void Main(){ u8 x = 300u8; }", "Cannot store 300u8 in u8 'x': integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ i8 x = -(-128i8); }", "Cannot store --128i8 in i8 'x': integer literal --128i8 does not fit i8 (allowed -128..127). Write (i8)128 for its bit pattern.")]
    [InlineData("void Main(){ u8 x = -128i8; }", "Integer literal -128i8 has suffix 'i8' but is stored in u8 'x'. It does not fit u8 (allowed 0..255). Write (u8)-128 for its bit pattern.")]
    [InlineData("void Main(){ u8 x = true ? 300i8 : 0; }", "Cannot store 300i8 in u8 'x': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("const A = 300i8; void Main(){ u8 x = A; }", "Cannot store 300i8 in i8 constant 'A': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ const B = 300u8; u8 x = B; }", "Cannot store 300u8 in u8 constant 'B': integer literal 300u8 does not fit u8 (allowed 0..255). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ u8 x = 300i8 + 0; }", "Integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void F(u8 x) { } void Main(){ F(300i8); }", "Cannot store 300i8 in u8 parameter 'x' of 'F': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("u8 F(){ return 300i8; } void Main(){ }", "Cannot store 300i8 in the u8 result of 'F': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("const u8 A = 300i8; void Main(){ }", "Cannot store 300i8 in u8 constant 'A': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ u8 x = (u8)300i8; }", "Cannot store 300i8 in u8 'x': integer literal 300i8 does not fit i8 (allowed -128..127). Write a value in that range, or the suffix of a type that holds it.")]
    [InlineData("void Main(){ u8 x = true ? 5i8 : 0; }", "Integer literal 5i8 has suffix 'i8' but is stored in u8 'x'. Write 5 or 5u8.")]
    [InlineData("void Main(){ i8 x = 200u8; }", "Integer literal 200u8 has suffix 'u8' but is stored in i8 'x'. It does not fit i8 (allowed -128..127). Write (i8)200 for its bit pattern.")]
    [InlineData("void F(u8 x) { } void Main(){ F(-1i8); }", "Integer literal -1i8 has suffix 'i8' but is stored in u8 parameter 'x' of 'F'. It does not fit u8 (allowed 0..255). Write (u8)-1 for its bit pattern.")]
    [InlineData("void Main(){ u8 x = 5i8; }", "Integer literal 5i8 has suffix 'i8' but is stored in u8 'x'. Write 5 or 5u8.")]
    [InlineData("const u8 A = B; const B = 300; void Main(){ }", "Constant B (300) does not fit u8 constant 'A' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const C = B + 1; const B = 300; void Main(){ u8 x = C; }", "Constant C (301) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const A = 1; void Main() { const A = 300; const D = A + 1; u8 x = D; }", "Constant D (301) does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("struct Counter { const Max = 300; u8 v; void Reset() { v = Max; } } void Main(){ }", "Constant Counter.Max (300) does not fit u8 'v' (allowed 0..255). Use a value in that range, or store it in a wider type.")]
    [InlineData("const i8 Mask = (u8)300; void Main(){ }", "Constant 300 does not fit a cast to u8 (allowed -128..255). Use a value in that range.")]
    public void Rejects_constant_values_the_storage_cannot_hold(string source, string expected)
    {
        var action = () => Finalize(source);

        action.Should().Throw<InvalidOperationException>().WithMessage(expected);
    }

    [Fact]
    public void Accepts_the_edges_of_each_type_bit_patterns_by_cast_and_names_a_variable_hides()
    {
        const string source = """
            const i8 Mask = (i8)0xFF;
            const i8 LowEdge = -128i8;
            const Wide = 0x1FFF;
            const Big = 300;

            void Take(i8 value) { }

            void Main()
            {
                let inferred = -128i8;
                Take(-128i8);
                u8 u8Low = 0;
                u8 u8High = 255;
                i8 i8Low = -128;
                i8 i8High = 127;
                u16 u16High = 65535;
                i16 i16Low = -32768;
                i16 i16High = 32767;
                i8 mask = (i8)0xFF;
                i8 low = -128i8;
                i16 wordLow = -32768i16;
                i8 plus = +127i8;
                bool atLow = low == -128i8;
                bool atWordLow = wordLow == -32768i16;
                i8 fromConstant = Mask;
                u8 negative = (u8)-1;
                i16 word = (i16)0xFFFF;
                i16 sum = Mask + 1;
                u8 chosen = true ? 5 : Big;
                u8 run = 0;
                bool c = run == 0;
                u8 either = c ? 1 : 2;
                {
                    u8 Big = 7;
                    u8 hidden = Big;
                    run = Big;
                }
            }
            """;

        Finalize(source);
    }

    // Each constant is read with the values of the scope that declares it, not an inner redeclaration of a name it reads.
    [Theory]
    [InlineData("const A = 1; const C = A + 1; void Main() { const A = 300; u8 x = C; }")]
    [InlineData("const A = 1; void Main() { const B = A + 1; { const A = 300; u8 x = B; } }")]
    // A helper's constant, in each copy an expansion makes of the helper under a name of its own.
    [InlineData("struct S { u8 v; } static class E { static inline u8 Pad(ref S s) { const u8 n = 2; u8 buf[n]; buf[1] = n; return s.v + buf[1]; } } void Main() { S s; u8 x = E.Pad(ref s) + E.Pad(ref s); }")]
    public void Reads_a_constant_with_the_values_of_its_own_scope(string source)
    {
        Finalize(source);
    }

    [Fact]
    public void Keeps_the_runtime_truncation_of_an_inline_helper_given_a_constant()
    {
        Finalize("inline u8 Low(u16 v) { u8 b = (u8)v; return b; } void Main() { u8 x = Low(300); }");
    }

    private static ProgramSyntax Finalize(string source)
    {
        var parse = new RetroSharpParser().Parse(source);
        parse.Should().Succeed();
        return Prepared.Finalized(parse.Value).Program;
    }
}
