namespace RetroSharp.Language.Frontend;

/// <summary>
/// An element of a fixed array that a helper expansion reaches through a captured runtime index
/// (<c>array[$capture]</c>), with how often the statements name it and whether every path through
/// them accesses it at least once.
/// </summary>
/// <param name="ArrayBase">The array, as the base of the first access to the element names it.</param>
/// <param name="IndexCapture">The compiler-owned index capture that selects the element.</param>
/// <param name="Accesses">How many accesses to the element the statements spell, each field access counting once.</param>
/// <param name="AccessedOnEveryPath">Whether an access runs on every path through the statements.</param>
internal sealed record SelectedArrayElement(ExpressionSyntax ArrayBase, string IndexCapture, int Accesses, bool AccessedOnEveryPath);

// The syntax questions a target asks about a helper expansion before it decides how to keep a
// selected element's address for the expansion (#1272). Every answer is conservative: an access
// counts as reached on every path only where no branch, short-circuit, call argument or earlier exit
// could skip it.
internal static class SelectedElementAnalysis
{
    public static bool IsElementIndexCapture(StatementSyntax statement, out DeclarationSyntax capture)
    {
        if (statement is DeclarationSyntax { CompilerStorage.SelectsElement: true } declaration)
        {
            capture = declaration;
            return true;
        }

        capture = null!;
        return false;
    }

    // Whether a value is a name that reads an index capture (CompilerStorageOrigin.SelectsElement).
    public static bool ReadsCapture(ExpressionSyntax value) => value is IdentifierSyntax { CompilerStorage.SelectsElement: true };

    // A capture can read its index in place when the scope cannot write the index, by the fact of what the scope
    // reads and writes (FunctionEffects), and no helper body can name it on its own: its root is a name that no helper
    // names without binding it, a global a helper writes having the same name in every function. A helper local bound
    // to a fresh name is one, and so is another capture: a body that declares one binds it to a fresh name, and no
    // body names one a call makes. An index in a fixed union's case view shares its bytes with the union's other
    // cases, so any write inside the union counts. A scope that declares a variable of the root's name does not read
    // the index in place: there the name is that variable. The path is returned joined by dots, the name the targets
    // give its storage.
    public static string? InPlaceIndex(
        DeclarationSyntax capture, IReadOnlyList<StatementSyntax> scope, IReadOnlySet<string> freelyNamedRoots, FunctionEffects effects)
    {
        if (!capture.Initialization.HasValue
            || PathOf(capture.Initialization.Value) is not { } path
            || path.Contains(StoragePath.AnyElement)
            || freelyNamedRoots.Contains(path[0]))
        {
            return null;
        }

        var block = new BlockSyntax([.. scope]);
        if (DeclaredNames.VariablesIn(block).Contains(path[0]))
        {
            return null;
        }

        var union = UnionStorageOf(capture.Initialization.Value);
        return effects.PathsOf(block).MayWrite(union ?? path, within: union is not null) ? null : string.Join('.', path);
    }

    // The fixed union a lowered index reads through, by its path: `mode` for `mode.__rs_union_case_0_slot`, the target of
    // the access nearest the root that reads a member of a union's layout (MemberAccessSyntax.Union).
    private static IReadOnlyList<string>? UnionStorageOf(ISyntax value) => value switch
    {
        CastSyntax cast => UnionStorageOf(cast.Expression),
        RefArgumentSyntax reference => UnionStorageOf(reference.Target),
        NamedArgumentSyntax named => UnionStorageOf(named.Expression),
        MemberAccessSyntax member => UnionStorageOf(member.Target) ?? (member.Union is null ? null : StoragePath.Of(member.Target)),
        _ => null,
    };

    public static IReadOnlyList<SelectedArrayElement> Find(IReadOnlyList<StatementSyntax> statements)
    {
        var counter = new AccessCounter();
        foreach (var statement in statements)
        {
            counter.Visit(statement);
        }

        var certain = new HashSet<(string, string)>();
        CertainAccesses.Statements(statements, certain);
        return counter.Counts
            .Select(pair => new SelectedArrayElement(pair.Value.Base, pair.Key.Capture, pair.Value.Accesses, certain.Contains(pair.Key)))
            .ToList();
    }

    private static string? CaptureOf(ExpressionSyntax index) =>
        ReadsCapture(index) ? ((IdentifierSyntax)index).Identifier : null;

    // The element an access reaches: its array, as the base names it, and its index capture.
    private static (string Base, string Capture) ElementOf(ExpressionSyntax arrayBase, string capture) => (NamePath.Text(arrayBase), capture);

    // The names along the storage a value, an assigned place or an argument names, through a cast too: `slot`,
    // `game.carried` (StoragePath.OfTarget). It unwraps `ref` and named arguments itself to reach a cast under them.
    private static IReadOnlyList<string>? PathOf(ISyntax value) => value switch
    {
        CastSyntax cast => PathOf(cast.Expression),
        RefArgumentSyntax reference => PathOf(reference.Target),
        NamedArgumentSyntax named => PathOf(named.Expression),
        _ => StoragePath.OfTarget(value),
    };

    private sealed class AccessCounter : SyntaxWalker
    {
        public Dictionary<(string Base, string Capture), (ExpressionSyntax Base, int Accesses)> Counts { get; } = [];

        protected override void VisitIndexExpression(IndexExpressionSyntax node)
        {
            Count(node.Base, node.Index);
            base.VisitIndexExpression(node);
        }

        protected override void VisitIndexLValue(IndexLValue node)
        {
            Count(node.Base, node.Index);
            base.VisitIndexLValue(node);
        }

        private void Count(ExpressionSyntax arrayBase, ExpressionSyntax index)
        {
            if (CaptureOf(index) is { } capture)
            {
                var key = ElementOf(arrayBase, capture);
                Counts[key] = Counts.TryGetValue(key, out var counted) ? counted with { Accesses = counted.Accesses + 1 } : (arrayBase, 1);
            }
        }
    }

    // Records the selected elements that statements access on every path through them.
    private static class CertainAccesses
    {
        public static void Statements(IEnumerable<StatementSyntax> statements, HashSet<(string, string)> found)
        {
            foreach (var statement in statements)
            {
                Statement(statement, found);
                if (ExitFinder.Exits(statement))
                {
                    return;
                }
            }
        }

        private static void Statement(StatementSyntax statement, HashSet<(string, string)> found)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    Statements(block.Statements, found);
                    break;
                case DeclarationSyntax declaration when declaration.Initialization.HasValue:
                    Expression(declaration.Initialization.Value, found);
                    break;
                case ExpressionStatementSyntax expressionStatement:
                    Expression(expressionStatement.Expression, found);
                    break;
                case IfElseSyntax ifElse:
                    Expression(ifElse.Condition, found);
                    break;
                case WhileSyntax loop:
                    Expression(loop.Condition, found);
                    break;
                case ForSyntax loop:
                    if (loop.Initializer.HasValue)
                    {
                        Statement(loop.Initializer.Value, found);
                    }

                    if (loop.Condition.HasValue)
                    {
                        Expression(loop.Condition.Value, found);
                    }

                    break;
                case ReturnSyntax { Expression.HasValue: true } returned:
                    Expression(returned.Expression.Value, found);
                    break;
            }
        }

        private static void Expression(ExpressionSyntax expression, HashSet<(string, string)> found)
        {
            switch (expression)
            {
                case IndexExpressionSyntax index:
                    if (CaptureOf(index.Index) is { } capture)
                    {
                        found.Add(ElementOf(index.Base, capture));
                    }

                    Expression(index.Index, found);
                    break;
                case MemberAccessSyntax member:
                    Expression(member.Target, found);
                    break;
                case CastSyntax cast:
                    Expression(cast.Expression, found);
                    break;
                case UnaryExpressionSyntax unary:
                    Expression(unary.Operand, found);
                    break;
                case BinaryExpressionSyntax binary:
                    Expression(binary.Left, found);
                    if (binary.Operator.Symbol is not ("&&" or "||"))
                    {
                        Expression(binary.Right, found);
                    }

                    break;
                case ConditionalExpressionSyntax conditional:
                    Expression(conditional.Condition, found);
                    break;
                case AssignmentSyntax assignment:
                    LValue(assignment.Left, found);
                    Expression(assignment.Right, found);
                    break;
                case PostfixMutationSyntax postfix:
                    LValue(postfix.Target, found);
                    break;
            }
        }

        private static void LValue(LValue value, HashSet<(string, string)> found)
        {
            switch (value)
            {
                case IndexLValue index:
                    if (CaptureOf(index.Index) is { } capture)
                    {
                        found.Add(ElementOf(index.Base, capture));
                    }

                    Expression(index.Index, found);
                    break;
                case MemberAccessLValue member:
                    Expression(member.MemberAccess, found);
                    break;
            }
        }
    }

    private sealed class ExitFinder : SyntaxWalker
    {
        private bool exits;

        public static bool Exits(StatementSyntax statement)
        {
            var finder = new ExitFinder();
            finder.Visit(statement);
            return finder.exits;
        }

        protected override void VisitReturn(ReturnSyntax node) => exits = true;

        protected override void VisitBreak(BreakSyntax node) => exits = true;

        protected override void VisitContinue(ContinueSyntax node) => exits = true;
    }
}
