namespace RetroSharp.Sdk;

using System.Collections.Immutable;
using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// What a backend lends <see cref="Statements{TWord, TLoop}"/> beyond the condition jumps: the
/// statements whose body is its own, and the few places where the two CPUs differ in how a loop
/// keeps what the code before it left. <typeparamref name="TLoop"/> is what a loop head hands
/// back to its jumps (a bank marker on the NES, the element address HL is assumed to hold on the Z80
/// family).
/// </summary>
internal interface IStatementPort<TWord, TLoop> : IExpressionPort<TWord>
{
    void EmitExpressionStatement(ExpressionStatementSyntax statement);

    ICallExpansion CallExpansion { get; }

    /// <summary>Emits the increment of a <c>for</c>, which a backend may lower to a single step.</summary>
    void EmitForIncrement(AssignmentSyntax increment);

    /// <summary>Places the label a loop jumps back to; <paramref name="testsAtHead"/> when the head tests the condition.</summary>
    TLoop BeginLoop(string head, bool testsAtHead);

    /// <summary>After the head condition is emitted: the loop keeps its head assumption or drops it.</summary>
    TLoop SettleLoopHead(TLoop loop) => loop;

    /// <summary>Before each jump back to the head, and before <c>continue</c>.</summary>
    void HoldLoopHead(TLoop loop)
    {
    }

    /// <summary>After the jump back of a loop.</summary>
    void EndLoop(TLoop loop)
    {
    }

    /// <summary>Emits the jump to <paramref name="falseLabel"/> when the condition of an <c>if</c> fails.</summary>
    void EmitIfFalse(ExpressionSyntax condition, string falseLabel);

    /// <summary>A return target entered from the target's own code assumes nothing about what the CPU holds.</summary>
    void ForgetEntryAssumptions()
    {
    }

    /// <summary>Places the label returns jump forward to.</summary>
    void PlaceReturnLabel(string label) => Place(label);

    /// <summary>
    /// Intercepts a call that passes text to a sink (#3404), emitting its children through <paramref name="emit"/>
    /// when handled; returns <see langword="false"/> to emit in the shared default order
    /// (<see cref="TextSinkCallEmission.Emit"/>).
    /// </summary>
    bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action<BlockSyntax> emit);
}

/// <summary>
/// Shared emission order for <see cref="TextSinkCallSyntax"/>: <c>Begin</c>, each part in order, then <c>Call</c>.
/// Used both as the default when no backend extension intercepts a sink call and by library print emitters.
/// </summary>
public static class TextSinkCallEmission
{
    public static void Emit(TextSinkCallSyntax call, Action<BlockSyntax> emit)
    {
        emit(call.Begin);
        foreach (var part in call.Parts)
        {
            emit(part);
        }

        emit(call.Call);
    }
}

/// <summary>
/// The statements of a function body, written once for every CPU: the block walk, scopes, <c>if</c>,
/// <c>while</c>, <c>do</c>, <c>for</c>, <c>break</c>, <c>continue</c> and <c>return</c> with the cleanup of the
/// transient captures they jump out of, and the loop and return targets they jump to.
/// </summary>
internal sealed class Statements<TWord, TLoop>(
    IStatementPort<TWord, TLoop> port,
    LocalScopes scopes,
    LocalDeclarations declarations,
    TransientCaptures transientCaptures,
    ConditionJumps<TWord> conditionJumps)
{
    // Head: what the loop's head hands back (on the Z80 family, the element address HL is assumed to
    // hold), which every jump to ContinueLabel holds again (#1374).
    private readonly record struct LoopTarget(string BreakLabel, string ContinueLabel, int TransientDepth, TLoop Head);

    // Where the returns of a block go. Jumped says that one of them jumps there: a block none of whose returns does
    // ends where its code ends, with no label, so what the code after it knows of the registers stays known.
    private sealed record ReturnTarget(string Label, int TransientDepth)
    {
        public bool Jumped { get; set; }
    }

    private readonly Stack<LoopTarget> loopTargets = [];
    private readonly Stack<ReturnTarget> returnTargets = [];
    private readonly Stack<LivenessFrame?> livenessFrames = [];
    private int nextOwnerHandle;

    private sealed class LivenessFrame(int bindingCount)
    {
        public int[] OwnerHandles { get; } = new int[bindingCount];

        public bool[] Released { get; } = new bool[bindingCount];

        public Stack<ImmutableHashSet<int>> PendingUnions { get; } = new([LocalLiveness.EmptyLive]);
    }

    /// <summary>How many loops enclose the statement being emitted.</summary>
    public int LoopDepth => loopTargets.Count;

    // How many while, do and for statements, and ifs no constant decides, enclose the statement being emitted.
    private int branchDepth;

    /// <summary>
    /// Whether the statement being emitted is in setup position: reached from the top level of Main through blocks,
    /// scopes, the arms of ifs a constant decides and statement-helper expansions only, as the SDK library's static setup walks it, which draws the
    /// resource calls there; anywhere else a tilemap_set runs at run time, and static setup refuses the other resource
    /// calls.
    /// </summary>
    public bool IsSetupPosition => branchDepth == 0;

    public void EmitBlockWithReturnTarget(BlockSyntax block, string labelPrefix)
    {
        var enteredFromTarget = returnTargets.Count == 0;
        if (enteredFromTarget)
        {
            port.ForgetEntryAssumptions();
        }

        var analysis = LocalLiveness.AnalyzeBlock(block, declarations.Functions, trackTopLevel: !scopes.IsProgramLifetime);
        var frame = analysis.BindingCount > 0 ? new LivenessFrame(analysis.BindingCount) : null;
        var target = new ReturnTarget(port.CreateLabel(labelPrefix), transientCaptures.Count);
        returnTargets.Push(target);
        livenessFrames.Push(frame);
        try
        {
            EmitBlock(block, analysis.Root, target.TransientDepth);
        }
        finally
        {
            livenessFrames.Pop();
            returnTargets.Pop();
            transientCaptures.RestoreDepth(target.TransientDepth);
        }

        if (target.Jumped)
        {
            port.PlaceReturnLabel(target.Label);
        }

        if (enteredFromTarget)
        {
            port.ForgetEntryAssumptions();
        }
    }

    public void EmitBoundArguments(BoundArgumentsExpressionSyntax bound, Action<ExpressionSyntax> emitValue)
    {
        scopes.PushBlockScope();
        var analysis = LocalLiveness.AnalyzeBoundArguments(bound.Bindings, bound.Expression, declarations.Functions);
        var frame = analysis.BindingCount > 0 ? new LivenessFrame(analysis.BindingCount) : null;
        livenessFrames.Push(frame);
        try
        {
            EmitBlock(new BlockSyntax([.. bound.Bindings]), analysis.Root);
            SyncLiveness(analysis.LiveAfterBindings);
            emitValue(bound.Expression);
        }
        finally
        {
            livenessFrames.Pop();
            scopes.PopScope();
        }
    }

    private bool EmitBlock(BlockSyntax block, LocalLiveness.BlockPlan? plan, int? terminalReturnFallthroughDepth = null)
    {
        for (var index = 0; index < block.Statements.Count; index++)
        {
            var statement = block.Statements[index];
            if (index == block.Statements.Count - 1
                && terminalReturnFallthroughDepth.HasValue
                && statement is ReturnSyntax { Expression.HasNoValue: true }
                && transientCaptures.Count == terminalReturnFallthroughDepth.Value)
            {
                return true;
            }

            var childPlan = plan is not null ? plan.Children[index] : null;
            if (LanguageFrontend.IsElementIndexCapture(statement, out var capture))
            {
                EmitWithOwner(childPlan as LocalLiveness.DeclarationPlan, () => declarations.EmitElementIndexCapture(capture, block.Statements.Skip(index + 1).ToList()));
                SyncAfterStatement(plan, index);
                continue;
            }

            var liveAfter = plan is not null ? plan.LiveAfter[index] : LocalLiveness.EmptyLive;
            if (EmitStatement(statement, childPlan, liveAfter))
            {
                return true;
            }

            SyncAfterStatement(plan, index);
        }

        return false;
    }

    private bool EmitStatement(StatementSyntax statement, LocalLiveness.StatementPlan? plan, ImmutableHashSet<int> liveAfter)
    {
        // An if a constant decides is no branch: the arm it takes, the one emitted, stands where the if does, as static
        // setup walks it (#2391).
        var entersBranch = statement is WhileSyntax or DoWhileSyntax or RangeForSyntax or ForSyntax
            || (statement is IfElseSyntax ifElse && LanguageFrontend.ConstantCondition(ifElse.Condition) is null);
        if (entersBranch)
        {
            branchDepth++;
        }

        try
        {
            return EmitStatementCore(statement, plan, liveAfter);
        }
        finally
        {
            if (entersBranch)
            {
                branchDepth--;
            }
        }
    }

    private bool EmitStatementCore(StatementSyntax statement, LocalLiveness.StatementPlan? plan, ImmutableHashSet<int> liveAfter)
    {
        switch (statement)
        {
            case TextSinkCallSyntax textSinkCall:
                return EmitTextSinkCall(textSinkCall, plan as LocalLiveness.BlockPlan);
            case BlockSyntax nestedBlock:
                return EmitNestedBlock(nestedBlock, plan as LocalLiveness.BlockPlan);
            case DeclarationSyntax declaration:
                if (declaration.IsTransient)
                {
                    transientCaptures.Capture(declaration);
                }
                else
                {
                    EmitWithOwner(plan as LocalLiveness.DeclarationPlan, () => declarations.Emit(declaration));
                }
                return false;
            case TransientReleaseSyntax release:
                transientCaptures.Release(release.Capture);
                return false;
            case ExpressionStatementSyntax expressionStatement:
                port.EmitExpressionStatement(expressionStatement);
                return false;
            case WhileSyntax whileSyntax:
                EmitWhile(whileSyntax, plan as LocalLiveness.WhilePlan, liveAfter);
                return false;
            case DoWhileSyntax doWhileSyntax:
                EmitDoWhile(doWhileSyntax, plan as LocalLiveness.DoWhilePlan, liveAfter);
                return false;
            case RangeForSyntax rangeForSyntax:
                EmitFor(LanguageFrontend.NormalizeRangeFor(rangeForSyntax), plan as LocalLiveness.ForPlan, liveAfter);
                return false;
            case ForSyntax forSyntax:
                EmitFor(forSyntax, plan as LocalLiveness.ForPlan, liveAfter);
                return false;
            case IfElseSyntax ifElseSyntax:
                return EmitIf(ifElseSyntax, plan as LocalLiveness.IfPlan, liveAfter);
            case BreakSyntax:
                transientCaptures.EmitCleanup(loopTargets.Peek().TransientDepth);
                port.Jump(loopTargets.Peek().BreakLabel);
                return true;
            case ContinueSyntax:
                transientCaptures.EmitCleanup(loopTargets.Peek().TransientDepth);
                port.HoldLoopHead(loopTargets.Peek().Head);
                port.Jump(loopTargets.Peek().ContinueLabel);
                return true;
            case ReturnSyntax:
                if (returnTargets.Count == 0)
                {
                    throw new InternalCompilerError($"return has no active {port.TargetName} function target.");
                }

                var returnTarget = returnTargets.Peek();
                transientCaptures.EmitCleanup(returnTarget.TransientDepth);
                returnTarget.Jumped = true;
                port.Jump(returnTarget.Label);
                return true;
            default:
                throw new InternalCompilerError($"Unsupported {port.TargetName} statement '{statement.GetType().Name}'.");
        }
    }

    private bool EmitNestedBlock(BlockSyntax block, LocalLiveness.BlockPlan? plan)
    {
        scopes.PushBlockScope();
        try
        {
            return EmitBlock(block, plan);
        }
        finally
        {
            scopes.PopScope();
        }
    }

    // A call that passes text to a sink, a block of its own: the values it evaluates once, as a block's statements, then
    // its start, its parts and the call, which the port emits knowing which is which (#3404). None of them returns.
    private bool EmitTextSinkCall(TextSinkCallSyntax call, LocalLiveness.BlockPlan? plan)
    {
        scopes.PushBlockScope();
        try
        {
            var evaluatedCount = call.Statements.Count - call.PartCount - 2;
            for (var index = 0; index < evaluatedCount; index++)
            {
                var statement = call.Statements[index];
                var childPlan = plan is not null ? plan.Children[index] : null;
                var liveAfter = plan is not null ? plan.LiveAfter[index] : LocalLiveness.EmptyLive;
                EmitStatement(statement, childPlan, liveAfter);
                SyncAfterStatement(plan, index);
            }

            var childIndex = evaluatedCount;
            void EmitChild(BlockSyntax child)
            {
                var index = childIndex++;
                EmitNestedBlock(child, plan is not null ? plan.Children[index] as LocalLiveness.BlockPlan : null);
                SyncAfterStatement(plan, index);
            }

            if (!port.TryEmitTextSinkCall(call, EmitChild))
            {
                TextSinkCallEmission.Emit(call, EmitChild);
            }
            return false;
        }
        finally
        {
            scopes.PopScope();
        }
    }

    private void EmitLoopBody(BlockSyntax body, LocalLiveness.BlockPlan? plan, string endLabel, string continueLabel, TLoop head)
    {
        loopTargets.Push(new LoopTarget(endLabel, continueLabel, transientCaptures.Count, head));
        try
        {
            EmitNestedBlock(body, plan);
        }
        finally
        {
            loopTargets.Pop();
        }
    }

    private void EmitWhile(WhileSyntax whileSyntax, LocalLiveness.WhilePlan? plan, ImmutableHashSet<int> liveAfter)
    {
        if (LanguageFrontend.ConstantCondition(whileSyntax.Condition) == false)
        {
            return;
        }

        var startLabel = port.CreateLabel("while_start");
        var endLabel = port.CreateLabel("while_end");
        var loop = port.BeginLoop(startLabel, testsAtHead: true);
        conditionJumps.Emit(whileSyntax.Condition, endLabel, jumpWhenTrue: false);
        loop = port.SettleLoopHead(loop);
        if (plan is not null)
        {
            PushPending(plan.LoopHead.Union(liveAfter));
            SyncLiveness(plan.BodyIn);
        }

        try
        {
            EmitLoopBody(whileSyntax.Body, plan?.BodyPlan, endLabel, startLabel, loop);
        }
        finally
        {
            if (plan is not null)
            {
                PopPending();
            }
        }

        port.HoldLoopHead(loop);
        port.Jump(startLabel);
        port.EndLoop(loop);
        port.Place(endLabel);
    }

    private void EmitDoWhile(DoWhileSyntax doWhileSyntax, LocalLiveness.DoWhilePlan? plan, ImmutableHashSet<int> liveAfter)
    {
        var startLabel = port.CreateLabel("do_start");
        var continueLabel = port.CreateLabel("do_continue");
        var endLabel = port.CreateLabel("do_end");

        var loop = port.BeginLoop(startLabel, testsAtHead: false);
        if (plan is not null)
        {
            PushPending(plan.ContinueLive.Union(liveAfter));
            SyncLiveness(plan.BodyIn);
        }

        try
        {
            EmitLoopBody(doWhileSyntax.Body, plan?.BodyPlan, endLabel, continueLabel, loop);
        }
        finally
        {
            if (plan is not null)
            {
                PopPending();
            }
        }

        if (plan is not null)
        {
            SyncLiveness(plan.ContinueLive);
        }

        port.Place(continueLabel);
        conditionJumps.Emit(doWhileSyntax.Condition, endLabel, jumpWhenTrue: false);
        port.Jump(startLabel);
        port.EndLoop(loop);
        port.Place(endLabel);
    }

    private void EmitFor(ForSyntax forSyntax, LocalLiveness.ForPlan? plan, ImmutableHashSet<int> liveAfter)
    {
        scopes.PushBlockScope();
        try
        {
            if (forSyntax.Initializer.HasValue)
            {
                EmitStatement(forSyntax.Initializer.Value, plan?.Initializer, plan?.AfterInit ?? LocalLiveness.EmptyLive);
                if (plan is not null)
                {
                    SyncLiveness(plan.AfterInit);
                }
            }

            // The condition is tested after each pass, where a taken jump goes back to the body, so a
            // pass costs no jump of its own; entry jumps to the test unless the condition holds then.
            var startLabel = port.CreateLabel("for_start");
            var continueLabel = port.CreateLabel("for_continue");
            var conditionLabel = port.CreateLabel("for_condition");
            var endLabel = port.CreateLabel("for_end");

            var testsOnEntry = forSyntax.Condition.HasValue && !LanguageFrontend.ForConditionHoldsOnEntry(forSyntax);
            if (testsOnEntry)
            {
                port.Jump(conditionLabel);
            }

            var loop = port.BeginLoop(startLabel, testsAtHead: false);
            port.CallExpansion.EnterForBody(forSyntax);
            if (plan is not null)
            {
                PushPending(plan.ContinueLive.Union(liveAfter));
                SyncLiveness(plan.BodyIn);
            }

            try
            {
                EmitLoopBody(forSyntax.Body, plan?.BodyPlan, endLabel, continueLabel, loop);
            }
            finally
            {
                if (plan is not null)
                {
                    PopPending();
                }
            }

            port.CallExpansion.LeaveForBody();
            if (plan is not null)
            {
                SyncLiveness(plan.ContinueLive);
            }

            port.Place(continueLabel);
            if (forSyntax.Increment.HasValue)
            {
                EmitForIncrementValue(forSyntax.Increment.Value);
            }

            // The test follows the increment directly unless entry jumps to it, so code there may still
            // rely on what the increment left, such as A holding the loop variable.
            if (testsOnEntry)
            {
                port.Place(conditionLabel);
            }

            if (forSyntax.Condition.HasValue)
            {
                conditionJumps.Emit(forSyntax.Condition.Value, startLabel, jumpWhenTrue: true);
            }
            else
            {
                port.Jump(startLabel);
            }

            port.EndLoop(loop);
            port.Place(endLabel);
        }
        finally
        {
            scopes.PopScope();
        }
    }

    private void EmitForIncrementValue(ExpressionSyntax value)
    {
        if (value is BoundArgumentsExpressionSyntax bound)
        {
            port.EmitBoundArguments(bound, EmitForIncrementValue);
            return;
        }

        if (value is not AssignmentSyntax increment)
        {
            throw new InternalCompilerError($"Unsupported {port.TargetName} for increment '{value.GetType().Name}'.");
        }

        port.EmitForIncrement(increment);
    }

    private bool EmitIf(IfElseSyntax ifElseSyntax, LocalLiveness.IfPlan? plan, ImmutableHashSet<int> liveAfter)
    {
        if (LanguageFrontend.ConstantCondition(ifElseSyntax.Condition) is { } taken)
        {
            // Emit only the arm a compile-time condition selects.
            return taken
                ? EmitNestedBlock(ifElseSyntax.ThenBlock, plan?.ThenPlan)
                : ifElseSyntax.ElseBlock.HasValue && EmitNestedBlock(ifElseSyntax.ElseBlock.Value, plan?.ElsePlan);
        }

        var falseLabel = port.CreateLabel("if_false");
        var endLabel = port.CreateLabel("if_end");

        port.EmitIfFalse(ifElseSyntax.Condition, falseLabel);
        bool thenTerminates;
        if (plan is not null)
        {
            PushPending(plan.ElseIn.Union(liveAfter));
            SyncLiveness(plan.ThenIn);
        }

        try
        {
            thenTerminates = EmitNestedBlock(ifElseSyntax.ThenBlock, plan?.ThenPlan);
        }
        finally
        {
            if (plan is not null)
            {
                PopPending();
            }
        }

        if (!ifElseSyntax.ElseBlock.HasValue)
        {
            port.Place(falseLabel);
            return false;
        }

        if (!thenTerminates)
        {
            port.Jump(endLabel);
        }

        port.Place(falseLabel);
        bool elseTerminates;
        if (plan is not null)
        {
            PushPending(liveAfter);
            SyncLiveness(plan.ElseIn);
        }

        try
        {
            elseTerminates = EmitNestedBlock(ifElseSyntax.ElseBlock.Value, plan?.ElsePlan);
        }
        finally
        {
            if (plan is not null)
            {
                PopPending();
            }
        }

        port.Place(endLabel);
        return thenTerminates && elseTerminates;
    }

    private void EmitWithOwner(LocalLiveness.DeclarationPlan? declPlan, Action emit)
    {
        if (declPlan is null || !livenessFrames.TryPeek(out var frame) || frame is null)
        {
            emit();
            return;
        }

        var handle = ++nextOwnerHandle;
        frame.OwnerHandles[declPlan.BindingId] = handle;
        scopes.Storage.BeginOwner(handle);
        try
        {
            emit();
        }
        finally
        {
            scopes.Storage.EndOwner();
        }
    }

    private void PushPending(ImmutableHashSet<int> additional)
    {
        if (livenessFrames.TryPeek(out var frame) && frame is not null)
        {
            frame.PendingUnions.Push(frame.PendingUnions.Peek().Union(additional));
        }
    }

    private void PopPending()
    {
        if (livenessFrames.TryPeek(out var frame) && frame is not null)
        {
            frame.PendingUnions.Pop();
        }
    }

    private void SyncAfterStatement(LocalLiveness.BlockPlan? plan, int index)
    {
        if (plan is not null)
        {
            SyncLiveness(plan.LiveAfter[index]);
        }
    }

    private void SyncLiveness(ImmutableHashSet<int> targetLive)
    {
        if (!livenessFrames.TryPeek(out var frame) || frame is null)
        {
            return;
        }

        var pending = frame.PendingUnions.Peek();
        var storage = scopes.Storage;
        for (var id = 0; id < frame.OwnerHandles.Length; id++)
        {
            var handle = frame.OwnerHandles[id];
            if (handle == 0)
            {
                continue;
            }

            if (targetLive.Contains(id))
            {
                storage.SetOwnerLive(handle, true);
            }
            else if (!frame.Released[id])
            {
                if (!pending.Contains(id))
                {
                    storage.ReleaseOwner(handle);
                    frame.Released[id] = true;
                }
                else
                {
                    storage.SetOwnerLive(handle, false);
                }
            }
        }
    }
}
