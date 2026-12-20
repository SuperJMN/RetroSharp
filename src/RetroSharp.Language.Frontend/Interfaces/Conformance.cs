namespace RetroSharp.Language.Frontend;

/// <summary>
/// What a type takes from the interfaces it conforms to (#3023): the one walk of those interfaces with those they
/// compose, the one decision of the member bodies a struct or a class takes, and the one rule of the constraints a type
/// argument meets. The binder (a class's scope and a body's), the lookup and the choice of a call's function
/// (<see cref="BoundTypes"/>), the expansion (<see cref="InterfaceBodies"/>), specialization and the static interfaces'
/// checks read them, each reaching an interface from a reference as its stage holds references: the bind's through the
/// symbol it gave the reference, the lowered program's through the interface of the name the reference holds, which the
/// bind wrote.
/// </summary>
internal static class Conformance
{
    /// <summary>
    /// The interfaces the roots are, with those they compose, transitively, each once, in the order a depth-first walk
    /// of the written lists meets them. <paramref name="composes"/> gives the interfaces an interface's composition list
    /// names.
    /// </summary>
    public static IReadOnlyList<InterfaceSyntax> Interfaces(
        IEnumerable<InterfaceSyntax> roots,
        Func<InterfaceSyntax, IEnumerable<InterfaceSyntax>> composes) =>
        Interfaces(roots, composes, ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The constraints a type argument does not meet: those that none of the interfaces it conforms to is, with those
    /// they compose, transitively, as C# requires of a type argument (a type parameter conforming through its own
    /// constraints); null when it is no concrete closed struct, class or union, which has no
    /// <paramref name="conformances"/>, so it meets none. Each stage names an interface its own way, by
    /// <paramref name="comparer"/>.
    /// </summary>
    public static IReadOnlyList<T>? Unmet<T>(
        IEnumerable<T>? conformances,
        IEnumerable<T> constraints,
        Func<T, IEnumerable<T>> composes,
        IEqualityComparer<T> comparer)
        where T : notnull
    {
        if (conformances is null)
        {
            return null;
        }

        var met = Interfaces(conformances, composes, comparer).ToHashSet(comparer);
        return constraints.Where(constraint => !met.Contains(constraint)).ToList();
    }

    private static IReadOnlyList<T> Interfaces<T>(IEnumerable<T> roots, Func<T, IEnumerable<T>> composes, IEqualityComparer<T> comparer)
        where T : notnull
    {
        var found = new List<T>();
        var seen = new HashSet<T>(comparer);
        var pending = new Stack<T>(roots.Reverse());
        while (pending.TryPop(out var contract))
        {
            if (!seen.Add(contract))
            {
                continue;
            }

            found.Add(contract);
            foreach (var composed in composes(contract).Reverse())
            {
                pending.Push(composed);
            }
        }

        return found;
    }

    /// <summary>
    /// The receiver functions each type writes outside its declaration, every [target] variant included: those whose
    /// <c>this</c> parameter's type, as <paramref name="typeOf"/> identifies a written type through aliases, is the type,
    /// each by the name its author wrote (<see cref="ReceiverMethodIdentity.Of"/>); one <paramref name="typeOf"/> gives no
    /// identity is left out. A generic type writes those of any of its instantiations, as the expansion
    /// (<see cref="InterfaceBodies"/>) counts them by the template. The binder (a class's members, while it binds) and the
    /// lookup (<see cref="BoundTypes"/>) read it.
    /// </summary>
    public static ILookup<TypeIdentity, (string Name, FunctionSyntax Function)> ReceiverFunctions(
        IEnumerable<FunctionSyntax> functions,
        Func<TypeSyntax, TypeIdentity?> typeOf,
        IReadOnlyDictionary<string, string> writtenNames) =>
        functions.Select(function => (Function: function, Type: function.Parameters.FirstOrDefault() is { IsReceiver: true, WrittenType: { } self } ? typeOf(self) : null))
            .Where(written => written.Type is not null)
            .ToLookup(
                written => written.Type!.Value,
                written => (ReceiverMethodIdentity.Of(written.Function, writtenNames)!.Value.SourceName, written.Function));

    /// <summary>
    /// The members the interfaces declare (<see cref="Interfaces"/>), one per name: members of one name that several of them
    /// declare are one member, as conformance merges them (<see cref="InterfaceMember"/>), their declarations in the
    /// interfaces' order.
    /// </summary>
    public static IReadOnlyList<InterfaceMember> Members(IEnumerable<InterfaceSyntax> interfaces) =>
        interfaces.SelectMany(contract => contract.Methods)
            .GroupBy(member => member.Name, StringComparer.Ordinal)
            .Select(name => new InterfaceMember(name.Key, name.ToList()))
            .ToList();

    /// <summary>
    /// The bodies a type takes from the interfaces it conforms to (<see cref="Interfaces"/>): for each member they give
    /// a body for that the type does not write, the member of the declarations that give it one, in the interfaces'
    /// order. A type that writes the member runs its own; bodies from two interfaces or more are a choice the type makes
    /// by writing it.
    /// </summary>
    public static IReadOnlyList<TakenBody> Bodies(IEnumerable<InterfaceSyntax> interfaces, Func<string, bool> writes) =>
        interfaces.SelectMany(contract => contract.Methods.Where(member => member.Body is not null).Select(member => (Contract: contract, Member: member)))
            .Where(body => !writes(body.Member.Name))
            .GroupBy(body => body.Member.Name, StringComparer.Ordinal)
            .Select(name => new TakenBody(
                new InterfaceMember(name.Key, name.Select(body => body.Member).ToList()),
                name.Select(body => body.Contract).Distinct().ToList()))
            .ToList();
}

/// <summary>
/// Interface members of one name that the interfaces a type conforms to, or that an interface composes, declare: one
/// member, whichever of them declares it. Its declaration is the one place that says which of them stands for it: the
/// first that writes a body, which a type that takes the member runs, else the first. Lookup through any value that
/// reaches the member, and a call of it, name that declaration (#3209).
/// </summary>
internal sealed record InterfaceMember(string Name, IReadOnlyList<InterfaceMethodSyntax> Declarations)
{
    public InterfaceMethodSyntax Declaration { get; } = Declarations.FirstOrDefault(member => member.Body is not null) ?? Declarations[0];
}

/// <summary>
/// A member a type does not write, of the interface members whose bodies it takes for it, and their interfaces: one body
/// is the type's, and bodies from two interfaces or more are a choice the type has to make by writing the member.
/// </summary>
internal sealed record TakenBody(InterfaceMember Member, IReadOnlyList<InterfaceSyntax> Contracts)
{
    public string Name => Member.Name;

    public bool IsChoice => Contracts.Count > 1;
}
