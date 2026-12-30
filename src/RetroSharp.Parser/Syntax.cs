using RetroSharp.Core;

namespace RetroSharp.Parser;

public abstract class Syntax : ISyntax
{
    /// <summary>
    /// Where the node is written; <c>default</c> (unknown) for a node no source produced. The first mark keeps
    /// it, so a node reused in two places keeps its first, and it takes no part in comparing nodes.
    /// </summary>
    public SourceSpan Span { get; private set; }

    /// <summary>
    /// Where the name the node declares or names is written, as the parser read it: a function's, a parameter's, a local's
    /// or a type's name, and the name a call or a member access names; <c>default</c> for a node that
    /// declares or names none, or that no source produced. An identifier's own span is its name.
    /// </summary>
    public SourceSpan NameSpan { get; private set; }

    public abstract void Accept(ISyntaxVisitor visitor);

    /// <summary>Gives the node its span unless it has one; returns the node.</summary>
    internal T Mark<T>(SourceSpan span) where T : Syntax
    {
        if (Span.Document is null)
        {
            Span = span;
        }

        return (T)this;
    }

    /// <summary>Gives the node the span of the name it declares or names; returns the node.</summary>
    internal T MarkName<T>(SourceSpan span) where T : Syntax
    {
        NameSpan = span;
        return (T)this;
    }

    /// <summary>
    /// The node a pass rebuilt or cloned this one from, whatever the pass; null on a node the parser made and on one no
    /// source writes. It is read for calls, qualified calls, functions, countofs, elements, names, member accesses and
    /// sizeofs, which the name bind answers about by node: a lowered one stands for the first node along these links that
    /// the bind holds (#2944, #3141, #3564); and for binary operations, whose errors a copy of a body does not report again
    /// (#3145).
    /// </summary>
    public Syntax? RebuiltFrom { get; internal set; }

    /// <summary>The node and the nodes it was rebuilt from (<see cref="RebuiltFrom"/>), the nearest first.</summary>
    public IEnumerable<Syntax> AndRebuiltFrom()
    {
        for (Syntax? each = this; each is not null; each = each.RebuiltFrom)
        {
            yield return each;
        }
    }

    /// <summary>
    /// A pass generated the node for no node of its kind, as Roslyn marks a bound node <c>WasCompilerGenerated</c>: a
    /// function the compiler declares, or a call or element a pass writes that reaches the check of linked nodes, such as
    /// the element of a ROM table's lookup or each element a zero form clears. It stands for no node of the bound program,
    /// and a copy keeps the mark.
    /// </summary>
    public bool IsCompilerGenerated { get; internal set; }

    /// <summary>A member-wise copy that keeps every datum of the node, its spans included, and links to the node.</summary>
    internal Syntax Copy() => ((Syntax)MemberwiseClone()).Rebuilt(this);

    internal Syntax WithoutSpan()
    {
        var copy = ((Syntax)MemberwiseClone()).Rebuilt(this);
        copy.Span = default;
        copy.NameSpan = default;
        return copy;
    }
}

public static class SyntaxSpanExtensions
{
    /// <summary>
    /// Locates a node a pass builds where the node it replaces is written, and returns it. A node that
    /// already has a span keeps it, so a node reused from elsewhere stays where its author wrote it.
    /// </summary>
    public static T From<T>(this T node, ISyntax original) where T : Syntax
    {
        if (node is ExpressionSyntax expression && node.Span.Document is null && original is ExpressionSyntax written)
            expression.ArgumentPosition = written.ArgumentPosition;

        return original is Syntax source ? node.Mark<T>(source.Span) : node;
    }

    /// <summary>
    /// Links a node a pass rebuilds to the node it rebuilds it from (<see cref="Syntax.RebuiltFrom"/>), and returns it.
    /// </summary>
    public static T Rebuilt<T>(this T node, Syntax original) where T : Syntax
    {
        if (ReferenceEquals(node, original))
        {
            throw new InternalCompilerError($"A '{node.GetType().Name}' cannot be rebuilt from itself.");
        }

        if (node is FunctionCall call && original is FunctionCall source)
        {
            call.ExpansionName = source.ExpansionName;
            call.MissingVariant ??= source.MissingVariant;
        }

        node.RebuiltFrom = original;
        return node;
    }

    /// <summary>Marks a node a pass generates for no node of its kind (<see cref="Syntax.IsCompilerGenerated"/>), and returns it.</summary>
    public static T Generated<T>(this T node) where T : Syntax
    {
        node.IsCompilerGenerated = true;
        return node;
    }

    /// <summary>
    /// A shallow copy with no span, for a leaf a pass copies out of a tree that stays shared, such as a helper's
    /// definition: the copy can be located where the expansion is written without moving the original.
    /// </summary>
    public static T WithoutSpan<T>(this T leaf) where T : Syntax => (T)leaf.WithoutSpan();
}
