namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A portable audio call: one of the six plugin operations that start and step the player, and play and stop music and sound effects.</summary>
public enum SdkAudioCall
{
    Init,
    Update,
    MusicPlay,
    MusicStop,
    SfxPlay,
    SfxStop,
}

// Portable2D's reading of its audio calls. Audio is kept separate from SpriteDraw so frame/video lowering does not
// need to know about music or effects. Read gives the audio call of one extern, Collect those a program calls, for what
// a machine extension plans from the program whole: whether its player, RAM and streams exist.
public static class SdkAudioOperationCollector
{
    private static readonly IReadOnlyDictionary<string, SdkAudioCall> AudioCalls = new Dictionary<string, SdkAudioCall>(StringComparer.Ordinal)
    {
        [Portable2DIds.AudioInitOperationId] = SdkAudioCall.Init,
        [Portable2DIds.AudioUpdateOperationId] = SdkAudioCall.Update,
        [Portable2DIds.MusicPlayOperationId] = SdkAudioCall.MusicPlay,
        [Portable2DIds.MusicStopOperationId] = SdkAudioCall.MusicStop,
        [Portable2DIds.SfxPlayOperationId] = SdkAudioCall.SfxPlay,
        [Portable2DIds.SfxStopOperationId] = SdkAudioCall.SfxStop,
    };

    /// <summary>
    /// The audio calls the program makes in every arm, in call order, with every user function inlined: what
    /// the program may run, which selects its audio runtime once the frontend removed the arms its constant conditions
    /// decide.
    /// </summary>
    public static IReadOnlyList<SdkAudioCall> Collect(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        TargetIntrinsicCatalog? targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        var collector = new Collector(functions, resourceDeclarations, targetIntrinsics);
        collector.CollectBlock(mainBlock);
        return collector.Operations;
    }

    /// <summary>
    /// The audio call of the extern <paramref name="function"/>, or null when it is none: the one reading of an audio
    /// call, which the collector and a machine extension emitting the call both ask.
    /// </summary>
    public static SdkAudioCall? Read(FunctionSyntax function, TargetIntrinsicCatalog targetIntrinsics) =>
        TargetIntrinsicResolver.Resolve(function, targetIntrinsics) is { IsPluginOperation: true } intrinsic
        && AudioCalls.TryGetValue(intrinsic.PluginOperation.OperationId, out var audioCall)
            ? audioCall
            : null;

    private sealed class Collector(
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations,
        TargetIntrinsicCatalog? targetIntrinsics)
    {
        private readonly List<SdkAudioCall> operations = [];

        public IReadOnlyList<SdkAudioCall> Operations => operations;

        public void CollectBlock(BlockSyntax block)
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
                    if (declaration.ArrayLength.HasValue)
                    {
                        CollectExpression(declaration.ArrayLength.Value);
                    }

                    if (declaration.Initialization.HasValue)
                    {
                        CollectExpression(declaration.Initialization.Value);
                    }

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
                    if (loop.Initializer.HasValue)
                    {
                        CollectStatement(loop.Initializer.Value);
                    }

                    if (loop.Condition.HasValue)
                    {
                        CollectExpression(loop.Condition.Value);
                    }

                    CollectBlock(loop.Body);
                    if (loop.Increment.HasValue)
                    {
                        CollectExpression(loop.Increment.Value);
                    }

                    break;
                case IfElseSyntax branch:
                    CollectExpression(branch.Condition);
                    CollectBlock(branch.ThenBlock);
                    if (branch.ElseBlock.HasValue)
                    {
                        CollectBlock(branch.ElseBlock.Value);
                    }

                    break;
            }
        }

        private void CollectCall(FunctionCall call)
        {
            if (IsResourceDeclarationCall(call))
            {
                return;
            }

            switch (call.Name)
            {
                default:
                    if (CollectTargetIntrinsic(call))
                    {
                        break;
                    }

                    CollectCallArguments(call);
                    CollectUserFunction(call);
                    break;
            }
        }

        private bool CollectTargetIntrinsic(FunctionCall call)
        {
            if (targetIntrinsics is null ||
                !functions.TryGetValue(call.Name, out var function) ||
                !function.IsExtern)
            {
                return false;
            }

            if (Read(function, targetIntrinsics) is { } operation)
            {
                operations.Add(operation);
                return true;
            }

            return TargetIntrinsicResolver.Resolve(function, targetIntrinsics).IsPluginOperation;
        }

        private bool IsResourceDeclarationCall(FunctionCall call)
        {
            return functions.TryGetValue(call.Name, out var function)
                   && SdkResourceDeclarationResolver.TryResolve(function, out _, resourceDeclarations);
        }

        private void CollectExpression(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case FunctionCall call:
                    CollectValueCall(call);
                    break;
                case NamedArgumentSyntax namedArgument:
                    CollectExpression(namedArgument.Expression);
                    break;
                case ArrayInitializerSyntax arrayInitializer:
                    foreach (var element in arrayInitializer.Elements)
                    {
                        CollectExpression(element);
                    }

                    break;
                case StructInitializerSyntax structInitializer:
                    foreach (var field in structInitializer.Fields)
                    {
                        CollectExpression(field.Expression);
                    }

                    break;
                case BinaryExpressionSyntax binary:
                    CollectExpression(binary.Left);
                    CollectExpression(binary.Right);
                    break;
                case ConditionalExpressionSyntax conditional:
                    CollectExpression(conditional.Condition);
                    CollectExpression(conditional.WhenTrue);
                    CollectExpression(conditional.WhenFalse);
                    break;
                case CastSyntax cast:
                    CollectExpression(cast.Expression);
                    break;
                case IndexExpressionSyntax indexExpression:
                    CollectExpression(indexExpression.Index);
                    break;
                case TransientCaptureExpressionSyntax capture:
                    foreach (var declaration in capture.Captures)
                    {
                        if (declaration.ArrayLength.HasValue) CollectExpression(declaration.ArrayLength.Value);
                        if (declaration.Initialization.HasValue) CollectExpression(declaration.Initialization.Value);
                    }
                    CollectExpression(capture.Expression);
                    break;
                case BoundArgumentsExpressionSyntax bound:
                    CollectBlock(new BlockSyntax([.. bound.Bindings]));
                    CollectExpression(bound.Expression);
                    break;
            }
        }

        private void CollectLValue(LValue lValue)
        {
            if (lValue is IndexLValue index)
            {
                CollectExpression(index.Index);
            }
        }

        private void CollectValueCall(FunctionCall call)
        {
            if (CollectUserValueFunction(call))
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

        private void CollectUserFunction(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function))
            {
                return;
            }

            CollectBlock(LanguageFrontend.ExpandStatementHelper(function, call, functions: functions));
        }

        private bool CollectUserValueFunction(FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function))
            {
                return false;
            }

            if (function.IsExtern)
            {
                return false;
            }

            CollectExpression(LanguageFrontend.ExpandValueHelper(function, call, functions));

            return true;
        }
    }
}
