namespace RetroSharp.LanguageServer;

/// <summary>A half-open source range between two zero-based positions.</summary>
public readonly record struct TextRange(TextPosition Start, TextPosition End)
{
    public bool Contains(TextPosition position) => Start <= position && position <= End;

    public bool Contains(TextRange other) => Start <= other.Start && other.End <= End;

    /// <summary>The range a span covers in its document.</summary>
    public static TextRange Of(SourceSpan span) =>
        new(span.Document!.PositionOf(span.Start), span.Document.PositionOf(span.Start + span.Length));

    internal static TextRange FromToken(IToken token)
    {
        var start = new TextPosition(token.Line - 1, token.Column);
        var length = Math.Max(1, token.StopIndex - token.StartIndex + 1);
        return new TextRange(start, start with { Column = token.Column + length });
    }

    internal static TextRange FromContext(ParserRuleContext context)
    {
        var start = FromToken(context.Start).Start;
        var stop = context.Stop is null || context.Stop.StartIndex < context.Start.StartIndex ? context.Start : context.Stop;
        return new TextRange(start, EndOf(stop));
    }

    private static TextPosition EndOf(IToken token)
    {
        var text = token.Text ?? string.Empty;
        var lastBreak = text.LastIndexOf('\n');
        if (lastBreak < 0)
        {
            return new TextPosition(token.Line - 1, token.Column + Math.Max(1, text.Length));
        }

        var breaks = text.Count(character => character == '\n');
        return new TextPosition(token.Line - 1 + breaks, text.Length - lastBreak - 1);
    }
}
