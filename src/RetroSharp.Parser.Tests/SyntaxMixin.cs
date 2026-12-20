namespace RetroSharp.Parser.Tests;

public static class SyntaxMixin
{
    public static string ToSyntaxString(this ISyntax syntax)
    {
        var visitor = new PrintNodeVisitor();
        syntax.Accept(visitor);
        return visitor.ToString();
    }

    /// <summary>The source text a node is written at, so a test reads where an error would point.</summary>
    public static string SourceText(this Syntax syntax) =>
        syntax.Span.Document?.Text.Substring(syntax.Span.Start, syntax.Span.Length) ?? "<unlocated>";
}
