using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// Finds the nodes of one document whose span holds a position, outermost first, as Roslyn's <c>FindNode</c> and its
/// <c>AncestorsAndSelf</c> do.
/// </summary>
internal sealed class NodeLocator(SourceFile document, int position) : SyntaxWalker
{
    private readonly List<Syntax> path = [];

    public IReadOnlyList<Syntax> Path => path;

    protected override void Enter(ISyntax syntax)
    {
        if (syntax is Syntax { Span: var span } node
            && span.Document == document
            && span.Start <= position
            && position < span.Start + span.Length)
        {
            path.Add(node);
        }
    }
}
