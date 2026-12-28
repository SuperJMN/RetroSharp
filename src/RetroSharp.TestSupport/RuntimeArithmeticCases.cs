namespace RetroSharp.TestSupport;

using Xunit;

// Multiplication, division, remainder and shifts over runtime operands, with the result the
// language defines for each destination type. Expected values are written out by hand so the
// cases check the targets against the language, not against a second implementation.
internal static class RuntimeArithmeticCases
{
    // Operands every case may read, so one program shape serves byte and word results.
    private const string Operands = """
                                    u8 a8 = 200;
                                    u8 b8 = 7;
                                    i8 m8 = -100;
                                    i8 n8 = 7;
                                    u16 a16 = 54321;
                                    u16 b16 = 7;
                                    i16 m16 = -20000;
                                    i16 n16 = 7;
                                    u8 zero8 = 0;
                                    u16 zero16 = 0;
                                    u8 count = 3;
                                    u8 big = 9;
                                    u16 big16 = 17;
                                    u8 values[2];
                                    values[0] = 0;
                                    values[1] = 9;
                                    u16 words[2];
                                    words[0] = 0;
                                    words[1] = 1234;
                                    u8 index = 1;
                                    """;

    internal static TheoryData<string, string, int> All => new()
    {
        // Byte results wrap at 8 bits.
        { "u8", "a8 * b8", 120 },
        { "u8", "a8 * 3", 88 },
        { "u8", "5 * b8", 35 },
        { "u8", "a8 * 0", 0 },
        { "u8", "values[index] * b8", 63 },
        { "u8", "a8 / b8", 28 },
        { "u8", "a8 % b8", 4 },
        { "u8", "a8 / 10", 20 },
        { "u8", "a8 % 10", 0 },
        { "u8", "a8 / 8", 25 },
        { "u8", "b8 % 4", 3 },
        { "u8", "a8 / 1", 200 },
        { "u8", "a8 % 1", 0 },
        { "i16", "a8 / 300", 0 },
        { "u8", "a8 / zero8", 255 },
        { "u8", "a8 % zero8", 200 },
        { "u8", "a8 << 2", 32 },
        { "u8", "a8 >> 3", 25 },
        { "u8", "a8 << count", 64 },
        { "u8", "a8 >> count", 25 },
        { "u8", "1 << count", 8 },
        { "u8", "a8 >> 9", 0 },
        { "u8", "a8 << big", 0 },
        { "u8", "a8 >> big", 0 },
        { "u8", "(u8)(54321 >> count)", 134 },
        { "u8", "(u8)(a16 % 10)", 1 },
        { "u8", "(u8)(a16 / 1000)", 54 },
        { "u8", "a16 / 1000 == 54 ? 1 : 2", 1 },
        { "u8", "m16 >> 4 < -1000 ? 1 : 2", 1 },
        { "u8", "a8 / b8 * b8 + a8 % b8", 200 },
        { "u8", "(a8 - b8) + (b8 - 3)", 197 },
        { "u8", "(a8 - b8) | (b8 - 3)", 197 },
        { "u8", "-b8", 249 },
        { "u8", "~a8", 55 },
        { "u8", "-values[index]", 247 },
        { "u8", "-(a8 / b8)", 228 },

        // Signed bytes divide toward zero; the remainder takes the dividend's sign.
        { "i8", "m8 / n8", -14 },
        { "i8", "m8 % n8", -2 },
        { "i8", "m8 / -7", 14 },
        { "i8", "n8 / -2", -3 },
        { "i8", "n8 % -2", 1 },
        { "i8", "m8 / 4", -25 },
        { "i8", "m8 % 8", -4 },
        { "i8", "m8 * 2", 56 },
        { "i8", "m8 >> 2", -25 },
        { "i8", "m8 >> count", -13 },
        { "i8", "m8 >> 9", -1 },
        { "i8", "m8 / zero8", 1 },
        { "i8", "n8 / zero8", -1 },
        { "i8", "m8 % zero8", -100 },
        { "i8", "(m8 + 1) / 4", -24 },
        { "i8", "(m8 + 1) % 4", -3 },
        { "i8", "n8 % 4", 3 },
        { "i8", "m8 << 1", 56 },
        { "i8", "n8 << count", 56 },
        { "i8", "-m8", 100 },
        { "i8", "-n8", -7 },
        { "i8", "~n8", -8 },
        { "i8", "-m8 / n8", 14 },

        // Word results compute at 16 bits, widening byte operands by their own type.
        { "u16", "a16 / b16", 7760 },
        { "u16", "a16 % b16", 1 },
        { "u16", "a16 / 10", 5432 },
        { "u16", "a16 % 10", 1 },
        { "u16", "a16 / 256", 212 },
        { "u16", "a16 % 256", 49 },
        { "u16", "1000 / b16", 142 },
        { "u16", "a16 / (b16 + 3)", 5432 },
        { "u16", "words[index] / b16", 176 },
        { "u16", "a16 / b16 * b16 + a16 % b16", 54321 },
        { "u16", "a16 * 3", 31891 },
        { "u16", "b16 * 1000", 7000 },
        { "u16", "a16 * b16", 52567 },
        { "u16", "words[index] * 5", 6170 },
        { "u16", "a8 * b8", 1400 },
        { "u16", "(u16)(a8 * 300)", 60000 },
        { "u16", "a16 << 3", 41352 },
        { "u16", "a16 >> 3", 6790 },
        { "u16", "a16 >> 12", 13 },
        { "u16", "a16 << 12", 4096 },
        { "u16", "a16 >> count", 6790 },
        { "u16", "a16 << count", 41352 },
        { "u16", "a16 >> big16", 0 },
        { "u16", "a16 >> 16", 0 },
        { "u16", "(a16 >> 8) + (a16 << 8)", 12756 },
        { "u16", "a16 / zero16", 65535 },
        { "u16", "a16 % zero16", 54321 },
        { "u16", "a16 & 0xFF00", 54272 },
        { "u16", "a16 | b16", 54327 },
        { "u16", "a16 ^ 0xFFFF", 11214 },
        { "u16", "-b16", 65529 },
        { "u16", "~a16", 11214 },
        { "u16", "-b8", 65529 },
        { "u16", "~b8", 65528 },
        { "u16", "-words[index]", 64302 },

        // Signed words.
        { "i16", "m16 / n16", -2857 },
        { "i16", "m16 % n16", -1 },
        { "i16", "m16 / -7", 2857 },
        { "i16", "m16 / 4", -5000 },
        { "i16", "m16 / 1000", -20 },
        { "i16", "m16 % 300", -200 },
        { "i16", "m16 >> 3", -2500 },
        { "i16", "m16 >> 4", -1250 },
        { "i16", "(m16 + 1) >> 4", -1250 },
        { "i16", "m16 >> 15", -1 },
        { "i16", "m16 >> 20", -1 },
        { "i16", "m16 >> count", -2500 },
        { "i16", "m16 * 3", 5536 },
        { "i16", "m16 * -1", 20000 },
        { "i16", "m8 * n8", -700 },
        { "i16", "m8 / n8", -14 },
        { "i16", "m16 / (i16)zero16", 1 },
        { "i16", "m16 & 0xFF", 224 },
        { "i16", "(m16 + 1) / 16", -1249 },
        { "i16", "(m16 + 1) % 16", -15 },
        { "i16", "m16 % 16", 0 },
        { "i16", "n16 % 4", 3 },
        { "i16", "m16 * n16", -8928 },
        { "i16", "m16 << 2", -14464 },
        { "i16", "m16 << count", -28928 },
        { "i16", "m16 % (i16)zero16", -20000 },
        { "i16", "-m16", 20000 },
        { "i16", "-m8", 100 },
        { "i16", "~m16", 19999 },
        { "i16", "-(m16 + 1)", 19999 },
        { "i16", "-m16 / n16", 2857 },
        { "i16", "n16 - -m16", -19993 },
    };

    // A destination indexed at run time keeps its address while the right side is computed.
    internal static TheoryData<string, string, int> IndexedDestinations => new()
    {
        { "values[1]", "values[index] = a8 / b8;", 28 },
        { "values[1]", "values[index] += a8 % b8;", 13 },
        { "values[1]", "values[index] = a8 << count;", 64 },
        { "values[1]", "values[index] += (u8)(a16 % 10);", 10 },
        { "words[1]", "words[index] = a16 / b16;", 7760 },
        { "words[1]", "words[index] = (a16 >> 4) * b16;", 23765 },
    };

    // `target op= n` on a local, a field and an element at a runtime index leaves the value of `target = target op n`:
    // 13 and 1000 with the runtime operands n = 3 and s = 2.
    internal static TheoryData<string, string, string, string, int> CompoundAssignments
    {
        get
        {
            var data = new TheoryData<string, string, string, string, int>();
            var results = new Dictionary<string, int[]>
            {
                ["u8"] = [39, 4, 1, 52, 3],
                ["u16"] = [3000, 333, 1, 4000, 250],
            };
            (string Operator, string Operand)[] operators = [("*", "n"), ("/", "n"), ("%", "n"), ("<<", "s"), (">>", "s")];
            foreach (var (type, expected) in results)
            {
                foreach (var place in new[] { "x", type == "u8" ? "slot.b" : "slot.w", "arr[1]" })
                {
                    for (var index = 0; index < operators.Length; index++)
                    {
                        data.Add(type, place, operators[index].Operator, operators[index].Operand, expected[index]);
                    }
                }
            }

            return data;
        }
    }

    // `place op= operand`, or with longForm `place = place op operand`; the element "arr[1]" is reached through the runtime index i.
    internal static string CompoundAssignmentSource(string type, string place, string binaryOperator, string operand, bool longForm = false)
    {
        var value = type == "u8" ? 13 : 1000;
        var target = place == "arr[1]" ? "arr[i]" : place;
        var statement = longForm ? $"{target} = {target} {binaryOperator} {operand};" : $"{target} {binaryOperator}= {operand};";
        return $$"""
            struct Slot { u8 b; u16 w; }

            void Main()
            {
                {{type}} x = {{value}};
                Slot slot;
                slot.b = 13;
                slot.w = 1000;
                {{type}} arr[2];
                arr[0] = 0;
                arr[1] = {{value}};
                u8 i = 1;
                u8 n = 3;
                u8 s = 2;
                {{statement}}
                u8 done = 1;
                while (true) { }
            }
            """;
    }

    // `arr[counter.Take()] *= 2` takes the element once: counter.Take() returns 1, so arr[1] = 20 * 2; the second take gives 2, so items[2].a = 3 << 2 and next ends at 2.
    internal const string CompoundAssignmentWithEffectfulIndexSource = """
        struct Item { u8 a; }

        struct Counter
        {
            u8 next;

            inline u8 Take()
            {
                next += 1;
                return next;
            }
        }

        void Main()
        {
            Counter counter;
            u8 arr[4];
            Item items[4];
            arr[0] = 10;
            arr[1] = 20;
            arr[2] = 30;
            arr[3] = 40;
            items[1].a = 5;
            items[2].a = 3;
            counter.next = 0;
            arr[counter.Take()] *= 2;
            items[counter.Take()].a <<= 2;
            u8 done = 1;
            while (true) { }
        }
        """;

    // Division and remainder by a constant power of two, which lower to shifts and masks.
    internal static TheoryData<string, string> PowerOfTwoDivisions => new()
    {
        { "u8", "a8 / 4" },
        { "u8", "a8 % 4" },
        { "i8", "m8 / 4" },
        { "i8", "m8 % 4" },
        { "u16", "a16 / 16" },
        { "u16", "a16 % 16" },
        { "i16", "m16 / 16" },
        { "i16", "m16 % 16" },
    };

    // Word comparisons with computed operands on one side, the other or both, and whether each
    // holds. The constant, direct and computed shapes reach every branch form of the comparison.
    internal static TheoryData<string, bool> ComputedWordComparisons => new()
    {
        { "a16 / 10 == 5432", true },
        { "5432 != a16 / 10", false },
        { "a16 / 10 == a16", false },
        { "b16 < a16 / 10", true },
        { "a16 / 10 < a16 / 9", true },
        { "a16 / 10 > a16 / 9", false },
        { "a16 / 10 >= a16 / 10", true },
        { "a16 / 10 <= a16 / 11", false },
        { "a16 / 10 != a16 / 11", true },
        { "a16 % b16 + 1 == b16 / 3", true },
        { "a8 + b8 < a16 / 256", true },
        { "m16 / n16 < m16 / 1000", true },
        { "m16 / 1000 > m16 / n16", true },
        { "m16 / n16 >= n16", false },
        { "m16 % 300 == -200", true },
        { "m8 < m16 / 1000", true },
        { "m16 / 1000 > m8", true },
        { "m16 / 1000 <= m8", false },
        { "-m16 > m16 / n16", true },
        { "-n16 < 0", true },
    };

    // Word comparisons and the number of word divisions their source writes, which is how many
    // division loops they emit when each computed operand is evaluated once.
    internal static TheoryData<string, int> WordComparisonDivisions => new()
    {
        { "a16 / 10 == b16", 1 },
        { "a16 / 10 < b16", 1 },
        { "b16 >= a16 / 10", 1 },
        { "a16 / 10 != a16 / 9", 2 },
        { "a16 / 10 > a16 / 9", 2 },
        { "a16 / 10 > a16 / 9 || zero8 == 1", 2 },
    };

    // Constant operands the language frontend rejects, with the one diagnostic every target reports.
    internal static TheoryData<string, string> Rejected => new()
    {
        { "u8 result = a8 / 0;", "'a8 / 0' divides by the constant zero in function 'Main'." },
        { "u16 result = a16 % (3 - 3);", "'a16 % (3 - 3)' divides by the constant zero in function 'Main'." },
        { "const u8 Nothing = 0; u8 result = a8 / Nothing;", "'a8 / Nothing' divides by the constant zero in function 'Main'." },
        { "u8 result = a8 << -1;", "'a8 << -1' shifts by the negative constant -1 in function 'Main'." },
        { "u16 result = a16 >> (1 - 3);", "'a16 >> (1 - 3)' shifts by the negative constant -2 in function 'Main'." },
    };

    // A target substitutes a helper's arguments into its body, so a zero divisor or a negative count
    // passed to a parameter reaches the target as a constant. It is a runtime value of the parameter
    // and gives the runtime result: a signed quotient is 1 for a negative dividend and -1 otherwise, and
    // the count reads unsigned, so it shifts every bit out; a product that leaves 16 bits wraps.
    internal const string SubstitutedConstantOperandsSource = """
        inline u16 Square(u16 value) => value * value;
        u16 SquareCall(u16 value) => value * value;
        inline u8 Divide(u8 value, u8 divisor) => value / divisor;
        inline u8 Remainder(u8 value, u8 divisor) => value % divisor;
        inline u16 DivideWord(u16 value, u16 divisor) => value / divisor;
        inline i8 DivideSigned(i8 value, i8 divisor) => value / divisor;
        inline i16 DivideSignedWord(i16 value, i16 divisor) => value / divisor;
        inline i16 RemainderSignedWord(i16 value, i16 divisor) => value % divisor;
        inline u8 ShiftLeft(u8 value, i8 count) => value << count;
        inline u16 ShiftRightWord(u16 value, i8 count) => value >> count;

        void Main()
        {
            u8 a8 = 200;
            u16 a16 = 54321;
            i8 m8 = -100;
            i16 p16 = 20000;
            i16 m16 = -20000;
            u8 quotient = Divide(a8, 0);
            u8 remainder = Remainder(a8, 0);
            u16 wordQuotient = DivideWord(a16, 0);
            i8 signedQuotient = DivideSigned(m8, 0);
            i16 signedWordQuotient = DivideSignedWord(p16, 0);
            i16 signedWordRemainder = RemainderSignedWord(m16, 0);
            u8 shifted = ShiftLeft(a8, -1);
            u16 wordShifted = ShiftRightWord(a16, -1);
            u16 square = Square(50000);
            u16 squareCall = SquareCall(50000);
            u8 done = 1;
            while (true) { }
        }
        """;

    internal static IReadOnlyDictionary<string, int> SubstitutedConstantOperandResults { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["quotient"] = 0xFF,
        ["remainder"] = 200,
        ["wordQuotient"] = 0xFFFF,
        ["signedQuotient"] = 1,
        ["signedWordQuotient"] = 0xFFFF,
        ["signedWordRemainder"] = -20000 & 0xFFFF,
        ["shifted"] = 0,
        ["wordShifted"] = 0,
        ["square"] = 0xF900,
        ["squareCall"] = 0xF900,
    };

    internal static string Source(string type, string expression) => $$"""
        void Main()
        {
            {{Operands}}
            {{type}} result = 0;
            result = {{expression}};
            u8 done = 1;
            while (true) { }
        }
        """;

    internal static string StatementSource(string statement) => $$"""
        void Main()
        {
            {{Operands}}
            {{statement}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // A statement helper substitutes a literal argument into its body, so `(u8)(value >> 8)` and
    // `(u8)value` reach the target with a constant wider than a byte. Leaves high 0xBE, low 0xEF.
    internal const string WideLiteralArgumentSource = """
        struct Pair { u8 high; u8 low; }

        inline void Split(ref Pair pair, u16 value)
        {
            pair.high = (u8)(value >> 8);
            pair.low = (u8)value;
        }

        void Main()
        {
            Pair pair;
            Split(ref pair, 0xBEEF);
            u8 done = 1;
            while (true) { }
        }
        """;

    // `result` is 1 when the condition holds and 2 otherwise; `either` takes the same value through
    // the branch an `||` takes when its first operand holds.
    internal static string ConditionSource(string condition) => $$"""
        void Main()
        {
            {{Operands}}
            u8 result = 2;
            if ({{condition}}) { result = 1; }
            u8 either = 2;
            if ({{condition}} || zero8 == 1) { either = 1; }
            u8 done = 1;
            while (true) { }
        }
        """;

    // `result` is 1 when the condition holds and 2 otherwise.
    internal static string IfSource(string condition) => StatementSource($"u8 result = 2; if ({condition}) {{ result = 1; }}");

    // The value as the destination type reads it.
    internal static int Normalize(string type, int value) => type switch
    {
        "u8" => value & 0xFF,
        "i8" => unchecked((sbyte)value),
        "u16" => value & 0xFFFF,
        "i16" => unchecked((short)value),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };
}
