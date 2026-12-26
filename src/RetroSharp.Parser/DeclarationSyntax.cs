using RetroSharp.Core;

namespace RetroSharp.Parser;

public class DeclarationSyntax : StatementSyntax, IWrittenType
{
    public const string InferredTypeName = "<inferred>";

    public DeclarationSyntax(string type, string name, Maybe<ExpressionSyntax> initialization)
        : this(type, name, Maybe<ExpressionSyntax>.None, initialization)
    {
    }

    public DeclarationSyntax(string type, string name, Maybe<ExpressionSyntax> arrayLength, Maybe<ExpressionSyntax> initialization)
        : this(type, name, arrayLength, initialization, false)
    {
    }

    public DeclarationSyntax(string type, string name, Maybe<ExpressionSyntax> arrayLength, Maybe<ExpressionSyntax> initialization, bool isImmutable)
        : this(type, name, arrayLength, initialization, isImmutable, false)
    {
    }

    public DeclarationSyntax(string type, string name, Maybe<ExpressionSyntax> arrayLength, Maybe<ExpressionSyntax> initialization, bool isImmutable, bool isTransient)
    {
        Type = type;
        Name = name;
        ArrayLength = arrayLength;
        Initialization = initialization;
        IsImmutable = isImmutable;
        IsTransient = isTransient;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public string Name { get; private set; }

    internal void Rename(string name) => Name = name;
    public Maybe<ExpressionSyntax> ArrayLength { get; private set; }
    public Maybe<ExpressionSyntax> Initialization { get; private set; }
    public bool IsImmutable { get; }

    /// <summary>A <c>const</c> array: an immutable array, whose elements the language frontend places in ROM.</summary>
    public bool IsConstArray => IsImmutable && ArrayLength.HasValue;

    public bool IsTransient { get; }

    /// <summary>A ref local, <c>ref T name = ref target;</c>: <c>name</c> is another name for the target, the element or field it names in place.</summary>
    public bool IsRefLocal => Initialization is { HasValue: true, Value: RefArgumentSyntax };

    /// <summary>
    /// Written as a ref local, <c>ref T name = …;</c>, whether or not its value starts with <c>ref</c>: one whose value
    /// does not is no alias, which the bind reports. The stages after the bind do not keep it.
    /// </summary>
    public bool IsRefDeclaration { get; internal set; }

    /// <summary>Why the compiler declared this local, for the build report; null for a local the author declared.</summary>
    public CompilerStorageOrigin? CompilerStorage { get => compilerStorage; init => compilerStorage = value; }

    private CompilerStorageOrigin? compilerStorage;

    /// <summary>
    /// The function whose body a call expanded in place declared this local, which the copy declares under a name the
    /// compiler coins; null for any other local. A copy expanded into another copy is the outer function's.
    /// </summary>
    public FunctionSyntax? ExpandedFrom { get => expandedFrom; init => expandedFrom = value; }

    private FunctionSyntax? expandedFrom;

    /// <summary>
    /// The local a pass rebuilds with the parts it changes, as Roslyn's <c>Update</c> rebuilds a node: an omitted part is
    /// this one's, and every other datum is kept (spans, <see cref="CompilerStorage"/>, <see cref="ExpandedFrom"/> and
    /// any added later), except what the parser read (<see cref="WrittenType"/>, <see cref="IsRefDeclaration"/>), which a
    /// rebuilt node does not keep (<see cref="SyntaxRewriter"/>). It links to this one (<see cref="Syntax.RebuiltFrom"/>).
    /// </summary>
    public DeclarationSyntax With(
        string? type = null,
        string? name = null,
        Maybe<ExpressionSyntax>? arrayLength = null,
        Maybe<ExpressionSyntax>? initialization = null,
        CompilerStorageOrigin? compilerStorage = null,
        FunctionSyntax? expandedFrom = null)
    {
        var copy = (DeclarationSyntax)Copy();
        copy.Type = type ?? Type;
        copy.Name = name ?? Name;
        copy.ArrayLength = arrayLength ?? ArrayLength;
        copy.Initialization = initialization ?? Initialization;
        copy.compilerStorage = compilerStorage ?? CompilerStorage;
        copy.expandedFrom = expandedFrom ?? ExpandedFrom;
        copy.WrittenType = null;
        copy.IsRefDeclaration = false;
        return copy;
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitDeclaration(this);
    }
}

/// <summary>
/// What a local the compiler declares holds and why: the construct as the author wrote it, the reason it needs
/// storage of its own, where that construct is written (<paramref name="Span"/>, unknown for a construct no source
/// produced) and, for a local a helper's expansion declares for its caller's argument, that helper, so the local is
/// attributed to the function where the construct is written. A reason names the function called as its author
/// spells it. A local that holds a variable of the author's under a name of the compiler's, as a static field does,
/// has that variable (<paramref name="Variable"/>), which a message names it as. A local that holds an element's index,
/// evaluated once, has the element a pass wrote with that local as its index (<paramref name="Element"/>), as Roslyn's
/// synthesized local keeps the syntax it was made for: that element links to the one the author wrote
/// (<see cref="Syntax.RebuiltFrom"/>), so the rule of a constant index judges the local's folded value at the index as
/// written (#3155).
/// </summary>
public sealed record CompilerStorageOrigin(string Construct, string Reason, SourceSpan Span, string? ExpandedHelper = null, AuthoredVariable? Variable = null, Syntax? Element = null)
{
    /// <summary>Held for the whole program, as a static field is, rather than for the moment its construct runs.</summary>
    public bool WholeProgram { get; init; }

    /// <summary>
    /// Fixes, for a call or a ref local's block, the index of the element it takes by reference (<see cref="Element"/>),
    /// as Roslyn's synthesized local has its kind: what follows reads the local only as that element's index and never
    /// writes it, so a nested call passed the element keeps the index, and a target may read the index in place or hold
    /// the element's offset. Other locals that hold an index, evaluated once for one operation, do not (#3158).
    /// </summary>
    public bool SelectsElement { get; init; }

    /// <summary>
    /// Holds what its statement evaluates once ahead of it, as an argument or a call's value is stored for the statement
    /// that passes it, which is the one that reads it until an expansion copies that read: where the local is still read
    /// once, a pass that would hold the value in a local of its own passes this one as it is.
    /// </summary>
    public bool EvaluatedAhead { get; init; }

    /// <summary>The call evaluated into this temporary, for checks on the origin of its value.</summary>
    public FunctionCall? StoredCall { get; init; }

    /// <summary>
    /// Holds a value read once before what its statement does can change what it reads, as the struct and union lowerings
    /// hold an initializer's field value or the index of the element their statement selects: nothing writes the local
    /// after its initializer, so where that value folds to a constant the fold reads the local as that constant, and the
    /// local takes no storage (#3031).
    /// </summary>
    public bool ReadBeforeStores { get; init; }

    /// <summary>
    /// Holds an argument an expansion binds once (<see cref="BoundArgumentsExpressionSyntax"/>): every read of the local
    /// follows the binding that assigns it, so its declaration reserves the storage and writes nothing (#3938).
    /// </summary>
    public bool AssignedBeforeRead { get; init; }
}

/// <summary>A variable of the author's as a message names it: what it is, as <c>static field</c>, and the name its author reads it by.</summary>
public sealed record AuthoredVariable(string Kind, string Name);
