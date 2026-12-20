namespace RetroSharp.Parser;

/// <summary>
/// A type as the parser read it, where each of its names is written, as Roslyn's <c>NameSyntax</c>: a name, the path
/// before it (<c>V.K</c> is <c>K</c> qualified by <c>V</c>) and its type arguments (<c>ActorSlots&lt;Enemy, 4&gt;</c>).
/// The passes read a type as its text; the bind reads this node, which only the parser builds
/// (<see cref="IWrittenType"/>).
/// </summary>
public sealed class TypeSyntax : Syntax
{
    public TypeSyntax(string name, TypeSyntax? qualifier, IReadOnlyList<TypeArgumentSyntax> arguments)
    {
        Name = name;
        Qualifier = qualifier;
        Arguments = arguments;
    }

    /// <summary>The last name of the type: <c>Vec</c>, <c>ActorSlots</c>, <c>u8</c>, <c>ptr</c>.</summary>
    public string Name { get; private set; }

    /// <summary>The path before the name, or null for a type of one name.</summary>
    public TypeSyntax? Qualifier { get; private set; }

    public IReadOnlyList<TypeArgumentSyntax> Arguments { get; }

    /// <summary>
    /// The first name of the path is written after <c>global::</c>, so it is looked up in the global namespace only; the
    /// type's <see cref="Text"/> does not spell it.
    /// </summary>
    public bool IsGlobal { get; init; }

    /// <summary>
    /// The type's text as the passes read it, spelled from its parts as the source writes them without spaces:
    /// <c>Level.Board</c>, <c>ActorSlots&lt;Enemy,4&gt;</c>, <c>ptr&lt;u8&gt;</c>. It is read each time, so a part renamed
    /// in place (<see cref="WrittenNames"/>) is spelled in every type that holds it.
    /// </summary>
    public string Text =>
        (Qualifier is null ? "" : Qualifier.Text + ".")
        + Name
        + (Arguments.Count == 0 ? "" : "<" + string.Join(",", Arguments.Select(argument => argument.Type?.Text ?? argument.Literal)) + ">");

    /// <summary>The type under its internal name, the path through namespaces before it dropped when it led to it.</summary>
    internal void Rename(string name, bool dropQualifier)
    {
        Name = name;
        if (dropQualifier)
        {
            Qualifier = null;
        }
    }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitType(this);
}

/// <summary>A type argument: a type, or a literal such as the capacity in <c>Pool&lt;Enemy, 4&gt;</c>, held as its text.</summary>
public sealed record TypeArgumentSyntax(TypeSyntax? Type, string? Literal);

/// <summary>A node that names one type: its text, which the passes read, and the type as the parser read it.</summary>
public interface IWrittenType
{
    /// <summary>
    /// The type as the parser read it, whose <see cref="TypeSyntax.Text"/> is the node's type text; null on a node a
    /// pass builds, since only the parser sets it, so only the tree as written has it.
    /// </summary>
    TypeSyntax? WrittenType { get; }
}

/// <summary>
/// A declaration a call names, which declares the type of the call's value, as Roslyn's <c>IMethodSymbol.ReturnType</c>:
/// a function, or an interface's member with a body or without (#3167).
/// </summary>
public interface IMethodSignature : IWrittenType
{
    /// <summary>The return type's text.</summary>
    string Type { get; }
}
