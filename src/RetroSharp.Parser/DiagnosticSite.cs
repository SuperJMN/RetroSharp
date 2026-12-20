using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// The node a lowering engine is rewriting: an error with no node of its own is placed there.
/// </summary>
public sealed class DiagnosticSite
{
    private SourceSpan site;

    public CompilerDiagnosticException Error(string code, string message, Syntax? at = null) =>
        Diagnostics.Error(at is { Span.Document: not null } ? at.Span : site, code, message);

    // Places the errors of the node's rewrite at it until the scope ends; a node with no document leaves the enclosing place.
    public Scope At(Syntax node)
    {
        var scope = new Scope(this, site);
        if (node.Span.Document is not null)
        {
            site = node.Span;
        }

        return scope;
    }

    public readonly struct Scope(DiagnosticSite owner, SourceSpan enclosing) : IDisposable
    {
        public void Dispose() => owner.site = enclosing;
    }
}
