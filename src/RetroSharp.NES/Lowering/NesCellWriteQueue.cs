namespace RetroSharp.NES.Lowering;

using RetroSharp.Parser;
using Writes = RetroSharp.NES.NesRuntimeMemoryLayout.TilemapWrites;

/// <summary>
/// The NES's hardware queue of deferred name-table cell writes (<c>vblank_cell_write</c>, <c>vblank_cell_room</c>,
/// <c>vblank_cell_flush</c>, #3346), which a machine extension writes its own cells through: entries of a name-table
/// address (high byte first) and a tile, their count in bytes, and the routines that join it.
/// </summary>
public static class NesCellWriteQueue
{
    /// <summary>A = a tile, X = the low byte of its name-table address and Y the high: drops an address past the name table, then joins.</summary>
    public const string CheckedWriteLabel = "nes_tilemap_queue_set";

    /// <summary>A = a tile, X = the low byte of a name-table address within it and Y the high: joins the queue. Keeps Y.</summary>
    public const string WriteLabel = "nes_tilemap_queue_cell";

    /// <summary>vblank_cell_write's routine: A = a tile, the stack holding its row above its column, pushed by the caller.</summary>
    public const string CellLabel = "nes_tilemap_cell";

    /// <summary>The queue's whole reservation, entries and count.</summary>
    public const int Bytes = Writes.Bytes;

    /// <summary>The bytes of an entry.</summary>
    public const int EntryBytes = Writes.EntryBytes;

    /// <summary>The entries the queue holds.</summary>
    public const int Capacity = Writes.Capacity;

    /// <summary>The bytes the queue's entries take, which a write that finds them all taken waits for a vertical blank to empty.</summary>
    public static ushort Count => Writes.Count;

    /// <summary>
    /// In a routine called with a column and a row pushed (the column first) that then pushed A: jumps to
    /// <paramref name="drop"/> when the row is at or past <paramref name="rows"/>. Clobbers A and X.
    /// </summary>
    public static void EmitDropStackRowAtOrPast(INesCodeBuilder builder, int rows, string drop)
    {
        var inside = builder.CreateLabel("nes_tilemap_set_row");
        builder.TransferStackPointerToX();
        builder.LoadAAbsoluteX(0x0104);
        builder.CompareImmediate(rows);
        builder.BranchRelative(0x90, inside); // BCC
        builder.JumpAbsolute(drop);
        builder.Label(inside);
    }

    /// <summary>
    /// A call of <c>(x, y, tile)</c> to a routine of <see cref="EmitQueueStackCell"/>'s convention at
    /// <paramref name="label"/>: x and y pushed in that order, the tile in A, then both pulled again.
    /// </summary>
    public static void EmitStackCellCall(INesCodeBuilder builder, INesExpressionEmitter expressions, FunctionCall call, string label)
    {
        var args = call.Parameters.ToList();
        expressions.EmitExpressionToA(args[0]);
        expressions.PushTemporaryA();
        expressions.EmitExpressionToA(args[1]);
        expressions.PushTemporaryA();
        expressions.EmitExpressionToA(args[2]);
        builder.CallSubroutine(label);
        expressions.PopTemporaryA();
        expressions.PopTemporaryA();
    }

    /// <summary>The queue's entries go: they were for a screen a new one replaces. Clobbers A.</summary>
    public static void EmitDiscard(INesCodeBuilder builder)
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Writes.Count);
    }

    /// <summary>
    /// In a routine called with a column and a row pushed (the column first) that then pushed A: the cell of the
    /// column shifted left by <paramref name="shift"/> plus <paramref name="column"/>, wrapping in its row, and of the
    /// row shifted alike plus <paramref name="row"/>, takes the pushed tile, after <paramref name="translateTile"/>
    /// (which takes it in A and leaves the cell's tile in A, free to use X) turns it into the cell's, and joins the queue
    /// checked (<see cref="CheckedWriteLabel"/>). Clobbers A, X and Y.
    /// </summary>
    public static void EmitQueueStackCell(INesCodeBuilder builder, int shift, int column, int row, Action? translateTile)
    {
        // The stack, from X = the stack pointer: the pushed tile, the return address, the row, the column.
        const ushort Tile = 0x0101;
        const ushort Row = 0x0104;
        const ushort Column = 0x0105;
        var cx = NesRuntimeMemoryLayout.Runtime.IndexScratch;
        var rowScratch = NesRuntimeMemoryLayout.Runtime.ExpressionScratch;
        builder.TransferStackPointerToX();
        builder.LoadAAbsoluteX(Column);
        for (var i = 0; i < shift; i++)
        {
            builder.ShiftLeftA();
        }

        builder.ClearCarry();
        builder.AddImmediate(column);
        builder.AndImmediate(31);
        builder.StoreAZeroPage(cx);
        builder.LoadAAbsoluteX(Row);
        for (var i = 0; i < shift; i++)
        {
            builder.ShiftLeftA();
        }

        builder.ClearCarry();
        builder.AddImmediate(row);
        builder.StoreAZeroPage(rowScratch);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ClearCarry();
        builder.AddImmediate(0x20);
        builder.TransferAToY();
        builder.LoadAZeroPage(rowScratch);
        for (var i = 0; i < 5; i++)
        {
            builder.ShiftLeftA();
        }

        builder.ClearCarry();
        builder.AddZeroPage(cx);
        builder.StoreAZeroPage(cx);
        builder.LoadAAbsoluteX(Tile);
        translateTile?.Invoke();
        builder.LoadXZeroPage(cx);
        builder.CallSubroutine(CheckedWriteLabel);
    }
}
