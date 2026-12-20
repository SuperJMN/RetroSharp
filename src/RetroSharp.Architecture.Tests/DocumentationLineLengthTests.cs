namespace RetroSharp.Architecture.Tests;

// Agents read the documents a bounded number of lines at a time (`rg … | head`, `sed -n a,bp`), and that bound
// holds only while each line is short. Fenced code and table rows cannot wrap without changing what they render.
public sealed class DocumentationLineLengthTests
{
    private const int Limit = 200;

    [Fact]
    public void Markdown_prose_under_docs_stays_under_the_line_limit()
    {
        var docs = Path.Combine(TestRepository.Root(), "docs");
        var files = Directory.GetFiles(docs, "*.md", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(TestRepository.Root(), path).Replace('\\', '/'))
            .Where(path => !path.StartsWith("docs/history/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Contains("docs/RetroSharp.Language.md", files);

        var violations = files
            .SelectMany(path => ProseLines(File.ReadAllLines(Path.Combine(TestRepository.Root(), path)))
                .Where(line => line.Text.Length > Limit)
                .Select(line => $"{path}:{line.Number}: {line.Text.Length} chars (limit {Limit})"))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Wrap these Markdown lines:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void A_fence_closes_only_on_a_bare_run_of_its_character_at_least_as_long()
    {
        string[] lines = ["prose", "````", "````bash", "code", "```", "~~~~", "````", "| table |", "after"];

        Assert.Equal([1, 9], ProseLines(lines).Select(line => line.Number));
    }

    // Lines outside fenced code blocks and table rows. A fence closes as CommonMark closes it: a run of the
    // opening character at least as long as the opening one, with nothing after it.
    private static IEnumerable<(int Number, string Text)> ProseLines(string[] lines)
    {
        string? fence = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            var run = FenceRun(trimmed);
            if (fence is null && run is not null)
            {
                fence = run;
            }
            else if (fence is not null)
            {
                if (run is not null && run[0] == fence[0] && run.Length >= fence.Length && run.Length == trimmed.Length)
                {
                    fence = null;
                }
            }
            else if (!trimmed.StartsWith('|'))
            {
                yield return (index + 1, lines[index]);
            }
        }
    }

    private static string? FenceRun(string trimmed)
    {
        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
        {
            return null;
        }

        var length = trimmed.TakeWhile(character => character == trimmed[0]).Count();
        return length >= 3 ? trimmed[..length] : null;
    }
}
