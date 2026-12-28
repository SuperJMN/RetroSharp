namespace RetroSharp.Parser;

public class IndexExpressionSyntax : ExpressionSyntax
{
    /// <summary>The element of the array that <paramref name="base"/>, a name or a field path such as <c>pool.slots</c>, names.</summary>
    public IndexExpressionSyntax(ExpressionSyntax @base, ExpressionSyntax index)
    {
        Base = NamePath.Required(@base, nameof(IndexExpressionSyntax));
        Index = index;
    }

    /// <summary>
    /// The array, as a name or a field path: as written until the lowering of aggregates, which the bind reads, then the
    /// value the lowered program binds, such as <c>Lamp::this.items</c> and <c>Level::map</c>. Every stage that needs
    /// to know what the array is reads it.
    /// </summary>
    public ExpressionSyntax Base { get; }

    /// <summary>
    /// The names of <see cref="Base"/> joined by dots: what messages quote, never how the array is found. Every stage
    /// finds and names the array from <see cref="Base"/>.
    /// </summary>
    public string BaseIdentifier => NamePath.Text(Base);

    public ExpressionSyntax Index { get; }

    /// <summary>The element of the same array at another index.</summary>
    public IndexExpressionSyntax WithIndex(ExpressionSyntax index) => With(Base, index);

    /// <summary>The element of another array path at another index, which stands for this one (<see cref="Syntax.RebuiltFrom"/>).</summary>
    public IndexExpressionSyntax With(ExpressionSyntax @base, ExpressionSyntax index) => new IndexExpressionSyntax(@base, index).Rebuilt(this);

    /// <summary>The same element as an assignment target.</summary>
    public IndexLValue Target() => new IndexLValue(Base, Index).Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitIndexExpression(this);
    }
}
