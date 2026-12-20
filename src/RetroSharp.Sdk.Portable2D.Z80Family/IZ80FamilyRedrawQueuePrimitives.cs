namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Where a Z80-family target keeps the queue of tilemap writes that redraw collected and changed cells the tilemap
/// holds (ADR 0016 D3.2): its count, and its entries, each the tilemap place (a word), the tile and the target's stamp,
/// in one 256-byte page.
/// </summary>
/// <param name="Count">The number of writes the queue holds.</param>
/// <param name="Entries">The first entry.</param>
/// <param name="EntryBytes">The bytes of an entry: three, then the stamp's.</param>
/// <param name="Capacity">The writes the queue holds at most.</param>
/// <param name="WritesPerTile">
/// The places the tilemap shows a world column at most, each of which takes a cell's redraw: 1, or more where the
/// target's tilemap shows an active world narrower than the screen more than once. A write a waiting column's list takes
/// then goes to the tilemap's other places too.
/// </param>
public sealed record Z80FamilyRedrawQueueLayout(ushort Count, ushort Entries, int EntryBytes, int Capacity, int WritesPerTile = 1)
{
    /// <summary>The bytes of an entry past its place and its tile.</summary>
    public int StampBytes => EntryBytes - 3;
}

/// <summary>
/// Where a Z80-family target's redraw queue keeps an entry's stamp along one axis, a byte, which the shared drain
/// compares with the camera under the plan's drop rule of the axis (<see cref="WorldCollectiblePlan.ColumnStaleness"/>,
/// <see cref="WorldCollectiblePlan.RowStaleness"/>). The entry's stamps follow its place and its tile, the column's
/// first.
/// </summary>
/// <param name="Camera">The byte of the camera's position along the axis, in the same units as the stamp.</param>
public sealed record Z80FamilyQueueStamp(ushort Camera);

/// <summary>
/// What the shared redraw queue (<see cref="Z80FamilyRedrawQueue"/>) needs from a Z80-family target beside the column
/// lists' primitives, whose <see cref="IZ80FamilyColumnListPrimitives.EmitTilemapWriteAtDe"/> writes an entry (ADR 0016
/// D3.2): where the queue lives, whether and where the tilemap holds a cell, how an entry is stamped and where each
/// stamp lies, and when the vertical blank has room for the drain. No member decides which edge list or the queue
/// takes a write, in which order the enqueue tries them, in which order the drain walks the queue, which writes it
/// drops (the plan's rule, ADR 0016 D2.2) or what a full queue does.
/// </summary>
public interface IZ80FamilyRedrawQueuePrimitives : IZ80FamilyColumnListPrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    Z80FamilyRedrawQueueLayout Queue { get; }

    /// <summary>
    /// The byte that holds 0 while every queued write still holds its place, as while the tilemap holds the world as
    /// boot drew it; none for a target whose stamps tell it always, or whose queue holds only writes that hold their
    /// place, the routes that write a place again having taken its writes out.
    /// </summary>
    ushort? HoldsAllWhileZero { get; }

    /// <summary>The stamp of a queued write's column; none when the entry carries none.</summary>
    Z80FamilyQueueStamp? ColumnStamp { get; }

    /// <summary>The stamp of a queued write's row; none when the entry carries none.</summary>
    Z80FamilyQueueStamp? RowStamp { get; }

    /// <summary>
    /// In the enqueue, no edge list having taken the write: HL = the cell's local 8x8 column, E = its local 8x8 row,
    /// C = its tile, the column lists' SourceLow/High = its source column. Returns when the tilemap does not hold the
    /// cell, which its edge then streams in; else HL = its tilemap place and what <see cref="EmitStampEntry"/> reads is
    /// set. Keeps C.
    /// </summary>
    void EmitResidentPlaceToHl();

    /// <summary>
    /// HL = the stamp of the entry the queue appends, its place and its tile written: the stamp's bytes. May clobber A,
    /// B, DE and HL; keeps the count.
    /// </summary>
    void EmitStampEntry();

    /// <summary>
    /// In the vertical blank, the queue holding writes: falls through when the blank has room for the drain, else
    /// jumps to <paramref name="wait"/> or returns, keeping the queue for a later one. May clobber A, B and HL. Only for
    /// a target that drains the whole queue or none of it.
    /// </summary>
    void EmitAdmitDrain(string wait) =>
        throw new InternalCompilerError("A target that drains what fits admits no whole queue.");

    /// <summary>
    /// Whether the drain writes the oldest entries the vertical blank has room for and keeps the rest, in order, for a
    /// later one (<see cref="EmitWritesWithRoomToA"/>), instead of admitting the whole queue or none of it
    /// (<see cref="EmitAdmitDrain"/>).
    /// </summary>
    bool DrainsWhatFits => false;

    /// <summary>
    /// In the drain, the queue holding writes: A = how many of its writes the rest of the vertical blank has room for,
    /// at most the queue's capacity, and none outside it. May clobber B and HL.
    /// </summary>
    void EmitWritesWithRoomToA() =>
        throw new InternalCompilerError("Only a target that drains what fits counts the writes it has room for.");
}
