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
    private enum Kind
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
        if (!TryClassify(descriptor, out var kind) || kind == Kind.Draw)
        {
            return false;
        }

        // The asset or clip the call names, and the tick after it.
        var asset = Asset(function, descriptor, call, targetIntrinsics, resourceDeclarations);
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

    public static string? WidthAsset(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics, SdkResourceDeclarationRegistry resourceDeclarations) =>
        TryClassify(descriptor, out var kind) && kind == Kind.Width
            ? Asset(function, descriptor, call, targetIntrinsics, resourceDeclarations) : null;

    private static string Asset(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics, SdkResourceDeclarationRegistry resourceDeclarations) =>
        TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, resourceDeclarations).CompileTimeOperands.Single().Identifier
        ?? throw new InternalCompilerError($"SDK operation '{descriptor.PluginOperation.OperationId}' reached its emitter without its compile-time operand.");

    internal sealed class ClipTables
    {
        private readonly Dictionary<string, ByteOperation.Lookup> tables = [];

        public ByteOperation? Resolve(PreparedTargetProgram program, TargetIntrinsicDescriptor descriptor,
            FunctionSyntax function, FunctionCall call, int? constant)
        {
            if (!TryClassify(descriptor, out var kind) || kind is not (Kind.AnimationFrame or Kind.AnimationAdvance)) return null;
            var symbol = Asset(function, descriptor, call, program.TargetIntrinsics, program.ResourceDeclarations);
            var declaration = program.TypedResources.OfType<SdkPluginAnimationClipResourceDeclaration>().Single(c => c.Handle.Symbol == symbol);
            var clip = SpriteAnimationClip.From(declaration.Descriptor);
            if (constant is int tick)
                return new ByteOperation.Constant(kind == Kind.AnimationFrame ? clip.FrameAtTick(tick) : clip.NextTick(tick));
            if (kind == Kind.AnimationAdvance) return clip.Advance;
            if (tables.TryGetValue(symbol, out var table)) return table;
            return tables[symbol] = new ByteOperation.Lookup(new CompilerGeneratedRomTable($"$lookup{tables.Count}",
                [.. Enumerable.Range(0, 256).Select(i => (byte)clip.FrameAtTick(i))]));
        }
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
            default:
                kind = default;
                return false;
        }
    }
}
