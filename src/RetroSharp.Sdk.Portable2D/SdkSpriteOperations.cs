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

    /// <summary>A frame, a pose or a next tick, over the clip <see cref="SpriteAnimationClip.For"/> gives for <paramref name="call"/>.</summary>
    void EmitAnimation(SdkSpriteValue call);
}

/// <summary>
/// A sprite width or animation call the target emits, with the symbol of the asset or clip it names, and whether it gives a
/// word: a frame of a program with a sprite of more than 256.
/// </summary>
public sealed record SdkSpriteValue(SdkSpriteOperations.Kind Kind, string Asset, FunctionCall Call, bool Word)
{
    public bool Advances => Kind == SdkSpriteOperations.Kind.AnimationAdvance;

    /// <summary>The tick of an animation call, or the position of a pose.</summary>
    public ExpressionSyntax Tick => Call.Parameters.ElementAt(1);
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
        AnimationPose,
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
    /// when it is a sprite width or an animation frame, pose or advance; false when it is none.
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

        var emitter = sprites();
        if (value.Kind == Kind.Width) emitter.EmitWidth(value.Asset);
        else emitter.EmitAnimation(value);
        return true;
    }

    public static bool IsDraw(TargetIntrinsicDescriptor descriptor) =>
        TryClassify(descriptor, out var kind) && kind == Kind.Draw;

    public static bool IsPose(TargetIntrinsicDescriptor descriptor) =>
        TryClassify(descriptor, out var kind) && kind == Kind.AnimationPose;

    public static SdkSpriteValue? Value(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics, SdkResourceDeclarationRegistry resourceDeclarations)
    {
        if (!TryClassify(descriptor, out var kind) || kind == Kind.Draw)
        {
            return null;
        }

        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, resourceDeclarations);
        return new(kind, resolved.CompileTimeOperands.Single().Identifier
            ?? throw new InternalCompilerError($"SDK operation '{descriptor.PluginOperation!.OperationId}' reached its emitter without its compile-time operand."), call, function.Type == "u16");
    }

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
            case Portable2DIds.AnimationPoseOperationId:
                kind = Kind.AnimationPose;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
