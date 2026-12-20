namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;

/// <summary>
/// The tests search bytes in one place, <c>ByteSequences</c> in <c>RetroSharp.TestSupport</c>
/// (#1392): private copies of the search drifted apart, and each one made exact-byte checks easy
/// to write again. This guard rejects, in the test sources, a method that searches one byte list
/// for another (its name starts like a search and it takes the bytes and the sequence), a search
/// done in place with the base library on byte data, and the window comparison a hand-rolled
/// search loop makes. A loop that compares bytes one by one against a predicate of its own, such as
/// an opcode followed by any of several operands, is outside what it checks: by text it looks like
/// a loop that scans for a fixed sequence, which <c>ContainsSequence</c> replaces and review catches.
/// </summary>
public sealed class ByteSequenceSearchGuardTests
{
    private const string SharedSource = "src/RetroSharp.TestSupport/ByteSequences.cs";

    // This file, whose examples are searches.
    private const string GuardSource = "src/RetroSharp.Architecture.Tests/ByteSequenceSearchGuardTests.cs";

    private const string Remedy =
        "Search bytes with ByteSequences (src/RetroSharp.TestSupport/ByteSequences.cs), which every target's test project " +
        "imports with a global static using; link it into a test project that lacks it. See docs/workflow/Validation.md.";

    private const string ByteList =
        @"(?:byte\s*\[\]|(?:ReadOnly)?Span<byte>|(?:ReadOnly)?Memory<byte>|IReadOnlyList<byte>|IList<byte>|List<byte>|IEnumerable<byte>|ArraySegment<byte>)";

    private const string SequenceList = @"(?:" + ByteList + @"|int\?\s*\[\]|(?:ReadOnly)?Span<int\?>|IReadOnlyList<int\?>)";

    private static readonly Regex SearchHelper = new(
        @"\b(?<name>(?:Contains|IndexOf|LastIndexOf|Count|Find|Locate|Search|Matches)\w*)\s*\(\s*(?:this\s+)?"
        + ByteList + @"\s+\w+\s*,\s*(?:params\s+)?" + SequenceList + @"\s+\w+",
        RegexOptions.Compiled);

    private static readonly Regex InlineSearch = new(
        @"\.AsSpan\([^()]*\)\s*\.(?:Last)?IndexOf\((?!\s*[""'@$])"
        + @"|\.(?:Last)?IndexOf\(\s*new\s+byte\s*\["
        + @"|\.AsSpan\(\s*\w+\s*,\s*\w+\.(?:Length|Count)\s*\)\s*\.SequenceEqual\(",
        RegexOptions.Compiled);

    [Fact]
    public void Test_sources_search_bytes_only_through_ByteSequences()
    {
        var root = TestRepository.Root();
        var sources = TestSources(root).ToArray();
        Assert.True(
            sources.Contains(SharedSource, StringComparer.Ordinal) && sources.Length > 100,
            $"The guard read {sources.Length} test sources without {SharedSource}: it no longer reads the test projects.");
        var shared = Searches(File.ReadAllText(Path.Combine(root, SharedSource))).ToArray();
        foreach (var name in new[] { "IndexOfSequence", "ContainsSequence", "CountSequence", "IndexOfPattern", "CountPattern" })
        {
            Assert.True(
                shared.Any(search => search.Contains(name, StringComparison.Ordinal)),
                $"The guard does not recognize ByteSequences.{name} as a search: its rule no longer finds the shape it rejects.");
        }

        var violations = sources
            .Where(path => path != SharedSource)
            .SelectMany(path => Searches(File.ReadAllText(Path.Combine(root, path))).Select(search => $"{path}: {search}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Byte searches outside ByteSequences:" + Environment.NewLine
            + string.Join(Environment.NewLine, violations) + Environment.NewLine + Remedy);
    }

    [Theory]
    [InlineData("private static bool ContainsSequence(byte[] bytes, byte[] sequence)")]
    [InlineData("internal static int IndexOfSequence(IReadOnlyList<byte> bytes, IReadOnlyList<byte> sequence)")]
    [InlineData("private static int CountSequence(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> pattern)")]
    [InlineData("private static int CountOccurrences(byte[] haystack, byte[] needle)")]
    [InlineData("private static int Count(byte[] rom, byte[] sequence) =>")]
    [InlineData("internal static int CountPattern(byte[] bytes, int?[] pattern)")]
    [InlineData("Assert.True(rom.AsSpan().IndexOf(new byte[] { 0x3E, 0x42 }) >= 0);")]
    [InlineData("Assert.True(prg.IndexOf(new byte[] { 0xA9, 0xFF, 0xAA }) >= 0);")]
    [InlineData("Assert.False(rom.AsSpan(0, 0x8000).IndexOf(columns) >= 0);")]
    [InlineData("if (haystack.AsSpan(index, needle.Length).SequenceEqual(needle))")]
    public void Recognizes_a_byte_search(string source) =>
        Assert.NotEmpty(Searches(source));

    [Theory]
    [InlineData("Assert.True(ContainsSequence(rom, [0x3E, 0x42]));")]
    [InlineData("private static uint Crc32(byte[] type, byte[] data)")]
    [InlineData("rom.AsSpan(ret - 3, restoring.Length).SequenceEqual(restoring)")]
    [InlineData("var index = text.IndexOf(\"Main\", StringComparison.Ordinal);")]
    [InlineData("var index = line.AsSpan().IndexOf(\"//\");")]
    [InlineData("var index = line.AsSpan(start).IndexOf('=');")]
    public void Leaves_other_code_alone(string source) =>
        Assert.Empty(Searches(source));

    private static IEnumerable<string> Searches(string source) =>
        SearchHelper.Matches(source).Concat(InlineSearch.Matches(source))
            .Select(match => $"line {source[..match.Index].Count(character => character == '\n') + 1}: {match.Value}");

    private static IEnumerable<string> TestSources(string root) =>
        Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Where(directory => Path.GetFileName(directory).EndsWith(".Tests", StringComparison.Ordinal)
                                || Path.GetFileName(directory) == "RetroSharp.TestSupport")
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal))
            .Where(path => path != GuardSource);
}
