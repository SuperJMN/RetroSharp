using RetroSharp.Core;

namespace RetroSharp.Parser;

public class BinaryExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Left { get; }
    public ExpressionSyntax Right { get; }
    public Operator Operator { get; }

    /// <summary>The conjunction written as <c>in</c>, whose comparisons share one evaluation of their subject.</summary>
    public bool IsRangeMembership { get; init; }

    /// <summary>The compound assignment (<c>/=</c>) this operation was written as, for messages that quote it.</summary>
    public CompoundForm? Compound { get; }

    public BinaryExpressionSyntax(ExpressionSyntax left, ExpressionSyntax right, Operator @operator, CompoundForm? compound = null)
    {
        Left = left;
        Right = right;
        Operator = @operator;
        Compound = compound;
    }

    /// <summary>
    /// The same operation over other operands, which stands for this one (<see cref="Syntax.RebuiltFrom"/>), so a
    /// diagnostic of a copy or a lowering of it is known as one of the operation the author wrote.
    /// </summary>
    public BinaryExpressionSyntax With(ExpressionSyntax left, ExpressionSyntax right) => new BinaryExpressionSyntax(left, right, Operator, Compound) { IsRangeMembership = IsRangeMembership }.Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitBinaryOperator(this);
    }
}
/// <summary>
/// A compound assignment's operator symbol, and its target as the author wrote it when the parser stored a part
/// of it in a local, so messages quote the construct as written and not the local.
/// </summary>
public sealed record CompoundForm(string Symbol, string? AuthoredTarget);
