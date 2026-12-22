namespace RetroSharp.Language.Frontend;

/// <summary>
/// The one rule for what a pass over a function's body, which does not know the arguments, may reorder: what two
/// expressions read and write by name, and whether a parameter that names its caller's storage
/// (<see cref="FunctionEffects.Reaches"/>) may name the same storage as another such parameter or as a variable the
/// function, or one it calls, names on its own. Two names may meet when one's type is or holds the other's, and then only
/// where the fields they name share bytes; a local of the function is its own.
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

    /// <summary>The rule for the body of <paramref name="function"/>, or for code of no function, which has no parameter.</summary>
    /// <param name="isLocal">Whether a name is a local of the body that is not another name for some storage.</param>
    public static ParameterStorage Of(
        FunctionSyntax? function,
        Func<string, bool> isLocal,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlyDictionary<string, string> globals,
        FunctionEffects effects)
    {
        var parameters = function?.Parameters ?? [];
        var reaching = parameters.Where(effects.Reaches).ToDictionary(parameter => parameter.Name, parameter => parameter.Type, StringComparer.Ordinal);
        var copies = parameters.Select(parameter => parameter.Name).Where(name => !reaching.ContainsKey(name)).ToHashSet(StringComparer.Ordinal);
        return new ParameterStorage(reaching, name => copies.Contains(name) || isLocal(name), structs, globals, effects);
    }

    /// <summary>Whether no parameter of the function names its caller's storage, so its names alone tell what meets.</summary>
    public bool IsEmpty => reaching.Count == 0;

    /// <summary>
    /// Whether evaluating the two in either order may give a different result: one writes what the other reads or
    /// writes, the target's state included, by its name or through a parameter that may name it.
    /// </summary>
    /// <param name="accessOf">What a node reads and writes, by its pass, which adds what its own aliases name.</param>
    /// <param name="pathsOf">The same with its storage paths (<see cref="FunctionEffects.PathsOf(ISyntax)"/>).</param>
    public bool Meets(ISyntax first, ISyntax second, Func<ISyntax, Access> accessOf, Func<ISyntax, Access> pathsOf)
    {
        var (one, other) = (accessOf(first), accessOf(second));
        if (one.Meets(other))
        {
            return true;
        }

        if (IsEmpty || (one.Writes.Count == 0 && other.Writes.Count == 0))
        {
            return false;
        }

        (one, other) = (pathsOf(first), pathsOf(second));
        return MayWrite(one, other) || MayWrite(other, one);
    }

    /// <summary>
    /// Whether <paramref name="writer"/> may write, through a parameter, storage <paramref name="other"/> reads or writes,
    /// both walked with their storage paths.
    /// </summary>
    public bool MayWrite(Access writer, Access other)
    {
        var written = writer.WritePaths.ToList();
        return written.Count != 0 && other.ReadPaths.Concat(other.WritePaths).Any(path => written.Any(write => MayMeet(write, path)));
    }

    private bool MayMeet(IReadOnlyList<string> one, IReadOnlyList<string> other) =>
        reaching.ContainsKey(one[0]) ? MayName(one, other) : reaching.ContainsKey(other[0]) && MayName(other, one);

    // Whether the storage at a path of a parameter may be, or share bytes with, that at another name's path.
    private bool MayName(IReadOnlyList<string> path, IReadOnlyList<string> other)
    {
        if (path[0] == other[0] || isOwn(other[0]))
        {
            return false;
        }

        var (type, fields, otherFields) = (reaching[path[0]], FieldsOf(path), FieldsOf(other));
        if (reaching.TryGetValue(other[0], out var otherType))
        {
            return MayHold(type, fields, otherType, otherFields) || MayHold(otherType, otherFields, type, fields);
        }

        return !globals.TryGetValue(other[0], out var globalType) || MayHold(globalType, otherFields, type, fields);
    }

    // The fields a path names after its root. Any element of an array may be any other, so an index tells nothing apart.
    private static string[] FieldsOf(IReadOnlyList<string> path) => path.Skip(1).Where(name => name != StoragePath.AnyElement).ToArray();

    // Whether the storage at outerPath of a value of type outer may share bytes with that at innerPath of a value of type
    // inner that outer is, or holds in a field. What the program does not declare, or a union's layout has flattened, may
    // hold anything.
    private bool MayHold(string outer, string[] outerPath, string inner, string[] innerPath, int depth = 8)
    {
        if (outer == inner)
        {
            return Overlap(outer, outerPath, innerPath);
        }

        if (effects.IsScalar(outer))
        {
            return false;
        }

        if (depth == 0 || !structs.TryGetValue(outer, out var aggregate))
        {
            return true;
        }

        var (fields, rest) = outerPath is [var name, ..] ? (FieldsAt(aggregate, name), outerPath[1..]) : (aggregate.Fields, []);
        return (outerPath.Length != 0 && fields.Count == 0)
            || fields.Any(field => field.Union is not null || MayHold(field.Type, rest, inner, innerPath, depth - 1));
    }

    // Whether two paths into one value of a type may name the same bytes: unless they part at two fields, which share
    // none but in the layout of a union.
    private bool Overlap(string type, string[] one, string[] other)
    {
        if (one.Length == 0 || other.Length == 0 || !structs.TryGetValue(type, out var aggregate)
            || FieldsAt(aggregate, one[0]) is not [var first, ..] || FieldsAt(aggregate, other[0]).Count == 0
            || first.Union is { SpreadFrom: null })
        {
            return true;
        }

        return one[0] == other[0] && (first.Union is not null || Overlap(first.Type, one[1..], other[1..]));
    }

    // The fields a name reaches in an aggregate: one, those of the union spread into it as that field, or none.
    private static IList<StructFieldSyntax> FieldsAt(StructSyntax aggregate, string name) =>
        aggregate.Fields.Where(field => field.Path[0] == name).ToList();
}
