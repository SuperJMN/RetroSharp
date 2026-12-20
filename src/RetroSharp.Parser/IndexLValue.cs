namespace RetroSharp.Parser;

public class IndexLValue : LValue
{
    /// <summary>The element of the array that <paramref name="base"/>, a name or a field path such as <c>pool.slots</c>, names.</summary>
    public IndexLValue(ExpressionSyntax @base, ExpressionSyntax index)
    {
        Base = NamePath.Required(@base, nameof(IndexLValue));
        Index = index;
    }

    /// <inheritdoc cref="IndexExpressionSyntax.Base"/>
    public ExpressionSyntax Base { get; }

    /// <inheritdoc cref="IndexExpressionSyntax.BaseIdentifier"/>
    public string BaseIdentifier => NamePath.Text(Base);

    public ExpressionSyntax Index { get; }

    /// <summary>The element of the same array at another index.</summary>
    public IndexLValue WithIndex(ExpressionSyntax index) => With(Base, index);

    /// <inheritdoc cref="IndexExpressionSyntax.With"/>
    public IndexLValue With(ExpressionSyntax @base, ExpressionSyntax index) => new IndexLValue(@base, index).Rebuilt(this);

    /// <summary>The same element read as a value.</summary>
    public IndexExpressionSyntax Read() => new IndexExpressionSyntax(Base, Index).Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitIndexLValue(this);
    }
}
