namespace RetroSharp.Parser;

public class TypeAliasSyntax : Syntax, IWrittenType
{
    public TypeAliasSyntax(string name, string type)
    {
        Name = name;
        Type = type;
    }

    public string Name { get; private set; }


    internal void Rename(string name) => Name = name;
    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitTypeAlias(this);
    }
}
