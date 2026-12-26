namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

/// <summary>Animation.Frame on the Z80 family: the frame a clip shows at a tick.</summary>
public static class Z80FamilySpriteAnimation
{
    public static void EmitFrame(IZ80FamilySpritePiecePrimitives target, SpriteAnimationClip clip, ExpressionSyntax tick) =>
        Emit(target, clip, tick, false);

    public static void EmitAdvance(IZ80FamilySpritePiecePrimitives target, SpriteAnimationClip clip, ExpressionSyntax tick) =>
        Emit(target, clip, tick, true);

    private static void Emit(IZ80FamilySpritePiecePrimitives target, SpriteAnimationClip clip, ExpressionSyntax tick, bool advance)
    {
        var builder = target.Builder;
        clip.Emit(advance, target.TrySourceConstant(tick, out var value) ? value : null,
            () => target.EmitSourceExpressionToA(tick),
            new(builder.CreateLabel, builder.Label, builder.JumpAbsolute, n => builder.LoadAImmediate(n),
                n => builder.CompareImmediate(n), label => builder.JumpAbsolute(0xDA, label),
                builder.IncrementA, n => builder.SubtractAImmediate(n)));
    }
}
