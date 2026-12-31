namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

/// <summary>The animation calls on the Z80 family: the frame a clip shows at a tick, a pose of it or its next tick, in A, or in HL when it is a word.</summary>
public static class Z80FamilySpriteAnimation
{
    public static void Emit(IZ80FamilySpritePiecePrimitives target, IReadOnlyDictionary<string, SpriteAnimationClip> clips, SdkSpriteValue call)
    {
        var builder = target.Builder;
        SpriteAnimationClip.For(clips, call).Emit(call.Advances, target.TrySourceConstant(call.Tick, out var value) ? value : null,
            () => target.EmitSourceExpressionToA(call.Tick),
            new(builder.CreateLabel, builder.Label, builder.JumpAbsolute, n => { if (call.Word) builder.LoadHl(checked((ushort)n)); else builder.LoadAImmediate(n); },
                n => builder.CompareImmediate(n), label => builder.JumpAbsolute(0xDA, label),
                builder.IncrementA, n => builder.SubtractAImmediate(n)));
    }
}
