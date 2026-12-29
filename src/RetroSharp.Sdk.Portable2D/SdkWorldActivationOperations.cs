namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The Portable2D scene-activation operations, classified once from Portable2D's plugin operation IDs.</summary>
public enum SdkWorldActivationOperationKind
{
    BeginActivate,
    AdvanceActivation,
    IsActive,
    IsActivating,
    SceneColor,
    ScreenLevel,
    Prepared,
    Commit,
    Show,
    Place,
    Hold,
    DisplayFrames,
}

/// <summary>Single classification table for Portable2D's scene-activation plugin operations.</summary>
public static class SdkWorldActivationOperations
{
    /// <summary>A query on a target that needs the scene activation state to answer it.</summary>
    public static CompilerDiagnosticException NoActivation(string target, SourceSpan at) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget,
            $"Target '{target}' can answer Scene.IsActivating only over SceneAsset scenes. Request a SceneAsset with Scene.BeginActivate or remove the query.");

    public static string SceneSymbol(FunctionSyntax function, FunctionCall call, TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resources, IReadOnlyDictionary<string, string>? locals = null) =>
        TargetIntrinsicResolver.ResolveCall(function, call, intrinsics, resources, locals).CompileTimeOperands
            .Single(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef).Identifier
            ?? throw new InternalCompilerError($"'{call.Name}' requires a compile-time SceneAsset handle.");

    public static bool TryClassify(TargetIntrinsicDescriptor descriptor, out SdkWorldActivationOperationKind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.WorldBeginActivateOperationId:
                kind = SdkWorldActivationOperationKind.BeginActivate;
                return true;
            case Portable2DIds.WorldAdvanceActivationOperationId:
                kind = SdkWorldActivationOperationKind.AdvanceActivation;
                return true;
            case Portable2DIds.WorldIsActiveOperationId:
                kind = SdkWorldActivationOperationKind.IsActive;
                return true;
            case Portable2DIds.WorldIsActivatingOperationId:
                kind = SdkWorldActivationOperationKind.IsActivating;
                return true;
            case Portable2DIds.SceneColorOperationId:
                kind = SdkWorldActivationOperationKind.SceneColor;
                return true;
            case Portable2DIds.ScreenLevelOperationId:
                kind = SdkWorldActivationOperationKind.ScreenLevel;
                return true;
            case Portable2DIds.WorldPreparedOperationId:
                kind = SdkWorldActivationOperationKind.Prepared;
                return true;
            case Portable2DIds.WorldCommitOperationId:
                kind = SdkWorldActivationOperationKind.Commit;
                return true;
            case Portable2DIds.WorldShowOperationId:
                kind = SdkWorldActivationOperationKind.Show;
                return true;
            case Portable2DIds.WorldPlaceOperationId:
                kind = SdkWorldActivationOperationKind.Place;
                return true;
            case Portable2DIds.WorldHoldOperationId:
                kind = SdkWorldActivationOperationKind.Hold;
                return true;
            case Portable2DIds.WorldDisplayFramesOperationId:
                kind = SdkWorldActivationOperationKind.DisplayFrames;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
