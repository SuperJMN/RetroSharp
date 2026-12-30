namespace RetroSharp.Sdk.Portable2D;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// The one walk over a main block and the user functions it inlines, for what is read from the program whole: the
// operations a program holds, its frame budgets, and its hardware sprite placement plan, each of which says what to do
// with an operation the walk reads, and how the passes of a loop and the arms of an if combine. What a call does is
// read by DrawOf, from the call alone, which a target also asks at each call it emits (Sdk2DCallReader):
// the sprite placement walk (followsEmission: true, SkipUnreachableStatements: true) keys every draw by Sdk2DCallSite
// and every non-constant if/else branch by Sdk2DBranchSite, and emission reads the planned slots and sharing branches
// directly from SpritePlacementPlan.
public static partial class Portable2DAnalysis
{
    private abstract class Traversal
    {
        private readonly Dictionary<string, string> runtimeLocals = new(StringComparer.Ordinal);

        // A walk that follows emission reads, as the emitter does, only the arm a constant condition selects, also
        // once an inlined call's arguments are in place; any other walk reads every arm of the program it is given, so
        // it holds at least what a target that emits the helper once for every call emits.
        protected Traversal(
            ProgramFunctions functions,
            Target2DCapabilities capabilities,
            Sdk2DCollectionOptions options,
            bool followsEmission)
        {
            Functions = functions;
            Capabilities = capabilities;
            Options = options;
            ResourceDeclarations = options.ResourceDeclarations;
            FollowsEmission = followsEmission;
        }

        protected bool FollowsEmission { get; }

        protected ProgramFunctions Functions { get; }

        protected Target2DCapabilities Capabilities { get; }

        protected Sdk2DCollectionOptions Options { get; }

        private SdkResourceDeclarationRegistry ResourceDeclarations { get; }

        // The name a sprite resource has in the source, for diagnostics.
        protected string SpriteName(string spriteId) =>
            ResourceDeclarations.TryResolveHandle(spriteId, out var handle) ? handle.Name : spriteId;

        // The expansions around the statement being read, which name the site of each call the walk reads.
        protected Sdk2DCallSites Sites { get; } = new();

        private PluginOperandScope OperandScope(FunctionCall call) =>
            new(Functions, Options.TargetIntrinsics!, ResourceDeclarations, runtimeLocals, Sites.Of(call));

        // A library may guard an optional operation with a compile-time capability
        // (e.g. ChangedBox). Resolve it after folding. Authored calls are always
        // checked, even inside a constant-false arm.
        private bool Deferred(FunctionSyntax function) =>
            Options.BeforeFolding && function.Span.Document is { IsLibrary: true } &&
            TargetAttributeReader.StringArgument(function, "intrinsic") is { } id && !Options.TargetIntrinsics!.TryResolve(id, out _);

        // An extern call reached as a statement or value (before any 2D operation it produces).
        protected virtual void OnExternCall(FunctionSyntax function, FunctionCall call)
        {
        }

        protected virtual void FrameBoundary() { }

        // An operation a call produces, in the order the walk reaches it.
        protected abstract void VisitDraw(SpriteDraw operation);

        // A Portable2D camera setup or placement call, in the order the walk reaches it.
        protected virtual void CameraOperation(SdkCameraOperation operation)
        {
        }

        // A Portable2D world or camera collision query, in the order the walk reaches it.
        protected virtual void CollisionOperation(SdkCollisionOperation operation)
        {
        }

        // A Portable2D tile-change or collectible operation, in the order the walk reaches it.
        protected virtual void TileChangeOperation(SdkTileChangeOperation operation)
        {
        }

        // An Animation.Pose call, which its clip's art accepts or refuses once the target has read it.
        protected virtual void AnimationPose(ResolvedTargetIntrinsicCall pose)
        {
        }

        // A continue statement, which starts the next pass of the innermost loop.
        protected virtual void ContinuePass()
        {
        }

        // A return statement, which leaves the user function being walked.
        protected virtual void ReturnFromCall()
        {
        }

        // A break statement, which leaves the innermost enclosing loop.
        protected virtual void BreakLoop()
        {
        }

        // The body of a while or do-while loop, given with the loop, whose condition the walk reads apart: before the
        // body for a while, after it for a do-while.
        protected abstract void LoopBody(StatementSyntax loop, BlockSyntax body);

        // The body of a while or do-while loop with its static entry/exit bounds.
        protected virtual void LoopBody(StatementSyntax loop, BlockSyntax body, bool runsAtLeastOnce, bool canExitOnCondition, int? constantIterations) =>
            LoopBody(loop, body);

        // The body and the increment of a for loop, once its initializer and condition are walked.
        protected abstract void ForBody(ForSyntax loop);

        // The arms of an if the walk does not prune; true when both leave the enclosing block.
        protected abstract bool Arms(IfElseSyntax branch);

        public void WalkBlock(BlockSyntax block)
        {
            _ = Block(block);
        }

        // True when the block leaves its enclosing block, which only a walk that skips unreachable statements
        // observes; it stops at that statement.
        protected virtual bool Block(BlockSyntax block)
        {
            if (!Options.SkipUnreachableStatements)
            {
                foreach (var statement in block.Statements)
                {
                    _ = Statement(statement);
                }

                return false;
            }

            foreach (var statement in block.Statements)
            {
                if (Statement(statement))
                {
                    return true;
                }
            }

            return false;
        }

        private bool Statement(StatementSyntax statement)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    return Block(nestedBlock);
                case DeclarationSyntax declaration:
                    runtimeLocals[declaration.Name] = Options.AuthoredLocals.GetValueOrDefault(declaration.Name, declaration.Name);
                    if (declaration.ArrayLength.HasValue)
                    {
                        Expression(declaration.ArrayLength.Value);
                    }

                    if (declaration.Initialization.HasValue)
                    {
                        Expression(declaration.Initialization.Value);
                    }

                    break;
                case ExpressionStatementSyntax { Expression: FunctionCall call }:
                    Call(call);
                    break;
                case ExpressionStatementSyntax { Expression: AssignmentSyntax assignment }:
                    if (assignment.Left is IndexLValue index)
                    {
                        Expression(index.Index);
                    }
                    else if (assignment.Left is MemberAccessLValue member)
                    {
                        Expression(member.MemberAccess);
                    }

                    Expression(assignment.Right);
                    break;
                case WhileSyntax loop:
                    Expression(loop.Condition);
                    if ((!Options.SkipUnreachableStatements || !IsConstantFalse(loop.Condition))
                        && !(FollowsEmission && LanguageFrontend.ConstantCondition(loop.Condition) == false))
                    {
                        var alwaysTrue = FollowsEmission && LanguageFrontend.ConstantCondition(loop.Condition) == true;
                        LoopBody(loop, loop.Body, runsAtLeastOnce: alwaysTrue, canExitOnCondition: !alwaysTrue, constantIterations: null);
                    }

                    break;
                case DoWhileSyntax loop:
                {
                    var constantCondition = FollowsEmission ? LanguageFrontend.ConstantCondition(loop.Condition) : null;
                    LoopBody(
                        loop,
                        loop.Body,
                        runsAtLeastOnce: true,
                        canExitOnCondition: constantCondition != true,
                        constantIterations: constantCondition == false ? 1 : null);
                    Expression(loop.Condition);
                    break;
                }
                case RangeForSyntax loop:
                    return Statement(LanguageFrontend.NormalizeRangeFor(loop));
                case ForSyntax loop:
                    if (loop.Initializer.HasValue)
                    {
                        _ = Statement(loop.Initializer.Value);
                    }

                    if (loop.Condition.HasValue)
                    {
                        Expression(loop.Condition.Value);
                    }

                    ForBody(loop);
                    break;
                case IfElseSyntax branch:
                    Expression(branch.Condition);
                    if (FollowsEmission && LanguageFrontend.ConstantCondition(branch.Condition) is { } taken)
                    {
                        return taken
                            ? Block(branch.ThenBlock)
                            : branch.ElseBlock.HasValue && Block(branch.ElseBlock.Value);
                    }

                    return Arms(branch);
                case ContinueSyntax:
                    ContinuePass();
                    return Options.SkipUnreachableStatements;
                case ReturnSyntax:
                    ReturnFromCall();
                    return Options.SkipUnreachableStatements;
                case BreakSyntax:
                    BreakLoop();
                    return Options.SkipUnreachableStatements;
            }

            return false;
        }

        private static bool IsConstantFalse(ExpressionSyntax expression) =>
            expression is IdentifierSyntax { Identifier: "false" }
            || SdkCallReader.TryConstValue(expression, out var value) && value == 0;

        protected void Expression(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case FunctionCall call:
                    ValueCall(call);
                    break;
                case NamedArgumentSyntax namedArgument:
                    Expression(namedArgument.Expression);
                    break;
                case ArrayInitializerSyntax arrayInitializer:
                    foreach (var element in arrayInitializer.Elements)
                    {
                        Expression(element);
                    }

                    break;
                case StructInitializerSyntax structInitializer:
                    foreach (var field in structInitializer.Fields)
                    {
                        Expression(field.Expression);
                    }

                    break;
                case BinaryExpressionSyntax binary:
                    Expression(binary.Left);
                    Expression(binary.Right);
                    break;
                case UnaryExpressionSyntax unary:
                    Expression(unary.Operand);
                    break;
                case ConditionalExpressionSyntax conditional:
                    Expression(conditional.Condition);
                    Expression(conditional.WhenTrue);
                    Expression(conditional.WhenFalse);
                    break;
                case CastSyntax cast:
                    Expression(cast.Expression);
                    break;
                case IndexExpressionSyntax indexExpression:
                    Expression(indexExpression.Index);
                    break;
                case TransientCaptureExpressionSyntax capture:
                    foreach (var declaration in capture.Captures)
                    {
                        if (declaration.ArrayLength.HasValue)
                        {
                            Expression(declaration.ArrayLength.Value);
                        }

                        if (declaration.Initialization.HasValue)
                        {
                            Expression(declaration.Initialization.Value);
                        }
                    }

                    Expression(capture.Expression);
                    break;
                case BoundArgumentsExpressionSyntax bound:
                    WalkBlock(new BlockSyntax([.. bound.Bindings]));
                    Expression(bound.Expression);
                    break;
                case IdentifierSyntax or ConstantSyntax:
                    break;
                default:
                    // Any other form runs the calls it holds where they stand, a shared body's among them (#3819).
                    foreach (var held in SdkOutermostCalls.In(expression))
                    {
                        ValueCall(held);
                    }

                    break;
            }
        }

        private ResolvedTargetIntrinsicCall ResolveCall(FunctionSyntax function, FunctionCall call, PluginOperandScope scope)
        {
            var resolved = TargetIntrinsicResolver.ResolveCall(function, call, scope.TargetIntrinsics, scope.ResourceDeclarations, scope.RuntimeLocals);
            if (Options.WithoutScene) Portable2DChecks.RequireScene(resolved);
            return resolved;
        }

        // The setup walk binds tile edits even in statement arguments. When no scene was
        // declared the emission walk also checks those arguments for queries and camera calls.
        private bool CheckStatementArguments => Options.WithoutScene || (!FollowsEmission && !Options.SkipUnreachableStatements);

        // A call standing as a statement of its own. A setup or 2D operation normally reads its
        // own operands. A user function reads its arguments where it evaluates them (UserFunction).
        private void Call(FunctionCall call)
        {
            Functions.TryGetValue(call.Name, out var function);
            if (function is not null
                && SdkResourceDeclarationResolver.RuntimeOperands(function, ResourceDeclarations) is { } operands)
            {
                if (operands.Count != 0)
                {
                    Options.RuntimeWrites?.Add(call);
                    if (CheckStatementArguments) Arguments(call);
                }

                return;
            }

            // An intrinsic that answers a value, called as a statement of its own, runs as that value, which is dropped.
            if (function is { IsExtern: true } && function.Type != "void")
            {
                ValueCall(call);
                return;
            }

            if (Options.TargetIntrinsics is not null && function is { IsExtern: true })
            {
                if (Deferred(function)) return;
                OnExternCall(function, call);
                var scope = OperandScope(call);
                var resolved = ResolveCall(function, call, scope);
                if (resolved.Descriptor.BuiltInOperation == TargetIntrinsicOperation.WaitVBlank)
                {
                    FrameBoundary();
                }
                else if (DrawOf(resolved, call, scope.Site) is { } operation)
                {
                    VisitDraw(operation);
                }
                else if (CameraOperationOf(resolved, call, scope.Site, Capabilities) is { } cameraOperation)
                {
                    CameraOperation(cameraOperation);
                }

                if (CheckStatementArguments) Arguments(call);
                return;
            }

            if (function is { IsExtern: false })
            {
                UserFunction(call, function);
                return;
            }

            Arguments(call);
        }

        // A call inside an expression. A user value helper is walked as its function is emitted; any other
        // call walks its arguments, after the operation an SDK 2D one produces.
        private void ValueCall(FunctionCall call)
        {
            if (Functions.TryGetValue(call.Name, out var function) && !function.IsExtern)
            {
                UserValueFunction(call, function);
                return;
            }

            if (Options.TargetIntrinsics is not null && function is not null)
            {
                if (function.IsExtern)
                {
                    if (Deferred(function)) return;
                    OnExternCall(function, call);
                }

                var scope = OperandScope(call);
                var resolved = ResolveCall(function, call, scope);
                if (CollisionOperationOf(resolved, call, scope) is { } collisionOperation)
                {
                    CollisionOperation(collisionOperation);
                }
                else if (TileChangeOperationOf(resolved, call, scope.Site) is { } tileChangeOperation)
                {
                    TileChangeOperation(tileChangeOperation);
                }
                else if (SdkSpriteOperations.IsPose(resolved.Descriptor))
                {
                    AnimationPose(resolved);
                }
            }

            Arguments(call);
        }

        protected void Arguments(FunctionCall call)
        {
            foreach (var parameter in call.Parameters)
            {
                Expression(parameter);
            }
        }

        // A user function called inside an expression, inlined: the expression it returns is walked where the call stands.
        protected virtual void UserValueFunction(FunctionCall call, FunctionSyntax function)
        {
            Expression(LanguageFrontend.ExpandValueHelper(function, call, Functions));
        }

        // A user function called as a statement, inlined: its body is walked where the call stands, with each argument
        // where the expansion puts it, which is where the targets evaluate it (#1381).
        protected virtual void UserFunction(FunctionCall call, FunctionSyntax function)
        {
            Sites.EnterExpandedCall(call);
            try
            {
                WalkBlock(LanguageFrontend.ExpandStatementHelper(function, call, Functions));
            }
            finally
            {
                Sites.Leave();
            }
        }
    }

    // The frame and placement walks and Sdk2DCallReader classify the same resolved draw here.
    private static SpriteDraw? DrawOf(
        ResolvedTargetIntrinsicCall resolved,
        FunctionCall call,
        Sdk2DCallSite site) =>
        resolved.Descriptor.IsPluginOperation && IsPluginSpriteDrawDescriptor(resolved.Descriptor)
            ? ReadSpriteDraw(resolved) with { Span = call.Span, Site = site }
            : null;

    private static SdkCameraOperation? CameraOperationOf(ResolvedTargetIntrinsicCall resolved, FunctionCall call, Sdk2DCallSite site, Target2DCapabilities capabilities)
    {
        if (!SdkCameraOperations.TryClassify(resolved.Descriptor, out var kind))
        {
            return null;
        }

        SdkCameraOperation? operation = kind switch
        {
            SdkCameraOperationKind.Init => ReadCameraInit(resolved),
            SdkCameraOperationKind.SetPosition => ReadSetCameraPosition(call, resolved.Invocation.Target),
            SdkCameraOperationKind.Apply => ReadApplyCamera(call, capabilities.ScrollAxes),
            _ => null,
        };
        return operation is null ? null : operation with { Span = call.Span, Site = site };
    }

    private static SdkCollisionOperation? CollisionOperationOf(ResolvedTargetIntrinsicCall resolved, FunctionCall call, PluginOperandScope scope)
    {
        if (!SdkCollisionOperations.TryClassify(resolved.Descriptor, out var kind))
        {
            return null;
        }

        SdkCollisionOperation? operation = kind switch
        {
            SdkCollisionOperationKind.WorldRun or SdkCollisionOperationKind.WorldAabbTiles or SdkCollisionOperationKind.WorldAabbHitTop
                => ReadWorldAabb(resolved, scope, kind),
            SdkCollisionOperationKind.CameraAabbTiles => ReadCameraAabb(resolved, scope, hitTop: false),
            SdkCollisionOperationKind.CameraAabbHitTop => ReadCameraAabb(resolved, scope, hitTop: true),
            SdkCollisionOperationKind.WorldTileKindScan => ReadScanWorldTileKinds(resolved),
            SdkCollisionOperationKind.WorldTileFlagsAt => ReadWorldTileFlags(resolved),
            _ => null,
        };
        return operation is null ? null : operation with { Span = call.Span, Site = scope.Site };
    }

    /// <summary>Reads a Portable2D collision query call for target machine-extension lowering.</summary>
    public static SdkCollisionOperation ReadCollisionOperation(
        ResolvedTargetIntrinsicCall resolved,
        FunctionCall call,
        ProgramFunctions functions,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resources,
        Sdk2DCallSite site)
    {
        var scope = new PluginOperandScope(functions, intrinsics, resources, new Dictionary<string, string>(), site);
        return CollisionOperationOf(resolved, call, scope)
            ?? throw new InternalCompilerError($"SDK call '{call.Name}' is not a Portable2D collision operation.");
    }

    private static SdkTileChangeOperation? TileChangeOperationOf(ResolvedTargetIntrinsicCall resolved, FunctionCall call, Sdk2DCallSite site)
    {
        if (!SdkTileChangeOperations.TryClassify(resolved.Descriptor, out var kind))
        {
            return null;
        }

        SdkTileChangeOperation? operation = kind switch
        {
            SdkTileChangeOperationKind.WorldCollect => ReadCollectWorldTiles(resolved),
            SdkTileChangeOperationKind.ChangeCount => new SdkReadChangeListCall(SdkAabbQuery.DefaultWorldId, null, kind),
            SdkTileChangeOperationKind.ChangeCell or SdkTileChangeOperationKind.ChangeFlags or SdkTileChangeOperationKind.ChangeRow =>
                new SdkReadChangeListCall(SdkAabbQuery.DefaultWorldId, ReadByteExpression(resolved.RuntimeOperands.Single().Expression, resolved.Argument(0)),
                    kind),
            SdkTileChangeOperationKind.WorldSetTile => ReadSetWorldTile(resolved),
            SdkTileChangeOperationKind.WorldTileChange => ReadWorldTileChange(resolved),
            _ => null,
        };
        return operation is null ? null : operation with { Span = call.Span, Site = site };
    }

    /// <summary>Reads a Portable2D tile-change or collectible call for target machine-extension lowering.</summary>
    public static SdkTileChangeOperation ReadTileChangeOperation(
        ResolvedTargetIntrinsicCall resolved,
        FunctionCall call,
        Sdk2DCallSite site) =>
        TileChangeOperationOf(resolved, call, site)
            ?? throw new InternalCompilerError($"SDK call '{call.Name}' is not a Portable2D tile-change or collectible operation.");

    // The draw of an emitted call, classified in the same way as in the frame and placement walks.
    internal static SpriteDraw? DrawOf(
        FunctionCall call,
        Sdk2DCallSite site,
        ProgramFunctions functions,
        Sdk2DCollectionOptions options)
    {
        if (options.TargetIntrinsics is not { } targetIntrinsics || !functions.TryGetValue(call.Name, out var function) || !function.IsExtern)
        {
            return null;
        }

        // The frontend's walk of the whole program already refused a compile-time operand that names a runtime local.
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, options.ResourceDeclarations, new Dictionary<string, string>());
        return DrawOf(resolved, call, site);
    }

    // The band of a `for (u8 i = start; i < end; i += 1)` loop with constant bounds whose body
    // never writes i and cannot wrap past 255, so each pass selects its own band; null for any other loop.
    private static DrawBand? DrawBandOf(ForSyntax loop, int id, FunctionEffects effects)
    {
        if (ConstantByteLoop(loop, effects) is not { Step: 1, Iterations: >= 1 and <= 255 } counted)
        {
            return null;
        }

        return new DrawBand(
            new SdkByteExpression.Variable(new SdkStorageLocation.Local(counted.Name)),
            counted.Start,
            counted.Iterations,
            id);
    }

    // A counted u8 `for` loop with constant bounds whose body never writes its counter, by the program's fact (a call
    // writes the counter it takes by ref or as its receiver, however it is spelled), and whose progression cannot wrap
    // past 255; null for any other loop. Every consumer (frame-region summary, draw bands, zero-pass skip) reads this
    // one predicate so band counts and frame-region counts always agree.
    private static CountedLoop? ConstantByteLoop(ForSyntax loop, FunctionEffects effects)
    {
        if (CountedLoop.Of(loop, expression => SdkCallReader.IntegerValue(expression)) is not { Type: "u8" } counted)
        {
            return null;
        }

        if (counted.Iterations > 0 && (effects.AccessOf(loop.Body).MayWrite(counted.Name) || counted.Last + counted.Step > 255))
        {
            return null;
        }

        return counted;
    }
}
