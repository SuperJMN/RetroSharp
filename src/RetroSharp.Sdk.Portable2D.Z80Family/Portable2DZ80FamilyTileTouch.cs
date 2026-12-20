namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>What Portable2D's shared Z80-family tile-kind scan emitter needs from its target.</summary>
public interface IPortable2DZ80FamilyTileTouchPrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    /// <summary>Whether the program sets tiles at run time so changed cells must be consulted.</summary>
    bool ReadsChangedCells { get; }

    /// <summary>Label of the collectibles' kind fixup routine, or null when the program does not collect.</summary>
    string? KindFixupLabel { get; }

    ushort CountAddress { get; }

    ushort XLowAddress { get; }

    ushort YLowAddress { get; }

    ushort WidthLess1Address { get; }

    ushort HeightLess1Address { get; }

    ushort CornerXLowAddress { get; }

    ushort CornerYLowAddress { get; }

    ushort EndXLowAddress { get; }

    ushort EndYLowAddress { get; }

    ushort MaskAddress { get; }

    ushort ModeAddress { get; }

    void EmitWordToAddress(SdkWordExpression value, ushort address);

    void EmitByteToA(SdkByteExpression value);

    void EmitJumpUnlessChangeOnRows(int heightLess1, string none);

    void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap);

    void EmitLocateAndWorldFlagsRoutines();

    /// <summary>
    /// The routine at <see cref="Portable2DZ80FamilyTileTouch.RowsLabel"/>, which reads the world as it holds it:
    /// XLow, YLow = the world pixel of a box's first cell, D = its rows and E = its columns, 1 to 255 each. H =
    /// which of the box's first <see cref="SdkWorldTileKindScanCall.RowsAnswered"/> rows hold a cell whose flags
    /// byte has a kind, bit 0 for the first, and L = the first column, 0 for the box's first, of those rows' first
    /// cells with one (#4773). A cell outside the active world has none. May clobber every register.
    /// </summary>
    void EmitKindRowsRoutine();

    /// <summary>
    /// Jumps to <paramref name="none"/> while no world is active, on a target whose cell read does not answer 0 by
    /// itself then. Changes only A.
    /// </summary>
    void EmitJumpWhileNoWorldActive(string none);
}

/// <summary>
/// The kinds of a box of cells on a Z80-family target (#3703), behind <c>Scene.TileKindAt</c> and
/// <c>Scene.TouchTiles</c> (<see cref="SdkWorldTileKindScanCall"/>), emitted once for the Game Boy, the Master System
/// and the Game Gear (ADR 0016 D3.2, ADR 0019 D4): the call, and the two routines it reaches.
/// </summary>
public sealed class Portable2DZ80FamilyTileTouch(IPortable2DZ80FamilyTileTouchPrimitives target)
{
    public const string CellLabel = "touch_cell";
    public const string BoxLabel = "touch_rows";
    public const string RowsLabel = "world_kind_rows";

    private const string KindAtLabel = "settile_kind_at";
    private const string WorldFlagsLabel = "world_cell_flags";
    private const string SplitLabel = "settile_split";
    private const byte BoxRowsMode = 2;

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    /// <summary>
    /// The first column of a row's first cell with a kind in a target's <see cref="RowsLabel"/> (#4773): the byte at
    /// <paramref name="first"/> becomes the cell's column if that is smaller, its column counted from the first the row
    /// reads, so that a box reaching left of the world answers an earlier column, never a later one; the cell's row has
    /// the register <paramref name="subtract"/> subtracts (SUB B, SUB D) cells left, this one included, of the byte at
    /// <paramref name="columns"/>, the cells the row reads. Clobbers A and HL.
    /// </summary>
    public static void EmitFirstColumn(IZ80FamilyCodeBuilder builder, ushort columns, byte subtract, ushort first)
    {
        var later = builder.CreateLabel("kind_rows_column_later");
        builder.LoadA(columns);
        builder.Emit(subtract);
        builder.LoadHl(first);
        builder.Emit(0xBE); // CP (HL)
        builder.JumpRelative(0x30, later); // JR NC
        builder.Emit(0x77); // LD (HL),A
        builder.Label(later);
    }

    /// <summary>The call: the box's first pixel into the pixel scratch, then the routine of its form; HL = its answer.</summary>
    public void EmitScan(SdkWorldTileKindScanCall operation)
    {
        if (operation.IsOneCell)
        {
            target.EmitWordToAddress(operation.Left, target.XLowAddress);
            target.EmitWordToAddress(operation.Top, target.YLowAddress);
            Builder.Call(CellLabel);
            return;
        }

        // D = the rows and E = the columns: the rows wait on the stack while the columns are read.
        target.EmitWordToAddress(operation.Left, target.XLowAddress);
        target.EmitWordToAddress(operation.Top, target.YLowAddress);
        target.EmitByteToA(operation.Rows);
        Builder.PushAf();
        target.EmitByteToA(operation.Columns);
        Builder.LoadEFromA();
        Builder.PopAf();
        Builder.LoadDFromA();
        Builder.Call(BoxLabel);
    }

    /// <summary>
    /// The routines of the program's reads: <c>touch_cell</c> for the boxes of one cell (<paramref name="cell"/>), and
    /// <c>touch_rows</c> with the target's read of a box's rows for the others (<paramref name="box"/>).
    /// </summary>
    public void EmitRoutines(bool cell, bool box)
    {
        if (cell)
        {
            EmitCellRoutine();
        }

        if (box)
        {
            EmitBoxRoutine();
        }
    }

    // XLow, YLow = a world pixel: HL = the kind of the one cell under it.
    private void EmitCellRoutine()
    {
        var world = Builder.CreateLabel("touch_cell_world");
        var kind = Builder.CreateLabel("touch_cell_kind");
        var none = Builder.CreateLabel("touch_cell_none");
        Builder.Label(CellLabel);
        target.EmitJumpWhileNoWorldActive(none);
        if (target.ReadsChangedCells)
        {
            Builder.LoadA(target.CountAddress);
            Builder.Emit(0xB7); // OR A
            Builder.JumpRelative(0x28, world); // JR Z: no change
            Builder.Call(KindAtLabel);
            Builder.JumpRelative(0x18, kind); // JR
        }

        Builder.Label(world);
        Builder.Call(WorldFlagsLabel);
        for (var shift = 0; shift < WorldTileKinds.Shift; shift++)
        {
            Builder.ShiftRightLogicalA();
        }

        if (target.KindFixupLabel is { } fixup)
        {
            Builder.Call(fixup);
        }

        Builder.Label(kind);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.Return();
        Builder.Label(none);
        Builder.LoadHl(0);
        Builder.Return();
        target.EmitLocateAndWorldFlagsRoutines();
    }

    // XLow, YLow = the world pixel of a box's first cell, D = its rows, E = its columns: H = the rows that hold a
    // kind and L = the first column, as the scene shows them: while a change lies under the box, the rows settile_split
    // finds in its parts (#4127), the world's runs between its changed cells and the changed cells whose tiles have a
    // kind, and column 0; otherwise those the target finds, as the world holds them.
    private void EmitBoxRoutine()
    {
        Builder.Label(BoxLabel);
        if (!target.ReadsChangedCells)
        {
            Builder.Label(RowsLabel);
            target.EmitKindRowsRoutine();
            return;
        }

        var world = Builder.CreateLabel("touch_rows_world");
        var restore = Builder.CreateLabel("touch_rows_restore");
        var xOverlap = Builder.CreateLabel("touch_rows_x_overlap");
        var capped = Builder.CreateLabel("touch_rows_capped");
        Builder.LoadA(target.CountAddress);
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xCA, RowsLabel); // JP Z: no change

        // No change on the rows the answer is for, from the box's first pixel, leaves the box to the world.
        Builder.PushDe();
        Builder.LoadDeAbsolute(target.YLowAddress);
        target.EmitJumpUnlessChangeOnRows((SdkWorldTileKindScanCall.RowsAnswered * 8) - 1, world);
        Builder.PopDe();
        Builder.LoadAFromE();
        Builder.StoreA(target.WidthLess1Address);
        Builder.LoadAFromD();
        Builder.StoreA(target.HeightLess1Address);

        // The box's columns, from its first cell's first pixel to its last pixel column: skip settile_split when they
        // miss the changed cells' horizontal bounds (#4161).
        Builder.LoadHlAbsolute(target.XLowAddress);
        Builder.LoadAFromL();
        Builder.AndImmediate(0xF8);
        Builder.LoadLFromA();
        Builder.StoreHlAbsolute(target.CornerXLowAddress);
        Builder.LoadDeFromHl();
        Builder.LoadA(target.WidthLess1Address);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.AddHlHl();
        Builder.AddHlHl();
        Builder.AddHlHl();
        Builder.DecrementHl();
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(target.EndXLowAddress);
        target.EmitJumpUnlessRangeOverlapsChangeColumns(restore, xOverlap);

        // The box from its first cell's first pixel to the last pixel row of the last row the answer is for.
        Builder.Label(xOverlap);
        Builder.LoadHlAbsolute(target.YLowAddress);
        Builder.LoadAFromL();
        Builder.AndImmediate(0xF8);
        Builder.LoadLFromA();
        Builder.StoreHlAbsolute(target.CornerYLowAddress);
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        Builder.LoadA(target.HeightLess1Address);
        Builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
        Builder.JumpRelative(0x38, capped); // JR C
        Builder.LoadAImmediate(SdkWorldTileKindScanCall.RowsAnswered);
        Builder.Label(capped);
        Builder.AddAFromA();
        Builder.AddAFromA();
        Builder.AddAFromA();
        Builder.DecrementA();
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(target.EndYLowAddress);
        Builder.LoadAImmediate(WorldTileKinds.Mask);
        Builder.StoreA(target.MaskAddress);
        Builder.LoadAImmediate(BoxRowsMode);
        Builder.StoreA(target.ModeAddress);
        Builder.Call(SplitLabel);
        Builder.Emit(0xD0); // RET NC: answered

        // No change under the box: the world's rows, D = its rows and E = its columns again.
        Builder.Label(restore);
        Builder.LoadA(target.HeightLess1Address);
        Builder.LoadDFromA();
        Builder.LoadA(target.WidthLess1Address);
        Builder.LoadEFromA();
        Builder.JumpRelative(0x18, RowsLabel); // JR
        Builder.Label(world);
        Builder.PopDe();
        Builder.Label(RowsLabel);
        target.EmitKindRowsRoutine();
    }
}
