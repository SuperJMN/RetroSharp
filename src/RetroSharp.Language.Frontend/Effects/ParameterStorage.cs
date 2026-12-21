namespace RetroSharp.Language.Frontend;

/// <summary>
/// Whether a parameter of a function that names its caller's storage (<see cref="FunctionEffects.Reaches"/>) may name
/// the same storage as another such parameter or as a variable the function, or one it calls, names on its own: the one
/// rule for what a pass over the function's body, which does not know the arguments, may reorder. Two names may meet
/// when the type of one is, holds or is held by what the other names, by its fields' types; a local of the function is
/// its own.
/// </summary>
internal sealed class ParameterStorage
{
    private readonly IReadOnlyDictionary<string, string> reaching;
    private readonly Func<string, bool> isOwn;
    private readonly IReadOnlyDictionary<string, StructSyntax> structs;
    private readonly IReadOnlyDictionary<string, string> globals;
    private readonly FunctionEffects effects;

    private ParameterStorage(
        IReadOnlyDictionary<string, string> reaching,
        Func<string, bool> isOwn,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlyDictionary<string, string> globals,
        FunctionEffects effects)
    {
        this.reaching = reaching;
        this.isOwn = isOwn;
        this.structs = structs;
        this.globals = globals;
        this.effects = effects;
    }

    /// <summary>The rule for the body of <paramref name="function"/>, or null when no parameter of it names its caller's storage.</summary>
    /// <param name="isLocal">Whether a name is a local of the body that is not another name for some storage.</param>
    public static ParameterStorage? Of(
        FunctionSyntax function,
        Func<string, bool> isLocal,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlyDictionary<string, string> globals,
        FunctionEffects effects)
    {
        var reaching = function.Parameters.Where(effects.Reaches).ToDictionary(parameter => parameter.Name, parameter => parameter.Type, StringComparer.Ordinal);
        if (reaching.Count == 0)
        {
            return null;
        }

        var copies = function.Parameters.Select(parameter => parameter.Name).Where(name => !reaching.ContainsKey(name)).ToHashSet(StringComparer.Ordinal);
        return new ParameterStorage(reaching, name => copies.Contains(name) || isLocal(name), structs, globals, effects);
    }

    /// <summary>
    /// Whether one of the variables <paramref name="first"/> may be, through a parameter, one of <paramref name="second"/>,
    /// each with the storage paths the code names of them.
    /// </summary>
    public bool MayMeet(
        IReadOnlySet<string> first, IReadOnlyList<IReadOnlyList<string>> firstPaths,
        IReadOnlySet<string> second, IReadOnlyList<IReadOnlyList<string>> secondPaths) =>
        first.Any(one => second.Any(other =>
            reaching.ContainsKey(one) ? MayName(one, firstPaths, other, secondPaths)
            : reaching.ContainsKey(other) && MayName(other, secondPaths, one, firstPaths)));

    private bool MayName(string parameter, IReadOnlyList<IReadOnlyList<string>> paths, string other, IReadOnlyList<IReadOnlyList<string>> otherPaths)
    {
        if (parameter == other || isOwn(other))
        {
            return false;
        }

        var type = reaching[parameter];
        if (reaching.TryGetValue(other, out var otherType))
        {
            return PathsReach(type, paths, parameter, otherType) || PathsReach(otherType, otherPaths, other, type);
        }

        return !globals.TryGetValue(other, out var globalType) || PathsReach(globalType, otherPaths, other, type);
    }

    // A root the access names with no path of its own, as the target of an alias, is read or written whole.
    private bool PathsReach(string rootType, IReadOnlyList<IReadOnlyList<string>> paths, string root, string targetType)
    {
        var matching = paths.Where(path => path[0] == root).ToList();
        return matching.Count == 0
            ? ContainsType(rootType, targetType)
            : matching.Any(path => PathReachesType(rootType, path, targetType));
    }

    private bool PathReachesType(string rootType, IReadOnlyList<string> path, string targetType)
    {
        var current = rootType;
        if (current == targetType)
        {
            return true;
        }

        for (var i = 1; i < path.Count; i++)
        {
            if (!structs.TryGetValue(current, out var aggregate))
            {
                return !effects.IsScalar(current);
            }

            if (aggregate.Fields.FirstOrDefault(field => field.Name == path[i]) is not { } field)
            {
                return true;
            }

            current = field.Type;
            if (current == targetType)
            {
                return true;
            }
        }

        return ContainsType(current, targetType);
    }

    private bool ContainsType(string container, string inner, int depth = 8) =>
        container == inner
        || (structs.TryGetValue(container, out var aggregate)
            ? depth > 0 && aggregate.Fields.Any(field => ContainsType(field.Type, inner, depth - 1))
            : !effects.IsScalar(container));
}
