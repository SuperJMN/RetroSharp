namespace RetroSharp.Language.Frontend.Tests;

// Why the compiler declared each of its locals in a body, in order.
internal sealed class StoredLocals : SyntaxWalker
{
    private readonly List<string> reasons = [];

    public static IReadOnlyList<string> Reasons(BlockSyntax block)
    {
        var walker = new StoredLocals();
        walker.Visit(block);
        return walker.reasons;
    }

    protected override void VisitDeclaration(DeclarationSyntax node)
    {
        if (node.CompilerStorage is { } origin)
        {
            reasons.Add(origin.Reason);
        }

        base.VisitDeclaration(node);
    }
}
