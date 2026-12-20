namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using Xunit;

// Programs that exercise relational comparisons in the conditions that branch when the comparison
// is true: the left operand of `||`, a negated comparison, and range checks under `||` or `!`.
internal static class RelationalConditionProgram
{
    internal static readonly string[] Types = ["u8", "i8", "u16", "i16"];

    private static readonly string[] Operators = ["<", "<=", ">", ">="];

    // Locals the checks write, declared by the caller before Checks(type).
    internal const string Locals = """
                                   u8 failures = 0;
                                   u8 lastFailure = 0;
                                   u8 done = 0;
                                   u8 r = 0;
                                   bool stop = false;
                                   """;

    // Both forms of a size comparison branch directly, so they differ by at most one jump. Testing a
    // materialized 0/1 again costs 11 bytes more on NES and 12 on the Z80 family.
    internal const int SizeSlackBytes = 3;

    // A comparison, and the comparison that branches on false exactly when it branches on true.
    internal static TheoryData<string, string> SizeComparisons
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (left, right) in new[] { ("x", "y"), ("m", "n"), ("u", "v"), ("p", "q") })
            {
                foreach (var op in Operators)
                {
                    data.Add($"{left} {op} {right}", $"{left} {Inverse(op)} {right}");
                }
            }

            data.Add("x in 3..9", "x < 3 || x >= 9");
            data.Add("p in -20..900", "p < -20 || p >= 900");
            return data;
        }
    }

    // One condition per program, over byte and word operands of both signs.
    internal static string SizeProgram(string condition) => $$"""
        void Main() {
            u8 r = 0;
            bool stop = false;
            u8 x = 3;
            u8 y = 4;
            i8 m = -3;
            i8 n = 4;
            u16 u = 300;
            u16 v = 4;
            i16 p = 300;
            i16 q = -2;
            if ({{condition}}) { r += 1; }
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Counts a failure for every check whose taken branch disagrees with C#.
    internal static string Checks(string type)
    {
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"{type} a = 0;");
        builder.AppendLine(CultureInfo.InvariantCulture, $"{type} b = 0;");
        var check = 0;

        foreach (var op in Operators)
        {
            foreach (var (left, right) in Pairs(type))
            {
                var expected = Compare(left, op, right) ? 1 : 0;
                foreach (var condition in new[] { $"a {op} b", $"a {op} {right}", $"{left} {op} b" })
                {
                    builder.AppendLine(CultureInfo.InvariantCulture, $"a = {left}; b = {right};");
                    builder.AppendLine(CultureInfo.InvariantCulture, $"if ({condition} || stop) {{ r = 1; }} else {{ r = 0; }}");
                    AppendVerify(builder, expected, ++check);
                    builder.AppendLine(CultureInfo.InvariantCulture, $"if (!({condition})) {{ r = 0; }} else {{ r = 1; }}");
                    AppendVerify(builder, expected, ++check);
                }
            }
        }

        var (farLow, farHigh) = FarRange(type);
        foreach (var (value, low, high) in Ranges(type))
        {
            var expected = value >= low && value < high ? 1 : 0;
            builder.AppendLine(CultureInfo.InvariantCulture, $"a = {value};");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (a in {low}..{high} || stop) {{ r = 1; }} else {{ r = 0; }}");
            AppendVerify(builder, expected, ++check);
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (!(a in {low}..{high})) {{ r = 0; }} else {{ r = 1; }}");
            AppendVerify(builder, expected, ++check);

            // A case with several ranges lowers to `||` over range checks.
            builder.AppendLine(CultureInfo.InvariantCulture, $"switch (a) {{ case {low}..{high}, {farLow}..{farHigh} {{ r = 1; }} default {{ r = 0; }} }}");
            AppendVerify(builder, expected, ++check);
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }

    private static void AppendVerify(StringBuilder builder, int expected, int check) =>
        builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {expected}) {{ failures += 1; lastFailure = {check}; }}");

    private static bool Compare(int left, string op, int right) => op switch
    {
        "<" => left < right,
        "<=" => left <= right,
        ">" => left > right,
        ">=" => left >= right,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };

    private static string Inverse(string op) => op switch
    {
        "<" => ">=",
        "<=" => ">",
        ">" => "<=",
        ">=" => "<",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };

    // Equal, one below and one above, plus the pairs where the sign bit or the high byte decides.
    private static (int Left, int Right)[] Pairs(string type) => type switch
    {
        "u8" => [(5, 5), (4, 5), (5, 4), (0, 255), (255, 0), (127, 128), (128, 127)],
        "i8" => [(-5, -5), (-5, -4), (-4, -5), (-1, 0), (0, -1), (-128, 127), (127, -128)],
        "u16" => [(300, 300), (299, 300), (300, 299), (255, 256), (256, 255), (0, 65535), (65535, 0)],
        "i16" => [(-300, -300), (-300, -299), (-299, -300), (-1, 0), (0, -1), (-256, 255), (255, -256), (-32768, 32767), (32767, -32768)],
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private static (int Value, int Low, int High)[] Ranges(string type) => type switch
    {
        "u8" => [(9, 10, 20), (10, 10, 20), (19, 10, 20), (20, 10, 20)],
        "i8" => [(-11, -10, 10), (-10, -10, 10), (9, -10, 10), (10, -10, 10)],
        "u16" => [(255, 256, 512), (256, 256, 512), (511, 256, 512), (512, 256, 512)],
        "i16" => [(-301, -300, 300), (-300, -300, 300), (299, -300, 300), (300, -300, 300)],
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    // A second case range that no checked value falls in.
    private static (int Low, int High) FarRange(string type) => type switch
    {
        "u8" => (200, 210),
        "i8" => (50, 60),
        "u16" => (1000, 1010),
        "i16" => (1000, 1010),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };
}
