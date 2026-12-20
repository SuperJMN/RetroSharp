namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The entries a program's read of a box's rows holds (#3925, #3753): <c>nes_cell_rows</c>, or the pack's
/// <c>worldpack_collision_rows</c> where its cells are read in place. Scene.TouchTiles marks each of the box's first
/// rows with a cell that has a kind (<see cref="MarksRows"/>); a box query (WorldAabbTiles, WorldAabbHitTop) ends at
/// the first row with a cell that has one of its flags (<see cref="EndsAtHit"/>). A read holds the code of the entries
/// its program asks, and a byte says which one called it only where it holds both. Where no world may be active yet,
/// <see cref="ActiveWorld"/> is the byte of the map activation that names the active one.
/// </summary>
internal readonly record struct NesCellRowsEntries(bool MarksRows, bool EndsAtHit, ushort? ActiveWorld)
{
    public bool ChoosesAtRunTime => MarksRows && EndsAtHit;

    /// <summary>
    /// The first column of a row's first cell with a kind in the rows of a walk (#4773): A = the cell's column, counted
    /// from the first the row reads, so that a box reaching left of the world answers an earlier column, never a later
    /// one; the byte at <paramref name="first"/> becomes it if it is smaller. Clobbers A.
    /// </summary>
    public static void EmitFirstColumn(INesCodeBuilder builder, ushort first)
    {
        var later = builder.CreateLabel("nes_rows_column_later");
        builder.CompareAbsolute(first);
        builder.BranchRelative(0xB0, later); // BCS
        builder.StoreAAbsolute(first);
        builder.Label(later);
    }
}

/// <summary>Emission helpers for <see cref="NesCellRowsBox"/>.</summary>
internal static class NesCellRowsBoxExtensions
{
    /// <summary>
    /// The box entry's work before the walk, A = the flags asked, stored at <paramref name="flags"/>: Columns and Rows
    /// hold the box's width and height less one and the column and row its first pixel; they become the cells it
    /// covers on each axis, 1 to 33, and its first cell.
    /// </summary>
    public static void EmitBoxCells(this NesCellRowsBox box, INesCodeBuilder builder, ushort flags)
    {
        builder.StoreAAbsolute(flags);
        foreach (var (pixel, cells) in new[] { (box.ColumnLow, box.Columns), (box.RowLow, box.Rows) })
        {
            // (pixel & 7) + size - 1, its ninth bit through the carry, >> 3, + 1.
            builder.LoadAAbsolute(pixel);
            builder.AndImmediate(7);
            builder.ClearCarry();
            builder.AddAbsolute(cells);
            builder.RotateRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.TransferAToX();
            builder.IncrementX();
            builder.StoreXAbsolute(cells);
        }

        box.EmitPixelsToCells(builder);
    }

    /// <summary>The first pixel's column and row become its cell's, signed: each shift keeps the sign. Clobbers A and X.</summary>
    public static void EmitPixelsToCells(this NesCellRowsBox box, INesCodeBuilder builder)
    {
        var shift = builder.CreateLabel("nes_box_cells_shift");
        builder.LoadXImmediate(SdkAabbWorldTiles.Shift);
        builder.Label(shift);
        foreach (var (low, high) in new[] { (box.ColumnLow, box.ColumnHigh), (box.RowLow, box.RowHigh) })
        {
            builder.LoadAAbsolute(high);
            builder.CompareImmediate(0x80); // carry = the sign
            builder.RotateRightAbsolute(high);
            builder.RotateRightAbsolute(low);
        }

        builder.DecrementX();
        builder.BranchRelative(0xD0, shift); // BNE
    }
}
