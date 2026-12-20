namespace RetroSharp.Parser;

public sealed class RefArgumentSyntax(ExpressionSyntax target) : ExpressionSyntax
{
    public ExpressionSyntax Target { get; } = target;

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitRefArgument(this);
}
