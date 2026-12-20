using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

// How many times a body reads each parameter, a default it takes for an unsupplied parameter included.
internal class ReadCount : SyntaxWalker
{
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);

    public static Func<string, int> Of(FunctionSyntax helper, IReadOnlySet<string> arguments)
    {
        var walker = new ReadCount();
        walker.Visit(helper.Block);
        foreach (var parameter in helper.Parameters.Where(parameter => !arguments.Contains(parameter.Name) && parameter.DefaultValue.HasValue))
        {
            walker.Visit(parameter.DefaultValue.Value);
        }

        return name => walker.counts.GetValueOrDefault(name);
    }

    // The roots of the names a syntax reads or writes: what a body leaves of its identifiers after the renaming an expansion applies.
    public static HashSet<string> RootsIn(ISyntax syntax)
    {
        var walker = new ReadCount();
        walker.Visit(syntax);
        return walker.counts.Keys.ToHashSet(StringComparer.Ordinal);
    }

    // How many times a block reads each name, the names it assigns left out.
    public static Func<string, int> ReadsIn(BlockSyntax block)
    {
        var walker = new Reads();
        walker.Visit(block);
        return name => walker.counts.GetValueOrDefault(name);
    }

    public static bool Mentions(ISyntax expression, string name)
    {
        var walker = new ReadCount();
        walker.Visit(expression);
        return walker.counts.ContainsKey(name);
    }

    protected override void VisitIdentifier(IdentifierSyntax node) => Add(node.Identifier);

    protected override void VisitIdentifierLValue(IdentifierLValue node) => Add(node.Identifier);

    protected virtual void Add(string name) => counts[name] = counts.GetValueOrDefault(name) + 1;

    private sealed class Reads : ReadCount
    {
        protected override void VisitIdentifierLValue(IdentifierLValue node)
        {
        }
    }
}
