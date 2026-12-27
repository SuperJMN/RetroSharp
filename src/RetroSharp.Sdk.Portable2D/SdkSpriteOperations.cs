namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A target's sprites, which emit the code of each portable sprite and animation call.</summary>
public interface ISdkSpriteEmitter
{
    /// <summary>A sprite draw, which the target reads from <paramref name="call"/> in the pass it emits.</summary>
    void EmitDraw(FunctionCall call);

    void EmitWidth(string assetSymbol);

    void EmitAnimationFrame(string clipSymbol, ExpressionSyntax tick);

    void EmitAnimationAdvance(string clipSymbol, ExpressionSyntax tick);
}

/// <summary>
/// The one reading of Portable2D's sprite and animation calls: each call classified from its plugin operation id,
/// resolved, and handed with its asset or clip and its tick to the program's sprites, which only emit.
/// </summary>
public static class SdkSpriteOperations
{
    public enum Kind
    {
        Draw,
        Width,
        AnimationFrame,
        AnimationAdvance,
    }

    /// <summary>
    /// Emits <paramref name="call"/>, a call of the extern <paramref name="function"/>, with <paramref name="sprites"/>
    /// when it is a sprite draw; false when it is none.
    /// </summary>
    public static bool TryEmitCall(
        FunctionSyntax function,
        TargetIntrinsicDescriptor descriptor,
        FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        Func<ISdkSpriteEmitter> sprites)
    {
        if (!IsDraw(descriptor))
        {
            return false;
        }

        _ = TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, resourceDeclarations: resourceDeclarations);
        sprites().EmitDraw(call);
        return true;
    }

    /// <summary>
    /// Emits <paramref name="call"/>, a call of the extern <paramref name="function"/>, with <paramref name="sprites"/>
    /// when it is a sprite width or an animation frame or advance; false when it is none.
    /// </summary>
    public static bool TryEmitValueCall(
        FunctionSyntax function,
        TargetIntrinsicDescriptor descriptor,
        FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        Func<ISdkSpriteEmitter> sprites)
    {
        if (Value(function, descriptor, call, targetIntrinsics, resourceDeclarations) is not { } value)
        {
            return false;
        }

        // The asset or clip the call names, and the tick after it.
        var (kind, asset) = value;
        var emitter = sprites();
        switch (kind)
        {
            case Kind.Width:
                emitter.EmitWidth(asset);
                return true;
            case Kind.AnimationFrame:
                emitter.EmitAnimationFrame(asset, call.Parameters.ElementAt(1));
                return true;
            case Kind.AnimationAdvance:
                emitter.EmitAnimationAdvance(asset, call.Parameters.ElementAt(1));
                return true;
            default:
                throw new InternalCompilerError($"Portable2D's sprites have no value lowering for {kind}.");
        }
    }

    public static bool IsDraw(TargetIntrinsicDescriptor descriptor) =>
        TryClassify(descriptor, out var kind) && kind == Kind.Draw;

    public static (Kind Kind, string Asset)? Value(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics, SdkResourceDeclarationRegistry resourceDeclarations) =>
        TryClassify(descriptor, out var kind) && kind != Kind.Draw
            ? (kind, Asset(function, descriptor, call, targetIntrinsics, resourceDeclarations)) : null;

    private static string Asset(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics, SdkResourceDeclarationRegistry resourceDeclarations) =>
        TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, resourceDeclarations).CompileTimeOperands.Single().Identifier
        ?? throw new InternalCompilerError($"SDK operation '{descriptor.PluginOperation.OperationId}' reached its emitter without its compile-time operand.");

    private static bool TryClassify(TargetIntrinsicDescriptor descriptor, out Kind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.SpriteDrawOperationId:
            case Portable2DIds.SpriteDrawWorldOperationId:
            case Portable2DIds.SpriteDrawTransformedOperationId:
                kind = Kind.Draw;
                return true;
            case Portable2DIds.SpriteWidthOperationId:
                kind = Kind.Width;
                return true;
            case Portable2DIds.AnimationFrameOperationId:
                kind = Kind.AnimationFrame;
                return true;
            case Portable2DIds.AnimationAdvanceOperationId:
                kind = Kind.AnimationAdvance;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
