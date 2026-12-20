namespace RetroSharp.Core.Tests;

using Xunit;

public sealed class SourceSpanTests
{
    private static readonly SourceFile Main = new("/game/main.rcs", "const bool Shown = Hidden != 0;");
    private static readonly SourceFile Other = new("/game/other.rcs", "const bool Shown = Hidden != 0;");

    // A span contains each span of its document that lies within it, its own included, and none that leaves it or lies
    // in another document.
    [Theory]
    [InlineData("main", 19, 6, true)]
    [InlineData("main", 20, 2, true)]
    [InlineData("main", 18, 3, false)]
    [InlineData("main", 23, 3, false)]
    [InlineData("other", 19, 6, false)]
    public void A_span_contains_the_spans_within_it_in_its_document(string document, int start, int length, bool contains)
    {
        var hidden = new SourceSpan(Main, 19, 6);

        Assert.Equal(contains, hidden.Contains(new SourceSpan(document == "main" ? Main : Other, start, length)));
    }
}
