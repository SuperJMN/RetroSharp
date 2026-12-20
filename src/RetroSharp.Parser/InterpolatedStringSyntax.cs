using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// Interpolated text, as <c>$"SCORE {score:D6}"</c>: its parts in the order written, each a text segment or a hole. The
/// parser reads its form only; which formats and holes the language takes, and where the text may stand, the bind
/// judges.
/// </summary>
public sealed class InterpolatedStringSyntax(IReadOnlyList<InterpolationPart> parts) : ExpressionSyntax
{
    public IReadOnlyList<InterpolationPart> Parts { get; } = parts;

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitInterpolatedString(this);
}

/// <summary>
/// A part of interpolated text: a text segment, with its escapes and its <c>{{</c> and <c>}}</c> decoded, or a hole,
/// <c>{expression,alignment:format}</c>, with its alignment and format as written (null when absent). Its span covers
/// the segment, or the hole with its braces.
/// </summary>
public sealed record InterpolationPart(string? Text, ExpressionSyntax? Hole, string? Alignment, string? Format, SourceSpan Span)
{
    public static InterpolationPart Segment(string text, SourceSpan span) => new(text, null, null, null, span);

    /// <summary>The width as a whole number; null when the hole has none or it is no whole number.</summary>
    public int? Width =>
        int.TryParse(Alignment, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var width) ? width : null;

    /// <summary>
    /// The format, when it is <c>D</c> or <c>X</c> with at most two digits after it, the least number of digits; null when
    /// the hole has none or another, which the bind reports.
    /// </summary>
    public InterpolationFormat? Formatting =>
        Format is { Length: >= 1 and <= 3 } format && format[0] is 'D' or 'X' && format[1..].All(char.IsAsciiDigit)
            ? new InterpolationFormat(format[0] == 'X', format.Length == 1 ? 0 : int.Parse(format[1..], CultureInfo.InvariantCulture))
            : null;
}

/// <summary>A hole's format: decimal or hexadecimal, and the least number of digits, padded with zeros (0 for none).</summary>
public sealed record InterpolationFormat(bool Hexadecimal, int Digits);
