namespace RetroSharp.Sdk.Portable2D.Z80Family;

/// <summary>
/// Where a Z80-family target keeps the edge lists of the rows its camera queues over a world taller than the screen
/// (ADR 0016 D3.2): two lists, or one, each a header of the source row, its tilemap row, the span of columns the row
/// streams and its count, then its writes, each a tilemap address (a word) and a tile; and the
/// scratch of the routines that fill and write them. A free list's count is the column lists' free count.
/// </summary>
/// <param name="List0">The first list.</param>
/// <param name="List1">The second list; the first again for a camera that queues one row at a time and commits it
/// before the next (<see cref="IZ80FamilyRowListPrimitives.QueuedRows"/> none), which keeps one list.</param>
/// <param name="ListLow">The word of the list a fill or a write joins.</param>
/// <param name="SourceRow">The source row of the row a list fills, or of the cell a write redraws.</param>
/// <param name="TargetRow">The tilemap row of the row a list fills.</param>
/// <param name="Span">The span of the row a list fills, four bytes: its first local column (a word), the tilemap column
/// of that column and how many columns it holds.</param>
/// <param name="LocalColumn">The local column of the cell a write redraws, whose high byte is at
/// <paramref name="LocalColumnHigh"/>.</param>
/// <param name="LocalColumnHigh">The high byte of that column.</param>
/// <param name="Joined">The byte a write that joined a row's list sets.</param>
/// <param name="Capacity">The writes the list a write joins holds at most.</param>
/// <param name="CountLow">The word of the count of the list a write joins.</param>
/// <param name="AddressLow">The word of the tilemap address of the write a list takes, which a waiting column's list
/// takes too, under a camera that queues its rows apart (<see cref="IZ80FamilyRowListPrimitives.QueuedRows"/>); none
/// for a camera that keeps one list, which never crosses a cell into a column's list.</param>
/// <param name="TilesLow">The word of the tiles a fill reads on the row.</param>
/// <param name="SubRow">The 8x8 row of the row's cells within their authored cell.</param>
public sealed record Z80FamilyRowListLayout(
    ushort List0,
    ushort List1,
    ushort ListLow,
    ushort SourceRow,
    ushort TargetRow,
    ushort Span,
    ushort LocalColumn,
    ushort LocalColumnHigh,
    ushort Joined,
    ushort Capacity,
    ushort CountLow,
    ushort? AddressLow,
    ushort TilesLow,
    ushort SubRow);

/// <summary>
/// What the shared row edge lists (<see cref="Z80FamilyRowLists"/>) need from a Z80-family target beside the column
/// lists' primitives (ADR 0016 D3.2): where the lists live, which rows the camera queues, how many writes the lists
/// take, and how a cell reaches the tilemap. No member takes a plan type.
/// </summary>
public interface IZ80FamilyRowListPrimitives : IZ80FamilyColumnListPrimitives
{
    Z80FamilyRowListLayout RowLists { get; }

    /// <summary>
    /// The rows the camera has queued, read when a row is queued; none for a camera that queues one row at a time and
    /// commits it before it queues the next, which keeps one list, the first: its queued row takes it.
    /// </summary>
    Z80FamilyQueuedEdges? QueuedRows { get; }

    /// <summary>The writes a row's list takes at most.</summary>
    int RowListTiles { get; }

    /// <summary>The writes a column's list takes at most from the cells of a waiting row, for a camera that may queue a
    /// column and a row together.</summary>
    int ColumnListTiles { get; }

    /// <summary>The columns of the tilemap, a power of two at which tilemap columns wrap.</summary>
    int TilemapColumns { get; }

    /// <summary>
    /// Whether a row's span counts its columns round the active world's, as the camera does (#1786): a span across
    /// the world's edge then shows a column past it, and over a world narrower than the span at more than one place,
    /// where a cell joins the list.
    /// </summary>
    bool SpanCountsRound { get; }

    /// <summary>
    /// For <see cref="SpanCountsRound"/>: HL = the column HL holds from the one DE holds, counted round the active
    /// world's width, or before any activation the map's, and DE = the columns between the places a span shows a
    /// column at: that width, or 256 or more, past any span, for a world the target shows once (a target that blanks
    /// staged columns outside a scene that shows once may also leave DE = the width). Keeps BC.
    /// </summary>
    void EmitCountColumnRound();

    /// <summary>
    /// DE = a tilemap address, A = a tile: a plain camera's commit applies a row's list through it, which by default is
    /// the column lists' write to the tilemap. A target whose camera stages the row in RAM, outside its vertical blank,
    /// patches the staged bytes instead.
    /// </summary>
    void EmitRowListWriteAtDe() => EmitTilemapWriteAtDe();

    /// <summary>
    /// The column lists' TargetColumn = a tilemap column, E = a tilemap row: HL = their tilemap address. Keeps C.
    /// </summary>
    void EmitTilemapAddressToHl();

    /// <summary>
    /// The column lists' SourceLow/High = the source column of a cell a write redraws: jumps to <paramref name="join"/>
    /// with A = its tilemap column (or calls <paramref name="join"/> for each held copy and returns) when the camera's
    /// column cursors hold the column; falls through to the non-wrapping span check when no cursors apply, or returns
    /// directly when the held columns equal the queued row's span and do not hold the column. Keeps C.
    /// </summary>
    void EmitJumpWhenCursorsHoldColumn(string join);
}
