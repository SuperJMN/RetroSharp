namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

/// <summary>Animation.Frame on the Z80 family: the frame a clip shows at a tick.</summary>
public static class Z80FamilySpriteAnimation
{
    /// <summary>
    /// Leaves the clip's frame index at <paramref name="tick"/> in A: a constant for a tick the language core folds,
    /// otherwise the lookup of the tick it evaluates into A.
    /// </summary>
    public static void EmitFrame(IZ80FamilySpritePiecePrimitives target, SpriteAnimationClip clip, ExpressionSyntax tick)
    {
        if (target.TrySourceConstant(tick, out var constant))
        {
            target.Builder.LoadAImmediate(clip.FrameAtTick(constant));
            return;
        }

        target.EmitSourceExpressionToA(tick);
        EmitFrameFromTickInA(target.Builder, clip);
    }

    /// <summary>
    /// Leaves the tick Animation.Advance gives after <paramref name="tick"/> in A: a tick before the clip's last
    /// is incremented, and the last starts a looping clip over and stays the last of a one-pass one.
    /// </summary>
    public static void EmitAdvance(IZ80FamilySpritePiecePrimitives target, SpriteAnimationClip clip, ExpressionSyntax tick)
    {
        var builder = target.Builder;
        if (target.TrySourceConstant(tick, out var constant))
        {
            builder.LoadAImmediate(clip.NextTick(constant));
            return;
        }

        var incrementLabel = builder.CreateLabel("animation_advance_increment");
        var endLabel = builder.CreateLabel("animation_advance_end");
        target.EmitSourceExpressionToA(tick);
        builder.CompareImmediate(clip.DurationTicks - 1);
        builder.JumpAbsolute(0xDA, incrementLabel); // JP C,incrementLabel
        builder.LoadAImmediate(clip.NextTick(clip.DurationTicks - 1));
        builder.JumpAbsolute(endLabel);
        builder.Label(incrementLabel);
        builder.IncrementA();
        builder.Label(endLabel);
    }

    // A looping clip's tick in A wraps by subtracting the clip's length until it is shorter; a one-pass clip's
    // tick past the end falls through to the last frame. Then it compares against each frame's start, so a
    // clip of n frames costs n - 1 compares.
    private static void EmitFrameFromTickInA(IZ80FamilyCodeBuilder builder, SpriteAnimationClip clip)
    {
        var moduloLabel = builder.CreateLabel("animation_frame_modulo");
        var afterModuloLabel = builder.CreateLabel("animation_frame_after_modulo");
        var endLabel = builder.CreateLabel("animation_frame_end");
        var frameLabels = Enumerable
            .Range(0, Math.Max(clip.FrameCount - 1, 0))
            .Select(_ => builder.CreateLabel("animation_frame_match"))
            .ToArray();

        builder.Label(moduloLabel);
        if (clip.Loops)
        {
            builder.CompareImmediate(clip.DurationTicks);
            builder.JumpAbsolute(0xDA, afterModuloLabel); // JP C,afterModuloLabel
            builder.SubtractAImmediate(clip.DurationTicks);
            builder.JumpAbsolute(moduloLabel);
        }

        builder.Label(afterModuloLabel);
        for (var i = 0; i < clip.FrameCount - 1; i++)
        {
            builder.CompareImmediate(clip.FrameStartTicks[i + 1]);
            builder.JumpAbsolute(0xDA, frameLabels[i]); // JP C,frameLabel
        }

        builder.LoadAImmediate(clip.FrameIndices[^1]);
        builder.JumpAbsolute(endLabel);

        for (var i = 0; i < frameLabels.Length; i++)
        {
            builder.Label(frameLabels[i]);
            builder.LoadAImmediate(clip.FrameIndices[i]);
            builder.JumpAbsolute(endLabel);
        }

        builder.Label(endLabel);
    }
}
