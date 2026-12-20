namespace RetroSharp.Language.Frontend;

/// <summary>
/// How a symbol of the bind that is an alias is followed: as the first alias of its name says, alias after alias, to the
/// last alias of the chain, the one whose written type names no alias, wherever each alias is declared. An alias whose
/// written type leads back to it, through its head or a type argument, names no type (<see cref="Cycle"/>), as in
/// <c>type A = B; type B = A;</c>: the binder reports it, and a chain that reaches it ends nowhere. The binder, while it
/// binds, the bind's types (<see cref="BoundTypes"/>) and the passes that resolve aliases by name after it
/// (<see cref="TypeAliasResolver"/>) all read it, each through the symbols it holds for the nodes it has bound.
/// </summary>
internal static class AliasTarget
{
    /// <summary>The type a symbol names: itself, or the type the last alias of its chain is written as names.</summary>
    public static NameSymbol? Of(NameSymbol symbol, Func<Syntax, NameSymbol?> symbolOf) =>
        AliasOf(symbol) is null ? symbol : WrittenAs(symbol, symbolOf) is { } written ? symbolOf(written) : null;

    /// <summary>
    /// The type the last alias of the chain a symbol starts is written as; none for a symbol that is no alias, a chain
    /// that reaches an alias of a cycle or an alias written as no type.
    /// </summary>
    public static TypeSyntax? WrittenAs(NameSymbol symbol, Func<Syntax, NameSymbol?> symbolOf) =>
        AliasOf(symbol) is { } alias ? LastOf(alias, symbolOf)?.WrittenType : null;

    /// <summary>
    /// The last alias of the chain an alias starts, the one whose written type names no alias: the alias itself, or the
    /// last of those its written type names, alias after alias; none for a chain that reaches an alias of a cycle or an
    /// alias written as no type.
    /// </summary>
    public static TypeAliasSyntax? LastOf(TypeAliasSyntax alias, Func<Syntax, NameSymbol?> symbolOf)
    {
        var current = alias;
        while (current.WrittenType is { } written && Cycle(current, symbolOf) is null)
        {
            if (symbolOf(written) is not { } target || AliasOf(target) is not { } next)
            {
                return current;
            }

            current = next;
        }

        return null;
    }

    /// <summary>
    /// The aliases an alias's written type leads back to it through, itself first, each naming the next by its head or a
    /// type argument, alias after alias; none when it leads to no type that leads back to it.
    /// </summary>
    public static IReadOnlyList<TypeAliasSyntax>? Cycle(TypeAliasSyntax alias, Func<Syntax, NameSymbol?> symbolOf)
    {
        var path = new List<TypeAliasSyntax>();
        var followed = new HashSet<TypeAliasSyntax>(ReferenceEqualityComparer.Instance) { alias };
        return LeadsBack(alias) ? path : null;

        bool LeadsBack(TypeAliasSyntax current)
        {
            path.Add(current);
            foreach (var named in Named(current.WrittenType))
            {
                if (symbolOf(named) is { } symbol && AliasOf(symbol) is { } next
                    && (ReferenceEquals(next, alias) || (followed.Add(next) && LeadsBack(next))))
                {
                    return true;
                }
            }

            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    // A type as written and each type its arguments write, at any depth.
    private static IEnumerable<TypeSyntax> Named(TypeSyntax? type) =>
        type is null ? [] : [type, .. type.Arguments.SelectMany(argument => Named(argument.Type))];

    private static TypeAliasSyntax? AliasOf(NameSymbol symbol) =>
        symbol.Declarations.Select(declaration => declaration.Node).OfType<TypeAliasSyntax>().FirstOrDefault();
}
