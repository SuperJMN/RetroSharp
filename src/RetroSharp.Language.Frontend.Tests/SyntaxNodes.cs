namespace RetroSharp.Language.Frontend.Tests;

/// <summary>The nodes of a kind under a root, in the order a walk meets them.</summary>
internal static class SyntaxNodes
{
    public static IReadOnlyList<T> Of<T>(ISyntax root) where T : Syntax
    {
        var found = new List<T>();
        new Collector<T>(found).Visit(root);
        return found;
    }

    private sealed class Collector<T>(List<T> found) : SyntaxWalker where T : Syntax
    {
        protected override void Enter(ISyntax syntax)
        {
            if (syntax is T node)
            {
                found.Add(node);
            }
        }
    }
}
