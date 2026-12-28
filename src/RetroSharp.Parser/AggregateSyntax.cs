namespace RetroSharp.Parser;

/// <summary>
/// An aggregate as its author wrote it: its members under their own names, in the lists of their kind.
/// A qualified use of a member, <c>Type.Method(...)</c> or <c>Type.NAME</c>, is not resolved here; the language
/// frontend lowers the aggregate to storage and functions named <c>Type::Method</c>.
/// </summary>
public sealed class AggregateSyntax : Syntax
{
    private string name = "";

    public required string Name { get => name; init => name = value; }

    internal void Rename(string name) => this.name = name;
    public required AggregateDeclarationKind DeclarationKind { get; init; }
    public bool IsStatic => DeclarationKind == AggregateDeclarationKind.StaticClass;

    /// <summary>The attributes written before the declaration, as <c>[text_sink] struct PrintText</c>.</summary>
    public IReadOnlyList<AttributeSyntax> Attributes { get; init; } = [];

    /// <summary>Whether the struct is a text sink (<c>[text_sink]</c>), the type interpolated text is written through.</summary>
    public bool IsTextSink => Attributes.Any(attribute => attribute.Name == TextSinkAttribute);

    /// <summary>The attribute that makes a struct a text sink.</summary>
    public const string TextSinkAttribute = "text_sink";

    private IReadOnlyList<TypeParameterSyntax> typeParameters = [];
    private IList<string> conformances = [];

    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get => typeParameters; init => typeParameters = value; }
    public IList<string> Conformances { get => conformances; init => conformances = value; }

    // The types as their written types spell them, after a lowering renamed those in place (WrittenNames).
    internal void Respell(IReadOnlyList<TypeParameterSyntax> parameters, IList<string> written)
    {
        typeParameters = parameters;
        conformances = written;
    }

    /// <summary>The conformances as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenConformances { get; internal set; } = [];
    public IList<StructFieldSyntax> Fields { get; init; } = [];
    public IList<ConstDeclarationSyntax> Constants { get; init; } = [];
    public IList<DeclarationSyntax> ConstArrays { get; init; } = [];
    public IList<DeclarationSyntax> StaticFields { get; init; } = [];
    public IList<FunctionSyntax> InstanceMethods { get; init; } = [];
    public IList<FunctionSyntax> StaticMethods { get; init; } = [];

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitAggregate(this);
}
