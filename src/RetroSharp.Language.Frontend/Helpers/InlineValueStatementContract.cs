namespace RetroSharp.Language.Frontend;

internal static class InlineValueStatementContract
{
    /// <summary>The expression a function returns when its body is that one return statement; null for any other body.</summary>
    internal static ExpressionSyntax? SingleReturnExpression(FunctionSyntax function) =>
        function.Block.Statements is [ReturnSyntax { Expression.HasValue: true } returnSyntax] ? returnSyntax.Expression.Value : null;

    internal static bool HasStatementValueBody(FunctionSyntax function) =>
        !function.IsExtern
        && function.Type != "void"
        && SingleReturnExpression(function) is null;

    // A value helper computed by statements that returns a value on every path, inline or not: the shared frontend
    // expands both alike, each return writing the call's destination and ending the copy there (#1872, #2986).
    internal static bool IsStatementBodiedValueHelper(FunctionSyntax function, ConstantNames? names) =>
        HasStatementValueBody(function)
        && AlwaysReturns(function.Block, names);

    // Both union and general value lowering need a place for a missing aggregate result. The
    // call stands where a helper would build the value, so only emission reports it.
    internal static string? StatementValueType(FunctionCall call, FunctionSyntax? helper, ExpressionTypes types, ConstantNames names) =>
        call.MissingVariant?.ResultType is { } missing && types.IsAggregate(missing)
            ? missing
            : helper is not null && IsStatementBodiedValueHelper(helper, names) ? helper.Type : null;

    /// <summary>
    /// Whether control never runs past the end of <paramref name="statement"/>, as C# finds an end point unreachable: a
    /// return; a block one of whose statements never does; an <c>if</c> with an <c>else</c>, both of whose branches never
    /// do; a <c>switch</c> with a default, none of whose blocks does; and a loop whose condition is constant true that no
    /// <c>break</c> of its own leaves. A function body of which that holds returns a value on every path.
    /// </summary>
    internal static bool AlwaysReturns(StatementSyntax statement, ConstantNames? names) => statement switch
    {
        ReturnSyntax => true,
        BlockSyntax block => block.Statements.Any(inner => AlwaysReturns(inner, names)),
        IfElseSyntax conditional => conditional.ElseBlock.HasValue && AlwaysReturns(conditional.ThenBlock, names) && AlwaysReturns(conditional.ElseBlock.Value, names),
        SwitchSyntax choice => choice.DefaultBlock.HasValue && AlwaysReturns(choice.DefaultBlock.Value, names) && choice.Cases.All(item => AlwaysReturns(item.Block, names)),
        WhileSyntax loop => Endless(loop.Condition, names) && !Breaks(loop.Body),
        DoWhileSyntax loop => Endless(loop.Condition, names) && !Breaks(loop.Body),
        ForSyntax loop => (loop.Condition.HasNoValue || Endless(loop.Condition.Value, names)) && !Breaks(loop.Body),
        _ => false,
    };

    private static bool Endless(ExpressionSyntax condition, ConstantNames? names) => ConstantBranchPruner.ConstantCondition(condition, names: names) == true;

    // Whether a break leaves the loop whose body the block is: one in a nested loop leaves that loop; a switch, which
    // lowers to an if chain, leaves none.
    private static bool Breaks(BlockSyntax block) =>
        block.Statements.Any(statement => statement is BreakSyntax
            || (statement is not (WhileSyntax or DoWhileSyntax or ForSyntax or RangeForSyntax) && NestedBlocks(statement).Any(Breaks)));

    // A value function the shared frontend expands where a call of it stands as a statement of its own: one return
    // expression, or a statement-bodied value helper.
    internal static bool IsExpandedValueFunction(FunctionSyntax function, ConstantNames? names) =>
        !function.IsExtern
        && function.Type != "void"
        && function.TypeParameters.Count == 0
        && (SingleReturnExpression(function) is not null || IsStatementBodiedValueHelper(function, names));

    /// <summary>
    /// Whether the expansion of a value helper of <paramref name="type"/> fills its value in place where
    /// <paramref name="statement"/> holds <paramref name="written"/>: the call is a statement of its own, or the whole value
    /// a mutable local of its type is declared or assigned with, a for loop's initializer included. Every other use is
    /// stored first (ArgumentEvaluation). <paramref name="localType"/> gives the type of a local of the function, and null
    /// for any other name, such as a parameter or a global. A struct value is built in its local itself
    /// (InlineValueStatementLowerer.Fill), so, as C++ builds f(d) in a temporary before assigning it to d, it is built there
    /// only when no argument of the call as passed names the local, which would see the value change as it is built. A
    /// declaration's arguments never name the local it declares: one that reads a variable its local hides names the local
    /// apart (NameBinder, #2995). A scalar is computed apart and stored at the end.
    /// </summary>
    internal static bool FillsInPlace(
        StatementSyntax statement,
        ExpressionSyntax written,
        FunctionCall call,
        string type,
        Func<string, string?> localType,
        Func<string, bool> isScalar)
    {
        return statement switch
        {
            ExpressionStatementSyntax { Expression: var expression } when ReferenceEquals(expression, written) => true,
            DeclarationSyntax { Initialization.HasValue: true, IsImmutable: false, ArrayLength.HasValue: false } declaration
                when ReferenceEquals(declaration.Initialization.Value, written) => declaration.Type == type,
            ExpressionStatementSyntax { Expression: AssignmentSyntax { OperatorSymbol: "=", Left: IdentifierLValue target } assignment }
                when ReferenceEquals(assignment.Right, written) => localType(target.Identifier) == type && Apart(target.Identifier),
            _ => false,
        };

        bool Apart(string local) => isScalar(type) || !call.Parameters.Any(argument => ReadCount.Mentions(argument, local));
    }

    internal static IEnumerable<ReturnSyntax> EnumerateReturns(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            if (statement is ReturnSyntax returnSyntax)
            {
                yield return returnSyntax;
            }

            foreach (var nested in NestedBlocks(statement))
            {
                foreach (var nestedReturn in EnumerateReturns(nested))
                {
                    yield return nestedReturn;
                }
            }
        }
    }

    private static IEnumerable<BlockSyntax> NestedBlocks(StatementSyntax statement) => statement switch
    {
        BlockSyntax nestedBlock => [nestedBlock],
        IfElseSyntax conditional => new[] { conditional.ThenBlock }
            .Concat(conditional.ElseBlock.HasValue ? [conditional.ElseBlock.Value] : []),
        WhileSyntax loop => [loop.Body],
        DoWhileSyntax loop => [loop.Body],
        ForSyntax loop => [loop.Body],
        RangeForSyntax loop => [loop.Body],
        SwitchSyntax switchSyntax => switchSyntax.Cases
            .Select(item => item.Block)
            .Concat(switchSyntax.DefaultBlock.HasValue ? [switchSyntax.DefaultBlock.Value] : []),
        _ => [],
    };
}
