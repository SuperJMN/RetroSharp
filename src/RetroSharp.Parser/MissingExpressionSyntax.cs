namespace RetroSharp.Parser;

/// <summary>
/// An expression the source leaves out where the grammar needs one, as the operand after <c>a +</c> or the argument
/// after <c>x.M(a,</c>: its span is empty, at the end of the text read before it. Only
/// <see cref="RetroSharpParser.ParseRecovering"/> builds it; its error is in the syntax errors.
/// </summary>
public sealed class MissingExpressionSyntax : ExpressionSyntax
{
    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitMissingExpression(this);
}
