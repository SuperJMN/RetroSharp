namespace RetroSharp.Parser;

/// <summary>
/// Compiler IR for scalar values that must be captured once for the duration of
/// one expression evaluation without reserving persistent user storage.
/// </summary>
public sealed class TransientCaptureExpressionSyntax : ExpressionSyntax
{
    public TransientCaptureExpressionSyntax(
        IReadOnlyList<DeclarationSyntax> captures,
        ExpressionSyntax expression)
    {
        Captures = captures;
        Expression = expression;
    }

    public IReadOnlyList<DeclarationSyntax> Captures { get; }
    public ExpressionSyntax Expression { get; }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitTransientCaptureExpression(this);
}
