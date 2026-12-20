namespace RetroSharp.Language.Frontend;

/// <summary>
/// Removes the arm of each <c>if</c> that its compile-time constant condition does not select, and each <c>while</c> whose
/// condition is constantly false, as every target emits them: what reads the program afterwards sees the code a target
/// compiles, without the arm that never runs. Given named constants, it decides only the conditions that read one of
/// them and fold to a value from them alone, such as a target's facts, and puts the taken arm where the if was; a
/// condition that reads none, such as the author's <c>if (false)</c>, stays, for the checks that read both arms.
/// </summary>
internal sealed class ConstantBranchRemover(IReadOnlyDictionary<string, int>? constants) : SyntaxRewriter
{
    public static ProgramSyntax Remove(ProgramSyntax program, IReadOnlyDictionary<string, int>? constants) =>
        (ProgramSyntax)new ConstantBranchRemover(constants).Rewrite(program);

    protected override BlockSyntax RewriteBlock(BlockSyntax node)
    {
        var changed = false;
        var statements = new List<StatementSyntax>(node.Statements.Count);
        foreach (var statement in node.Statements)
        {
            var rewritten = (StatementSyntax)Rewrite(statement);
            if (rewritten is IfElseSyntax branch && Decided(branch.Condition) is { } taken)
            {
                var arm = TakenArm(branch, taken);
                changed |= !ReferenceEquals(arm, statement);
                if (arm is not null)
                {
                    statements.Add(arm);
                }

                continue;
            }

            if (rewritten is WhileSyntax loop && Decided(loop.Condition) == false)
            {
                changed = true;
                continue;
            }

            changed |= !ReferenceEquals(rewritten, statement);
            statements.Add(rewritten);
        }

        return changed ? node.WithStatements(statements) : node;
    }

    // The statement left of a decided if. The target's facts decide it before any check, so the taken arm stands where
    // the if was. A condition of the program keeps the taken arm under its if, as written, which every walk that follows
    // the targets reads as the arm alone (#2391); an if with no arm left goes.
    private StatementSyntax? TakenArm(IfElseSyntax branch, bool taken)
    {
        if (constants is not null)
        {
            return taken ? branch.ThenBlock : branch.ElseBlock.GetValueOrDefault();
        }

        // A rebuilt node is written where the if it replaces is: this runs after the spans are filled in.
        return taken
            ? branch.ElseBlock.HasValue ? new IfElseSyntax(branch.Condition, branch.ThenBlock, Maybe<BlockSyntax>.None).From(branch) : branch
            : branch.ElseBlock.HasValue ? new IfElseSyntax(branch.Condition, new BlockSyntax([]).From(branch.ThenBlock), branch.ElseBlock).From(branch) : null;
    }

    private bool? Decided(ExpressionSyntax condition) =>
        constants is null || ConstantFolder.ConstantReferences(condition).Any(constants.ContainsKey)
            ? ConstantBranchPruner.ConstantCondition(condition, constants)
            : null;
}
