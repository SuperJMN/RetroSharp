using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>A <c>using</c> directive of a file: the namespace it opens, each name as written, and where it is written.</summary>
public sealed record UsingSyntax(IReadOnlyList<string> Path, SourceSpan Span);

/// <summary>
/// The namespace a file of the program is in, each name of its path, which the project's layout gives it
/// (<see cref="SourceTree.Namespace"/>; empty for a file without one), and the <c>using</c> directives it writes.
/// </summary>
public sealed record NamespaceSyntax(SourceFile Document, IReadOnlyList<string> Path, IReadOnlyList<UsingSyntax> Usings)
{
    /// <summary>The namespace as written, such as <c>Game.Level</c>; empty for a file without one.</summary>
    public string Name => string.Join(".", Path);

    /// <summary>
    /// The documents, other than <see cref="Document"/>, the file's nodes are placed in: those of the files a text that
    /// other stages composed or rewrote comes from (<see cref="SourceTree.Locate"/>).
    /// </summary>
    public IReadOnlyCollection<SourceFile> Placed { get; init; } = [];

    /// <summary>Every document the file's nodes are in: its own and those it places nodes in.</summary>
    public IEnumerable<SourceFile> Documents => Placed.Prepend(Document);
}

public static class DeclarationNames
{
    /// <summary>
    /// A top-level declaration under another name, with everything else the parser read: its spans, its name's span and
    /// the data only the parser sets (written types and lists, attributes). It is a member-wise copy, so a datum the
    /// parser adds to a declaration later is kept too, unlike a node <see cref="SyntaxRewriter"/> rebuilds.
    /// </summary>
    public static T WithName<T>(this T declaration, string name) where T : Syntax
    {
        var copy = (T)declaration.Copy();
        switch (copy)
        {
            case FunctionSyntax function: function.Rename(name); break;
            case AggregateSyntax source: source.Rename(name); break;
            case StructSyntax structure: structure.Rename(name); break;
            case EnumSyntax enumeration: enumeration.Rename(name); break;
            case InterfaceSyntax contract: contract.Rename(name); break;
            case UnionSyntax union: union.Rename(name); break;
            case TypeAliasSyntax alias: alias.Rename(name); break;
            case ConstDeclarationSyntax constant: constant.Rename(name); break;
            case DeclarationSyntax variable: variable.Rename(name); break;
            default: throw new ArgumentException($"A {declaration.GetType().Name} declares no name to change.", nameof(declaration));
        }

        return copy;
    }
}
