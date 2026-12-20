namespace RetroSharp.Parser;

public class ConstDeclarationSyntax : StatementSyntax, IWrittenType
{
    public ConstDeclarationSyntax(string name, ExpressionSyntax value)
        : this(Maybe<string>.None, name, value)
    {
    }

    public ConstDeclarationSyntax(string type, string name, ExpressionSyntax value)
        : this(Maybe.From(type), name, value)
    {
    }

    public ConstDeclarationSyntax(Maybe<string> typeAnnotation, string name, ExpressionSyntax value)
    {
        TypeAnnotation = typeAnnotation;
        Name = name;
        Value = value;
    }

    public Maybe<string> TypeAnnotation { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public string Type => TypeAnnotation.GetValueOrDefault("u8");
    public string Name { get; private set; }

    internal void Rename(string name) => Name = name;
    public ExpressionSyntax Value { get; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitConstDeclaration(this);
    }
}
