namespace RetroSharp.Parser;

/// <summary>
/// Source the parser could not read as a statement, a declaration or a member: a run of unreadable text, or the
/// empty place where a block was left open. It has no meaning; its error is in the syntax errors, at the culprit token.
/// </summary>
public sealed class SkippedSyntax : StatementSyntax
{
    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitSkipped(this);
}
