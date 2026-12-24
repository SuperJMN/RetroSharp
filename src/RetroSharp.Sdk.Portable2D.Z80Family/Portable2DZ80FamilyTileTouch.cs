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

    void EmitWordToAddress(SdkWordExpression value, ushort address);

    void EmitByteToA(SdkByteExpression value);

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
            Builder.Label(BoxLabel);
            Builder.Label(RowsLabel);
            target.EmitKindRowsRoutine();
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
        Builder.ShiftARight(WorldTileKinds.Shift);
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
}
