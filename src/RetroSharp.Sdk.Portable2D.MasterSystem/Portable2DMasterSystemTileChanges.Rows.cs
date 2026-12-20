namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;

/// <summary>
/// Scene.Collect and Scene.SetTile under a camera that streams rows on the Master System and the Game Gear (#1503,
/// #2232), over a world of any height (#3389). The camera stages the row it brings into view in RAM, outside the VBlank
/// (<see cref="Portable2DMasterSystemRam.StagedRowBlock"/>), and the row's edge list
/// (<see cref="Z80FamilyRowLists"/>, ADR 0016 D3.2), filled when the step queues the row, patches the replacement tiles
/// of its collected cells and the tiles of its changed cells into the staged bytes; a write a call queues for a cell of
/// that row joins the list before the frame wait stages the row. The VBlank only copies the staged row to the name
/// table, so a cell never comes back as the camera scrolls up or down and back, and the row costs the VBlank the same
/// whatever it holds.
/// </summary>
/// <remarks>
/// <para>
/// A write a call queues goes to the name-table row of its world row, counted from the camera's Y (the top row cursor
/// wraps at the scene's height, #3374) and placed from the top slot, wrapping at the name table's 28 rows, when the
/// camera streams the row and its cursors hold the column. A column's edge list takes the rows the same way.
/// </para>
/// <para>
/// A row's list holds a name-table address once and all its addresses lie in one row, so it takes up to 32 tiles, a
/// whole row of collected and changed cells, and needs no room check or cap on the cells a row holds. The column is the
/// part that still writes its list in the VBlank, beside the staged row's copy; the busy-VBlank test in
/// MasterSystemSetTileTests runs the worst frame, a column and a row with their cells, 64 sprites and a full queue, and
/// docs/MasterSystemTarget.md gives its lines. The staged row is the camera's
/// (<see cref="Portable2DMasterSystemRam.StagedRowBlock"/>), in every camera that streams rows.
/// </para>
/// </remarks>
internal sealed partial class Portable2DMasterSystemTileChanges
{
    private Z80FamilyRowLists? rowLists;

    /// <summary>
    /// Whether the camera streams rows over a world whose tiles change (#1503), so each written row redraws its collected
    /// and changed cells.
    /// </summary>
    internal bool StreamsRows { get; }

    /// <summary>
    /// The edge list of the row the camera stages, filled when the camera queues it and patched into the staged row
    /// before the commit: a row the camera streams, or a band's row (Portable2DMasterSystemRam.SceneRowsBlock), whose list the stage fills
    /// and patches at once, so nothing else waits on it (#3984). None for a program that stages no row with its
    /// collected and changed cells.
    /// </summary>
    internal Z80FamilyRowLists? RowLists => HasRowLists
        ? rowLists ??= new Z80FamilyRowLists(
            new MasterSystemTileChangePrimitives(this),
            TileChangeEmitter,
            IsUsed ? CollectibleEmitter : null,
            SetsTiles)
        : null;

    /// <summary>
    /// Whether a program's camera streams rows over a world whose tiles change, whatever its height: one that collects
    /// tiles some world holds, or changes tiles some world names, under a camera that scrolls vertically.
    /// </summary>
    private static bool StreamsRowsOf(Portable2DMasterSystemBackgroundSetup background, SdkCameraStreamingFeatures features, bool collects)
    {
        if (!features.UsesCamera || !features.StreamsRows || background.Maps.Count == 0)
        {
            return false;
        }

        var sets = background.SetTileNames.Count != 0 && background.Maps.Any(map => map.TileChanges is not null);
        return collects || sets;
    }

    // A = a world row's row below the camera's top row, below StreamedRows: A = its name-table row. Clobbers B.
    private void EmitSlotOfRelativeRow()
    {
        var nameTableRows = checked((byte)Context.Hardware.NameTableRows);
        var ready = Builder.CreateLabel("collect_slot_ready");
        Builder.LoadBFromA();
        Builder.LoadA(ram.Camera.Required().TopSlot);
        Builder.AddAFromB();
        Builder.CompareImmediate(nameTableRows);
        Builder.JumpRelative(0x38, ready); // JR C
        Builder.SubtractAImmediate(nameTableRows);
        Builder.Label(ready);
    }

    // In a column's fill, the 8x8 row `y` below the world row at `row`: A = its name-table row when the column writes
    // it, else jumps to `skip`. Clobbers B.
    private void EmitFillRowSlot(ushort row, int y, string skip)
    {
        EmitRowBelowTop(() =>
        {
            Builder.LoadA(row);
            if (y != 0)
            {
                Builder.AddAImmediate(checked((byte)y));
            }
        });
        Builder.JumpRelative(0x30, skip); // JR NC: a row the column does not write
        EmitSlotOfRelativeRow();
    }

    // A = the world row loadRow loads, below the camera's top row, carry set when the camera streams it: counted from
    // the camera's Y, as a scene with collected or changed cells does not repeat vertically (WorldCollectiblePlan,
    // WorldTileChangePlan) and so shows blank, holding no cell, outside its rows, where the top row cursor wraps (#3374).
    private void EmitRowBelowTop(Action loadRow)
    {
        loadRow();
        camera.EmitRowOnScreen();
    }
}
