using System.Text;
using Antlr4.Runtime;
using RetroSharp.Core;
using AntlrParser = RetroSharp.Parser.Antlr.RetroSharpParser;
using static RetroSharp.Parser.Antlr.RetroSharpParser;

namespace RetroSharp.Parser;

/// <summary>
/// Interpolated text: the lexer gives it as one token, <c>$"..."</c>, which <see cref="Read"/> splits into text segments
/// and holes, as Roslyn's lexer scans an interpolated string, each hole's expression parsed over the file's own text, so
/// its nodes and its syntax errors are where the author wrote them.
/// </summary>
public partial class RetroSharpParser
{
    // Each interpolated text of the file scanned for its syntax errors, which go to errors; the tree is built from a new
    // scan of each (ParseInterpolatedString), whose errors these already are.
    private void ScanInterpolations(IEnumerable<IToken> fileTokens, SyntaxErrorCollector errors)
    {
        foreach (var token in fileTokens.Where(token => token.Type == RetroSharpLexer.INTERPOLATED_STRING))
        {
            Scan(token, errors);
        }
    }

    // A segment's escapes, \" and \\, and its {{ and }} are decoded; a hole runs from { to the } that closes it, its
    // expression up to the first , or : outside parentheses and brackets, as C# reads one.
    private IReadOnlyList<ScannedPart> Scan(IToken token, SyntaxErrorCollector errors)
    {
        var text = token.Text;
        var start = token.StartIndex;
        var close = text.Length - 1;
        var parts = new List<ScannedPart>();
        var segment = new StringBuilder();
        var segmentStart = 2;

        void Flush(int end)
        {
            if (segment.Length != 0)
            {
                parts.Add(new ScannedPart(ConstantSyntax.Decode(segment.ToString()), null, null, null, start + segmentStart, start + end));
                segment.Clear();
            }
        }

        var i = 2;
        while (i < close)
        {
            var next = i + 1 < close ? text[i + 1] : '\0';
            switch (text[i])
            {
                case '\\':
                    segment.Append(text[i]).Append(next);
                    i += 2;
                    break;
                case '{' when next == '{':
                case '}' when next == '}':
                    segment.Append(text[i]);
                    i += 2;
                    break;
                case '}':
                    errors.Add(SpanOf(start + i, start + i + 1), "A '}' in interpolated text closes no hole: write '}}' for the character.");
                    i++;
                    break;
                case '{':
                    Flush(i);
                    i = ScanHole(text, start, i, close, parts, errors);
                    segmentStart = i;
                    break;
                default:
                    segment.Append(text[i]);
                    i++;
                    break;
            }
        }

        Flush(close);
        return parts;
    }

    // Reads the hole that opens at open and returns where the text goes on after it.
    private int ScanHole(string text, int start, int open, int close, List<ScannedPart> parts, SyntaxErrorCollector errors)
    {
        var depth = 0;
        int? alignment = null;
        int? format = null;
        var end = open + 1;
        for (; end < close; end++)
        {
            var character = text[end];
            if (format is null && character is '(' or '[')
            {
                depth++;
            }
            else if (format is null && character is ')' or ']')
            {
                depth--;
            }
            else if (depth == 0 && character == '}')
            {
                break;
            }
            else if (depth == 0 && character == ',' && alignment is null && format is null)
            {
                alignment = end;
            }
            else if (depth == 0 && character == ':' && format is null)
            {
                format = end;
            }
        }

        if (end >= close)
        {
            errors.Add(SpanOf(start + open, start + close), "A '{' in interpolated text opens a hole that no '}' closes: close it, or write '{{' for the character.");
            return close;
        }

        var expressionEnd = alignment ?? format ?? end;
        var hole = text[(open + 1)..expressionEnd];
        if (string.IsNullOrWhiteSpace(hole))
        {
            errors.Add(SpanOf(start + open, start + end + 1), "A hole of interpolated text holds no value: write the value to show in it, such as {score}.");
            return end + 1;
        }

        parts.Add(new ScannedPart(
            null,
            ParseHole(start + open + 1, start + expressionEnd, errors),
            alignment is { } comma ? text[(comma + 1)..(format ?? end)].Trim() : null,
            format is { } colon ? text[(colon + 1)..end] : null,
            start + open,
            start + end + 1));
        return end + 1;
    }

    // The hole's expression, from start to end of the file, and the character that ends it, read by the grammar's own
    // rule, so its tokens keep their offsets in the file; null when it is no expression, which the error says.
    private InterpolationHoleContext? ParseHole(int start, int end, SyntaxErrorCollector errors)
    {
        var input = new AntlrInputStream(source.Text[..(end + 1)]);
        input.Seek(start);
        var lexer = new RetroSharpLexer(input);
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errors);
        var parser = new AntlrParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(errors);
        var hole = parser.interpolationHole();
        return parser.NumberOfSyntaxErrors == 0 ? hole : null;
    }

    private InterpolatedStringSyntax ParseInterpolatedString(IToken token) =>
        new(Scan(token, new SyntaxErrorCollector(this))
            .Where(part => part.Text is not null || part.Hole is not null)
            .Select(part => part.Hole is { } hole
                ? new InterpolationPart(null, ParseExpression(hole.expression()), part.Alignment, part.Format, SpanOf(part.Start, part.End))
                : InterpolationPart.Segment(part.Text!, SpanOf(part.Start, part.End)))
            .ToList());

    /// <summary>A part of interpolated text as <see cref="Read"/> scans it: a segment's text, or a hole's parse tree.</summary>
    internal sealed record ScannedPart(string? Text, InterpolationHoleContext? Hole, string? Alignment, string? Format, int Start, int End);
}
