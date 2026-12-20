namespace RetroSharp.Parser;

public class OffsetOfSyntax : ExpressionSyntax, IWrittenType
{
    public OffsetOfSyntax(string type, string field)
    {
        Type = type;
        Field = field;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public string Field { get; }

    /// <summary>The offset of the same field of the same written type under another name, which stands for this one (<see cref="Syntax.RebuiltFrom"/>).</summary>
    public OffsetOfSyntax WithType(string type) => new OffsetOfSyntax(type, Field) { WrittenType = WrittenType }.Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitOffsetOf(this);
    }
}
