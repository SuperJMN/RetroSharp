namespace RetroSharp.Parser;

/// <summary>
/// Compiler IR for the bindings a helper's expansion or expression-position lowering runs once before
/// <see cref="Expression"/> is evaluated (#3938, #3949): each binding runs, in order, inside a scope of this
/// expression's own, and <see cref="Expression"/> reads the locals they declare. Its value and type are the
/// expression's.
/// </summary>
public sealed class BoundArgumentsExpressionSyntax : ExpressionSyntax
{
    public BoundArgumentsExpressionSyntax(
        IReadOnlyList<StatementSyntax> bindings,
        ExpressionSyntax expression)
    {
        Bindings = bindings;
        Expression = expression;
    }

    public IReadOnlyList<StatementSyntax> Bindings { get; }
    public ExpressionSyntax Expression { get; }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitBoundArgumentsExpression(this);
}
