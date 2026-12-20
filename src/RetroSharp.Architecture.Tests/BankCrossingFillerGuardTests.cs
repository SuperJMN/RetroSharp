namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;

/// <summary>
/// Tests cross ROM banks with a test program capacity, not with a filler program sized to today's
/// code (#1298): such a filler stops overflowing its bank when an optimization shrinks the code,
/// and the test then fails, or passes without crossing. This guard rejects the filler's shape in
/// the test sources: one statement repeated, or emitted by a counted for or while loop, a literal or constant
/// number of times past <see cref="MaxRepeatedStatements"/>. Shorter repetitions (a branch body
/// past a relative branch's reach, a few dozen locals) stay allowed. A count that reaches the loop
/// through a parameter or a computation is not checked: loops over queries, columns and measured
/// sizes have that shape too, and telling them apart by text would make the guard brittle.
/// </summary>
public sealed class BankCrossingFillerGuardTests
{
    /// <summary>
    /// The most statements a test may repeat. Fillers that crossed a bank repeated thousands; a
    /// test that needs more code than this in a bank uses a test capacity instead.
    /// </summary>
    private const int MaxRepeatedStatements = 500;

    private const string Remedy =
        "A test that needs to cross a ROM bank lowers the bank capacity instead of growing a filler program " +
        "(GameBoyBankCrossing, MasterSystemBankCrossing, NesBankCrossing; see docs/workflow/Validation.md). " +
        "A test that measures capacity with more statements on purpose belongs in Allowed with its reason.";

    // This file, whose examples are fillers.
    private const string GuardSource = "src/RetroSharp.Architecture.Tests/BankCrossingFillerGuardTests.cs";

    /// <summary>
    /// Test files allowed to repeat more statements, each with the reason. None needs it today: the
    /// capacity measurements (ProgramCapacityReportTests, CameraFollowFixture) size their programs
    /// from a measurement, not from a constant.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly Regex RepeatedStatement = new(
        @"Enumerable\.Repeat\(\s*\$?@?""(?<text>[^""\r\n]*;[^""\r\n]*)""\s*,\s*(?<count>[\w.]+)\s*\)",
        RegexOptions.Compiled);

    private static readonly Regex RangeOfStatements = new(
        @"Enumerable\.Range\(\s*\d+\s*,\s*(?<count>[\w.]+)\s*\)\s*\.Select\([^;]*?""[^""\r\n]*;[^""\r\n]*""",
        RegexOptions.Compiled);

    private static readonly Regex CountedLoop = new(
        @"for\s*\(\s*(?:var|int)\s+(?<index>\w+)\s*=\s*\d+\s*;\s*\k<index>\s*<=?\s*(?<count>[\w.]+)\s*;\s*(?:\k<index>\s*\+\+|\+\+\s*\k<index>|\k<index>\s*\+=\s*1)\s*\)"
        + @"|while\s*\(\s*(?<index>\w+)\s*\+?\+?\s*<=?\s*(?<count>[\w.]+)\s*\)",
        RegexOptions.Compiled);

    private static readonly Regex Constant = new(
        @"const\s+int\s+(?<name>\w+)\s*=\s*(?<value>[\d_]+)\s*;",
        RegexOptions.Compiled);

    private static readonly Regex EmittedStatement = new(
        @"\.Append(?:Line)?\(\s*\$?@?""[^""\r\n]*;[^""\r\n]*""",
        RegexOptions.Compiled);

    [Fact]
    public void Test_sources_do_not_grow_filler_programs_to_cross_a_bank()
    {
        var root = TestRepository.Root();
        var violations = TestSources(root)
            .Where(path => !Allowed.ContainsKey(path))
            .SelectMany(path => Fillers(File.ReadAllText(Path.Combine(root, path))).Select(filler => $"{path}: {filler}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            $"Filler programs of more than {MaxRepeatedStatements} statements:" + Environment.NewLine
            + string.Join(Environment.NewLine, violations) + Environment.NewLine + Remedy);
    }

    [Theory]
    [InlineData("var filler = string.Join(Environment.NewLine, Enumerable.Repeat(\"    x += 1;\", 5600));")]
    [InlineData("var body = string.Concat(Enumerable.Repeat($\"value += 1;\\n\", 4_000));")]
    [InlineData("private const int Padding = 4000;\nvar x = Enumerable.Repeat(\"padding = padding + 1;\", Padding);")]
    [InlineData("for (var i = 0; i < 9600; i++)\n{\n    builder.AppendLine(\"    x += 1;\");\n}")]
    [InlineData("for (var i = 0; i < 880; i++)\n    builder.AppendLine($\"    x{function} += 1;\");")]
    [InlineData("var body = string.Join(\"\\n\", Enumerable.Range(0, 1200).Select(index => $\"a = a + {index};\"));")]
    [InlineData("var body = string.Join(\"\\n\", Enumerable.Range(1, 1200).Select(index => $\"a = a + {index};\"));")]
    [InlineData("for (int i = 0; i < 9600; i += 1)\n{\n    builder.AppendLine(\"    x += 1;\");\n}")]
    [InlineData("for (var i = 1; i <= 9600; ++i)\n    builder.AppendLine(\"    x += 1;\");")]
    [InlineData("var i = 0;\nwhile (i < 9600)\n{\n    builder.AppendLine(\"    x += 1;\");\n    i++;\n}")]
    public void The_guard_finds_a_filler(string source) =>
        Assert.NotEmpty(Fillers(source));

    [Theory]
    [InlineData("var body = string.Join(Environment.NewLine, Enumerable.Repeat(\"x += 1;\", 120));")]
    [InlineData("var cells = string.Join(\", \", Enumerable.Repeat(\"0\", 4000));")]
    [InlineData("var rows = Enumerable.Repeat(\"11111111\", 1024).ToArray();")]
    [InlineData("for (var i = 0; i < 4000; i++)\n{\n    events.Add(new Event(i));\n}")]
    [InlineData("private const int Statements = 200;\nfor (var i = 0; i < Statements; i++)\n    builder.AppendLine(\"    x += 1;\");")]
    [InlineData("for (var i = 0; i < queries.Count; i++)\n{\n    builder.AppendLine($\"    i16 r{i} = 0;\");\n}")]
    public void The_guard_allows_data_short_bodies_and_counts_it_cannot_see(string source) =>
        Assert.Empty(Fillers(source));

    private static IEnumerable<string> TestSources(string root) =>
        Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Where(directory => Path.GetFileName(directory).EndsWith(".Tests", StringComparison.Ordinal)
                                || Path.GetFileName(directory) == "RetroSharp.TestSupport")
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal))
            .Where(path => path != GuardSource);

    private static IEnumerable<string> Fillers(string source)
    {
        var constants = Constant.Matches(source)
            .GroupBy(match => match.Groups["name"].Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Parse(group.First().Groups["value"].Value), StringComparer.Ordinal);
        foreach (Match match in RepeatedStatement.Matches(source).Concat(RangeOfStatements.Matches(source)))
        {
            if (Count(match.Groups["count"].Value, constants) is > MaxRepeatedStatements and var count)
            {
                yield return $"{count} statements at line {Line(source, match.Index)}: {match.Value}";
            }
        }

        foreach (Match match in CountedLoop.Matches(source))
        {
            if (Count(match.Groups["count"].Value, constants) is > MaxRepeatedStatements and var count
                && EmittedStatement.IsMatch(LoopBody(source, match.Index + match.Length)))
            {
                yield return $"{count} statements at line {Line(source, match.Index)}: a loop that emits one per pass";
            }
        }
    }

    private static int? Count(string text, IReadOnlyDictionary<string, int> constants) =>
        int.TryParse(text.Replace("_", string.Empty, StringComparison.Ordinal), out var literal)
            ? literal
            : constants.TryGetValue(text, out var constant) ? constant : null;

    private static int Parse(string text) => int.Parse(text.Replace("_", string.Empty, StringComparison.Ordinal));

    private static int Line(string source, int index) => source.AsSpan(0, index).Count('\n') + 1;

    // The loop's body: its braced block, or its one statement.
    private static string LoopBody(string source, int start)
    {
        var index = start;
        while (index < source.Length && char.IsWhiteSpace(source[index]))
        {
            index++;
        }

        if (index >= source.Length || source[index] != '{')
        {
            var end = source.IndexOf('\n', index);
            return end < 0 ? source[index..] : source[index..end];
        }

        var depth = 0;
        for (var position = index; position < source.Length; position++)
        {
            depth += source[position] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0,
            };
            if (depth == 0)
            {
                return source[index..(position + 1)];
            }
        }

        return source[index..];
    }
}
