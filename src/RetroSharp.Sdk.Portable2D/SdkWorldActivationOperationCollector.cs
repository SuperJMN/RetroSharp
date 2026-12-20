namespace RetroSharp.Sdk.Portable2D;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal static class SdkWorldActivationOperationCollector
{
    public static SdkWorldActivationProgram Collect(
        ProgramSyntax program,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        SdkWorldCatalog catalog)
    {
        var main = program.Functions.FirstOrDefault(LanguageFrontend.IsEntry);
        if (main is null)
        {
            return new SdkWorldActivationProgram(catalog, []);
        }

        var functions = LanguageFrontend.FunctionsByName(program);
        var mayBeShared = SdkSharedBodies.MayShare(functions, targetIntrinsics, resourceDeclarations);
        var collector = new Collector(
            functions,
            targetIntrinsics,
            resourceDeclarations,
            LanguageFrontend.AuthoredLocals(program.Declarations),
            mayBeShared);
        collector.CollectBlock(main.Block);
        return new SdkWorldActivationProgram(catalog, collector.Operations, collector.ShowsHeldWorld);
    }

    private sealed class Collector(
        ProgramFunctions functions,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyDictionary<string, string> authoredLocals,
        IReadOnlySet<string> mayBeShared)
    {
        private readonly List<SdkWorldActivationOperation> operations = [];

        // Each runtime local in scope, by its name in the lowered program, to its name as written.
        private readonly Dictionary<string, string> runtimeLocals = new(StringComparer.Ordinal);

        // Whether the code walked is emitted where it is written: outside every helper, or in a helper that no target
        // emits as a shared body. A helper that may be emitted once for all its calls, its arguments in slots, keeps
        // an arm only its arguments decide in what it emits (#2880).
        private bool expanded = true;

        public IReadOnlyList<SdkWorldActivationOperation> Operations => operations;

        public bool ShowsHeldWorld { get; private set; }

        public void CollectBlock(BlockSyntax block)
        {
            var inheritedIdentifiers = runtimeLocals.ToArray();
            try
            {
                CollectBlockCore(block);
            }
            finally
            {
                RestoreRuntimeIdentifiers(inheritedIdentifiers);
            }
        }

        private void CollectBlockCore(BlockSyntax block)
        {
            foreach (var statement in block.Statements)
            {
                CollectStatement(statement);
            }
        }

        private void CollectStatement(StatementSyntax statement)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    CollectBlock(nestedBlock);
                    break;
                case DeclarationSyntax declaration:
                    declaration.ArrayLength.Execute(CollectExpression);
                    declaration.Initialization.Execute(CollectExpression);
                    runtimeLocals[declaration.Name] = authoredLocals.GetValueOrDefault(declaration.Name, declaration.Name);
                    break;
                case ConstDeclarationSyntax constant:
                    CollectExpression(constant.Value);
                    break;
                case ExpressionStatementSyntax { Expression: FunctionCall call }:
                    CollectCall(call);
                    break;
                case ExpressionStatementSyntax { Expression: AssignmentSyntax assignment }:
                    CollectLValue(assignment.Left);
                    CollectExpression(assignment.Right);
                    break;
                case WhileSyntax loop:
                    CollectExpression(loop.Condition);
                    CollectBlock(loop.Body);
                    break;
                case DoWhileSyntax loop:
                    CollectBlock(loop.Body);
                    CollectExpression(loop.Condition);
                    break;
                case RangeForSyntax loop:
                    CollectStatement(LanguageFrontend.NormalizeRangeFor(loop));
                    break;
                case ForSyntax loop:
                    CollectFor(loop);
                    break;
                // A constant condition, such as the scene chain of an activation that names its scene (#3750), runs
                // only its taken arm, the one the targets emit.
                case IfElseSyntax branch when expanded && LanguageFrontend.ConstantCondition(branch.Condition) is { } taken:
                    if (taken)
                    {
                        CollectBlock(branch.ThenBlock);
                    }
                    else
                    {
                        branch.ElseBlock.Execute(CollectBlock);
                    }

                    break;
                case IfElseSyntax branch:
                    CollectExpression(branch.Condition);
                    CollectBlock(branch.ThenBlock);
                    branch.ElseBlock.Execute(CollectBlock);
                    break;
                case SwitchSyntax switchSyntax:
                    CollectExpression(switchSyntax.Subject);
                    foreach (var switchCase in switchSyntax.Cases)
                    {
                        CollectBlock(switchCase.Block);
                    }

                    switchSyntax.DefaultBlock.Execute(CollectBlock);
                    break;
                case ReturnSyntax returnSyntax:
                    returnSyntax.Expression.Execute(CollectExpression);
                    break;
            }
        }

        private void CollectFor(ForSyntax loop)
        {
            var inheritedIdentifiers = runtimeLocals.ToArray();
            try
            {
                loop.Initializer.Execute(CollectStatement);
                loop.Condition.Execute(CollectExpression);
                CollectBlock(loop.Body);
                loop.Increment.Execute(CollectExpression);
            }
            finally
            {
                RestoreRuntimeIdentifiers(inheritedIdentifiers);
            }
        }

        private void CollectCall(FunctionCall call)
        {
            if (IsResourceDeclarationCall(call))
            {
                return;
            }

            if (CollectTargetIntrinsic(call))
            {
                return;
            }

            // A helper's expansion binds each argument it evaluates, so its arguments are walked there, once.
            if (!CollectUserFunction(call))
            {
                CollectCallArguments(call);
            }
        }

        private bool IsResourceDeclarationCall(FunctionCall call)
        {
            return functions.TryGetValue(call.Name, out var function)
                   && SdkResourceDeclarationResolver.TryResolve(function, out _, resourceDeclarations);
        }

        // A scene operation's scene operand names a SceneAsset, which the library binds it to; the target's intrinsic
        // takes any compile-time resource.
        private bool CollectTargetIntrinsic(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function) || !function.IsExtern)
            {
                return false;
            }

            var descriptor = TargetIntrinsicResolver.Resolve(function, targetIntrinsics);
            if (!SdkWorldActivationOperations.TryClassify(descriptor, out var kind))
            {
                return false;
            }

            switch (kind)
            {
                case SdkWorldActivationOperationKind.BeginActivate:
                    var resolved = TargetIntrinsicResolver.ResolveCall(
                        function,
                        call,
                        targetIntrinsics,
                        resourceDeclarations,
                        runtimeLocals);
                    var worldName = resolved.CompileTimeOperands
                        .Single(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef)
                        .Identifier
                        ?? throw new InternalCompilerError(
                            $"Intrinsic '{descriptor.IntrinsicId}' requires a compile-time SceneAsset operand.");
                    var world = resourceDeclarations.ResolveHandle(worldName, Portable2DIds.WorldAssetResourceId, call.Span);
                    operations.Add(new SdkWorldActivationOperation.BeginActivate(world));
                    return true;
                case SdkWorldActivationOperationKind.AdvanceActivation:
                    _ = TargetIntrinsicResolver.ResolveCall(
                        function,
                        call,
                        targetIntrinsics,
                        resourceDeclarations,
                        runtimeLocals);
                    operations.Add(new SdkWorldActivationOperation.AdvanceActivation());
                    return true;
                case SdkWorldActivationOperationKind.IsActive:
                    var activeCall = TargetIntrinsicResolver.ResolveCall(
                        function,
                        call,
                        targetIntrinsics,
                        resourceDeclarations,
                        runtimeLocals);
                    var activeWorldName = activeCall.CompileTimeOperands
                        .Single(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef)
                        .Identifier
                        ?? throw new InternalCompilerError(
                            $"Intrinsic '{descriptor.IntrinsicId}' requires a compile-time SceneAsset operand.");
                    operations.Add(new SdkWorldActivationOperation.IsActive(
                        resourceDeclarations.ResolveHandle(activeWorldName, Portable2DIds.WorldAssetResourceId, call.Span)));
                    return true;
                case SdkWorldActivationOperationKind.Show:
                    ShowsHeldWorld = true;
                    return true;
                default:
                    return false;
            }
        }

        private void CollectExpression(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case FunctionCall call:
                    CollectValueCall(call);
                    break;
                case NamedArgumentSyntax named:
                    CollectExpression(named.Expression);
                    break;
                case BinaryExpressionSyntax binary:
                    CollectExpression(binary.Left);
                    CollectExpression(binary.Right);
                    break;
                case UnaryExpressionSyntax unary:
                    CollectExpression(unary.Operand);
                    break;
                case ConditionalExpressionSyntax conditional:
                    CollectExpression(conditional.Condition);
                    CollectExpression(conditional.WhenTrue);
                    CollectExpression(conditional.WhenFalse);
                    break;
                case CastSyntax cast:
                    CollectExpression(cast.Expression);
                    break;
                case MemberAccessSyntax member:
                    CollectExpression(member.Target);
                    break;
                case IndexExpressionSyntax index:
                    CollectExpression(index.Index);
                    break;
                case ArrayInitializerSyntax array:
                    foreach (var element in array.Elements)
                    {
                        CollectExpression(element);
                    }

                    break;
                case StructInitializerSyntax initializer:
                    foreach (var field in initializer.Fields)
                    {
                        CollectExpression(field.Expression);
                    }

                    break;
                case SwitchExpressionSyntax switchExpression:
                    CollectExpression(switchExpression.Subject);
                    foreach (var arm in switchExpression.Arms)
                    {
                        CollectExpression(arm.Value);
                    }

                    switchExpression.DefaultValue.Execute(CollectExpression);
                    break;
                case TransientCaptureExpressionSyntax capture:
                    foreach (var declaration in capture.Captures)
                    {
                        declaration.ArrayLength.Execute(CollectExpression);
                        declaration.Initialization.Execute(CollectExpression);
                    }
                    CollectExpression(capture.Expression);
                    break;
                case BoundArgumentsExpressionSyntax bound:
                    CollectBlockCore(new BlockSyntax([.. bound.Bindings]));
                    CollectExpression(bound.Expression);
                    break;
            }
        }

        private void CollectValueCall(FunctionCall call)
        {
            if (CollectTargetIntrinsic(call) || CollectUserValueFunction(call))
            {
                return;
            }

            CollectCallArguments(call);
        }

        private void CollectCallArguments(FunctionCall call)
        {
            foreach (var parameter in call.Parameters)
            {
                CollectExpression(parameter);
            }
        }

        private void CollectLValue(LValue lValue)
        {
            switch (lValue)
            {
                case MemberAccessLValue member:
                    CollectExpression(member.MemberAccess);
                    break;
                case IndexLValue index:
                    CollectExpression(index.Index);
                    break;
                case PointerDerefLValue pointer:
                    CollectExpression(pointer.Expression);
                    break;
                case CallLValue call:
                    CollectExpression(call.Call);
                    break;
            }
        }

        private bool CollectUserFunction(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function) || function.IsExtern)
            {
                return false;
            }

            InHelper(function, () => CollectFunctionBlock(
                LanguageFrontend.ExpandStatementHelper(function, call, functions: functions),
                PassedRuntimeIdentifiers(call)));
            return true;
        }

        private bool CollectUserValueFunction(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function) || function.IsExtern)
            {
                return false;
            }

            InHelper(function, () => CollectFunctionExpression(
                LanguageFrontend.ExpandValueHelper(function, call, functions),
                PassedRuntimeIdentifiers(call)));

            return true;
        }

        private void InHelper(FunctionSyntax function, Action collect)
        {
            var outer = expanded;
            expanded &= !mayBeShared.Contains(function.Name);
            try
            {
                collect();
            }
            finally
            {
                expanded = outer;
            }
        }

        private void CollectFunctionBlock(BlockSyntax block, IReadOnlyCollection<KeyValuePair<string, string>> passedRuntimeIdentifiers)
        {
            var callerIdentifiers = runtimeLocals.ToArray();
            try
            {
                RestoreRuntimeIdentifiers(passedRuntimeIdentifiers);
                CollectBlockCore(block);
            }
            finally
            {
                RestoreRuntimeIdentifiers(callerIdentifiers);
            }
        }

        private void CollectFunctionExpression(
            ExpressionSyntax expression,
            IReadOnlyCollection<KeyValuePair<string, string>> passedRuntimeIdentifiers)
        {
            var callerIdentifiers = runtimeLocals.ToArray();
            try
            {
                RestoreRuntimeIdentifiers(passedRuntimeIdentifiers);
                CollectExpression(expression);
            }
            finally
            {
                RestoreRuntimeIdentifiers(callerIdentifiers);
            }
        }

        private IReadOnlyCollection<KeyValuePair<string, string>> PassedRuntimeIdentifiers(FunctionCall call)
        {
            // Parameter substitution can carry a direct caller local into the callee.
            // Other expression shapes cannot satisfy the intrinsic's AssetRef identifier contract.
            return call.Parameters
                .Select(ArgumentExpression)
                .OfType<IdentifierSyntax>()
                .Select(identifier => identifier.Identifier)
                .Distinct(StringComparer.Ordinal)
                .Where(runtimeLocals.ContainsKey)
                .Select(name => KeyValuePair.Create(name, runtimeLocals[name]))
                .ToArray();
        }

        private static ExpressionSyntax ArgumentExpression(ExpressionSyntax expression)
        {
            return expression switch
            {
                NamedArgumentSyntax named => named.Expression,
                RefArgumentSyntax reference => reference.Target,
                _ => expression,
            };
        }

        private void RestoreRuntimeIdentifiers(IEnumerable<KeyValuePair<string, string>> locals)
        {
            runtimeLocals.Clear();
            foreach (var (name, written) in locals)
            {
                runtimeLocals[name] = written;
            }
        }
    }
}
