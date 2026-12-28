namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A word comparison keeps its left operand, and each byte of it, while the target computes a
/// nested right operand in its scratch storage, on every target. An operand is a word when it has a
/// word type, such as a helper's result, or holds a constant that fits no byte, so each case also
/// checks that the comparison sees the high byte. Each target project derives a sealed class that
/// names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class WordScratchArithmeticTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData("256 - width", 240)]
    [InlineData("240 + width", 256)]
    [InlineData("160 - Identity(width)", 144)]
    [InlineData("240 + Identity(width)", 256)]
    [InlineData("512 - (32 + Identity(width))", 464)]
    [InlineData("160 - (width + 1)", 143)]
    [InlineData("240 + (width + 1)", 257)]
    [InlineData("512 - (32 + (width + 1))", 463)]
    [InlineData("16 - (width + 1)", -1)]
    [InlineData("512 - step", 513)]
    [InlineData("512 - one", 511)]
    [InlineData("512 + step", 511)]
    [InlineData("step", -1)]
    public void Comparison_preserves_left_operand_while_materializing_right_operand(string expression, int expected)
    {
        AssertPassed(Program($"{expected} <= {expression} && {expected} >= {expression} && {expected ^ 0x100} != {expression}"));
    }

    // Where each operand of a comparison lives: fixed storage, an element at a runtime index, a field of the element the
    // method runs on (whose offset the NES holds), the word scratch, or a call. Peek changes nothing; Take overwrites the
    // left operand wherever it lives, and the index, after the left one was read. The compiler copies what a call may
    // write before the call, so an assignment inside the right operand does the same where nothing is copied.
    public static TheoryData<string, string> ComparandShapes => new()
    {
        { "Store.left", "Store.right" },
        { "Store.left", "Store.lefts[Store.at + 1]" },
        { "Store.left", "Store.right + zero" },
        { "Store.left", "Store.Take()" },
        { "Store.left", "(Store.left = 999) - 999 + Store.right" },
        { "Store.lefts[Store.at]", "Store.rights[Store.at]" },
        { "Store.lefts[Store.at]", "Store.right + zero" },
        { "Store.lefts[Store.at]", "Store.Peek()" },
        { "Store.lefts[Store.at]", "Store.Take()" },
        { "Store.lefts[Store.at]", "(Store.lefts[1] = 999) - 999 + Store.right" },
        { "Store.left + zero", "Store.rights[Store.at]" },
        { "Store.left + zero", "Store.cells[Store.at].right" },
        { "Store.left + zero", "Store.right + zero" },
        { "Store.left + zero", "Store.Take()" },
        { "Store.Read()", "Store.Take()" },
        { "left", "right" },
        { "left", "right + zero" },
        { "left", "Store.Peek()" },
        { "left", "Store.Take()" },
        { "left", "(left = 999) - 999 + Store.right" },
        { "left + zero", "right" },
        { "Store.Read()", "right" },
    };

    [Theory]
    [MemberData(nameof(ComparandShapes))]
    public void A_word_comparison_reads_the_left_operand_first_wherever_the_operands_live(string left, string right)
    {
        AssertPassed(ComparandProgram("u16", left, right, [(255, 256), (256, 255), (256, 256), (257, 256), (0, 65535), (65535, 0), (32767, 32768)]));
        AssertPassed(ComparandProgram("i16", left, right, [(255, 256), (256, 255), (256, 256), (257, 256), (-32768, 32767), (32767, -32768), (-1, 0), (0, -1)]));
    }

    // Each pair of values answers the six relations twice, once where a false answer jumps and once, on the left of `||`,
    // where a true one does. Each relation has its bit in the answers.
    private static string ComparandProgram(string type, string left, string right, (int Left, int Right)[] pairs)
    {
        (string Symbol, Func<int, bool> Holds)[] relations =
        [
            ("<", order => order < 0), ("<=", order => order <= 0), (">", order => order > 0),
            (">=", order => order >= 0), ("==", order => order == 0), ("!=", order => order != 0),
        ];
        var checks = string.Join("\n        ", relations.SelectMany((relation, bit) => new[]
        {
            $"Set(); if ({left} {relation.Symbol} {right}) {{ whenFalse += {1 << bit}; }}",
            $"Set(); if ({left} {relation.Symbol} {right} || zero != 0) {{ whenTrue += {1 << bit}; }}",
        }));
        var answers = pairs.Select(pair =>
            relations.Select((relation, bit) => relation.Holds(pair.Left.CompareTo(pair.Right)) ? 1 << bit : 0).Sum());
        return $$"""
            struct Cell
            {
                u8 tag;
                {{type}} left;
                {{type}} right;
                void Set()
                {
                    left = Store.first; right = Store.second; Store.left = Store.first; Store.right = Store.second;
                    Store.at = 1; Store.lefts[1] = Store.first; Store.rights[1] = Store.second; Store.lefts[2] = Store.second;
                }
                void Check(u8 zero, u8 answers)
                {
                    u8 whenFalse = 0;
                    u8 whenTrue = 0;
                    {{checks}}
                    if (whenFalse != answers) { Store.failed += 1; }
                    if (whenTrue != answers) { Store.failed += 1; }
                    Store.checked += 1;
                }
            }
            static class Store
            {
                static {{type}} first; static {{type}} second; static {{type}} left; static {{type}} right;
                static {{type}} lefts[3]; static {{type}} rights[3]; static Cell cells[2];
                static u8 at; static u8 failed; static u8 checked;
                static {{type}} Read() { return left; }
                static {{type}} Peek() { return right; }
                static {{type}} Take() { left = 999; lefts[1] = 999; cells[1].left = 999; at = 0; return second; }
            }
            void Main() {
                u8 zero = 0;
                u8 at = 1;
                u8 passed = 0;
                u8 done = 0;
                {{type}} firsts[{{pairs.Length}}] = [{{string.Join(", ", pairs.Select(pair => pair.Left))}}];
                {{type}} seconds[{{pairs.Length}}] = [{{string.Join(", ", pairs.Select(pair => pair.Right))}}];
                u8 answers[{{pairs.Length}}] = [{{string.Join(", ", answers)}}];
                for (u8 pair = 0; pair < {{pairs.Length}}; pair++) {
                    Store.first = firsts[pair]; Store.second = seconds[pair];
                    Store.cells[at].Check(zero, answers[pair]);
                }
                if (Store.failed == 0 && Store.checked == {{pairs.Length}}) { passed = 1; }
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
    }

    // The operands are values the program holds at run time, so the sums and differences are computed
    // by the target. Carries and borrows cross the byte boundary and the results wrap at 16 bits.
    public static TheoryData<string, int, int, int> WordOperands => new()
    {
        { "u16", 0x00FF, 0x0001, 0x0100 },
        { "u16", 0x0100, 0x0001, 0x00FF },
        { "u16", 0x0010, 0x0020, 0xFFF0 },
        { "u16", 0xFFFF, 0x0001, 0x0000 },
        { "u16", 0x8000, 0x7FFF, 0x00FF },
        { "i16", 0x00FF, 0x0001, 0x0100 },
        { "i16", -100, -30, -130 },
        { "i16", -1, 1, 0 },
        { "i16", 0x7FFF, 0x0001, -32768 },
        { "i16", -32768, 1, 32767 },
    };

    [Theory]
    [MemberData(nameof(WordOperands))]
    public void Sums_and_differences_of_stored_words_give_wrapped_results_and_compare_by_the_operand_type(string type, int x, int y, int z)
    {
        var signed = type == "i16";
        int Wrap(int value) => signed ? (short)value : (ushort)value;
        var one = 1;
        var step = -1;
        (string Text, int Value)[] values =
        [
            ("x - 32", Wrap(x - 32)),
            ("x + y", Wrap(x + y)),
            ("x - y", Wrap(x - y)),
            ("x + y - z", Wrap(x + y - z)),
            ("x - y + z", Wrap(x - y + z)),
            ("x + one", Wrap(x + one)),
            ("x - one", Wrap(x - one)),
            ("x + step", Wrap(x + step)),
            ("x - step", Wrap(x - step)),
            ("z + (x - 32)", Wrap(z + (x - 32))),
            ("z - (x + y)", Wrap(z - (x + y))),
            ("z - (x - y - one)", Wrap(z - (x - y - one))),
            ("step + x", Wrap(step + x)),
            ("step - y", Wrap(step - y)),
            ("one - z", Wrap(one - z)),
            ("cells[at].value + z", Wrap(y + z)),
            ("cells[at].value - 32", Wrap(y - 32)),
            ("words[at] - x - one", Wrap(y - x - one)),
        ];

        // Each expression is the left and the right operand of a comparison against another
        // expression and against a stored word, and the result of an assignment.
        var checks = new List<string>();
        for (var i = 0; i < values.Length; i++)
        {
            var (text, value) = values[i];
            var (otherText, otherValue) = values[(i + 1) % values.Length];
            checks.Add($"w = {text}; if (w != {value}) {{ failed = 1; }}");
            checks.Add(Check($"{text} < y", value < Wrap(y)));
            checks.Add(Check($"y >= {text}", Wrap(y) >= value));
            checks.Add(Check($"{text} < {otherText}", value < otherValue));
        }

        var source = $$"""
            struct Cell { {{type}} value; }
            void Main() {
                Cell cells[2] = [{ value: {{z}} }, { value: {{y}} }];
                {{type}} words[2] = [{{z}}, {{y}}];
                u8 at = 1;
                {{type}} x = {{x}};
                {{type}} y = {{y}};
                {{type}} z = {{z}};
                {{type}} w = 0;
                i8 step = -1;
                u8 one = 1;
                u8 failed = 0;
                u8 passed = 0;
                u8 done = 0;
                {{string.Join("\n    ", checks)}}
                if (failed == 0) { passed = 1; }
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        AssertPassed(source);
    }

    // A cast to a byte type narrows the operand to its low byte, whatever the operand's own type, also as a
    // helper's i8 argument.
    [Theory]
    [InlineData("(u8)x + 1", 0x35)]
    [InlineData("1 + (u8)x", 0x35)]
    [InlineData("(i8)b + w", 0xFF)]
    [InlineData("w + (u8)x", 0x134)]
    [InlineData("w - (i8)b", 0x101)]
    [InlineData("w - (u8)x", 0xCC)]
    [InlineData("(u16)Offset((i8)raw, 100)", 99)]
    public void A_cast_to_a_byte_type_keeps_only_the_low_byte_of_a_word_operand(string expression, int expected)
    {
        var source = $$"""
            i16 Offset(i8 d, i16 baseValue) { return d + baseValue; }
            void Main() {
                u16 x = 0x1234;
                u8 b = 0xFF;
                u8 raw = 0xFF;
                u16 w = 0x100;
                u16 r = 0;
                u8 failed = 0;
                u8 passed = 0;
                u8 done = 0;
                r = {{expression}};
                if (r != {{expected}}) { failed = 1; }
                if ({{expected}} != {{expression}}) { failed = 1; }
                if ((u8)x + 1 == 0x1235) { failed = 1; }
                if (failed == 0) { passed = 1; }
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        AssertPassed(source);
    }

    private static string Check(string condition, bool expected) =>
        $"if ({(expected ? "!" : "")}({condition})) {{ failed = 1; }}";

    private static string Program(string condition) => $$"""
            i16 Identity(i16 value) { return value; }
            void Main() {
                i16 width = 16;
                i8 step = -1;
                i8 one = 1;
                u8 passed = 0;
                u8 done = 0;
                if ({{condition}}) { passed = 1; }
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

    private void AssertPassed(string source)
    {
        var run = Target.RunToDone(source);

        Assert.Equal(1, run.Byte("passed"));
    }
}
