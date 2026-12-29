namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D runtime <c>Tilemap.Set</c> emission over <see cref="Z80FamilyCellWriteQueue"/> (#1806, #2368, #2373):
/// resolves scene tile tables (1x1, 2x2, 4x4 subtiles), active-scene dispatch, and plain-cell fallback on top of the
/// target's hardware cell-write queue.
/// </summary>
public sealed class Z80FamilyTilemapSetEmitter(
    IZ80FamilyCodeBuilder builder,
    TargetIntrinsicCatalog target,
    Z80FamilyCellWriteQueueLayout layout,
    Action emitCellRoutine,
    bool isUsed,
    IReadOnlyList<(int Id, SceneTileTable Table)>? sceneTiles = null,
    int sceneCount = 1,
    ushort? activeScene = null,
    bool writesCells = false)
{
    private const string SetLabel = "tilemap_set";
    private const string PutOneLabel = "tilemap_put_one";

    public IZ80FamilyCodeBuilder Builder => builder;

    public Z80FamilyCellWriteQueueLayout Layout => layout;

    /// <summary>Whether the program sets a cell at run time, found before any code is emitted (<see cref="SdkRuntimeTilemapSets"/>).</summary>
    public bool IsUsed => isUsed;

    private IReadOnlyList<(int Id, SceneTileTable Table)> TileTables => sceneTiles ?? [];

    /// <summary>
    /// Sets the tile x, y of the active scene's grid (the cell x, y without a scene with a tileset) to the tile: x
    /// wrapping in the grid's row, y past the tilemap's rows dropped, tile 0-255. A constant out of range fails with a
    /// diagnostic.
    /// </summary>
    public void EmitSet(FunctionCall call, IZ80FamilyExpressionEmitter expressions)
    {
        if (!IsUsed)
        {
            throw new InternalCompilerError($"A {Layout.TargetName} run-time {SdkRuntimeTilemapSets.Call} was not found before emission.");
        }

        SdkRuntimeTilemapSets.Validate(call, Layout.Rows, target, SceneTileTable.SmallestScale(TileTables.Select(entry => entry.Table), sceneCount));
        Z80FamilyCellWriteQueue.EmitXyTileCall(Builder, expressions, call, SetLabel);
    }

    /// <summary>
    /// Emits <c>tilemap_set</c>, scene-tile expansion tables, and delegates plain-cell emission to the queue's
    /// <see cref="Z80FamilyCellWriteQueue.EmitCellRoutine"/> right after the hardware cell-write queue routines.
    /// </summary>
    public void EmitRoutines()
    {
        Builder.Label(SetLabel);
        if (TileTables.Count == 0)
        {
            emitCellRoutine();
            return;
        }

        if (activeScene is not { } active)
        {
            EmitTable(TileTables[0]);
            if (writesCells)
            {
                emitCellRoutine();
            }
        }
        else
        {
            Builder.LoadA(active);
            foreach (var entry in TileTables)
            {
                var other = Builder.CreateLabel($"{SetLabel}_other");
                Builder.CompareImmediate(entry.Id);
                Builder.JumpAbsolute(0xC2, other); // JP NZ
                EmitTable(entry);
                Builder.Label(other);
            }

            emitCellRoutine();
        }

        EmitPutOne();
        foreach (var entry in TileTables)
        {
            for (var cell = 0; cell < entry.Table.Cells; cell++)
            {
                Builder.Label(PlaneLabel(entry.Id, cell));
                Builder.Emit(entry.Table.Tiles[(cell * entry.Table.Count)..((cell + 1) * entry.Table.Count)]);
                if (entry.Table.Count < 256)
                {
                    Builder.Emit(0); // the tile of a number past the table
                }
            }
        }
    }

    // The cells of the active table's tile C join the queue, in reading order.
    private void EmitTable((int Id, SceneTileTable Table) entry)
    {
        var table = entry.Table;
        if (table.Scale > 1)
        {
            // A row past the scene's grid is dropped before any shifting, so no row overflows the address math.
            var inGrid = Builder.CreateLabel($"{SetLabel}_row");
            Builder.Emit(0x7D); // LD A,L
            Builder.CompareImmediate(table.GridRows(Layout.Rows));
            Builder.JumpRelative(0x38, inGrid); // JR C
            Builder.Emit(0xC9); // RET
            Builder.Label(inGrid);
        }

        Z80FamilyCellWriteQueue.EmitPlace(Builder, Layout, table.Scale);
        if (table.Count < 256)
        {
            var inside = Builder.CreateLabel($"{SetLabel}_inside");
            Builder.LoadAFromC();
            Builder.CompareImmediate(table.Count);
            Builder.JumpRelative(0x38, inside); // JR C
            Builder.LoadAImmediate(table.Count);
            Builder.LoadCFromA(); // past the table, the trailing tile of each plane
            Builder.Label(inside);
        }

        for (var cell = 0; cell < table.Cells; cell++)
        {
            Builder.LoadDe(PlaneLabel(entry.Id, cell));
            Builder.JumpAbsolute(0xCD, PutOneLabel); // CALL
            if (cell + 1 < table.Cells)
            {
                var next = (cell + 1) % table.Scale != 0 ? 1 : Z80FamilyCellWriteQueueLayout.Columns + 1 - table.Scale;
                Builder.LoadDe(checked((ushort)(next * Layout.CellBytes)));
                Builder.AddHlDe();
            }
        }

        Builder.Emit(0xC9); // RET
    }

    // HL = the cell's place, DE = a plane of tiles, C = the tile number: the cell shows the plane's tile for the number.
    // Keeps HL and C.
    private void EmitPutOne()
    {
        Builder.Label(PutOneLabel);
        Builder.PushHl();
        Builder.PushBc();
        Builder.Emit(0x62); // LD H,D
        Builder.Emit(0x6B); // LD L,E
        Builder.Emit(0x59); // LD E,C
        Builder.LoadDImmediate(0);
        Builder.AddHlDe();
        Builder.Emit(0x7E); // LD A,(HL)
        Builder.PopDe(); // E = the number
        Builder.PopHl();
        Builder.PushHl();
        Builder.PushDe();
        Builder.LoadCFromA();
        Builder.JumpAbsolute(0xCD, Z80FamilyCellWriteQueue.QueueCheckedLabel); // CALL
        Builder.PopBc();
        Builder.PopHl();
        Builder.Emit(0xC9); // RET
    }

    private static string PlaneLabel(int id, int cell) => $"{SetLabel}_scene{id}_cell{cell}";
}
