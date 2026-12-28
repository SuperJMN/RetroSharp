using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Says that <see cref="LanguageFrontend.LowerAggregates"/> lowers the merged whole program, whose author code then gets
/// an error for each name it does not bind, and gives the <paramref name="Functions"/> the pipeline declares or lowers by
/// name in it after that lowering, such as a project table's lookup.
/// </summary>
public sealed record WholeProgram(IReadOnlyCollection<string> Functions)
{
    /// <summary>
    /// The functions whose calls a later stage of the pipeline binds by rules of its own, such as the SDK's resource calls:
    /// the bind does not judge their arguments.
    /// </summary>
    public IReadOnlyCollection<FunctionSyntax> ArgumentsBoundLater { get; init; } = [];

    /// <summary>
    /// The parameters whose argument a later stage of the pipeline binds by rules of its own, such as the SDK's
    /// <c>[tile_name]</c> parameters, which take a tile's name for its number: the bind takes any argument of theirs as
    /// applying, as one of a type it does not know.
    /// </summary>
    public IReadOnlyCollection<ParameterSyntax> ParametersBoundLater { get; init; } = [];

    /// <summary>The project's documents in project order, the order of the errors; an error elsewhere follows them.</summary>
    public IReadOnlyList<SourceFile> Documents { get; init; } = [];

    /// <summary>
    /// The target the build is for, whose choice of each call's function the bind judges (<c>[target]</c> variants
    /// remain only on theirs); null for a build for no target in particular, which keeps the functions naming none.
    /// </summary>
    public string? Target { get; init; }

    /// <summary>
    /// The types, by name, whose non-array fields a later stage of the pipeline stores as a scalar, each with that scalar,
    /// such as the SDK's asset selectors (a <c>u8</c>): the bind measures such a field by it, as that stage lowers it, and
    /// as the target's constants reach it by their values.
    /// </summary>
    public IReadOnlyDictionary<string, string> ScalarFields { get; init; } = new Dictionary<string, string>();
}
