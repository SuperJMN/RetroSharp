namespace RetroSharp.Parser;

public sealed class UnionSyntax : Syntax
{
    public UnionSyntax(
        string name,
        IReadOnlyList<string> caseTypes,
        IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
        IReadOnlyList<string>? conformances = null)
    {
        Name = name;
        CaseTypes = caseTypes;
        TypeParameters = typeParameters ?? [];
        Conformances = conformances ?? [];
    }

    public string Name { get; private set; }


    internal void Rename(string name) => Name = name;
    public IReadOnlyList<string> CaseTypes { get; internal set; }

    /// <summary>The case types as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenCaseTypes { get; internal set; } = [];
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; internal set; }
    public IReadOnlyList<string> Conformances { get; internal set; }

    /// <summary>The conformances as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenConformances { get; internal set; } = [];

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitUnion(this);
}
