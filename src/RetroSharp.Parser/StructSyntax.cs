namespace RetroSharp.Parser;

public enum AggregateDeclarationKind
{
    Struct,
    Class,
    StaticClass,
}

public static class AggregateSpelling
{
    public static string Keyword(this AggregateDeclarationKind kind) => kind switch
    {
        AggregateDeclarationKind.Struct => "struct",
        AggregateDeclarationKind.Class => "class",
        _ => "static class",
    };
}

public class StructSyntax : Syntax
{
    public StructSyntax(string name, IList<StructFieldSyntax> fields)
        : this(name, fields, [], AggregateDeclarationKind.Struct, [])
    {
    }

    public StructSyntax(
        string name,
        IList<StructFieldSyntax> fields,
        IList<string> conformances,
        AggregateDeclarationKind declarationKind = AggregateDeclarationKind.Struct,
        IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
        int? explicitSize = null)
    {
        Name = name;
        Fields = fields;
        Conformances = conformances;
        DeclarationKind = declarationKind;
        TypeParameters = typeParameters ?? [];
        ExplicitSize = explicitSize;
    }

    public string Name { get; private set; }


    internal void Rename(string name) => Name = name;
    public IList<StructFieldSyntax> Fields { get; }
    public IList<string> Conformances { get; internal set; }

    /// <summary>The conformances as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenConformances { get; internal set; } = [];
    public AggregateDeclarationKind DeclarationKind { get; }
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; internal set; }
    public int? ExplicitSize { get; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitStruct(this);
    }
}
