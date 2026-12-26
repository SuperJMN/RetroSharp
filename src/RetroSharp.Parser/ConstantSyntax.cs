namespace RetroSharp.Parser;

public class ConstantSyntax : ExpressionSyntax
{
    public ConstantSyntax(string text)
    {
        Value = text;
    }

    public ConstantSyntax(int value)
    {
        Value = value;
    }

    public object Value { get; set; }

    /// <summary>
    /// The value of a string literal, the text between its quotes with its escapes (<c>\"</c> and <c>\\</c>) decoded;
    /// null for any other literal. <see cref="Value"/> keeps the literal as written.
    /// </summary>
    public string? StringValue { get; init; }

    /// <summary>The literal of a string value, as source writes it, folded from <paramref name="foldedFrom"/> when one is given.</summary>
    public static ConstantSyntax OfString(string value, ExpressionSyntax? foldedFrom = null) =>
        new("\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"")
        {
            StringValue = value,
            FoldedFrom = foldedFrom,
        };

    /// <summary>The literal of the token text the lexer gives a literal: a string literal with its decoded value.</summary>
    public static ConstantSyntax OfToken(string text) =>
        text is ['"', .., '"'] && text.Length >= 2
            ? new ConstantSyntax(text) { StringValue = Decode(text[1..^1]) }
            : new ConstantSyntax(text);

    /// <summary>
    /// The first escape of a string literal's token text other than <c>\"</c> and <c>\\</c>, the only two a string takes;
    /// null when it has none.
    /// </summary>
    public static string? UnknownEscape(string text)
    {
        for (var i = 1; i < text.Length - 2; i++)
        {
            if (text[i] == '\\')
            {
                if (text[i + 1] is not ('"' or '\\'))
                {
                    return text.Substring(i, 2);
                }

                i++;
            }
        }

        return null;
    }

    // Each backslash escapes the character after it; the parser reports one that is not \" or \\ (UnknownEscape).
    internal static string Decode(string body)
    {
        var value = new System.Text.StringBuilder(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '\\' && i + 1 < body.Length)
            {
                i++;
            }

            value.Append(body[i]);
        }

        return value.ToString();
    }

    /// <summary>
    /// The expression this constant was folded from, such as a named constant or a constant
    /// expression, so that a diagnostic can quote the operand as the source spells it.
    /// </summary>
    public ExpressionSyntax? FoldedFrom { get; init; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitConstant(this);
    }
}