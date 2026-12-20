namespace RetroSharp.Parser;

public class CountOfSyntax : ExpressionSyntax
{
    /// <summary>The count of the array that <paramref name="base"/>, a name or a field path such as <c>Level.Table</c>, names.</summary>
    public CountOfSyntax(ExpressionSyntax @base)
    {
        Base = NamePath.Required(@base, nameof(CountOfSyntax));
    }

    /// <inheritdoc cref="IndexExpressionSyntax.Base"/>
    public ExpressionSyntax Base { get; }

    /// <inheritdoc cref="IndexExpressionSyntax.BaseIdentifier"/>
    public string BaseIdentifier => NamePath.Text(Base);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitCountOf(this);
    }
}
