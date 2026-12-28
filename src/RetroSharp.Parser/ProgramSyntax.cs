using RetroSharp.Core;

namespace RetroSharp.Parser;

public class ProgramSyntax : Syntax
{
    public IList<ImportSyntax> Imports { get; }
    public IList<TypeAliasSyntax> TypeAliases { get; }
    public IList<ConstDeclarationSyntax> Constants { get; }
    public IList<EnumSyntax> Enums { get; }
    public IList<InterfaceSyntax> Interfaces { get; }
    public IList<UnionSyntax> Unions { get; }
    public IList<StructSyntax> Structs { get; }

    /// <summary>
    /// The aggregates as written, which the language frontend lowers to <see cref="Structs"/>, constants, top-level
    /// declarations and functions before anything else reads the program; empty once it has.
    /// </summary>
    public IList<AggregateSyntax> Aggregates { get; init; } = [];

    /// <summary>
    /// The unreadable runs among the declarations and the members of the types, which the typed lists leave out: the
    /// top-level ones first, then those of each type, so their spans, not their order, place them.
    /// </summary>
    public IList<SkippedSyntax> Skipped { get; init; } = [];
    public IList<DeclarationSyntax> TopLevelDeclarations { get; }
    public IList<FunctionSyntax> Functions { get; }

    /// <summary>
    /// What the declarations of the program are, as their author wrote them: the types
    /// and, until the frontend places the fields, the static methods and static fields of the aggregates it lowered. The
    /// lowering of aggregates fills it where it gives those names.
    /// </summary>
    public IReadOnlyList<DeclarationSymbol> Declarations { get; init; } = [];

    /// <summary>Each file's namespace and <c>using</c> directives, one per file the program was read from.</summary>
    public IReadOnlyList<NamespaceSyntax> Namespaces { get; init; } = [];

    /// <summary>Whether the name is the variable of a static field.</summary>
    public bool IsStaticField(string name) => Declarations.Any(symbol => symbol.Kind == DeclarationKind.StaticField && symbol.Lowered == name);

    /// <summary>The types the program declares, by name and node: structs, enums, interfaces, unions and aliases.</summary>
    public IEnumerable<(string Name, Syntax Node)> TypeDeclarations =>
        Structs.Select(type => (type.Name, (Syntax)type))
            .Concat(Aggregates.Select(type => (type.Name, (Syntax)type)))
            .Concat(Enums.Select(type => (type.Name, (Syntax)type)))
            .Concat(Interfaces.Select(type => (type.Name, (Syntax)type)))
            .Concat(Unions.Select(type => (type.Name, (Syntax)type)))
            .Concat(TypeAliases.Select(type => (type.Name, (Syntax)type)));

    /// <summary>
    /// The type parameter lists of the program's generic declarations: structs, unions, aggregates and their methods (a
    /// type's list before its methods'), and functions.
    /// </summary>
    public IEnumerable<IReadOnlyList<TypeParameterSyntax>> TypeParameterLists =>
        Structs.Select(structure => structure.TypeParameters)
            .Concat(Unions.Select(union => union.TypeParameters))
            .Concat(Aggregates.SelectMany(source => source.InstanceMethods.Concat(source.StaticMethods)
                .Select(method => method.TypeParameters)
                .Prepend(source.TypeParameters)))
            .Concat(Functions.Select(function => function.TypeParameters));

    /// <summary>
    /// The nodes <paramref name="document"/> writes at <paramref name="position"/>, outermost first: the node that holds
    /// the position and every node that holds it.
    /// </summary>
    public IReadOnlyList<Syntax> NodesAt(SourceFile document, int position)
    {
        var locator = new NodeLocator(document, position);
        locator.Visit(this);
        return locator.Path;
    }

    public ProgramSyntax(IList<FunctionSyntax> functions)
        : this([], [], [], [], [], functions)
    {
    }

    public ProgramSyntax(IList<StructSyntax> structs, IList<FunctionSyntax> functions)
        : this([], [], [], [], structs, functions)
    {
    }

    public ProgramSyntax(IList<ConstDeclarationSyntax> constants, IList<StructSyntax> structs, IList<FunctionSyntax> functions)
        : this([], [], constants, [], structs, functions)
    {
    }

    public ProgramSyntax(IList<ConstDeclarationSyntax> constants, IList<EnumSyntax> enums, IList<StructSyntax> structs, IList<FunctionSyntax> functions)
        : this([], [], constants, enums, structs, functions)
    {
    }

    public ProgramSyntax(IList<TypeAliasSyntax> typeAliases, IList<ConstDeclarationSyntax> constants, IList<EnumSyntax> enums, IList<StructSyntax> structs, IList<FunctionSyntax> functions)
        : this([], typeAliases, constants, enums, structs, [], functions)
    {
    }

    public ProgramSyntax(IList<ImportSyntax> imports, IList<TypeAliasSyntax> typeAliases, IList<ConstDeclarationSyntax> constants, IList<EnumSyntax> enums, IList<StructSyntax> structs, IList<FunctionSyntax> functions)
        : this(imports, typeAliases, constants, enums, structs, [], functions)
    {
    }

    public ProgramSyntax(
        IList<ImportSyntax> imports,
        IList<TypeAliasSyntax> typeAliases,
        IList<ConstDeclarationSyntax> constants,
        IList<EnumSyntax> enums,
        IList<StructSyntax> structs,
        IList<DeclarationSyntax> topLevelDeclarations,
        IList<FunctionSyntax> functions)
        : this(imports, typeAliases, constants, enums, [], structs, topLevelDeclarations, functions)
    {
    }

    public ProgramSyntax(
        IList<ImportSyntax> imports,
        IList<TypeAliasSyntax> typeAliases,
        IList<ConstDeclarationSyntax> constants,
        IList<EnumSyntax> enums,
        IList<InterfaceSyntax> interfaces,
        IList<StructSyntax> structs,
        IList<DeclarationSyntax> topLevelDeclarations,
        IList<FunctionSyntax> functions)
        : this(imports, typeAliases, constants, enums, interfaces, [], structs, topLevelDeclarations, functions)
    {
    }

    public ProgramSyntax(
        IList<ImportSyntax> imports,
        IList<TypeAliasSyntax> typeAliases,
        IList<ConstDeclarationSyntax> constants,
        IList<EnumSyntax> enums,
        IList<InterfaceSyntax> interfaces,
        IList<UnionSyntax> unions,
        IList<StructSyntax> structs,
        IList<DeclarationSyntax> topLevelDeclarations,
        IList<FunctionSyntax> functions)
    {
        Imports = imports;
        TypeAliases = typeAliases;
        Constants = constants;
        Enums = enums;
        Interfaces = interfaces;
        Unions = unions;
        Structs = structs;
        TopLevelDeclarations = topLevelDeclarations;
        Functions = functions;
    }

    public ProgramSyntax With(
        IList<ImportSyntax>? imports = null,
        IList<TypeAliasSyntax>? typeAliases = null,
        IList<ConstDeclarationSyntax>? constants = null,
        IList<EnumSyntax>? enums = null,
        IList<InterfaceSyntax>? interfaces = null,
        IList<UnionSyntax>? unions = null,
        IList<StructSyntax>? structs = null,
        IList<DeclarationSyntax>? topLevelDeclarations = null,
        IList<FunctionSyntax>? functions = null,
        IReadOnlyList<DeclarationSymbol>? declarations = null,
        IList<AggregateSyntax>? aggregates = null,
        IList<SkippedSyntax>? skipped = null)
    {
        return new ProgramSyntax(
            imports ?? Imports,
            typeAliases ?? TypeAliases,
            constants ?? Constants,
            enums ?? Enums,
            interfaces ?? Interfaces,
            unions ?? Unions,
            structs ?? Structs,
            topLevelDeclarations ?? TopLevelDeclarations,
            functions ?? Functions)
        {
            Declarations = declarations ?? Declarations,
            Aggregates = aggregates ?? Aggregates,
            Skipped = skipped ?? Skipped,
            Namespaces = Namespaces,
        }.From(this);
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitProgram(this);
    }
}
