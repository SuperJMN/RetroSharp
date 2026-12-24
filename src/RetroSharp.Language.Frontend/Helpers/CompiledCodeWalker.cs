namespace RetroSharp.Language.Frontend;

/// <summary>
/// A walk over the code the program's entry (<see cref="LanguageFrontend.IsEntry"/>) reaches: the entry, then each function a call it sees names, every function of
/// that name, each once and whole, its parameter defaults included, since a target substitutes an omitted default at
/// the call. A program without an entry reaches every function.
/// <para>
/// Built to prune, the walk leaves out what the shared statement emitter leaves out (<c>Statements</c>): an <c>if</c>
/// whose condition is constant is its taken arm alone, without the condition; a <c>while (false)</c> goes whole;
/// and so do the statements of a block after one that ends it (<c>return</c>, <c>break</c>, <c>continue</c>, a block
/// that ends, an <c>if</c> whose arms end). Folding has already removed the arm of a program's constant <c>?:</c>; any
/// other <c>?:</c>, <c>&amp;&amp;</c> or <c>||</c> is emitted whole, as is the condition a <c>while</c> keeps. That is
/// the code a target compiles. Unpruned, it is the code the passes before folding rewrite, whose both arms the
/// validators then read.
/// </para>
/// </summary>
public class CompiledCodeWalker(bool pruneConstantArms) : SyntaxWalker
{
    public static bool EntersBranch(StatementSyntax statement) =>
        statement is WhileSyntax or DoWhileSyntax or RangeForSyntax or ForSyntax
        || statement is IfElseSyntax branch && LanguageFrontend.ConstantCondition(branch.Condition) is null;

    private readonly List<FunctionCall> calls = [];
    private readonly HashSet<FunctionSyntax> reached = new(ReferenceEqualityComparer.Instance);
    private ProgramFunctions? compileTimeHelperProgram;

    /// <summary>The calls the walk has seen, in walk order.</summary>
    public IReadOnlyList<FunctionCall> Calls => calls;

    /// <summary>The functions <see cref="VisitReached"/> visited, the entry included.</summary>
    public IReadOnlySet<FunctionSyntax> Reached => reached;

    /// <summary>
    /// The names of the functions of <paramref name="functions"/>, externs aside, whose compiled code (pruned) makes a call
    /// <paramref name="matches"/> accepts, directly or through a call to another of them.
    /// </summary>
    public static HashSet<string> Callers(IEnumerable<FunctionSyntax> functions, Func<FunctionCall, bool> matches)
    {
        var callees = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var callers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in functions.Where(function => !function.IsExtern))
        {
            var walk = new CompiledCodeWalker(pruneConstantArms: true);
            walk.Visit(function.Block);
            callees[function.Name] = walk.Calls.Select(call => call.Name).ToHashSet(StringComparer.Ordinal);
            if (walk.Calls.Any(matches))
            {
                callers.Add(function.Name);
            }
        }

        bool grew;
        do
        {
            grew = false;
            foreach (var (name, called) in callees)
            {
                if (!callers.Contains(name) && called.Overlaps(callers))
                {
                    grew |= callers.Add(name);
                }
            }
        }
        while (grew);

        return callers;
    }

    /// <summary>
    /// Visits each function of <paramref name="functions"/> that the entry reaches, once. When
    /// <paramref name="expandCompileTimeHelpers"/> is provided, calls to user functions with compile-time parameters
    /// are expanded at each call site (<see cref="LanguageFrontend.ExpandStatementHelper"/>) instead of visiting their
    /// unexpanded bodies, so compile-time arguments (such as <c>string</c> data names) resolve in context.
    /// </summary>
    public void VisitReached(IEnumerable<FunctionSyntax> functions, ProgramFunctions? expandCompileTimeHelpers = null)
    {
        var previous = compileTimeHelperProgram;
        compileTimeHelperProgram = expandCompileTimeHelpers;
        try
        {
            var all = functions.ToList();
            var byName = all.ToLookup(function => function.Name, StringComparer.Ordinal);
            var entries = all.Where(LanguageFrontend.IsEntry).ToList();
            var roots = entries.Count > 0
                ? entries
                : expandCompileTimeHelpers is null
                    ? all
                    : all.Where(function => !function.IsExtern && !function.Parameters.Any(parameter => parameter.IsCompileTime)).ToList();
            foreach (var start in roots)
            {
                VisitOnce(start);
            }

            for (var next = 0; next < calls.Count; next++)
            {
                foreach (var callee in byName[calls[next].Name])
                {
                    if (expandCompileTimeHelpers is not null
                        && !callee.IsExtern
                        && callee.Parameters.Any(parameter => parameter.IsCompileTime))
                    {
                        continue;
                    }

                    VisitOnce(callee);
                }
            }
        }
        finally
        {
            compileTimeHelperProgram = previous;
        }
    }

    private void VisitOnce(FunctionSyntax function)
    {
        if (reached.Add(function))
        {
            Visit(function);
        }
    }

    protected override void VisitFunctionCall(FunctionCall node)
    {
        if (compileTimeHelperProgram is { } programFunctions
            && programFunctions.TryGetValue(node.Name, out var callee)
            && !callee.IsExtern
            && callee.Parameters.Any(parameter => parameter.IsCompileTime))
        {
            Visit(LanguageFrontend.ExpandStatementHelper(callee, node, programFunctions));
            return;
        }

        calls.Add(node);
        base.VisitFunctionCall(node);
    }

    protected override void VisitBlock(BlockSyntax node)
    {
        foreach (var statement in node.Statements)
        {
            Visit(statement);
            if (pruneConstantArms && Ends(statement))
            {
                return;
            }
        }
    }

    // Whether a statement ends the block it is in, as the emitter ends it there (Statements.EmitBlock and EmitIf).
    public static bool Ends(StatementSyntax statement) => statement switch
    {
        ReturnSyntax or BreakSyntax or ContinueSyntax => true,
        BlockSyntax block => block.Statements.Any(Ends),
        IfElseSyntax branch => ConstantBranchPruner.ConstantCondition(branch.Condition) switch
        {
            true => Ends(branch.ThenBlock),
            false => branch.ElseBlock.HasValue && Ends(branch.ElseBlock.Value),
            null => branch.ElseBlock.HasValue && Ends(branch.ThenBlock) && Ends(branch.ElseBlock.Value),
        },
        _ => false,
    };

    protected override void VisitIfElse(IfElseSyntax node)
    {
        var taken = pruneConstantArms ? ConstantBranchPruner.ConstantCondition(node.Condition) : null;
        if (taken is null)
        {
            Visit(node.Condition);
        }

        if (taken != false)
        {
            Visit(node.ThenBlock);
        }

        if (taken != true && node.ElseBlock.HasValue)
        {
            Visit(node.ElseBlock.Value);
        }
    }

    protected override void VisitWhile(WhileSyntax node)
    {
        if (!pruneConstantArms || ConstantBranchPruner.ConstantCondition(node.Condition) != false)
        {
            Visit(node.Condition);
            Visit(node.Body);
        }
    }
}
