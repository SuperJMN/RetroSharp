namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

/// <summary>Where one axis of the camera walks: its position and the target it walks to, each a word.</summary>
/// <param name="Horizontal">The axis is X; otherwise Y.</param>
/// <param name="TargetLow">The target's low byte.</param>
/// <param name="TargetHigh">The target's high byte.</param>
/// <param name="PositionLow">The camera position's low byte.</param>
/// <param name="PositionHigh">The camera position's high byte.</param>
public readonly record struct Portable2DZ80FamilyCameraStepAxis(
    bool Horizontal,
    ushort TargetLow,
    ushort TargetHigh,
    ushort PositionLow,
    ushort PositionHigh);

/// <summary>
/// What Portable2D's shared camera walk (<see cref="Portable2DZ80FamilyCameraStep"/>) needs from a Z80-family target:
/// how its camera moves inside a tile and across a tile's edge, and when it must wait. The walk decides how far the
/// camera goes; each member here only encodes a move the walk asked for.
/// </summary>
public interface IPortable2DZ80FamilyCameraStepPrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    /// <summary>
    /// Where Camera.SetPosition stores the target on an axis and the camera's position there, when it moves
    /// <paramref name="bothAxes"/> or that axis alone.
    /// </summary>
    Portable2DZ80FamilyCameraStepAxis PlacedAxis(bool horizontal, bool bothAxes);

    /// <summary>A = the low byte of the word expression, or its high byte. May change any register.</summary>
    void EmitWordExpressionToA(SdkWordExpression expression, bool highByte);

    /// <summary>
    /// The target the program asked for is stored at <paramref name="axis"/>'s target: the target turns it into the
    /// word its camera walks to, as a world origin it adds. May change any register.
    /// </summary>
    void EmitTargetStored(Portable2DZ80FamilyCameraStepAxis axis);

    /// <summary>
    /// Camera.SetPosition moves both axes this frame, before either walks. When each axis keeps its own target, both
    /// are already stored where <see cref="PlacedAxis"/> says; when they share one, neither is stored yet. May change
    /// any register.
    /// </summary>
    void EmitPlacingBothAxes();

    /// <summary>The work RAM byte that holds the pixels the walk may still move on its axis this frame.</summary>
    ushort PixelsLeft { get; }

    /// <summary>A = the camera's pixel within its tile on the axis, 0 to 7. Changes A and the flags only.</summary>
    void EmitPixelInTileToA(bool horizontal);

    /// <summary>The camera is about to move on the axis this frame. Changes A and the flags only.</summary>
    void EmitMoving(bool horizontal);

    /// <summary>
    /// Moves the camera A pixels, 1 to 7, forward or back on the axis, never across its tile's edge. May change any
    /// register.
    /// </summary>
    void EmitMoveInsideTile(bool horizontal, bool forward);

    /// <summary>
    /// The camera at its tile's edge on the axis crosses it by one pixel, forward or back: the cursors follow and the
    /// edge it brought into view waits for the commit. When the crossing must wait, as for a full queue, it jumps to
    /// <paramref name="held"/> with the camera unmoved. May change any register.
    /// </summary>
    void EmitCross(bool horizontal, bool forward, string held);
}
