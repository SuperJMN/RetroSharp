namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using Xunit;

// Programs that use boolean expressions as values, and bool and bitwise values as conditions. Each
// check stores the value in a byte and compares it with the exact 0 or 1 that C# gives, so a value
// that is true but not 1 fails too.
internal static class BoolValueProgram
{
    internal static readonly string[] Groups = ["bool", "u8", "i8"];

    private static readonly string[] Operators = ["<", "<=", ">", ">=", "==", "!="];

    internal const string Declarations = """
                                         struct Flags { bool on; u8 count; }
                                         inline bool IsSmall(u8 value) { return value < 3; }
                                         """;

    // Locals the checks write, declared by the caller before Checks(group).
    internal const string Locals = """
                                   u8 failures = 0;
                                   u8 lastFailure = 0;
                                   u8 done = 0;
                                   u8 v = 0;
                                   u8 i = 0;
                                   bool a = false;
                                   bool b = false;
                                   bool r = false;
                                   u8 x = 0;
                                   u8 y = 0;
                                   i8 m = 0;
                                   i8 n = 0;
                                   Flags s = { on: false, count: 0 };
                                   bool seen[2];
                                   """;

    internal static string Checks(string group)
    {
        var builder = new StringBuilder();
        var check = 0;
        switch (group)
        {
            case "bool":
                AppendBoolChecks(builder, ref check);
                break;
            case "u8":
                AppendRelationalChecks(builder, ref check, "x", "y",
                    [(0, 0), (3, 3), (2, 3), (3, 2), (0, 255), (255, 0), (127, 128), (128, 127)]);
                break;
            case "i8":
                AppendRelationalChecks(builder, ref check, "m", "n",
                    [(-5, -5), (-5, -4), (-4, -5), (-1, 0), (0, -1), (-128, 127), (127, -128)]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(group), group, null);
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }

    private static void AppendBoolChecks(StringBuilder builder, ref int check)
    {
        foreach (var (first, second) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            foreach (var index in new[] { 0, 1 })
            {
                var element = index == 0 ? first : second;
                var setup = $"a = {Literal(first)}; b = {Literal(second)}; s.on = {Literal(first)}; seen[0] = {Literal(first)}; seen[1] = {Literal(second)}; i = {index}; x = {(second ? 2 : 7)};";
                var small = (second ? 2 : 7) < 3;
                var values = new (string Expression, bool Expected)[]
                {
                    ("!a", !first),
                    ("!s.on", !first),
                    ("!seen[i]", !element),
                    ("!!b", second),
                    ("!IsSmall(x)", !small),
                    ("!(a & b)", !(first & second)),
                    ("!(a == b)", first != second),
                    ("!(x < 3)", !small),
                    ("a & b", first & second),
                    ("a | b", first | second),
                    ("a ^ b", first ^ second),
                    ("s.on & seen[i]", first & element),
                    ("(x < 3) & a", small & first),
                    ("(x < 3) | b", small | second),
                    ("a == b", first == second),
                    ("a != b", first != second),
                    ("a == true", first),
                    ("a == false", !first),
                    ("true != b", !second),
                    ("seen[i] == b", element == second),
                };

                foreach (var (expression, expected) in values)
                {
                    builder.AppendLine(setup);
                    builder.AppendLine(CultureInfo.InvariantCulture, $"v = {expression};");
                    AppendVerify(builder, expected ? 1 : 0, ++check);
                }

                if (index == 0)
                {
                    // A shifted bool is a number, and a switch over bools is a bool.
                    builder.AppendLine(setup);
                    builder.AppendLine(CultureInfo.InvariantCulture, $"let shifted{check} = a << 1; v = !shifted{check};");
                    AppendVerify(builder, first ? 0 : 1, ++check);
                    builder.AppendLine(setup);
                    builder.AppendLine("r = x switch { 2 => true, _ => false }; v = !r;");
                    AppendVerify(builder, second ? 0 : 1, ++check);
                }

                // A bool that a value wrote reads back as exactly 0 or 1, and bool and bitwise values
                // branch on zero.
                builder.AppendLine(setup);
                builder.AppendLine("r = !a; v = r;");
                AppendVerify(builder, first ? 0 : 1, ++check);
                foreach (var (condition, expected) in new (string, bool)[]
                         {
                             ("a", first),
                             ("seen[i]", element),
                             ("s.on", first),
                             ("a & b", first & second),
                             ("a | b", first | second),
                             ("a ^ b", first ^ second),
                             ("(x & 4) != 0", ((second ? 2 : 7) & 4) != 0),
                             ("(x & 4) == 0", ((second ? 2 : 7) & 4) == 0),
                             ("0 != (x & 2)", ((second ? 2 : 7) & 2) != 0),
                         })
                {
                    builder.AppendLine(setup);
                    builder.AppendLine(CultureInfo.InvariantCulture, $"if ({condition}) {{ v = 1; }} else {{ v = 0; }}");
                    AppendVerify(builder, expected ? 1 : 0, ++check);
                }
            }
        }
    }

    // Each source stores a value that is not known to be a bool in a bool, or does arithmetic on a
    // bool, and must not compile: a bool that is not 0 or 1 would break `!` and the bitwise forms.
    internal static TheoryData<string> RejectedSources => new()
    {
        "const bool K = 2; void Main() { bool b = K; u8 r = !b; while (true) { } }",
        "void Main() { u8 x = 5; bool b = x > 0 ? x : false; u8 r = !b; while (true) { } }",
        "void Main() { u8 x = 5; bool c = true; bool b = c ? true : x; u8 r = !b; while (true) { } }",
        "void Main() { u8 x = 5; bool b = x switch { 0 => 2, _ => 6 }; u8 r = !b; while (true) { } }",
        "void Main() { bool a = true; let t = ~a; u8 r = !t; while (true) { } }",
        "void Main() { bool a = true; let t = -a; u8 r = !t; while (true) { } }",
        "void Main() { u8 x = 6; bool b = (bool)x; u8 r = !b; while (true) { } }",
        "struct Actor { bool on; u8 x; } void SetOn(this Actor actor, bool value) { actor.on = value; } void Main() { Actor a; u8 x = 6; a.SetOn(x); u8 r = !a.on; while (true) { } }",
        "inline bool Flag(u8 value) { return value; } void Main() { bool b = Flag(6); u8 r = !b; while (true) { } }",
        "void Main() { u8 r = 0; for (bool b in 0..3) { r = !b; } while (true) { } }",
        "struct F { bool on[2]; u8 n; } void Main() { F f; u8 x = 6; f.on[1] = x; u8 r = !f.on[1]; while (true) { } }",
    };

    // Each program leaves r = 0 when a bool read as a value is exactly 0 or 1. A fixed-union case
    // view can still write the shared payload after the union changed case, so a bool field there
    // reads as `!= false`.
    internal static TheoryData<string> ZeroResultSources => new()
    {
        """
        struct A { bool on; } struct B { u8 n; } union U(A, B);
        void Main() {
            u8 r = 99; u8 done = 0; B bv = { n: 1 }; U u = bv; A av = { on: true };
            switch (u) { case A a { } case B b { u = av; b.n = 6; } }
            switch (u) { case A a { r = !a.on; } case B b { r = 98; } }
            done = 1; while (true) { Video.WaitVBlank(); }
        }
        """,
        """
        struct F { bool on[2]; u8 n; }
        void Main() {
            u8 r = 99; u8 done = 0; F f; f.on[0] = true; bool c = f.on[0]; f.on[1] = c;
            r = !f.on[1];
            done = 1; while (true) { Video.WaitVBlank(); }
        }
        """,
        """
        struct A { bool on; } struct B { u8 n; }
        inline bool Get(this A a) { return a.on; }
        inline u8 Get(this B b) { return b.n; }
        void Main() {
            u8 r = 99; u8 done = 0; B bb; bb.n = 6;
            r = !bb.Get();
            done = 1; while (true) { Video.WaitVBlank(); }
        }
        """,
    };

    private static void AppendRelationalChecks(StringBuilder builder, ref int check, string left, string right, (int Left, int Right)[] pairs)
    {
        foreach (var op in Operators)
        {
            foreach (var (leftValue, rightValue) in pairs)
            {
                var expected = Compare(leftValue, op, rightValue);
                foreach (var (expression, value) in new (string, bool)[]
                         {
                             ($"{left} {op} {right}", expected),
                             ($"{left} {op} {rightValue}", expected),
                             ($"{leftValue} {op} {right}", expected),
                             ($"!({left} {op} {right})", !expected),
                             ($"!({left} {op} {rightValue})", !expected),
                         })
                {
                    builder.AppendLine(CultureInfo.InvariantCulture, $"{left} = {leftValue}; {right} = {rightValue};");
                    builder.AppendLine(CultureInfo.InvariantCulture, $"v = {expression};");
                    AppendVerify(builder, value ? 1 : 0, ++check);
                }
            }
        }
    }

    private static void AppendVerify(StringBuilder builder, int expected, int check) =>
        builder.AppendLine(CultureInfo.InvariantCulture, $"if (v != {expected}) {{ failures += 1; lastFailure = {check}; }}");

    private static string Literal(bool value) => value ? "true" : "false";

    private static bool Compare(int left, string op, int right) => op switch
    {
        "<" => left < right,
        "<=" => left <= right,
        ">" => left > right,
        ">=" => left >= right,
        "==" => left == right,
        "!=" => left != right,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };
}
