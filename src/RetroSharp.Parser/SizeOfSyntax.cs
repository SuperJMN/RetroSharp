namespace RetroSharp.Parser;

public class SizeOfSyntax : ExpressionSyntax, IWrittenType
{
    public SizeOfSyntax(string type)
    {
        Type = type;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }

    /// <summary>The size of the same written type under another name, which stands for this one (<see cref="Syntax.RebuiltFrom"/>).</summary>
    public SizeOfSyntax WithType(string type) => new SizeOfSyntax(type) { WrittenType = WrittenType }.Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitSizeOf(this);
    }
}
