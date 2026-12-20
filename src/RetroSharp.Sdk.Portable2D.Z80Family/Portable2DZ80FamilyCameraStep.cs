namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's camera walk toward its target on one axis, emitted once for the Game Boy, the Master System and the
/// Game Gear (ADR 0016 D3.2, ADR 0019 D4). Each frame the camera moves toward the target the program asked for, at most
/// the step plan's pixels (<see cref="SdkCameraAxisStep.MaxPixels"/>): the pixels to the tile's edge in one move, then
/// across the edge one pixel at a time, each crossing bringing its edge into view. The walk goes by the sign of target
/// minus position, and encodes moves through <see cref="IPortable2DZ80FamilyCameraStepPrimitives"/> using only
/// instructions shared by SM83 and Z80.
/// </summary>
public sealed class Portable2DZ80FamilyCameraStep(IPortable2DZ80FamilyCameraStepPrimitives target)
{
    private const byte JrNz = 0x20;
    private const byte JrNc = 0x30;
    private const byte Jr = 0x18;
    private const byte JpZ = 0xCA;
    private const byte JpC = 0xDA;

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    /// <summary>
    /// Camera.SetPosition: stores the targets the program asks for on <paramref name="axes"/> and walks one frame toward
    /// them, at most <paramref name="step"/>'s pixels on each axis.
    /// </summary>
    public void EmitPlace(SdkWordExpression x, SdkWordExpression y, ScrollAxes axes, SdkCameraStepPlan step)
    {
        var horizontal = axes.HasFlag(ScrollAxes.Horizontal);
        var vertical = axes.HasFlag(ScrollAxes.Vertical);
        var both = horizontal && vertical;
        var xAxis = target.PlacedAxis(horizontal: true, both);
        var yAxis = target.PlacedAxis(horizontal: false, both);
        var storedFirst = both && xAxis.TargetLow != yAxis.TargetLow;
        if (storedFirst)
        {
            EmitStoreTarget(x, xAxis, step.Horizontal);
            EmitStoreTarget(y, yAxis, step.Vertical);
        }

        if (both)
        {
            target.EmitPlacingBothAxes();
        }

        if (horizontal)
        {
            if (!storedFirst)
            {
                EmitStoreTarget(x, xAxis, step.Horizontal);
            }

            EmitWalk(xAxis, step.Horizontal);
        }

        if (vertical)
        {
            if (!storedFirst)
            {
                EmitStoreTarget(y, yAxis, step.Vertical);
            }

            EmitWalk(yAxis, step.Vertical);
        }
    }

    /// <summary>
    /// Stores at <paramref name="axis"/>'s target the word the camera walks to when the program asks for
    /// <paramref name="requested"/>: the requested word, or on an axis with a largest position
    /// (<see cref="SdkCameraAxisStep.LargestPosition"/>) that word kept from the smallest position to it, as signed words.
    /// </summary>
    public void EmitStoreTarget(SdkWordExpression requested, Portable2DZ80FamilyCameraStepAxis axis, SdkCameraAxisStep step)
    {
        if (requested is SdkWordExpression.Constant constant)
        {
            EmitStoreTargetWord(axis, step.Target(constant.Value));
        }
        else
        {
            target.EmitWordExpressionToA(requested, highByte: false);
            Builder.StoreA(axis.TargetLow);
            target.EmitWordExpressionToA(requested, highByte: true);
            Builder.StoreA(axis.TargetHigh);
            if (step.LargestPosition is { } largest)
            {
                EmitKeepTarget(axis, step.SmallestPosition, largest);
            }
        }

        target.EmitTargetStored(axis);
    }

    // The target at `axis` kept from `smallest` to `largest`, all signed words. With the sign bits flipped, signed words
    // order as unsigned ones do, so a borrow out of the high byte's SBC says which is less. Changes A, B and C.
    private void EmitKeepTarget(Portable2DZ80FamilyCameraStepAxis axis, int smallest, int largest)
    {
        const byte Sign = 0x80;
        var notBelow = Builder.CreateLabel("camera_target_not_below");
        var kept = Builder.CreateLabel("camera_target_kept");
        Builder.LoadA(axis.TargetHigh);
        Builder.XorImmediate(Sign);
        Builder.LoadCFromA(); // C = the target's high byte, its sign flipped
        Builder.LoadA(axis.TargetLow);
        Builder.LoadBFromA(); // B = the target's low byte

        // target - smallest borrows: the target lies below the smallest position.
        Builder.SubtractAImmediate((byte)(smallest & 0xFF));
        Builder.LoadAFromC();
        Builder.SbcAImmediate((byte)(((smallest >> 8) & 0xFF) ^ Sign));
        Builder.JumpRelative(JrNc, notBelow);
        EmitStoreTargetWord(axis, smallest);

        // largest - target borrows: the target lies past the largest position. B and C still hold a target below the
        // smallest position, which lies below the largest, so a raised target stays raised.
        Builder.Label(notBelow);
        Builder.LoadAImmediate((byte)(largest & 0xFF));
        Builder.SubtractB();
        Builder.LoadAImmediate((byte)(((largest >> 8) & 0xFF) ^ Sign));
        Builder.SbcC();
        Builder.JumpRelative(JrNc, kept);
        EmitStoreTargetWord(axis, largest);
        Builder.Label(kept);
    }

    private void EmitStoreTargetWord(Portable2DZ80FamilyCameraStepAxis axis, int value)
    {
        Builder.LoadAImmediate((byte)(value & 0xFF));
        Builder.StoreA(axis.TargetLow);
        Builder.LoadAImmediate((byte)((value >> 8) & 0xFF));
        Builder.StoreA(axis.TargetHigh);
    }

    /// <summary>A routine at <paramref name="label"/> that walks one frame on <paramref name="axis"/> and returns.</summary>
    public void EmitWalkRoutine(string label, Portable2DZ80FamilyCameraStepAxis axis, SdkCameraAxisStep step)
    {
        Builder.Label(label);
        EmitWalk(axis, step);
        Builder.Return();
    }

    /// <summary>
    /// One frame of the walk on <paramref name="axis"/>, toward the target stored there, at most
    /// <paramref name="step"/>'s pixels.
    /// </summary>
    public void EmitWalk(Portable2DZ80FamilyCameraStepAxis axis, SdkCameraAxisStep step)
    {
        var pixelsLeft = target.PixelsLeft;
        var loop = Builder.CreateLabel("camera_walk");
        var back = Builder.CreateLabel("camera_walk_back");
        var end = Builder.CreateLabel("camera_walk_end");

        Builder.LoadAImmediate(checked((byte)step.MaxPixels));
        Builder.StoreA(pixelsLeft);

        Builder.Label(loop);
        Builder.LoadA(pixelsLeft);
        Builder.OrAFromA();
        Builder.JumpAbsolute(JpZ, end); // JP Z: the frame's pixels are spent

        // BC = target - position.
        Builder.LoadA(axis.PositionLow);
        Builder.LoadCFromA();
        Builder.LoadA(axis.TargetLow);
        Builder.SubtractAFromC();
        Builder.LoadCFromA();
        Builder.LoadA(axis.PositionHigh);
        Builder.LoadBFromA();
        Builder.LoadA(axis.TargetHigh);
        Builder.SbcB();
        Builder.LoadBFromA();
        Builder.OrAFromC();
        Builder.JumpAbsolute(JpZ, end); // JP Z: at the target
        target.EmitMoving(axis.Horizontal);
        Builder.LoadAFromB();
        Builder.Rlca(); // the sign to carry
        Builder.JumpAbsolute(JpC, back); // JP C: the target is behind

        EmitDistanceToC(pixelsLeft);
        target.EmitPixelInTileToA(axis.Horizontal);
        Builder.XorImmediate(7); // the pixels to the tile's last
        EmitMoves(axis, forward: true, pixelsLeft, loop, end);

        // BC = position - target.
        Builder.Label(back);
        Builder.XorA();
        Builder.SubtractAFromC();
        Builder.LoadCFromA();
        Builder.LoadAImmediate(0);
        Builder.SbcB();
        Builder.LoadBFromA();
        EmitDistanceToC(pixelsLeft);
        target.EmitPixelInTileToA(axis.Horizontal); // the pixels to the tile's first
        EmitMoves(axis, forward: false, pixelsLeft, loop, end);

        Builder.Label(end);
    }

    // C = min(BC, the pixels left), for a positive BC.
    private void EmitDistanceToC(ushort pixelsLeft)
    {
        var capped = Builder.CreateLabel("camera_walk_capped");
        var distance = Builder.CreateLabel("camera_walk_distance");
        Builder.LoadAFromB();
        Builder.OrAFromA();
        Builder.JumpRelative(JrNz, capped); // JR NZ: 256 pixels or more away
        Builder.LoadA(pixelsLeft);
        Builder.CompareC();
        Builder.JumpRelative(JrNc, distance); // JR NC: the pixels left reach the target
        Builder.Label(capped);
        Builder.LoadA(pixelsLeft);
        Builder.LoadCFromA();
        Builder.Label(distance);
    }

    // A = the pixels to the tile's edge, C = the distance this frame.
    private void EmitMoves(Portable2DZ80FamilyCameraStepAxis axis, bool forward, ushort pixelsLeft, string loop, string end)
    {
        var last = Builder.CreateLabel("camera_walk_last");
        var move = Builder.CreateLabel("camera_walk_move");
        var cross = Builder.CreateLabel("camera_walk_cross");
        Builder.OrAFromA();
        Builder.JumpAbsolute(JpZ, cross); // JP Z: at the edge already
        Builder.CompareC();
        Builder.JumpRelative(JrNc, last); // JR NC: the distance stays inside the tile
        Builder.LoadBFromA();
        Builder.LoadA(pixelsLeft);
        Builder.SubtractB(); // leaves at least the crossing's pixel
        Builder.StoreA(pixelsLeft);
        Builder.LoadAFromB();
        Builder.JumpRelative(Jr, move);

        Builder.Label(last);
        Builder.XorA();
        Builder.StoreA(pixelsLeft);
        Builder.LoadAFromC();
        Builder.Label(move);
        target.EmitMoveInsideTile(axis.Horizontal, forward);
        Builder.LoadA(pixelsLeft);
        Builder.OrAFromA();
        Builder.JumpAbsolute(JpZ, end); // JP Z: the move reached the target, or spent the frame's pixels

        Builder.Label(cross);
        Builder.LoadA(pixelsLeft);
        Builder.DecrementA(); // the crossing's pixel
        Builder.StoreA(pixelsLeft);
        target.EmitCross(axis.Horizontal, forward, end);
        Builder.JumpAbsolute(loop);
    }
}
