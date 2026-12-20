using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// A value written as names, such as <c>pool.slots</c>: a name, or a member access of such a value. What a qualified
/// call is called on, and what an element and <c>countof</c> name the array by.
/// </summary>
public static class NamePath
{
    /// <summary>The value of the names: the first name, then one member access per next name, each node at its own name.</summary>
    public static ExpressionSyntax Of(IReadOnlyList<IdentifierSyntax> names) =>
        names.Skip(1).Aggregate(
            (ExpressionSyntax)new IdentifierSyntax(names[0].Identifier) { IsGlobal = names[0].IsGlobal }.From(names[0]),
            (target, name) => new MemberAccessSyntax(target, name.Identifier).From(name).MarkName<MemberAccessSyntax>(name.Span));

    /// <summary>
    /// The names of a value that is a name or a field path, such as <c>a.b</c>, each located at the node it comes from;
    /// null for any other value.
    /// </summary>
    public static IReadOnlyList<IdentifierSyntax>? NamesOf(ExpressionSyntax value) => value switch
    {
        IdentifierSyntax name => [name],
        MemberAccessSyntax member when NamesOf(member.Target) is { } owner => [.. owner, new IdentifierSyntax(member.Member).From(member)],
        _ => null,
    };

    /// <summary>Whether the value is a name or a field path.</summary>
    public static bool Is(ExpressionSyntax value) => value switch
    {
        IdentifierSyntax => true,
        MemberAccessSyntax member => Is(member.Target),
        _ => false,
    };

    /// <summary>The value itself, which must be a name path: what <paramref name="node"/> names its array or receiver by.</summary>
    internal static ExpressionSyntax Required(ExpressionSyntax value, string node) =>
        Is(value) ? value : throw new InternalCompilerError($"{node} was built with a value that is not a name or a field path.");

    /// <summary>The names of a name path joined by dots: what messages quote, never how the value is found.</summary>
    public static string Text(ExpressionSyntax value) => value switch
    {
        IdentifierSyntax name => name.Identifier,
        MemberAccessSyntax member => $"{Text(member.Target)}.{member.Member}",
        _ => throw new InternalCompilerError("Only a name path has a text."),
    };
}
