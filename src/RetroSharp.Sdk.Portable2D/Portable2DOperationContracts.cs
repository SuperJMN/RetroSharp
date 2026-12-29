namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>Portable2D's machine-extension operations and the contracts their emitters accept.</summary>
internal static class Portable2DOperationContracts
{
    private sealed record Entry(SdkPluginOperationCallKind CallKind, int RuntimeArity = 0)
    {
        public bool AnswersWorldHitTop { get; init; }
        public DescriptorContract? Contract { get; init; }
    }

    private sealed record DescriptorContract(Func<SdkPluginOperationDescriptor, bool> Holds, string Error);

    private static Entry Statement() => new(SdkPluginOperationCallKind.Statement);
    private static Entry Value(int runtimeArity = 0) => new(SdkPluginOperationCallKind.Value, runtimeArity);

    private static readonly IReadOnlyDictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.Ordinal)
    {
        [Portable2DIds.SpriteDrawOperationId] = Statement(),
        [Portable2DIds.SpriteDrawWorldOperationId] = Statement(),
        [Portable2DIds.SpriteDrawTransformedOperationId] = Statement(),
        [Portable2DIds.SpriteWidthOperationId] = Value(),
        [Portable2DIds.AnimationFrameOperationId] = Value(runtimeArity: 1),
        [Portable2DIds.AnimationAdvanceOperationId] = Value(runtimeArity: 1),
        [Portable2DIds.AnimationPoseOperationId] = Value(runtimeArity: 1),
        [Portable2DIds.CameraAabbTilesOperationId] = Value(runtimeArity: 4),
        [Portable2DIds.CameraAabbHitTopOperationId] = Value(runtimeArity: 4) with
        {
            AnswersWorldHitTop = true,
        },
        [Portable2DIds.WorldRunOperationId] = Value(runtimeArity: 4),
        [Portable2DIds.WorldAabbTilesOperationId] = Value(runtimeArity: 4),
        [Portable2DIds.WorldAabbHitTopOperationId] = Value(runtimeArity: 4) with
        {
            AnswersWorldHitTop = true,
        },
        [Portable2DIds.WorldTileKindScanOperationId] = Value(runtimeArity: 4),
        [Portable2DIds.WorldTileFlagsAtOperationId] = Value(runtimeArity: 2),
        [Portable2DIds.WorldCollectOperationId] = Value(runtimeArity: 2),
        [Portable2DIds.WorldSetTileOperationId] = Value(runtimeArity: 3),
        [Portable2DIds.WorldTileChangeOperationId] = Value(runtimeArity: 2),
        [Portable2DIds.ChangeCountOperationId] = Value(0),
        [Portable2DIds.ChangeCellOperationId] = Value(1),
        [Portable2DIds.ChangeFlagsOperationId] = Value(1),
        [Portable2DIds.ChangeRowOperationId] = Value(1),
        [Portable2DIds.CameraVerticalScrollMaxOperationId] = Value() with
        {
            Contract = new(
                operation => operation.RuntimeArity == 0 && operation.CompileTimeOperands.Count == 0
                    && operation.ReturnKind == SdkPluginReturnKind.U8,
                "The camera vertical-scroll-max port must be a zero-operand u8 value."),
        },
        [Portable2DIds.CameraFollowVerticalLimitOperationId] = Value() with
        {
            Contract = new(
                operation => operation.RuntimeArity == 0 && operation.CompileTimeOperands.Count == 0
                    && operation.ReturnKind == SdkPluginReturnKind.I16,
                "The camera follow vertical-limit port must be a zero-operand i16 value."),
        },
        [Portable2DIds.CameraInitOperationId] = Statement(),
        [Portable2DIds.CameraSetPositionOperationId] = Statement(),
        [Portable2DIds.CameraApplyOperationId] = Statement(),
        [Portable2DIds.CameraXOperationId] = Value(),
        [Portable2DIds.CameraYOperationId] = Value(),
        [Portable2DIds.AudioInitOperationId] = Statement(),
        [Portable2DIds.AudioUpdateOperationId] = Statement(),
        [Portable2DIds.MusicPlayOperationId] = Statement(),
        [Portable2DIds.MusicStopOperationId] = Statement(),
        [Portable2DIds.SfxPlayOperationId] = Statement(),
        [Portable2DIds.SfxStopOperationId] = Statement(),
        [Portable2DIds.WorldBeginActivateOperationId] = Statement(),
        [Portable2DIds.WorldAdvanceActivationOperationId] = Value(),
        [Portable2DIds.WorldIsActiveOperationId] = Value(),
        [Portable2DIds.WorldIsActivatingOperationId] = Value(),
        [Portable2DIds.SceneColorOperationId] = Value(1),
        [Portable2DIds.ScreenLevelOperationId] = Statement(),
        [Portable2DIds.WorldPreparedOperationId] = Value(),
        [Portable2DIds.WorldCommitOperationId] = Statement(),
        [Portable2DIds.WorldShowOperationId] = Statement(),
        [Portable2DIds.WorldPlaceOperationId] = Value(),
        [Portable2DIds.WorldHoldOperationId] = Value(),
        [Portable2DIds.WorldDisplayFramesOperationId] = Value(),
        [Portable2DIds.ScenePageOperationId] = Statement(),
        [Portable2DIds.SpriteEffectPaletteOperationId] = Value(),
        [Portable2DIds.SpriteEffectAskedOperationId] = Value(),
        [Portable2DIds.SpriteEffectShowLevelOperationId] = Statement(),
        [Portable2DIds.SpriteEffectEntryOperationId] = Value(),
        [Portable2DIds.SpriteEffectBaseEntryOperationId] = Value(),
        [Portable2DIds.SpriteEffectEntriesOperationId] = Value(),
    };

    internal static bool AnswersWorldHitTop(string operationId) => Entries.GetValueOrDefault(operationId)?.AnswersWorldHitTop == true;

    public static void Require(TargetIntrinsicDescriptor descriptor)
    {
        if (!descriptor.IsPluginOperation || !descriptor.PluginTargetLowering.ByLibraryEmitter)
        {
            return;
        }

        var operation = descriptor.PluginOperation;
        var kind = operation.CallKind;
        var entry = Entries.GetValueOrDefault(operation.OperationId) ?? throw new InternalCompilerError(
            $"{SdkPluginHooks.Named(descriptor.PluginId)} declares that its library's emitter lowers '{operation.OperationId}', and its library has none.");
        if (entry.CallKind != kind)
        {
            throw new InternalCompilerError($"SDK plugin feature '{operation.OperationId}' is emitted as a {kind} its library's emitter does not lower.");
        }

        if (kind == SdkPluginOperationCallKind.Statement && operation.ReturnKind != SdkPluginReturnKind.Void)
        {
            throw new InternalCompilerError($"SDK plugin feature '{operation.OperationId}' has an unsupported statement result contract.");
        }

        if (kind == SdkPluginOperationCallKind.Value &&
            (operation.ReturnKind is not (SdkPluginReturnKind.Bool or SdkPluginReturnKind.U8 or SdkPluginReturnKind.I16)
             || operation.RuntimeArity != 0 && operation.RuntimeArity != entry.RuntimeArity))
        {
            throw new InternalCompilerError($"SDK plugin feature '{operation.OperationId}' has an unsupported value result contract.");
        }

        if (entry.Contract is { } contract && !contract.Holds(operation))
        {
            throw new InternalCompilerError(contract.Error);
        }
    }
}
