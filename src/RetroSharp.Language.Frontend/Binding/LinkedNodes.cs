using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The calls, qualified calls, functions, interface members, <c>countof</c>s, <c>sizeof</c>s, <c>offsetof</c>s and elements of a program, the nodes the bind
/// answers about by node and a lowered program links back to (<see cref="NameBinding.BoundNodeOf"/>): those a
/// <see cref="SyntaxWalker"/> meets, each body of an interface's member, whose block alone the walker visits, and the
/// element whose index a compiler local holds (<see cref="CompilerStorageOrigin.Element"/>).
/// </summary>
internal sealed class LinkedNodes : SyntaxWalker
{
    private readonly List<Syntax> found = [];

    public static IReadOnlyList<Syntax> Of(ISyntax root)
    {
        var walker = new LinkedNodes();
        walker.Visit(root);
        return walker.found;
    }

    /// <summary>
    /// The names and member accesses of a program, which a lowered program also links back to, so the bind
    /// gives the constant value and the type of one a lowering rebuilt (<see cref="NameBinding.BoundNodeOf"/>). No check
    /// requires their links, as <see cref="Require"/> does the others': passes generate such nodes for no node written.
    /// </summary>
    public static IReadOnlyList<Syntax> NamesOf(ISyntax root)
    {
        var walker = new Names();
        walker.Visit(root);
        return walker.found;
    }

    /// <summary>
    /// Requires that each linked node of a lowered <paramref name="program"/> stand for a node of the bound program, or
    /// be one a pass generated (<see cref="Syntax.IsCompilerGenerated"/>), itself or a node it was rebuilt from: a pass
    /// that rebuilt one without linking it (<see cref="SyntaxSpanExtensions.Rebuilt{T}"/>) lost the node by which the bind
    /// answers about it, which is an internal error.
    /// </summary>
    public static void Require(ProgramSyntax program, NameBinding binding)
    {
        if (Of(program).FirstOrDefault(node => binding.BoundNodeOf(node) is null && !node.AndRebuiltFrom().Any(each => each.IsCompilerGenerated)) is { } lost)
        {
            var place = lost.Span.Document is { } document ? $"{document.Path}:{document.PositionOf(lost.Span.Start).Line}" : "a place no source writes";
            throw new InternalCompilerError($"The {lost.GetType().Name} at {place} stands for no node of the bound program; the pass that rebuilt it did not link it to the node it rebuilt (Syntax.Rebuilt).");
        }
    }

    protected override void Enter(ISyntax syntax)
    {
        if (syntax is FunctionCall or QualifiedCallSyntax or FunctionSyntax or InterfaceMethodSyntax or CountOfSyntax or SizeOfSyntax or OffsetOfSyntax or IndexExpressionSyntax or IndexLValue)
        {
            found.Add((Syntax)syntax);
        }
    }

    // The element a compiler local holds the index of (CompilerStorageOrigin.Element) stands for an element written too.
    protected override void VisitDeclaration(DeclarationSyntax node)
    {
        if (node.CompilerStorage?.Element is { } element)
        {
            Visit(element);
        }

        base.VisitDeclaration(node);
    }

    protected override void VisitInterfaceMethod(InterfaceMethodSyntax node)
    {
        if (node.Body is { } body)
        {
            found.Add(body);
        }

        base.VisitInterfaceMethod(node);
    }

    private sealed class Names : SyntaxWalker
    {
        public readonly List<Syntax> found = [];

        protected override void Enter(ISyntax syntax)
        {
            if (syntax is IdentifierSyntax or IdentifierLValue or MemberAccessSyntax)
            {
                found.Add((Syntax)syntax);
            }
        }
    }
}
