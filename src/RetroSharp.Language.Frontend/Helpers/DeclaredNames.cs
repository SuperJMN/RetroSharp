using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The names a body declares: its locals, a range <c>for</c> variable among them, and its constants. A parameter
/// a body redeclares is not the name its calls pass on.
/// </summary>
internal sealed class DeclaredNames : SyntaxWalker
{
    private readonly HashSet<string> constants = new(StringComparer.Ordinal);

    public HashSet<string> Variables { get; } = new(StringComparer.Ordinal);

    public HashSet<string> All => Variables.Concat(constants).ToHashSet(StringComparer.Ordinal);

    public static DeclaredNames In(IEnumerable<StatementSyntax> statements)
    {
        var declared = new DeclaredNames();
        foreach (var statement in statements)
        {
            declared.Visit(statement);
        }

        return declared;
    }

    public static IReadOnlySet<string> VariablesIn(BlockSyntax block) => In(block.Statements).Variables;

    protected override void VisitDeclaration(DeclarationSyntax node)
    {
        Variables.Add(node.Name);
        base.VisitDeclaration(node);
    }

    protected override void VisitConstDeclaration(ConstDeclarationSyntax node)
    {
        constants.Add(node.Name);
        base.VisitConstDeclaration(node);
    }

    protected override void VisitRangeFor(RangeForSyntax node)
    {
        Variables.Add(node.Identifier);
        base.VisitRangeFor(node);
    }
}
