using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Makes a body copied in place into its caller end where its returns go: a void body (#3028), and a value body, each
/// return of which first writes its value as the copy says (#2986). The frontend has no statement that ends a block
/// early, as the targets' return label does for the helpers they expand, so the copy is rewritten into structured code.
/// What follows an <c>if</c> one branch of which always returns goes into its other branch, where alone it runs.
/// Anywhere else a return becomes a compiler-owned flag: set, with a break out
/// of the body's loops around it, and read where code follows it. A block outside the body's loops runs what follows a
/// statement that may return only while the flag is clear; inside a loop, a nested loop that may return is followed by a
/// break when the flag is set, so the return leaves every loop of the body. A body whose returns all end it needs no
/// flag: a return outside its loops goes, one inside them is a break. The copy's locals are renamed apart before it is
/// ended, so a branch and what follows it share a block without a clash.
/// </summary>
internal static class CopiedReturns
{
    /// <summary>What the flag of a copy of <paramref name="function"/> is for, at the call it copies.</summary>
    public static CompilerStorageOrigin Origin(string call, string function, SourceSpan span) =>
        new(call, $"whether {function} has returned, so its copy skips what follows the return", span);

    /// <param name="returned">The statements a return runs before the copy ends there: none for a void body.</param>
    public static BlockSyntax EndAtReturns(
        BlockSyntax body,
        string flag,
        CompilerStorageOrigin origin,
        Func<ReturnSyntax, IEnumerable<StatementSyntax>> returned,
        ConstantNames? names)
    {
        if (!InlineValueStatementContract.EnumerateReturns(body).Any())
        {
            return body;
        }

        var flagged = new Walk(flag, returned, setsFlag: true, names);
        var ended = flagged.Block(body, inLoop: false);
        if (!flagged.ReadsFlag)
        {
            return new Walk(flag, returned, setsFlag: false, names).Block(body, inLoop: false);
        }

        var declaration = new DeclarationSyntax("bool", flag, Maybe.From<ExpressionSyntax>(new IdentifierSyntax("false")))
        {
            CompilerStorage = origin,
        };
        return new BlockSyntax([declaration, .. ended.Statements]).From(body);
    }

    private sealed class Walk(string flag, Func<ReturnSyntax, IEnumerable<StatementSyntax>> returned, bool setsFlag, ConstantNames? names)
    {
        public bool ReadsFlag { get; private set; }

        public BlockSyntax Block(BlockSyntax block, bool inLoop)
        {
            var statements = new List<StatementSyntax>();
            for (var index = 0; index < block.Statements.Count; index++)
            {
                var statement = block.Statements[index];
                if (statement is ReturnSyntax returnSyntax)
                {
                    // What follows a return in its block never runs.
                    statements.AddRange(Return(returnSyntax, inLoop));
                    break;
                }

                if (!MayReturn(statement))
                {
                    statements.Add(statement);
                    continue;
                }

                if (inLoop)
                {
                    statements.Add(Statement(statement, inLoop: true));

                    // A return in a nested loop left only that loop; one elsewhere in this loop's body already left it.
                    if (IsLoop(statement))
                    {
                        ReadsFlag = true;
                        statements.Add(new IfElseSyntax(new IdentifierSyntax(flag), new BlockSyntax([new BreakSyntax()]), Maybe<BlockSyntax>.None));
                    }

                    continue;
                }

                // A break out of a loop releases the transient captures it leaves, but nothing releases them for the
                // statement's returns here: the releases of captures taken before it run on every path, after what the
                // returns skip. A capture is read only by the statement it was taken for, so its release may wait.
                var (rest, releases) = Released(block.Statements.Skip(index + 1).ToList());
                if (statement is IfElseSyntax conditional && Joined(conditional, rest) is { } joined)
                {
                    statements.Add(joined);
                }
                else
                {
                    statements.Add(Statement(statement, inLoop: false));
                    if (rest.Count > 0)
                    {
                        ReadsFlag = true;
                        statements.Add(new IfElseSyntax(
                            new UnaryExpressionSyntax("!", new IdentifierSyntax(flag)),
                            Block(new BlockSyntax([.. rest]), inLoop: false),
                            Maybe<BlockSyntax>.None));
                    }
                }

                statements.AddRange(releases);
                break;
            }

            return new BlockSyntax(statements).From(block);
        }

        // What follows a statement, split into the releases of transient captures taken before it and the rest.
        private static (IReadOnlyList<StatementSyntax> Following, IReadOnlyList<StatementSyntax> Releases) Released(IReadOnlyList<StatementSyntax> following)
        {
            var taken = following.OfType<DeclarationSyntax>().Where(declaration => declaration.IsTransient).Select(declaration => declaration.Name).ToHashSet(StringComparer.Ordinal);
            bool Releases(StatementSyntax statement) => statement is TransientReleaseSyntax release && !taken.Contains(release.Capture);
            return ([.. following.Where(statement => !Releases(statement))], [.. following.Where(Releases)]);
        }

        // An if outside the body's loops one branch of which always returns, with what follows it in its other branch.
        private IfElseSyntax? Joined(IfElseSyntax conditional, IReadOnlyList<StatementSyntax> rest)
        {
            IReadOnlyList<StatementSyntax> otherwise = conditional.ElseBlock.HasValue ? conditional.ElseBlock.Value.Statements : [];
            if (InlineValueStatementContract.AlwaysReturns(conditional.ThenBlock, names))
            {
                return new IfElseSyntax(
                    conditional.Condition,
                    Block(conditional.ThenBlock, inLoop: false),
                    Maybe.From(Block(new BlockSyntax([.. otherwise, .. rest]), inLoop: false))).From(conditional);
            }

            return conditional.ElseBlock.HasValue && InlineValueStatementContract.AlwaysReturns(conditional.ElseBlock.Value, names)
                ? new IfElseSyntax(
                    conditional.Condition,
                    Block(new BlockSyntax([.. conditional.ThenBlock.Statements, .. rest]), inLoop: false),
                    Maybe.From(Block(conditional.ElseBlock.Value, inLoop: false))).From(conditional)
                : null;
        }

        private IEnumerable<StatementSyntax> Return(ReturnSyntax returnSyntax, bool inLoop)
        {
            foreach (var statement in returned(returnSyntax))
            {
                yield return statement;
            }

            if (setsFlag)
            {
                yield return new ExpressionStatementSyntax(
                    new AssignmentSyntax(new IdentifierLValue(flag), "=", new IdentifierSyntax("true")));
            }

            if (inLoop)
            {
                yield return new BreakSyntax();
            }
        }

        private StatementSyntax Statement(StatementSyntax statement, bool inLoop) => statement switch
        {
            BlockSyntax block => Block(block, inLoop),
            IfElseSyntax conditional => new IfElseSyntax(
                conditional.Condition,
                Block(conditional.ThenBlock, inLoop),
                conditional.ElseBlock.Map(block => Block(block, inLoop))).From(conditional),
            SwitchSyntax @switch => new SwitchSyntax(
                @switch.Subject,
                @switch.Cases.Select(@case => new SwitchCaseSyntax(@case.Patterns, Block(@case.Block, inLoop)).From(@case)).ToList(),
                @switch.DefaultBlock.Map(block => Block(block, inLoop))).From(@switch),
            WhileSyntax loop => new WhileSyntax(loop.Condition, Block(loop.Body, inLoop: true)).From(loop),
            DoWhileSyntax loop => new DoWhileSyntax(Block(loop.Body, inLoop: true), loop.Condition).From(loop),
            ForSyntax loop => new ForSyntax(loop.Initializer, loop.Condition, loop.Increment, Block(loop.Body, inLoop: true)).From(loop),
            RangeForSyntax loop => loop.With(body: Block(loop.Body, inLoop: true)),
            _ => throw new InternalCompilerError($"A copied body's '{statement.GetType().Name}' holds a return the copy cannot end at."),
        };

        private static bool MayReturn(StatementSyntax statement) =>
            InlineValueStatementContract.EnumerateReturns(new BlockSyntax([statement])).Any();

        private static bool IsLoop(StatementSyntax statement) =>
            statement is WhileSyntax or DoWhileSyntax or ForSyntax or RangeForSyntax;
    }
}
