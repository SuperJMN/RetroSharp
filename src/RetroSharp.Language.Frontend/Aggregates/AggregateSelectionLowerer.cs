namespace RetroSharp.Language.Frontend;

/// <summary>
/// Lowers a selection (<c>?:</c> or a <c>switch</c> expression) whose values have a struct, class or union type into
/// an <c>if</c>/<c>else</c> or <c>switch</c> statement that assigns each branch's value directly to its destination
/// local when the selection is the whole value of a local declaration or assignment, or to a compiler-owned local
/// declared before the statement everywhere else (#3843). Runs after <c>let</c> inference and type-alias resolution
/// and before union, ref-local, struct-copy and value-helper lowerings, so each branch's assignment follows their
/// ordinary rules.
/// </summary>
internal sealed class AggregateSelectionLowerer(ProgramSyntax program, NameBinding binding) : ArgumentCapture(program, LocalPrefix, binding)
{
    private const string LocalPrefix = "$select_";

    public static ProgramSyntax Lower(ProgramSyntax program, NameBinding binding) =>
        program.Structs.Count == 0 && program.Unions.Count == 0
            ? program
            : new AggregateSelectionLowerer(program, binding).Run();

    // Every function, called or not, is lowered so downstream union, struct-copy and fold passes never meet an aggregate selection.
    protected override bool EveryFunction => true;

    protected override bool LowersSelection(string type) => Types.IsAggregate(type);
}
