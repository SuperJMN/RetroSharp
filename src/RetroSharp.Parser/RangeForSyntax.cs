namespace RetroSharp.Parser;

public class RangeForSyntax : StatementSyntax, IWrittenType
{
    public RangeForSyntax(string type, string identifier, ExpressionSyntax start, ExpressionSyntax end, BlockSyntax body)
    {
        Type = type;
        Identifier = identifier;
        Start = start;
        End = end;
        Body = body;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public string Identifier { get; private set; }
    public ExpressionSyntax Start { get; private set; }
    public ExpressionSyntax End { get; private set; }
    public BlockSyntax Body { get; private set; }

    /// <summary>The function whose body a call expanded in place declared the loop's variable, as <see cref="DeclarationSyntax.ExpandedFrom"/>.</summary>
    public FunctionSyntax? ExpandedFrom { get => expandedFrom; init => expandedFrom = value; }

    private FunctionSyntax? expandedFrom;

    /// <summary>The loop a pass rebuilds with the parts it changes, every other datum kept, as <see cref="DeclarationSyntax.With"/>.</summary>
    public RangeForSyntax With(
        string? type = null,
        string? identifier = null,
        ExpressionSyntax? start = null,
        ExpressionSyntax? end = null,
        BlockSyntax? body = null,
        FunctionSyntax? expandedFrom = null)
    {
        var copy = (RangeForSyntax)Copy();
        copy.Type = type ?? Type;
        copy.Identifier = identifier ?? Identifier;
        copy.Start = start ?? Start;
        copy.End = end ?? End;
        copy.Body = body ?? Body;
        copy.expandedFrom = expandedFrom ?? ExpandedFrom;
        copy.WrittenType = null;
        return copy;
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitRangeFor(this);
    }
}
