namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// Diagnostic and contract tests for fixed-size array parameters (<c>T name[N]</c> and <c>ref T name[N]</c>):
/// element-type and length mismatches, read-only enforcement, <c>const</c> ROM <c>ref</c> rejection, bounds checks,
/// <c>pure</c> contracts, <c>ref</c> locals/returns, invalid declarations, and interface conformance (#4223).
/// Runtime value behaviour across all targets is covered in <c>LanguageFunctionTests</c> and <c>RuntimeTilemapSetCases</c>.
/// </summary>
public sealed class ArrayParameterTests
{
    [Fact]
    public void Array_parameter_element_type_and_length_mismatches_are_reported()
    {
        const string wrongLength = """
            u8 Sum(u8 data[4]) => data[0];
            void Main() { u8 big[6]; u8 x = Sum(big); }
            """;
        var lengthError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(wrongLength)), DiagnosticCodes.CallArgumentMismatch, wrongLength, "big");
        Assert.Contains("u8[4]", lengthError.Message);
        Assert.Contains("u8[6]", lengthError.Message);

        const string wrongElement = """
            u8 Sum(u8 data[4]) => data[0];
            void Main() { u16 words[4]; u8 x = Sum(words); }
            """;
        var elementError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(wrongElement)), DiagnosticCodes.CallArgumentMismatch, wrongElement, "words");
        Assert.Contains("u8[4]", elementError.Message);
        Assert.Contains("u16[4]", elementError.Message);

        const string scalarToArray = """
            u8 Sum(u8 data[4]) => data[0];
            void Main() { u8 single = 1; u8 x = Sum(single); }
            """;
        var scalarError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(scalarToArray)), DiagnosticCodes.CallArgumentMismatch, scalarToArray, "single");
        Assert.Contains("u8[4]", scalarError.Message);
        Assert.Contains("'u8'", scalarError.Message);

        const string conflictingGenericLengths = """
            void Copy<const N>(u8 src[N], ref u8 dst[N]) { dst[0] = src[0]; }
            void Main() { u8 a[4]; u8 b[6]; Copy(a, ref b); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(conflictingGenericLengths)), DiagnosticCodes.GenericCall, conflictingGenericLengths, "Copy(a, ref b)");

        const string wrongTail = """
            u8 Tail<const N>(u8 data[N + 1]) => data[N];
            void Main() { u8 a[5]; u8 t = Tail<3>(a); }
            """;
        var tailError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(wrongTail), Whole()), DiagnosticCodes.CallArgumentMismatch, wrongTail, "a");
        Assert.Contains("u8[4]", tailError.Message);
        Assert.Contains("u8[5]", tailError.Message);

        // Generic type parameter <T> does not unify with an array type (no 'Counter[2]' type argument leak).
        const string genericRefArrayInferred = """
            interface IBump { void Bump(); }
            struct Counter : IBump { u8 n; void Bump() { n += 1; } }
            void Step<T>(ref T p) where T : IBump { p.Bump(); }
            void Main() { Counter cs[2]; Step(ref cs); }
            """;
        var inferredError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(genericRefArrayInferred), Whole()), DiagnosticCodes.GenericCall, genericRefArrayInferred, "Step(ref cs)");
        Assert.DoesNotContain("Counter[2]", inferredError.Message);

        // Explicit <Counter> with whole array gives the unified element-indexing advice.
        const string genericRefArrayExplicit = """
            interface IBump { void Bump(); }
            struct Counter : IBump { u8 n; void Bump() { n += 1; } }
            void Step<T>(ref T p) where T : IBump { p.Bump(); }
            void Main() { Counter cs[2]; Step<Counter>(ref cs); }
            """;
        var explicitError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(genericRefArrayExplicit), Whole()), DiagnosticCodes.CallArgumentMismatch, genericRefArrayExplicit, "ref cs");
        Assert.Contains("parameter 'p' of type 'Counter' does not take an argument of type 'Counter[2]'", explicitError.Message);
        Assert.Contains("'cs' is a whole array; pass one element with 'ref cs[index]' instead.", explicitError.Message);

        // Whole-array element advice works through type aliases via semantic match, not string comparison.
        const string aliasedWholeArrayRef = """
            struct Enemy { u8 hp; }
            type Foe = Enemy;
            void Hit(ref Enemy e) { e.hp = 0; }
            void Main() { Foe foes[2]; Hit(ref foes); }
            """;
        var aliasError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(aliasedWholeArrayRef), Whole()), DiagnosticCodes.CallArgumentMismatch, aliasedWholeArrayRef, "ref foes");
        Assert.Contains("'foes' is a whole array; pass one element with 'ref foes[index]' instead.", aliasError.Message);
    }

    [Fact]
    public void Mutating_a_read_only_array_parameter_or_passing_const_array_by_ref_is_rejected()
    {
        const string writeElement = """
            void Bad(u8 data[4]) { data[0] = 1; }
            void Main() { u8 a[4]; Bad(a); }
            """;
        var writeError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(writeElement)), DiagnosticCodes.FixedAggregateRefViolation, writeElement, "data[0] = 1");
        Assert.Contains("read-only", writeError.Message);
        Assert.Contains("'data[...]'", writeError.Message);

        const string writeStructElementPostfix = """
            struct Outer { u8 y; }
            void Bad(Outer items[2]) { items[1].y++; }
            void Main() { Outer items[2]; Bad(items); }
            """;
        var postfixError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(writeStructElementPostfix)), DiagnosticCodes.FixedAggregateRefViolation, writeStructElementPostfix, "items[1].y++");
        Assert.Contains("postfix member mutation 'items[...].y++'", postfixError.Message);

        const string writeNestedStructElement = """
            struct Inner { u8 x; }
            struct Outer { Inner inner; }
            void Bad(Outer items[2], u8 i) { items[i].inner.x = 1; }
            void Main() { Outer items[2]; Bad(items, 0); }
            """;
        var nestedError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(writeNestedStructElement)), DiagnosticCodes.FixedAggregateRefViolation, writeNestedStructElement, "items[i].inner.x = 1");
        Assert.Contains("'items[...].inner.x'", nestedError.Message);

        const string indexedRefOnReadOnlyParam = """
            struct Item { u8 x; }
            void Reset(ref Item item) { item.x = 0; }
            void Bad(Item items[2]) { Reset(ref items[0]); }
            void Main() { Item items[2]; Bad(items); }
            """;
        var indexedRefError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(indexedRefOnReadOnlyParam)), DiagnosticCodes.FixedAggregateRefViolation, indexedRefOnReadOnlyParam, "items[0]");
        Assert.Contains("writable fixed array for indexed ref", indexedRefError.Message);
        Assert.DoesNotContain("local array", indexedRefError.Message);

        const string forwardRef = """
            void Write(ref u8 dst[4]) { dst[0] = 1; }
            void Bad(u8 data[4]) { Write(ref data); }
            void Main() { u8 a[4]; Bad(a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(forwardRef)), DiagnosticCodes.FixedAggregateRefViolation, forwardRef, "Write(ref data)");

        // A read-only parameter is no ref argument, also to a helper that only reads it: it may stand for a const array.
        const string forwardRefToReader = """
            const u8 Steps[] = [1, 2, 3, 4];
            u8 Peek(ref u8 dst[4]) => dst[2];
            u8 Relay(u8 data[4]) => Peek(ref data);
            void Main() { u8 r = Relay(Steps); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(forwardRefToReader)), DiagnosticCodes.FixedAggregateRefViolation, forwardRefToReader, "Peek(ref data)");

        const string constByRef = """
            const u8 Steps[] = [1, 2, 3, 4];
            void Write(ref u8 dst[4]) { dst[0] = 1; }
            void Main() { Write(ref Steps); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(constByRef)), DiagnosticCodes.FixedAggregateRefViolation, constByRef, "ref Steps");

        const string missingRef = """
            void Write(ref u8 dst[4]) { dst[0] = 1; }
            void Main() { u8 a[4]; Write(a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(missingRef), Whole()), DiagnosticCodes.FixedAggregateRefViolation, missingRef, "a");

        const string extraRef = """
            u8 Read(u8 data[4]) => data[0];
            void Main() { u8 a[4]; u8 x = Read(ref a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(extraRef), Whole()), DiagnosticCodes.FixedAggregateRefViolation, extraRef, "ref a");
    }

    [Fact]
    public void Array_parameter_bounds_are_checked_by_ArrayIndexRange()
    {
        const string source = """
            u8 OutOfRange<const N>(u8 data[N]) => data[N];
            void Main() { u8 a[4]; u8 x = OutOfRange(a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.ArrayIndexOutOfRange, source, "N");
    }

    [Fact]
    public void Pure_contracts_ref_locals_ref_returns_and_invalid_array_parameter_declarations_are_enforced()
    {
        // Writing a ref or read-only array parameter inside a pure function violates FunctionContractViolation.
        const string pureWriteRef = """
            pure void Bad(ref u8 data[4]) { data[0] = 1; }
            void Main() { u8 a[4]; Bad(ref a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(pureWriteRef)), DiagnosticCodes.FunctionContractViolation, pureWriteRef, "data[0] = 1");

        const string pureWriteReadOnly = """
            pure void Bad(u8 data[4]) { data[0] = 1; }
            void Main() { u8 a[4]; Bad(a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(pureWriteReadOnly)), DiagnosticCodes.FunctionContractViolation, pureWriteReadOnly, "data[0] = 1");

        // Mutating a struct element through a read-only struct array parameter via a receiver method is rejected.
        const string readOnlyElementMutate = """
            struct Counter { u8 n; void Bump() { n += 1; } }
            void Bad(Counter items[2]) { items[0].Bump(); }
            void Main() { Counter cs[2]; Bad(cs); }
            """;
        var receiverMutateError = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(readOnlyElementMutate)), DiagnosticCodes.FixedAggregateRefViolation, readOnlyElementMutate, "items[0].Bump()");
        Assert.Contains("read-only", receiverMutateError.Message);

        // Ref local to an element of a read-only array parameter is rejected.
        const string readOnlyRefLocal = """
            void Bad(u8 data[4]) { ref u8 first = ref data[0]; first = 1; }
            void Main() { u8 a[4]; Bad(a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(readOnlyRefLocal)), DiagnosticCodes.FixedAggregateRefViolation, readOnlyRefLocal, "data[0]");

        // Returning a whole array parameter by ref is rejected as WholeArray.
        const string wholeArrayRefReturn = """
            ref u8 Whole(ref u8 data[4]) => ref data;
            void Main() { u8 a[4]; u8 x = Whole(ref a); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(wholeArrayRefReturn)), DiagnosticCodes.RefReturnTarget, wholeArrayRefReturn, "data");

        // Returning an element of a read-only array parameter by ref is rejected as ReadOnly.
        const string readOnlyRefReturn = """
            ref u8 At(u8 data[4], u8 i) => ref data[i];
            void Main() { u8 a[4]; u8 x = At(a, 0); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(readOnlyRefReturn)), DiagnosticCodes.RefReturnTarget, readOnlyRefReturn, "data[i]");

        // Default values, omitted/zero length, string arrays, and interface arrays are rejected.
        const string defaultValue = """
            void Bad(u8 data[4] = 0) { }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(defaultValue)), DiagnosticCodes.FixedAggregateRefViolation, defaultValue, "u8 data[4] = 0");

        const string zeroLength = """
            void Bad(u8 data[]) { }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(zeroLength)), DiagnosticCodes.ConstantOperandOutOfRules, zeroLength, "[]");

        const string stringArray = """
            void Bad(string names[2]) { }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(stringArray)), DiagnosticCodes.StringUse, stringArray, "string names[2]");

        const string interfaceArray = """
            interface IItem { u8 Id(); }
            void Bad(IItem items[2]) { }
            void Main() { }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(interfaceArray)), DiagnosticCodes.StaticInterfaceViolation, interfaceArray, "IItem items[2]");

        // Passing an array field of an array element or call result is rejected cleanly (not a fixed NamePath).
        const string nestedElementField = """
            struct Row { u8 cells[4]; }
            u8 Head(u8 data[4]) => data[0];
            void Main() { Row rows[2]; u8 i = 0; u8 x = Head(rows[i].cells); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(nestedElementField)), DiagnosticCodes.FixedAggregateRefViolation, nestedElementField, "rows[i].cells");

        const string callResultField = """
            struct Row { u8 cells[4]; }
            Row Make() { Row r; return r; }
            u8 Head(u8 data[4]) => data[0];
            void Main() { u8 x = Head(Make().cells); }
            """;
        DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(callResultField)), DiagnosticCodes.FixedAggregateRefViolation, callResultField, "Make().cells");
    }

    [Fact]
    public void Interface_method_array_length_mismatch_is_reported()
    {
        const string source = """
            interface ICodec { void Write(ref u8 dst[4]); }
            struct Bad : ICodec { void Write(ref u8 dst[6]) { dst[0] = 1; } }
            void Main() { }
            """;
        var error = DiagnosticAssert.Throws(() => Prepared.Finalized(Parse(source)), DiagnosticCodes.StaticInterfaceViolation, source, "void Write(ref u8 dst[6]) { dst[0] = 1; }");
        Assert.Contains("ref u8[4]", error.Message);
        Assert.Contains("ref u8[6]", error.Message);
    }

    private static WholeProgram Whole() => new([]) { Target = "gb" };

    private static ProgramSyntax Parse(string source)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error.Message : null);
        return parsed.Value;
    }
}
