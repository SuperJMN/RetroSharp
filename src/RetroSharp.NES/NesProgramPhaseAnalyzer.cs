using CSharpFunctionalExtensions;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed record NesMainPlacementPlan(IReadOnlyList<NesMainPlacementUnitPlan> Units);

internal sealed record NesExpandedCall(FunctionCall Call, FunctionSyntax Function);

internal sealed record NesMainPlacementSegment(
    BlockSyntax Block,
    IReadOnlyList<NesExpandedCall> EnclosingCalls);

internal sealed record NesMainPlacementUnitPlan(
    string Name,
    NesPrgPlacementPhase Phase,
    bool EmitsTerminalIdleLoop,
    IReadOnlyList<NesMainPlacementSegment> Segments);

internal static class NesProgramPhaseAnalyzer
{
    internal static NesMainPlacementPlan Analyze(NesVideoProgram program) =>
        Analyze(program.MainBlock, program.Functions, program.TargetIntrinsics, program.SharedBodyPlan);

    internal static NesMainPlacementPlan Analyze(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        TargetIntrinsicCatalog targetIntrinsics,
        SharedBodyPlan sharedBodies)
    {
        var context = new AnalysisContext(functions, targetIntrinsics, sharedBodies);
        var statements = context.WithFrameLoopExpanded(mainBlock.Statements, []);
        var frameLoopIndex = -1;
        for (var index = 0; index < statements.Count; index++)
        {
            if (IsFrameLoop(statements[index].Statement, context))
            {
                frameLoopIndex = index;
                break;
            }
        }

        if (frameLoopIndex < 0)
        {
            return new NesMainPlacementPlan(
            [
                Unit(
                    NesRomBuilder.MainInitPlacementUnitName,
                    NesPrgPlacementPhase.OneShot,
                    statements,
                    0,
                    statements.Count,
                    emitsTerminalIdleLoop: true),
            ]);
        }

        var units = new List<NesMainPlacementUnitPlan>(3);
        if (frameLoopIndex > 0)
        {
            units.Add(Unit(
                NesRomBuilder.MainInitPlacementUnitName,
                NesPrgPlacementPhase.Cold,
                statements,
                0,
                frameLoopIndex,
                emitsTerminalIdleLoop: false));
        }

        units.Add(Unit(
            NesRomBuilder.MainFramePlacementUnitName,
            NesPrgPlacementPhase.Hot,
            statements,
            frameLoopIndex,
            1,
            emitsTerminalIdleLoop: false));

        units.Add(Unit(
            NesRomBuilder.MainTailPlacementUnitName,
            NesPrgPlacementPhase.Cold,
            statements,
            frameLoopIndex + 1,
            statements.Count - frameLoopIndex - 1,
            emitsTerminalIdleLoop: true));

        return new NesMainPlacementPlan(units);
    }

    private static bool IsFrameLoop(StatementSyntax statement, AnalysisContext context) =>
        statement is WhileSyntax whileSyntax &&
        IsConstantTrue(whileSyntax.Condition) &&
        context.ContainsFrameBoundary(whileSyntax.Body);

    private readonly record struct ExpandedStatement(StatementSyntax Statement, IReadOnlyList<NesExpandedCall> EnclosingCalls);

    private static NesMainPlacementUnitPlan Unit(
        string name,
        NesPrgPlacementPhase phase,
        IReadOnlyList<ExpandedStatement> statements,
        int start,
        int count,
        bool emitsTerminalIdleLoop)
    {
        var slice = statements.Skip(start).Take(count).ToList();
        var segments = new List<NesMainPlacementSegment>();
        var current = new List<StatementSyntax>();
        IReadOnlyList<NesExpandedCall>? currentCalls = null;
        foreach (var entry in slice)
        {
            if (currentCalls is not null && !SameEnclosingCalls(currentCalls, entry.EnclosingCalls))
            {
                segments.Add(new NesMainPlacementSegment(new BlockSyntax(current), currentCalls));
                current = [];
            }

            currentCalls = entry.EnclosingCalls;
            current.Add(entry.Statement);
        }

        if (current.Count > 0)
        {
            segments.Add(new NesMainPlacementSegment(new BlockSyntax(current), currentCalls!));
        }
        else if (segments.Count == 0)
        {
            segments.Add(new NesMainPlacementSegment(new BlockSyntax([]), []));
        }

        return new NesMainPlacementUnitPlan(name, phase, emitsTerminalIdleLoop, segments);
    }

    private static bool SameEnclosingCalls(IReadOnlyList<NesExpandedCall> left, IReadOnlyList<NesExpandedCall> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (!ReferenceEquals(left[index].Call, right[index].Call))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsConstantTrue(ExpressionSyntax expression)
    {
        if (expression is CastSyntax cast)
        {
            return IsConstantTrue(cast.Expression);
        }

        if (expression is IdentifierSyntax { Identifier: "true" })
        {
            return true;
        }

        if (expression is IdentifierSyntax { Identifier: "false" })
        {
            return false;
        }

        if (expression is not ConstantSyntax)
        {
            return false;
        }

        return SdkCallReader.ConstValue(expression, "while condition") != 0;
    }

    internal static void VisitBlockCalls(BlockSyntax block, Action<string> call)
    {
        foreach (var statement in block.Statements)
        {
            VisitStatementCalls(statement, call);
        }
    }

    private static void VisitStatementCalls(StatementSyntax statement, Action<string> call)
    {
        switch (statement)
        {
            case BlockSyntax nestedBlock:
                VisitBlockCalls(nestedBlock, call);
                break;
            case ConstDeclarationSyntax constDeclaration:
                VisitExpressionCalls(constDeclaration.Value, call);
                break;
            case DeclarationSyntax declaration:
                VisitMaybeExpressionCalls(declaration.ArrayLength, call);
                VisitMaybeExpressionCalls(declaration.Initialization, call);
                break;
            case ExpressionStatementSyntax expressionStatement:
                VisitExpressionCalls(expressionStatement.Expression, call);
                break;
            case WhileSyntax whileSyntax:
                VisitExpressionCalls(whileSyntax.Condition, call);
                VisitBlockCalls(whileSyntax.Body, call);
                break;
            case DoWhileSyntax doWhileSyntax:
                VisitBlockCalls(doWhileSyntax.Body, call);
                VisitExpressionCalls(doWhileSyntax.Condition, call);
                break;
            case RangeForSyntax rangeForSyntax:
                VisitExpressionCalls(rangeForSyntax.Start, call);
                VisitExpressionCalls(rangeForSyntax.End, call);
                VisitBlockCalls(rangeForSyntax.Body, call);
                break;
            case ForSyntax forSyntax:
                if (forSyntax.Initializer.HasValue)
                {
                    VisitStatementCalls(forSyntax.Initializer.Value, call);
                }

                VisitMaybeExpressionCalls(forSyntax.Condition, call);
                VisitMaybeExpressionCalls(forSyntax.Increment, call);
                VisitBlockCalls(forSyntax.Body, call);
                break;
            case IfElseSyntax ifElseSyntax:
                VisitExpressionCalls(ifElseSyntax.Condition, call);
                VisitBlockCalls(ifElseSyntax.ThenBlock, call);
                if (ifElseSyntax.ElseBlock.HasValue)
                {
                    VisitBlockCalls(ifElseSyntax.ElseBlock.Value, call);
                }

                break;
            case SwitchSyntax switchSyntax:
                VisitExpressionCalls(switchSyntax.Subject, call);
                foreach (var switchCase in switchSyntax.Cases)
                {
                    foreach (var pattern in switchCase.Patterns)
                    {
                        VisitSwitchCasePatternCalls(pattern, call);
                    }

                    VisitBlockCalls(switchCase.Block, call);
                }

                if (switchSyntax.DefaultBlock.HasValue)
                {
                    VisitBlockCalls(switchSyntax.DefaultBlock.Value, call);
                }

                break;
            case ReturnSyntax returnSyntax:
                VisitMaybeExpressionCalls(returnSyntax.Expression, call);
                break;
        }
    }

    private static void VisitExpressionCalls(ExpressionSyntax expression, Action<string> call)
    {
        switch (expression)
        {
            case FunctionCall functionCall:
                call(functionCall.Name);
                foreach (var parameter in functionCall.Parameters)
                {
                    VisitExpressionCalls(parameter, call);
                }

                break;
            case QualifiedCallSyntax qualifiedCall:
                foreach (var parameter in qualifiedCall.Parameters)
                {
                    VisitExpressionCalls(parameter, call);
                }

                break;
            case NamedArgumentSyntax namedArgument:
                VisitExpressionCalls(namedArgument.Expression, call);
                break;
            case AssignmentSyntax assignment:
                VisitLValueCalls(assignment.Left, call);
                VisitExpressionCalls(assignment.Right, call);
                break;
            case PostfixMutationSyntax postfixMutation:
                VisitLValueCalls(postfixMutation.Target, call);
                break;
            case MemberAccessSyntax memberAccess:
                VisitExpressionCalls(memberAccess.Target, call);
                break;
            case IndexExpressionSyntax indexExpression:
                VisitExpressionCalls(indexExpression.Index, call);
                break;
            case CastSyntax cast:
                VisitExpressionCalls(cast.Expression, call);
                break;
            case TransientCaptureExpressionSyntax capture:
                foreach (var declaration in capture.Captures)
                {
                    if (declaration.Initialization.HasValue)
                    {
                        VisitExpressionCalls(declaration.Initialization.Value, call);
                    }
                }

                VisitExpressionCalls(capture.Expression, call);
                break;
            case BoundArgumentsExpressionSyntax bound:
                VisitBlockCalls(new BlockSyntax([.. bound.Bindings]), call);
                VisitExpressionCalls(bound.Expression, call);
                break;
            case UnaryExpressionSyntax unary:
                VisitExpressionCalls(unary.Operand, call);
                break;
            case BinaryExpressionSyntax binary:
                VisitExpressionCalls(binary.Left, call);
                VisitExpressionCalls(binary.Right, call);
                break;
            case ConditionalExpressionSyntax conditional:
                VisitExpressionCalls(conditional.Condition, call);
                VisitExpressionCalls(conditional.WhenTrue, call);
                VisitExpressionCalls(conditional.WhenFalse, call);
                break;
            case SwitchExpressionSyntax switchExpression:
                VisitExpressionCalls(switchExpression.Subject, call);
                foreach (var arm in switchExpression.Arms)
                {
                    foreach (var pattern in arm.Patterns)
                    {
                        VisitSwitchCasePatternCalls(pattern, call);
                    }

                    VisitExpressionCalls(arm.Value, call);
                }

                VisitMaybeExpressionCalls(switchExpression.DefaultValue, call);
                break;
            case ArrayInitializerSyntax arrayInitializer:
                foreach (var element in arrayInitializer.Elements)
                {
                    VisitExpressionCalls(element, call);
                }

                break;
            case StructInitializerSyntax structInitializer:
                foreach (var field in structInitializer.Fields)
                {
                    VisitExpressionCalls(field.Expression, call);
                }

                break;
        }
    }

    private static void VisitSwitchCasePatternCalls(SwitchCasePatternSyntax pattern, Action<string> call)
    {
        VisitExpressionCalls(pattern.Start, call);
        VisitMaybeExpressionCalls(pattern.End, call);
    }

    private static void VisitMaybeExpressionCalls(Maybe<ExpressionSyntax> expression, Action<string> call)
    {
        if (expression.HasValue)
        {
            VisitExpressionCalls(expression.Value, call);
        }
    }

    private static void VisitLValueCalls(LValue lValue, Action<string> call)
    {
        switch (lValue)
        {
            case PointerDerefLValue pointer:
                VisitExpressionCalls(pointer.Expression, call);
                break;
            case IndexLValue index:
                VisitExpressionCalls(index.Index, call);
                break;
            case MemberAccessLValue member:
                VisitExpressionCalls(member.MemberAccess, call);
                break;
        }
    }

    private sealed class AnalysisContext(
        ProgramFunctions functions,
        TargetIntrinsicCatalog targetIntrinsics,
        SharedBodyPlan sharedBodies)
    {
        private readonly Dictionary<string, bool> frameBoundaryMemo = new(StringComparer.Ordinal);

        internal bool ContainsFrameBoundary(BlockSyntax block) => BlockContainsFrameBoundary(block);

        // Main's statements with the frame loop where it runs: a plain block's statements in place of the block, and a
        // call of an expanded function whose body holds the frame loop (such as Game.Run) replaced by that body, as the
        // call expands where it stands, so the loop is placed as one written in Main.
        internal IReadOnlyList<ExpandedStatement> WithFrameLoopExpanded(
            IReadOnlyList<StatementSyntax> statements,
            IReadOnlyList<NesExpandedCall> enclosingCalls)
        {
            var expanded = new List<ExpandedStatement>(statements.Count);
            foreach (var statement in statements)
            {
                var inner = statement switch
                {
                    BlockSyntax block when BlockContainsFrameBoundary(block) => WithFrameLoopExpanded(block.Statements, enclosingCalls),
                    ExpressionStatementSyntax { Expression: FunctionCall call }
                        when functions.TryGetValue(call.Name, out var function)
                             && !function.IsExtern
                             && sharedBodies.Of(function, call) is null
                             && CallContainsFrameBoundary(call.Name)
                        => WithFrameLoopExpanded(
                            LanguageFrontend.ExpandStatementHelper(function, call, functions).Statements,
                            [.. enclosingCalls, new NesExpandedCall(call, function)]),
                    _ => null,
                };
                if (inner is not null && inner.Any(inside => IsFrameLoop(inside.Statement, this)))
                {
                    expanded.AddRange(inner);
                }
                else
                {
                    expanded.Add(new ExpandedStatement(statement, enclosingCalls));
                }
            }

            return expanded;
        }

        private bool BlockContainsFrameBoundary(BlockSyntax block) =>
            block.Statements.Any(statement => StatementContainsFrameBoundary(statement));

        private bool StatementContainsFrameBoundary(StatementSyntax statement) =>
            statement switch
            {
                BlockSyntax nestedBlock => BlockContainsFrameBoundary(nestedBlock),
                ConstDeclarationSyntax constDeclaration => ExpressionContainsFrameBoundary(constDeclaration.Value),
                DeclarationSyntax declaration =>
                    MaybeExpressionContainsFrameBoundary(declaration.ArrayLength) ||
                    MaybeExpressionContainsFrameBoundary(declaration.Initialization),
                ExpressionStatementSyntax expressionStatement => ExpressionContainsFrameBoundary(expressionStatement.Expression),
                WhileSyntax whileSyntax =>
                    ExpressionContainsFrameBoundary(whileSyntax.Condition) ||
                    BlockContainsFrameBoundary(whileSyntax.Body),
                DoWhileSyntax doWhileSyntax =>
                    BlockContainsFrameBoundary(doWhileSyntax.Body) ||
                    ExpressionContainsFrameBoundary(doWhileSyntax.Condition),
                RangeForSyntax rangeForSyntax =>
                    ExpressionContainsFrameBoundary(rangeForSyntax.Start) ||
                    ExpressionContainsFrameBoundary(rangeForSyntax.End) ||
                    BlockContainsFrameBoundary(rangeForSyntax.Body),
                ForSyntax forSyntax =>
                    MaybeStatementContainsFrameBoundary(forSyntax.Initializer) ||
                    MaybeExpressionContainsFrameBoundary(forSyntax.Condition) ||
                    MaybeExpressionContainsFrameBoundary(forSyntax.Increment) ||
                    BlockContainsFrameBoundary(forSyntax.Body),
                IfElseSyntax ifElseSyntax =>
                    ExpressionContainsFrameBoundary(ifElseSyntax.Condition) ||
                    BlockContainsFrameBoundary(ifElseSyntax.ThenBlock) ||
                    MaybeBlockContainsFrameBoundary(ifElseSyntax.ElseBlock),
                SwitchSyntax switchSyntax =>
                    ExpressionContainsFrameBoundary(switchSyntax.Subject) ||
                    switchSyntax.Cases.Any(@case => SwitchCaseContainsFrameBoundary(@case)) ||
                    MaybeBlockContainsFrameBoundary(switchSyntax.DefaultBlock),
                ReturnSyntax returnSyntax => MaybeExpressionContainsFrameBoundary(returnSyntax.Expression),
                BreakSyntax or ContinueSyntax => false,
                _ => false,
            };

        private bool SwitchCaseContainsFrameBoundary(SwitchCaseSyntax @case) =>
            @case.Patterns.Any(pattern => SwitchCasePatternContainsFrameBoundary(pattern)) ||
            BlockContainsFrameBoundary(@case.Block);

        private bool SwitchCasePatternContainsFrameBoundary(SwitchCasePatternSyntax pattern) =>
            ExpressionContainsFrameBoundary(pattern.Start) ||
            MaybeExpressionContainsFrameBoundary(pattern.End);

        private bool ExpressionContainsFrameBoundary(ExpressionSyntax expression) =>
            expression switch
            {
                FunctionCall call =>
                    CallContainsFrameBoundary(call.Name) ||
                    call.Parameters.Any(parameter => ExpressionContainsFrameBoundary(parameter)),
                QualifiedCallSyntax call =>
                    call.Parameters.Any(parameter => ExpressionContainsFrameBoundary(parameter)),
                NamedArgumentSyntax namedArgument => ExpressionContainsFrameBoundary(namedArgument.Expression),
                AssignmentSyntax assignment =>
                    LValueContainsFrameBoundary(assignment.Left) ||
                    ExpressionContainsFrameBoundary(assignment.Right),
                PostfixMutationSyntax postfixMutation => LValueContainsFrameBoundary(postfixMutation.Target),
                MemberAccessSyntax memberAccess => ExpressionContainsFrameBoundary(memberAccess.Target),
                IndexExpressionSyntax indexExpression => ExpressionContainsFrameBoundary(indexExpression.Index),
                CastSyntax cast => ExpressionContainsFrameBoundary(cast.Expression),
                UnaryExpressionSyntax unary => ExpressionContainsFrameBoundary(unary.Operand),
                BinaryExpressionSyntax binary =>
                    ExpressionContainsFrameBoundary(binary.Left) ||
                    ExpressionContainsFrameBoundary(binary.Right),
                ConditionalExpressionSyntax conditional =>
                    ExpressionContainsFrameBoundary(conditional.Condition) ||
                    ExpressionContainsFrameBoundary(conditional.WhenTrue) ||
                    ExpressionContainsFrameBoundary(conditional.WhenFalse),
                SwitchExpressionSyntax switchExpression =>
                    ExpressionContainsFrameBoundary(switchExpression.Subject) ||
                    switchExpression.Arms.Any(arm => SwitchExpressionArmContainsFrameBoundary(arm)) ||
                    MaybeExpressionContainsFrameBoundary(switchExpression.DefaultValue),
                ArrayInitializerSyntax arrayInitializer =>
                    arrayInitializer.Elements.Any(element => ExpressionContainsFrameBoundary(element)),
                StructInitializerSyntax structInitializer =>
                    structInitializer.Fields.Any(field => ExpressionContainsFrameBoundary(field.Expression)),
                BoundArgumentsExpressionSyntax bound =>
                    bound.Bindings.Any(StatementContainsFrameBoundary) || ExpressionContainsFrameBoundary(bound.Expression),
                ConstantSyntax or IdentifierSyntax or SizeOfSyntax or OffsetOfSyntax or CountOfSyntax => false,
                _ => false,
            };

        private bool SwitchExpressionArmContainsFrameBoundary(SwitchExpressionArmSyntax arm) =>
            arm.Patterns.Any(pattern => SwitchCasePatternContainsFrameBoundary(pattern)) ||
            ExpressionContainsFrameBoundary(arm.Value);

        private bool CallContainsFrameBoundary(string name)
        {
            if (!functions.TryGetValue(name, out var function))
            {
                return false;
            }

            if (function.IsExtern)
            {
                return IsFrameBoundaryIntrinsic(function);
            }

            if (frameBoundaryMemo.TryGetValue(name, out var containsFrameBoundary))
            {
                return containsFrameBoundary;
            }

            containsFrameBoundary = BlockContainsFrameBoundary(function.Block);
            frameBoundaryMemo[name] = containsFrameBoundary;
            return containsFrameBoundary;
        }

        private bool IsFrameBoundaryIntrinsic(FunctionSyntax function) =>
            TargetIntrinsicResolver.TryResolve(function, targetIntrinsics, out var descriptor, out _)
            && descriptor.BuiltInOperation is TargetIntrinsicOperation.WaitVBlank;

        private bool MaybeStatementContainsFrameBoundary(Maybe<StatementSyntax> statement) =>
            statement.HasValue && StatementContainsFrameBoundary(statement.Value);

        private bool MaybeExpressionContainsFrameBoundary(Maybe<ExpressionSyntax> expression) =>
            expression.HasValue && ExpressionContainsFrameBoundary(expression.Value);

        private bool MaybeBlockContainsFrameBoundary(Maybe<BlockSyntax> block) =>
            block.HasValue && BlockContainsFrameBoundary(block.Value);

        private bool LValueContainsFrameBoundary(LValue lValue) =>
            lValue switch
            {
                IdentifierLValue => false,
                PointerDerefLValue pointer => ExpressionContainsFrameBoundary(pointer.Expression),
                IndexLValue index => ExpressionContainsFrameBoundary(index.Index),
                MemberAccessLValue member => ExpressionContainsFrameBoundary(member.MemberAccess),
                _ => false,
            };

    }
}
