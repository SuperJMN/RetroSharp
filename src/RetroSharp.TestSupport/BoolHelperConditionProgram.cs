namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using Xunit;

// Programs that use bool helpers as conditions: the helper's returned condition must branch the
// same way, and cost the same, as writing that condition at the call site.
internal static class BoolHelperConditionProgram
{
    internal const string Helpers = """
                                    static class Probe
                                    {
                                        static inline bool IsSet(u8 value) { return value != 0; }
                                        static inline bool Within(i16 value, i16 low, i16 high) { return value >= low && value < high; }
                                        static inline bool Both(u8 first, u8 second) { return Probe.IsSet(first) && Probe.IsSet(second); }
                                    }
                                    """;

    // Locals the checks write, declared by the caller before Checks.
    internal const string Locals = """
                                   u8 failures = 0;
                                   u8 lastFailure = 0;
                                   u8 done = 0;
                                   u8 r = 0;
                                   bool stop = false;
                                   bool go = true;
                                   u8 x = 0;
                                   u8 y = 0;
                                   i16 p = 0;
                                   """;

    // A helper call and the condition it returns, written at the call site.
    internal static TheoryData<string, string> SizeComparisons => new()
    {
        { "Probe.IsSet(x)", "x != 0" },
        { "!Probe.IsSet(x)", "x == 0" },
        { "Probe.Within(p, -20, 900)", "p >= -20 && p < 900" },
        { "!Probe.Within(p, -20, 900)", "p < -20 || p >= 900" },
        { "Probe.Both(x, y) || stop", "x != 0 && y != 0 || stop" },
    };

    internal static string SizeProgram(string condition) => $$"""
        {{Helpers}}

        void Main() {
            u8 r = 0;
            bool stop = false;
            u8 x = 3;
            u8 y = 4;
            i16 p = 300;
            if ({{condition}}) { r += 1; }
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Counts a failure for every check whose taken branch disagrees with C#.
    internal static string Checks()
    {
        var builder = new StringBuilder();
        var check = 0;
        var cases = new List<(string Setup, string Call, bool Expected)>();
        foreach (var value in new[] { 0, 1, 128, 255 })
        {
            cases.Add(($"x = {value};", "Probe.IsSet(x)", value != 0));
        }

        foreach (var value in new[] { -32768, -21, -20, 899, 900, 32767 })
        {
            cases.Add(($"p = {value};", "Probe.Within(p, -20, 900)", value is >= -20 and < 900));
        }

        foreach (var (first, second) in new[] { (0, 0), (0, 5), (5, 0), (5, 5) })
        {
            cases.Add(($"x = {first}; y = {second};", "Probe.Both(x, y)", first != 0 && second != 0));
        }

        foreach (var (setup, call, expected) in cases)
        {
            var result = expected ? 1 : 0;
            foreach (var shape in new[]
                     {
                         $"if ({call}) {{ r = 1; }} else {{ r = 0; }}",
                         $"if (!{call}) {{ r = 0; }} else {{ r = 1; }}",
                         $"if ({call} || stop) {{ r = 1; }} else {{ r = 0; }}",
                         $"if (stop || {call}) {{ r = 1; }} else {{ r = 0; }}",
                         $"if (go && {call}) {{ r = 1; }} else {{ r = 0; }}",
                         $"if (!({call} && go)) {{ r = 0; }} else {{ r = 1; }}",
                         $"bool b{check} = {call}; if (b{check}) {{ r = 1; }} else {{ r = 0; }}",
                     })
            {
                builder.AppendLine(setup);
                builder.AppendLine(shape);
                builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {result}) {{ failures += 1; lastFailure = {++check}; }}");
            }
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }
}
