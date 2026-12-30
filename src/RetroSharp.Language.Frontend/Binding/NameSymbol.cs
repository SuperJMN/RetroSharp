using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// What an authored name refers to, as <see cref="NameBinder"/> finds it: one object per declared thing, so two
/// symbols are the same only when they are one object, as Roslyn's symbols are.
/// </summary>
public abstract class NameSymbol
{
    private protected NameSymbol(IReadOnlyList<SymbolDeclaration> declarations) => Declarations = declarations;

    /// <summary>
    /// The declarations that introduce it, as Roslyn's <c>DeclaringSyntaxReferences</c>: one for most, several for the
    /// <c>[target]</c> variants of one function; none for what the pipeline declares later, such as a constant of the
    /// target, and for the implicit receiver of an instance method.
    /// </summary>
    public IReadOnlyList<SymbolDeclaration> Declarations { get; }

    /// <summary>What it is, as Roslyn's <c>ISymbol.Kind</c>.</summary>
    public abstract NameSymbolKind Kind { get; }

    /// <summary>
    /// Whether the lowering of aggregates writes a name bound to the symbol otherwise than as written
    /// (<c>AggregateLowerer</c>): a field through its receiver and a type's static by its entry.
    /// </summary>
    internal static bool IsRespelled(NameSymbol symbol) => symbol is InstanceMemberSymbol or StaticValueSymbol;
}

/// <summary>What a <see cref="NameSymbol"/> is.</summary>
public enum NameSymbolKind
{
    /// <summary>A local, a loop variable or a type pattern's designation.</summary>
    Local,
    Parameter,
    TypeParameter,

    /// <summary>A struct, enum, union or interface, or a type alias's target.</summary>
    Type,

    /// <summary>A free function, an extern or a static method of a type.</summary>
    Function,

    /// <summary>An instance method of a struct or a method of an interface.</summary>
    Method,

    /// <summary>A field of a struct, or a static field of a type.</summary>
    Field,

    /// <summary>A constant or a const array, of the program, of a type or of the target.</summary>
    Constant,

    /// <summary>A top-level variable: a resource.</summary>
    Global,
    EnumMember,

    /// <summary>The implicit receiver of an instance method.</summary>
    Receiver,
    Namespace,
}

/// <summary>
/// Where a symbol is declared: the node that declares it and where its name is written, whose document is the file. A
/// type parameter's node is its generic declaration, and a designation's the type pattern (<c>Circle c</c>).
/// </summary>
public sealed record SymbolDeclaration(Syntax Node, SourceSpan Name)
{
    internal static SymbolDeclaration Of(Syntax node) => new(node, node.NameSpan);
}

/// <summary>A parameter, a local, a loop variable or a <c>const</c> type parameter.</summary>
internal sealed class LocalSymbol(IReadOnlyList<SymbolDeclaration> declarations) : NameSymbol(declarations)
{
    /// <summary>The 'const' type parameter it is, a value; null for any other local.</summary>
    public TypeParameterSyntax? Parameter { get; init; }

    public override NameSymbolKind Kind => Parameter is not null ? NameSymbolKind.TypeParameter
        : Declarations is [{ Node: ParameterSyntax }, ..] ? NameSymbolKind.Parameter
        : NameSymbolKind.Local;
}

/// <summary>
/// A type pattern's designation, a local of its case: of the case type its patterns name, or of none when the patterns
/// of one case that declare it name different types. Its patterns are bound in one scope, so the first one's type as
/// written is theirs.
/// </summary>
internal sealed class DesignationSymbol(IReadOnlyList<SymbolDeclaration> declarations, string? type, TypeSyntax? written) : NameSymbol(declarations)
{
    public string? Type { get; } = type;

    public TypeSyntax? Written { get; } = written;

    public override NameSymbolKind Kind => NameSymbolKind.Local;
}

/// <summary>
/// A function, global or constant the program declares at top level, or one the pipeline declares later, which the
/// lowering of types leaves as written.
/// </summary>
internal sealed class TopLevelSymbol(IReadOnlyList<SymbolDeclaration> declarations, NameSymbolKind kind) : NameSymbol(declarations)
{
    public override NameSymbolKind Kind { get; } = kind;

    /// <summary>For a constant the target declares, its entry, which gives its lowered name; null for any other.</summary>
    public DeclarationSymbol? Entry { get; init; }
}

/// <summary>
/// A type or type parameter found while resolving a name. The named symbol can be an
/// aggregate with static members. An ambiguous reference has no single named symbol.
/// </summary>
internal sealed class TypeSymbol : NameSymbol
{
    public TypeSymbol(IReadOnlyList<SymbolDeclaration> declarations)
        : base(declarations) => Named = this;

    public TypeSymbol(NameSymbol? named)
        : base(named?.Declarations ?? []) => Named = named;

    /// <summary>What a name found as this type names.</summary>
    public NameSymbol? Named { get; }

    /// <summary>The type parameter it is, whose constraints a value of it reaches members through; null for any other type.</summary>
    public TypeParameterSyntax? Parameter { get; init; }

    public override NameSymbolKind Kind => Parameter is null ? NameSymbolKind.Type : NameSymbolKind.TypeParameter;
}

/// <summary>
/// A source aggregate or the owner of constants the target declares, such as <c>Viewport</c>, which a qualified
/// name can start with: its constants, const arrays and static fields by their own names, and its static methods.
/// </summary>
internal sealed class AggregateSymbol(
    IReadOnlyList<SymbolDeclaration> declarations,
    IReadOnlyDictionary<string, NameSymbol> statics,
    IReadOnlyDictionary<string, MethodGroup> staticMethods) : NameSymbol(declarations)
{
    public IReadOnlyDictionary<string, NameSymbol> Statics { get; } = statics;

    public IReadOnlyDictionary<string, MethodGroup> StaticMethods { get; } = staticMethods;

    public override NameSymbolKind Kind => NameSymbolKind.Type;
}

/// <summary>
/// A constant, const array or static field of a type, or a constant the target declares for an owner: the constant,
/// const array or variable its entry names, <c>Type::name</c> in the lowered program.
/// </summary>
internal sealed class StaticValueSymbol(DeclarationSymbol entry, IReadOnlyList<SymbolDeclaration> declarations) : NameSymbol(declarations)
{
    public DeclarationSymbol Entry { get; } = entry;

    public override NameSymbolKind Kind => Entry.Kind == DeclarationKind.StaticField ? NameSymbolKind.Field : NameSymbolKind.Constant;
}

/// <summary>A lexical lookup group. Its overloads are read after the bind has resolved parameter types.</summary>
internal sealed class MethodGroup
{
    private readonly Lazy<IReadOnlyList<NameSymbol>> symbols;

    public MethodGroup(IEnumerable<FunctionSyntax> methods, IReadOnlyDictionary<object, NameSymbol> declared) =>
        symbols = new(() => methods.Select(method => declared[method]).Distinct().ToList());

    public MethodGroup(NameSymbol single) => symbols = new(() => [single]);

    public IReadOnlyList<NameSymbol> Symbols => symbols.Value;
}

/// <summary>A static method of a type: the function its entry names.</summary>
internal sealed class StaticMethodSymbol(DeclarationSymbol entry, IReadOnlyList<SymbolDeclaration> declarations) : NameSymbol(declarations)
{
    public DeclarationSymbol Entry { get; } = entry;

    public override NameSymbolKind Kind => NameSymbolKind.Function;
}

/// <summary>
/// A field of a struct, an instance method of a struct or a method of an interface. A type's methods reach its
/// fields and instance methods through their receiver; a value reaches each through its type (<see cref="NameBinding.MemberOf"/>).
/// </summary>
internal sealed class InstanceMemberSymbol(string name, IReadOnlyList<SymbolDeclaration> declarations) : NameSymbol(declarations)
{
    public string Name { get; } = name;

    public override NameSymbolKind Kind => Declarations is [{ Node: FunctionSyntax or InterfaceMethodSyntax }, ..] ? NameSymbolKind.Method : NameSymbolKind.Field;
}

/// <summary>A member of an enum, named through its enum: <c>Color.Red</c>, a value of that enum.</summary>
internal sealed class EnumMemberSymbol(SymbolDeclaration declaration, EnumSyntax enumeration) : NameSymbol([declaration])
{
    public EnumSyntax Enum { get; } = enumeration;

    public override NameSymbolKind Kind => NameSymbolKind.EnumMember;
}

/// <summary>
/// The implicit receiver of one instance method, of the type's type as its methods write it (<c>Box&lt;T&gt;</c> for a
/// generic one), or of one interface member's body, of the interface's type. Its author writes no name for it, as C#'s
/// <c>this</c> is none, so it hides none of theirs: the lowered program names it <c>Owner::this</c>, which no author can
/// write, and reads each member of it through that name.
/// </summary>
internal sealed class ReceiverSymbol(Syntax owner, string ownerName, string type) : NameSymbol([])
{
    /// <summary>The type, one of the declarations of its symbol, or the interface whose member the body is.</summary>
    public Syntax Owner { get; } = owner;

    public string OwnerName { get; } = ownerName;

    public string Type { get; } = type;

    /// <summary>The receiver's parameter in the lowered program.</summary>
    public string LoweredName => StaticMemberName.Of(OwnerName, "this");

    public override NameSymbolKind Kind => NameSymbolKind.Receiver;
}

/// <summary>
/// A namespace a path starts with, as <c>Level</c> in <c>Level.Wall()</c>, where no variable, member or type of that name
/// is in scope: its names as written, which the file's own namespace and those it opens complete.
/// </summary>
internal sealed class NamespaceSymbol(IReadOnlyList<string> path) : NameSymbol([])
{
    public IReadOnlyList<string> Path { get; } = path;

    /// <summary>Reached from <c>global::</c>: the path names the namespace as written from the root, never one inside another.</summary>
    public bool IsGlobal { get; init; }

    public override NameSymbolKind Kind => NameSymbolKind.Namespace;
}
