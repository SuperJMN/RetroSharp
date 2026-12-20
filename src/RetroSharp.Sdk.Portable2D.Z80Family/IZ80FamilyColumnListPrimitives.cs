namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Where a Z80-family target keeps the edge lists of the columns its camera queues (ADR 0016 D3.2): two lists, each a
/// header of the source column (a word), its tilemap column and its count, <see cref="Free"/> while the list is free,
/// then up to <see cref="Entries"/> writes of a tilemap address (a word) and a tile; and the scratch of the routines
/// that fill and write them.
/// </summary>
/// <param name="List0">The first list.</param>
/// <param name="List1">The second list; the first again for a camera that queues one column at a time and commits it
/// before the next (<see cref="IZ80FamilyColumnListPrimitives.QueuedColumns"/> none), which keeps one list.</param>
/// <param name="Entries">The writes a list holds at most.</param>
/// <param name="Free">The count of a free list.</param>
/// <param name="ListLow">The word of the list a fill or a write joins.</param>
/// <param name="SourceLow">The word of the source column a routine looks for or fills.</param>
/// <param name="TargetColumn">The tilemap column of the column a fill fills.</param>
/// <param name="Scratch">The tile offset of a collectible's column a fill walks.</param>
/// <param name="Tile">The tile of the write a patch copies.</param>
/// <param name="SubColumn">The 8x8 column within a changed cell a fill walks.</param>
/// <param name="CellRow">The first 8x8 row of the changed cell a fill walks.</param>
/// <param name="Left">The changes a fill has still to read.</param>
public sealed record Z80FamilyColumnListLayout(
    ushort List0,
    ushort List1,
    int Entries,
    byte Free,
    ushort ListLow,
    ushort SourceLow,
    ushort TargetColumn,
    ushort Scratch,
    ushort Tile,
    ushort SubColumn,
    ushort CellRow,
    ushort Left);

/// <summary>
/// The edges of one axis the camera has queued and not committed, which only an edge list may wait for: the kind of the
/// pending stream, its first source edge and, for a double stream, its second.
/// </summary>
/// <param name="Kind">The byte that holds the kind of the pending stream.</param>
/// <param name="EdgeKind">The kind of a pending stream of the axis's edges.</param>
/// <param name="Source">The low byte of the first queued source edge.</param>
/// <param name="SourceHigh">Its high byte, for an axis whose source edges are words; none when they stay below 256.</param>
/// <param name="Count">The byte that holds how many edges the stream queues.</param>
/// <param name="Double">The count of a stream that queues two edges.</param>
/// <param name="SecondSource">The low byte of the second queued source edge.</param>
/// <param name="SecondSourceHigh">Its high byte, as <paramref name="SourceHigh"/>.</param>
public sealed record Z80FamilyQueuedEdges(
    ushort Kind,
    byte EdgeKind,
    ushort Source,
    ushort? SourceHigh,
    ushort Count,
    byte Double,
    ushort SecondSource,
    ushort? SecondSourceHigh);

/// <summary>
/// The slots a packed camera stages its columns and rows in, which an edge list's writes are copied into before a commit.
/// </summary>
/// <param name="Map">The fields of a slot's metadata.</param>
/// <param name="Metadata">The first byte of each slot's metadata.</param>
/// <param name="Payloads">The first byte of each slot's staged tiles, one per tilemap row from its first.</param>
/// <param name="TilemapRows">The rows of the tilemap, a power of two at which a slot's rows wrap.</param>
public sealed record Z80FamilyPackedColumnSlots(
    PackedCameraSlotMap Map,
    IReadOnlyList<ushort> Metadata,
    IReadOnlyList<ushort> Payloads,
    int TilemapRows);

/// <summary>
/// What the shared column edge lists (<see cref="Z80FamilyColumnLists"/>) need from a Z80-family target beside the
/// tile-change primitives (ADR 0016 D3.2): where the lists live, which columns the camera queues, and how a tile reaches
/// the tilemap. No member takes a plan type.
/// </summary>
public interface IZ80FamilyColumnListPrimitives
{
    Z80FamilyColumnListLayout Lists { get; }

    /// <summary>
    /// The word of the active world's first source column, under world activation; none when the program's only world
    /// starts at source column 0.
    /// </summary>
    ushort? WorldOriginColumnLow { get; }

    /// <summary>
    /// Whether a column the camera queues may lie outside the program's only world, which then holds none of its cells:
    /// past a scene the screen shows once, where the camera's columns are words that do not count round.
    /// </summary>
    bool QueuesColumnsPastWorld { get; }

    /// <summary>
    /// The columns the camera has queued, read when a column is queued; none for a camera that queues one column at a
    /// time and commits it before it queues the next, which keeps one list, the first: its queued column takes it.
    /// </summary>
    Z80FamilyQueuedEdges? QueuedColumns { get; }

    /// <summary>
    /// TargetColumn = the tilemap column of a queued column, C = a tile: HL = the tilemap place of the 8x8 row
    /// <paramref name="y"/> below the local row at <paramref name="firstRow"/> when the queued column holds that row,
    /// else jumps to <paramref name="skip"/>. The column's fill and the enqueue hand the place to the column's list.
    /// May clobber every register but C.
    /// </summary>
    void EmitColumnPlaceToHl(ushort firstRow, int y, string skip);

    /// <summary>
    /// The rows the edge lists count above the world's row 0: a cell's row in a list is its world row plus this. The
    /// enqueue adds it to the cell's row, and a fill adds it to the rows it walks.
    /// </summary>
    int EdgeListRowPadding => 0;

    /// <summary>A = a tile, DE = its tilemap address, in the vertical blank: the tile goes to the tilemap. Keeps C and HL.</summary>
    void EmitTilemapWriteAtDe();

    /// <summary>
    /// Whether the camera stages a column in RAM when it queues it, so each write of the queued column goes straight
    /// into the staged column (<see cref="EmitStagedColumnWrite"/>) and its list keeps its header alone, which tells
    /// the enqueue that the column waits and which the camera frees at the commit; false for a target whose list
    /// keeps the writes, for a patch or the vertical blank.
    /// </summary>
    bool StagesQueuedColumns => false;

    /// <summary>
    /// For <see cref="StagesQueuedColumns"/>: HL = the tilemap place of a tile of the queued column, C = the tile: the
    /// tile goes into the staged column. Keeps C.
    /// </summary>
    void EmitStagedColumnWrite() =>
        throw new InternalCompilerError("A target that stages a queued column says how a write reaches the staged column.");
}

/// <summary>
/// What a target whose camera stages its edges adds to <see cref="IZ80FamilyColumnListPrimitives"/>: the slots,
/// which an edge list's writes are copied into before a commit.
/// </summary>
public interface IZ80FamilyPackedColumnListPrimitives
{
    /// <summary>The slots the program's camera stages its edges in, or none for a program whose camera stages none.</summary>
    Z80FamilyPackedColumnSlots? PackedSlots { get; }

    /// <summary>DE = a tilemap address: A = its tilemap row. May clobber B.</summary>
    void EmitTilemapRowFromDe();

    /// <summary>A = the low byte of a tilemap address: A = its tilemap column.</summary>
    void EmitTilemapColumnFromAddressLow();
}
