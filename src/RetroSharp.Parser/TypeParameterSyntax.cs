using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// A declared generic parameter. A constant parameter (<c>const N</c>) stands for a byte-sized
/// compile-time constant instead of a type and takes no static-interface constraint. A <c>where</c> clause that names no
/// parameter the declaration lists, or that a declaration with no list writes, is a parameter that is not declared.
/// </summary>
public sealed record TypeParameterSyntax(
    string Name,
    IReadOnlyList<string> Constraints,
    bool IsInherited = false,
    bool IsDeclared = true,
    bool IsConst = false)
{
    /// <summary>Where the first <c>where</c> clause of the parameter is written; none for a parameter without one.</summary>
    public SourceSpan Clause { get; init; }

    /// <summary>Where the parameter's name is written in its list; none for a parameter its list does not declare.</summary>
    public SourceSpan NameSpan { get; init; }

    /// <summary>The constraints as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenConstraints { get; init; } = [];
}
