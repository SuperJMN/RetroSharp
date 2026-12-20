namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;

/// <summary>A camera cursor: the byte that holds its cell, and the byte of the cell's high part when it has one.</summary>
/// <param name="Low">The byte that holds the cell, or its low byte.</param>
/// <param name="High">The high byte, for a cursor that may pass cell 255; a step uses it only when the plan says the
/// axis passes it.</param>
public readonly record struct Portable2DZ80FamilyCameraCursor(ushort Low, ushort? High = null);

/// <summary>Where the edges a step brings into view on one axis wait for the commit.</summary>
/// <param name="Kind">The byte that holds the kind of the waiting edges, 0 when none waits.</param>
/// <param name="Count">The byte that holds how many wait, for a queue that holds two; none for a queue of one.</param>
/// <param name="Capacity">The edges the queue holds: one, or two with a count.</param>
public sealed record Portable2DZ80FamilyEdgeQueue(ushort Kind, ushort? Count, int Capacity);

/// <summary>
/// One value a queued edge keeps: copied from <paramref name="From"/>, or <paramref name="Value"/> when none, into
/// <paramref name="First"/> for the queue's first edge and <paramref name="Second"/> for its second.
/// </summary>
public readonly record struct Portable2DZ80FamilyEdgeField(ushort First, ushort? Second, ushort? From, byte Value = 0);

/// <summary>One axis of the camera: the cursors a step moves and the queue its edges wait in.</summary>
/// <param name="Ring">The cursors that hold background ring cells, which wrap in the plan's ring.</param>
/// <param name="Source">The cursors that hold world cells, which wrap in the plan's world.</param>
/// <param name="Queue">The queue the axis's edges wait in; the other axis's too when the two share it.</param>
public sealed record Portable2DZ80FamilyCameraAxis(
    IReadOnlyList<Portable2DZ80FamilyCameraCursor> Ring,
    IReadOnlyList<Portable2DZ80FamilyCameraCursor> Source,
    Portable2DZ80FamilyEdgeQueue Queue);

/// <summary>
/// What the shared camera cursor step and edge queue (<see cref="Portable2DZ80FamilyCameraEdges"/>) need from a Z80-family
/// target (ADR 0016 D3.2, ADR 0019 D4): the builder and, for each axis, where its cursors live and where its edges wait.
/// No member takes a plan type: the emitter reads the plan, the target answers about its memory.
/// </summary>
public interface IPortable2DZ80FamilyCameraEdgePrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    /// <summary>The column cursors and the queue of the columns a step brings into view.</summary>
    Portable2DZ80FamilyCameraAxis Columns { get; }

    /// <summary>The row cursors and the queue of the rows a step brings into view.</summary>
    Portable2DZ80FamilyCameraAxis Rows { get; }
}
