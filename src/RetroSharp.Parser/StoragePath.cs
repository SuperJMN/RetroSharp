namespace RetroSharp.Parser;

/// <summary>
/// The names along the storage an expression names, with any element of an indexed array written as one segment:
/// <c>a.b[i].c</c> is <c>a</c>, <c>b</c>, <c>[]</c>, <c>c</c>.
/// </summary>
public static class StoragePath
{
    /// <summary>Any element of an array, in a path.</summary>
    public const string AnyElement = "[]";

    /// <summary>The path of a storage read; null when the expression does more than name storage.</summary>
    public static List<string>? Of(ExpressionSyntax storage) => storage switch
    {
        IdentifierSyntax identifier => [identifier.Identifier],
        IndexExpressionSyntax index when Of(index.Base) is { } array => [.. array, AnyElement],
        MemberAccessSyntax member when Of(member.Target) is { } owner => [.. owner, member.Member],
        _ => null,
    };

    /// <summary>
    /// The path of the storage an assigned place or a call argument names, through <c>ref</c> and a named argument;
    /// null when it does more than name storage. <see cref="Root"/> reads the same node kinds: one added here is added there.
    /// </summary>
    public static IReadOnlyList<string>? OfTarget(ISyntax target) => target switch
    {
        IdentifierLValue identifier => [identifier.Identifier],
        IndexLValue indexed => Of(indexed.Read()),
        MemberAccessLValue member => Of(member.MemberAccess),
        RefArgumentSyntax reference => OfTarget(reference.Target),
        NamedArgumentSyntax named => OfTarget(named.Expression),
        ExpressionSyntax expression => Of(expression),
        _ => null,
    };

    /// <summary>
    /// The first name of the path <see cref="OfTarget"/> gives, without building the path; null when it gives none.
    /// </summary>
    public static string? Root(ISyntax target) => target switch
    {
        IdentifierSyntax identifier => identifier.Identifier,
        IdentifierLValue identifier => identifier.Identifier,
        IndexExpressionSyntax index => Root(index.Base),
        MemberAccessSyntax member => Root(member.Target),
        IndexLValue indexed => Root(indexed.Base),
        MemberAccessLValue member => Root(member.MemberAccess),
        RefArgumentSyntax reference => Root(reference.Target),
        NamedArgumentSyntax named => Root(named.Expression),
        _ => null,
    };

    /// <summary>
    /// The fixed union a lowered access reads through, <c>mode</c> for <c>mode.__rs_union_case_0_slot</c>: the target of the
    /// access nearest the root that reads a member of a union's layout (<see cref="MemberAccessSyntax.Union"/>); null for
    /// any other. Its cases share their bytes, so what reads or writes one of them does so of the whole union.
    /// </summary>
    public static ExpressionSyntax? UnionOf(ISyntax target) => target switch
    {
        MemberAccessSyntax member => UnionOf(member.Target) ?? (member.Union is null ? null : member.Target),
        IndexExpressionSyntax index => UnionOf(index.Base),
        IndexLValue indexed => UnionOf(indexed.Base),
        MemberAccessLValue member => UnionOf(member.MemberAccess),
        RefArgumentSyntax reference => UnionOf(reference.Target),
        NamedArgumentSyntax named => UnionOf(named.Expression),
        _ => null,
    };

    /// <summary>
    /// Whether a path is the owner's or lies inside it, as a field of an object or an element of an array: the
    /// owner's names begin it, any element meeting any other.
    /// </summary>
    public static bool Under(IReadOnlyList<string> path, IReadOnlyList<string> owner) =>
        path.Count >= owner.Count && owner.Zip(path).All(pair => pair.First == pair.Second);
}
