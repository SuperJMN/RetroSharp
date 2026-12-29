using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// Gives each node without a span the span of its nearest ancestor that has one, so a node a pass builds
/// is located at the statement or declaration it came from. Nodes that already have a span keep it. The root
/// gives its span to nobody: a program span says no more than "somewhere in the program", so a node with no
/// located ancestor below the root stays without a span.
/// </summary>
public sealed class SpanInheritance(string? expansion = null) : SyntaxWalker
{
    private readonly Stack<SourceSpan> ancestors = new();

    /// <summary>Fills <paramref name="root"/> in place; <paramref name="rootSpan"/> is what the nodes below it with no ancestor of their own take, such as the call an expansion stands for.</summary>
    public static T FillMissing<T>(T root, SourceSpan rootSpan = default, string? origin = null) where T : ISyntax
    {
        var inheritance = new SpanInheritance(origin);
        inheritance.ancestors.Push(rootSpan);
        inheritance.Visit(root);
        return root;
    }

    protected override void Enter(ISyntax syntax)
    {
        var span = ancestors.Peek();
        if (syntax is Syntax node)
        {
            if (node is FunctionCall call && call.Span.Document is null)
            {
                call.ExpansionName = expansion;
            }

            span = node.Mark<Syntax>(span).Span;
        }

        if (syntax is ProgramSyntax)
        {
            span = ancestors.Peek();
        }

        ancestors.Push(span);
    }

    protected override void Leave(ISyntax syntax) => ancestors.Pop();
}
