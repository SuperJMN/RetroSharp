namespace RetroSharp.Architecture.Tests;

using System.Diagnostics;
using RetroSharp.TestSupport;

/// <summary>
/// The agents' flow production code (tools and workflows), counted in lines per path:
/// each path stays at or below its ceiling in FlowCeiling.txt, and the ceiling total may not exceed
/// the ceiling's total at the merge base with origin/master. Markdown docs and tests are excluded.
/// </summary>
public sealed class FlowCeilingTests
{
    private const string Ceiling = "src/RetroSharp.Architecture.Tests/FlowCeiling.txt";

    private static readonly string[] Paths =
        ["tools/agent", "tools/test", "tools/roms", "tools/perf"];

    [Fact]
    public void The_flow_production_code_stays_within_its_ceiling()
    {
        var root = TestRepository.Root();
        var actual = Git(root, ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", .. Paths])
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct()
            .Where(file => File.Exists(Path.Combine(root, file)))
            .Where(file => !IsExcluded(file))
            .GroupBy(file => Paths.Single(path => file == path || file.StartsWith(path + "/", StringComparison.Ordinal)))
            .ToDictionary(group => group.Key, group => group.Sum(file => File.ReadLines(Path.Combine(root, file)).Count()));
        var mergeBase = Git(root, ["merge-base", "HEAD", "origin/master"]).Trim();

        var drift = Drift(Parse(File.ReadAllText(TestRepository.File(Ceiling))), Total(GitOrNull(root, ["show", $"{mergeBase}:{Ceiling}"])), actual);

        // The whole message, which Assert.Empty would cut short.
        Assert.True(drift.Length == 0, string.Join(Environment.NewLine, drift));
    }

    [Theory]
    // A path over its ceiling fails.
    [InlineData("a 10\nb 5", "a 11\nb 5", "a: 11, ")]
    // A tracked path missing from the ceiling fails.
    [InlineData("a 10", "a 10\nb 5", "b: 5, ")]
    // Raising the ceiling total above the merge base's total fails.
    [InlineData("a 12\nb 5", "a 12\nb 5", "the flow ceiling: 17 lines, ")]
    public void A_path_over_its_ceiling_or_a_ceiling_over_the_merge_base_total_fails(string ceiling, string counts, string drift) =>
        Assert.StartsWith(drift, Assert.Single(Drift(Parse(ceiling), 15, Parse(counts))));

    [Theory]
    // Below ceiling passes (upper bound, not exact match).
    [InlineData("a 10\nb 5", "a 7\nb 5")]
    // Exact ceiling passes.
    [InlineData("a 10\nb 5", "a 10\nb 5")]
    // Rebalancing ceilings within the merge-base total passes.
    [InlineData("a 12\nb 3", "a 12\nb 3")]
    // A ceiling entry whose files are gone passes.
    [InlineData("a 10\nb 5", "a 10")]
    public void Counts_at_or_below_their_ceiling_within_the_merge_base_total_pass(string ceiling, string counts) =>
        Assert.Empty(Drift(Parse(ceiling), 15, Parse(counts)));

    [Fact]
    public void Tests_and_markdown_files_are_excluded()
    {
        Assert.True(IsExcluded("tools/agent/tests/test_issue.py"));
        Assert.True(IsExcluded("tools/test/README.md"));
        Assert.False(IsExcluded("tools/agent/issue.py"));
        Assert.False(IsExcluded("tools/agent/batch.py"));
    }

    private static bool IsExcluded(string file) =>
        file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        || file.Split('/')[..^1].Contains("tests");

    private static string[] Drift(IReadOnlyDictionary<string, int> ceiling, int? baseTotal, IReadOnlyDictionary<string, int> actual) =>
        [
            .. actual.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Where(entry => entry.Value > ceiling.GetValueOrDefault(entry.Key))
                .Select(entry => $"{entry.Key}: {entry.Value}, {Ceiling} {ceiling.GetValueOrDefault(entry.Key)}; delete as many lines as the change adds, or lower another path's ceiling by the difference."),
            .. ceiling.Values.Sum() > baseTotal
                ? new[] { $"the flow ceiling: {ceiling.Values.Sum()} lines, {Ceiling} at the merge base with origin/master {baseTotal}; the flow ceiling may not grow." }
                : [],
        ];

    // Each line is "path lines".
    private static Dictionary<string, int> Parse(string ceiling) =>
        ceiling.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => parts[0], parts => int.Parse(parts[^1]));

    /// <summary>The ceiling's total across all lines, or null if absent.</summary>
    private static int? Total(string? ceiling) =>
        ceiling?.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Sum(line => int.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1]));

    private static string Git(string root, string[] arguments) =>
        GitOrNull(root, arguments) ?? throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed in {root}.");

    private static string? GitOrNull(string root, string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : null;
    }
}
