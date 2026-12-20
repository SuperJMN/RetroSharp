namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Banking = RetroSharp.NES.Lowering.NesLoweringMemory.Banking;
using Rt = RetroSharp.NES.Lowering.NesLoweringMemory.Runtime;

/// <summary>
/// The kinds of a box of cells on the NES (#3703), behind <c>Scene.TileKindAt</c> and <c>Scene.TouchTiles</c>
/// (<see cref="SdkWorldTileKindScanCall"/>), plus the shared row/box read (<c>nes_cell_rows</c> / <c>nes_cell_box</c>)
/// used by <c>Scene.Aabb*</c> and <c>nes_settile_split</c>.
/// </summary>
internal sealed partial class Portable2DNesCollision
{
    private const string CellRowsLabel = "nes_cell_rows";
    private const string CellBoxLabel = "nes_cell_box";
    private const string TouchRowsLabel = "nes_touch_rows";
    private const byte BoxRowsMode = 2;

    private bool rowsMarked;
    private bool rowsEnded;

    internal void MarkBoxRowsEnded() => rowsEnded = true;

    internal (string BoxEntryLabel, NesCellRowsBox Box) FlagRowsBoxTarget => (RowsRead.BoxEntry, RowsRead.Box);

    // Whether some read of a box of one cell may find a kind: over scenes, or tiles SetTile may draw, that carry one.
    private bool ReadsTileKindCells =>
        collisionProgram.EachOnce()
            .OfType<SdkWorldTileKindScanCall>()
            .Any(operation => operation.IsOneCell && !TouchPlan(operation).AlwaysMisses);

    // Whether the program reads a cell's kind, or a box of the scene's cells other than in place in the pack: the reads
    // that locate their cells in the scratch the tile changes share.
    private bool ReadsThroughTileChangeScratch =>
        ReadsTileKindCells
        || !ReadsRowsInPlace && collisionProgram.EachOnce().Any(operation => operation switch
        {
            SdkWorldTileKindScanCall scan => !scan.IsOneCell && !TouchPlan(scan).AlwaysMisses,
            SdkWorldAabbCall box => !AabbQueryPlan(box).AlwaysMisses,
            _ => false,
        });

    /// <summary>The entries of the read of a box's rows the pack's runtime holds, none when the program does not read the pack's rows.</summary>
    internal NesCellRowsEntries? CollisionRows => ReadsRowsInPlace ? RowsEntries : null;

    // The entries the program calls, none when it calls neither.
    private NesCellRowsEntries? RowsEntries =>
        rowsMarked || rowsEnded
            ? new(rowsMarked, rowsEnded, SdkAabbActiveWorld.Of(queryTarget, flagMaps).MayBeNone ? Activation.ActiveWorld : null)
            : null;

    // Whether the packed scene's cells can be read in place a row at a time.
    private bool ReadsRowsInPlace =>
        setup.UsePackedCollision
        && setup.PackedPlan is { } plan
        && plan.ReadsRowsInPlace(setup.PackedPlaced);

    private CellRowsRead RowsRead =>
        ReadsRowsInPlace
            ? new(
                NesWorldPackRuntimeEmitter.WorldPackCollisionRowsLabel,
                NesWorldPackRuntimeEmitter.WorldPackCollisionBoxLabel,
                new NesWorldPackCollisionLookupEmitter(ram.WorldPack).RowsBox,
                Wp.ResultTile,
                new NesWorldPackCollisionLookupEmitter(ram.WorldPack).RowsFirstColumn)
            : new(CellRowsLabel, CellBoxLabel, new(Col.XLow, Col.XHigh, Col.YLow, Col.YHigh, Col.SourceLow, Col.Count), Col.KindBits, Col.EnqueueRow);

    private SdkAabbQueryPlan TouchPlan(SdkWorldTileKindScanCall operation) =>
        WorldCollectiblePlan.TileKindPlan(operation, queryTarget, flagMaps);

    /// <summary>
    /// The read's call: its answer, the low byte in A and the high byte in X; 0 when no world the program may show,
    /// nor any tile SetTile may draw, carries a kind.
    /// </summary>
    internal void EmitScanWorldTileKinds(SdkWorldTileKindScanCall operation, NesLoweringContext context)
    {
        var builder = context.Builder;
        if (TouchPlan(operation).AlwaysMisses)
        {
            builder.LoadAImmediate(0);
            builder.LoadXImmediate(0);
            return;
        }

        if (!operation.IsOneCell)
        {
            EmitScanWorldTileKindRows(operation, context);
            return;
        }

        // The cell under the corner: A = its kind. The answer's high byte says nothing for a box of one cell.
        var read = builder.CreateLabel("nes_tile_kind_read");
        tileChanges.AttachLoweringContext(context);
        tileChanges.EmitCollectCorner(operation.Left, 0, operation.Top, 0);
        if (tileChanges.HasChangeMaps)
        {
            var world = builder.CreateLabel("nes_tile_kind_world");
            builder.LoadAAbsolute(Tc.Count);
            builder.BranchRelative(0xF0, world); // BEQ: no change
            builder.CallSubroutine(Portable2DNesTileChanges.SetTileKindAtLabel);
            builder.JumpAbsolute(read);
            builder.Label(world);
        }

        builder.LoadXImmediate(0);
        builder.LoadYImmediate(0);
        builder.CallSubroutine(setup.CollectsTiles ? Portable2DNesTileChanges.CollectKindAtLabel : Portable2DNesTileChanges.CollectReadLabel);
        builder.Label(read);
        builder.AndImmediate(WorldTileKinds.Mask);
        for (var shift = 0; shift < WorldTileKinds.Shift; shift++)
        {
            builder.ShiftRightA();
        }
    }

    private void EmitScanWorldTileKindRows(SdkWorldTileKindScanCall operation, NesLoweringContext context)
    {
        var builder = context.Builder;
        var read = RowsRead;
        var box = read.Box;
        rowsMarked = true;
        EmitStoreWord(context, operation.Left, 0, box.ColumnLow, box.ColumnHigh);
        EmitStoreWord(context, operation.Top, 0, box.RowLow, box.RowHigh);
        context.Expressions.EmitExpressionToA(operation.Columns);
        builder.StoreAAbsolute(box.Columns);
        context.Expressions.EmitExpressionToA(operation.Rows);
        builder.StoreAAbsolute(box.Rows);
        if (tileChanges.HasChangeMaps)
        {
            tileChanges.MarkTouchRowsSplit();
            rowsEnded = true;
            builder.CallSubroutine(TouchRowsLabel);
            return;
        }

        box.EmitPixelsToCells(builder);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(read.Known);
        builder.LoadAImmediate(0xFF); // past every column
        builder.StoreAAbsolute(read.FirstColumn);
        builder.CallSubroutine(read.Rows);
        builder.TransferAToX();
        builder.LoadAAbsolute(read.FirstColumn);
    }

    private void EmitWorldBoxQuery(
        NesLoweringContext context,
        SdkAabbQueryPlan plan,
        SdkWordExpression worldX,
        int worldXOffset,
        SdkWordExpression worldY,
        int worldYOffset)
    {
        var builder = context.Builder;
        var read = RowsRead;
        var box = read.Box;
        rowsEnded = true;
        EmitStoreWord(context, worldX, worldXOffset, box.ColumnLow, box.ColumnHigh);
        EmitStoreWord(context, worldY, worldYOffset, box.RowLow, box.RowHigh);
        builder.LoadAImmediate(plan.Probes.Width - 1);
        builder.StoreAAbsolute(box.Columns);
        builder.LoadAImmediate(plan.Probes.Height - 1);
        builder.StoreAAbsolute(box.Rows);
        builder.LoadAImmediate((int)plan.Query.Flags);
        builder.CallSubroutine(read.BoxEntry);
        if (!plan.Query.HitTop)
        {
            builder.LoadAImmediate(0);
            builder.RotateLeftA(); // A = the carry
            return;
        }

        var hit = builder.CreateLabel("nes_box_hit_top");
        var end = builder.CreateLabel("nes_box_hit_top_end");
        builder.BranchRelative(0xB0, hit); // BCS
        EmitAabbNoHit(builder, plan.Query);
        builder.JumpAbsolute(end);
        builder.Label(hit);
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(Rt.ExpressionScratch);
        builder.LoadAAbsolute(box.RowLow);
        for (var shift = 0; shift < SdkAabbWorldTiles.Shift; shift++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftZeroPage(Rt.ExpressionScratch);
        }

        builder.LoadXZeroPage(Rt.ExpressionScratch);
        builder.Label(end);
    }

    private void EmitStoreWord(NesLoweringContext context, SdkWordExpression word, int offset, ushort low, ushort high)
    {
        EmitSdkWordExpressionWithOffsetToAx(context, word, offset);
        context.Builder.StoreAAbsolute(low);
        context.Builder.StoreXAbsolute(high);
    }

    private void EmitTileTouchRoutines(NesLoweringContext context)
    {
        tileChanges.AttachLoweringContext(context);
        if (ReadsTileKindCells && !setup.CollectsTiles)
        {
            tileChanges.EmitCollectReadRoutine();
        }

        if (!ReadsRowsInPlace && RowsEntries is { } entries)
        {
            EmitCellRowsRoutine(context, entries);
        }

        if (rowsMarked && tileChanges.HasChangeMaps)
        {
            EmitTouchRowsRoutine(context);
        }
    }

    private void EmitTouchRowsRoutine(NesLoweringContext context)
    {
        var builder = context.Builder;
        var read = RowsRead;
        var box = read.Box;
        var world = builder.CreateLabel("nes_touch_rows_world");
        var capped = builder.CreateLabel("nes_touch_rows_capped");
        var done = builder.CreateLabel("nes_touch_rows_done");
        builder.Label(TouchRowsLabel);
        builder.LoadAAbsolute(Tc.Count);
        builder.JumpIf(0xF0, world); // BEQ: no change
        builder.LoadAAbsolute(box.RowLow);
        builder.StoreAAbsolute(Tcs.CornerYLow);
        builder.LoadAAbsolute(box.RowHigh);
        builder.StoreAAbsolute(Tcs.CornerYHigh);
        builder.LoadYImmediate((SdkWorldTileKindScanCall.RowsAnswered * 8) - 1);
        builder.CallSubroutine(Portable2DNesTileChanges.SetTileRowsLabel);
        builder.JumpIf(0xB0, world); // BCS: no change on the box's rows

        // CornerX = Left & ~7, EndX = CornerX + Columns * 8 - 1 (16-bit); skip split when outside changed columns.
        builder.LoadAAbsolute(box.ColumnLow);
        builder.AndImmediate(0xF8);
        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.LoadAAbsolute(box.ColumnHigh);
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.EndXHigh);
        builder.LoadAAbsolute(box.Columns);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftAbsolute(Tcs.EndXHigh);
        }

        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Tcs.EndXLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(Tcs.EndXHigh);
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.ClearCarry();
        builder.AddAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.EndXLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.AddAbsolute(Tcs.CornerXHigh);
        builder.StoreAAbsolute(Tcs.EndXHigh);
        builder.CallSubroutine(Portable2DNesTileChanges.SetTileColumnsOverlapLabel);
        builder.JumpIf(0xB0, world); // BCS: outside changed columns

        // CornerY = Top & ~7, EndY = CornerY + min(Rows, 8) * 8 - 1.
        builder.LoadAAbsolute(Tcs.CornerYLow);
        builder.AndImmediate(0xF8);
        builder.StoreAAbsolute(Tcs.CornerYLow);
        builder.LoadAAbsolute(box.Rows);
        builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
        builder.BranchRelative(0x90, capped); // BCC
        builder.LoadAImmediate(SdkWorldTileKindScanCall.RowsAnswered);
        builder.Label(capped);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.ClearCarry();
        builder.AddAbsolute(Tcs.CornerYLow);
        builder.StoreAAbsolute(Tcs.EndYLow);
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Tcs.EndYHigh);
        builder.LoadAImmediate(WorldTileKinds.Mask);
        builder.StoreAAbsolute(Tcs.SplitMask);
        builder.LoadAImmediate(BoxRowsMode);
        builder.StoreAAbsolute(Tcs.SplitMode);
        builder.CallSubroutine(Portable2DNesTileChanges.SetTileSplitLabel);
        builder.BranchRelative(0x90, done); // BCC: answered (X = rows, A = 0)

        builder.Label(world);
        box.EmitPixelsToCells(builder);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(read.Known);
        builder.LoadAImmediate(0xFF); // past every column
        builder.StoreAAbsolute(read.FirstColumn);
        builder.CallSubroutine(read.Rows);
        builder.TransferAToX();
        builder.LoadAAbsolute(read.FirstColumn);
        builder.Label(done);
        builder.Return();
    }

    private int GetPlacedSceneR6Bank(byte sceneIndex) =>
        romData is not null && romData.TryGetPlacement(Portable2DNesWorldActivationEmitter.NameTableLabel(sceneIndex), out var bank, out _)
            ? bank
            : -1;

    private void EmitCellRowsRoutine(NesLoweringContext context, NesCellRowsEntries entries)
    {
        var builder = context.Builder;
        var world = flagMaps.Count == 0
            ? throw WorldTileChanges.Worldless("Scene.TouchTiles", WorldRedrawTarget.TileKindCall(collisionProgram.EachOnce()))
            : SdkAabbActiveWorld.Of(queryTarget, flagMaps);
        var packed = setup.UsePackedCollision;
        var wideColumn = packed || world.Width > 256;
        var scenes = packed || !context.Video.HasCompiledWorlds ? null : context.Video.Scenes;
        var banked = scenes is not null && scenes.Any(descriptor => GetPlacedSceneR6Bank(descriptor.Index) >= 0);
        var box = RowsRead.Box;
        var walk = builder.CreateLabel("nes_cell_rows_walk");
        var none = builder.CreateLabel("nes_cell_rows_none");
        var row = builder.CreateLabel("nes_cell_rows_row");
        var pointer = builder.CreateLabel("nes_cell_rows_pointer");
        var cell = builder.CreateLabel("nes_cell_rows_cell");
        var cellNext = builder.CreateLabel("nes_cell_rows_cell_next");
        var sameColumnHigh = builder.CreateLabel("nes_cell_rows_same_column_high");
        var rowNext = builder.CreateLabel("nes_cell_rows_row_next");
        var sameRowHigh = builder.CreateLabel("nes_cell_rows_same_row_high");
        var hit = builder.CreateLabel("nes_cell_rows_hit");
        if (entries.MarksRows)
        {
            var capped = builder.CreateLabel("nes_cell_rows_capped");
            builder.Label(CellRowsLabel);
            builder.LoadAAbsolute(Col.Count);
            builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
            builder.BranchRelative(0x90, capped); // BCC
            builder.LoadAImmediate(SdkWorldTileKindScanCall.RowsAnswered);
            builder.StoreAAbsolute(Col.Count);
            builder.Label(capped);
            builder.LoadAImmediate(WorldTileKinds.Mask);
            builder.StoreAAbsolute(Col.TargetColumn);
            if (entries.ChoosesAtRunTime)
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Col.ListOffset);
                builder.BranchRelative(0xF0, walk); // BEQ: always
            }
        }

        if (entries.EndsAtHit)
        {
            builder.Label(CellBoxLabel);
            box.EmitBoxCells(builder, Col.TargetColumn);
            if (entries.ChoosesAtRunTime)
            {
                builder.LoadAImmediate(1);
                builder.StoreAAbsolute(Col.ListOffset);
            }
        }

        builder.Label(walk);
        builder.LoadAAbsolute(Col.SourceLow);
        builder.JumpIf(0xF0, none); // BEQ: no column
        builder.LoadAAbsolute(Col.Count);
        builder.JumpIf(0xF0, none); // BEQ: no row
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Col.TileIndex);
        if (scenes is not null)
        {
            var selected = builder.CreateLabel("nes_cell_rows_selected");
            builder.LoadAAbsolute(Activation.ActiveWorld);
            builder.StoreAAbsolute(Col.Tile);
            foreach (var descriptor in scenes)
            {
                var next = builder.CreateLabel("nes_cell_rows_world_next");
                builder.CompareImmediate(descriptor.Index);
                builder.BranchRelative(0xD0, next); // BNE
                var prgBank = GetPlacedSceneR6Bank(descriptor.Index);
                if (prgBank >= 0)
                {
                    builder.LoadAImmediate(checked((byte)prgBank));
                }
                else
                {
                    builder.LoadAAbsolute(Banking.Mmc3R6Shadow);
                }

                builder.JumpAbsolute(selected);
                builder.Label(next);
            }

            builder.Label(none);
            builder.LoadAAbsolute(Col.KindBits);
            builder.ClearCarry();
            builder.Return();
            builder.Label(selected);
            if (banked)
            {
                builder.TransferAToX();
                builder.LoadAAbsolute(Banking.Mmc3R6Shadow);
                builder.StoreAAbsolute(Col.Temp2);
                builder.TransferXToA();
                builder.CallSubroutine(context.Hardware.Mmc3SelectR6Label);
            }
        }
        else
        {
            if (entries.ActiveWorld is { } activeWorld)
            {
                builder.LoadAAbsolute(activeWorld);
                builder.CompareImmediate(NesMapActivationRam.NoMap);
                builder.BranchRelative(0xF0, none); // BEQ
            }

            builder.JumpAbsolute(row);
            builder.Label(none);
            builder.LoadAAbsolute(Col.KindBits);
            builder.ClearCarry();
            builder.Return();
        }

        // Each row inside the world, over flag rows its flag row's pointer.
        builder.Label(row);
        builder.LoadAAbsolute(Col.YHigh);
        builder.JumpIf(0xD0, rowNext); // BNE: above the world, or past the rows a cell read reaches
        builder.LoadXAbsolute(Col.YLow);
        if (WorldCollectiblePlan.CellRows.EndsBeforeLimit(world.Height))
        {
            builder.CompareXImmediate(world.Height);
            builder.JumpIf(0xB0, rowNext); // BCS: below the world
        }

        builder.StoreXAbsolute(Col.Row);
        if (!packed)
        {
            builder.CallSubroutine(pointer);
        }

        builder.LoadAAbsolute(Col.XLow);
        builder.StoreAAbsolute(Col.Column);
        builder.LoadAAbsolute(Col.XHigh);
        builder.StoreAAbsolute(Col.ColumnHigh);
        builder.LoadAAbsolute(Col.SourceLow);
        builder.StoreAAbsolute(Col.SourceHigh);

        builder.Label(cell);
        tileChanges.EmitJumpUnlessColumnInWorld(world.Width, cellNext);
        if (packed)
        {
            tileChanges.EmitCollectFlagsAtColumnAndRow(world.Width);
        }
        else
        {
            if (wideColumn)
            {
                builder.ClearCarry();
                builder.LoadAAbsolute(Col.Scratch);
                builder.AddAbsolute(Col.ColumnHigh);
                builder.StoreAZeroPage(Rt.ExpressionScratch);
            }

            builder.LoadYAbsolute(Col.Column);
            builder.LoadAIndirectY(Rt.IndexScratch);
        }

        builder.And(Col.TargetColumn);
        builder.BranchRelative(0xF0, cellNext); // BEQ: none of the flags
        var mark = builder.CreateLabel("nes_cell_rows_mark");
        if (setup.CollectsTiles && !packed)
        {
            var collectible = builder.CreateLabel("nes_cell_rows_collectible");
            foreach (var code in tileChanges.CollectibleKindCodes)
            {
                builder.CompareImmediate(code << WorldTileKinds.Shift);
                builder.BranchRelative(0xF0, collectible); // BEQ
            }

            builder.JumpAbsolute(mark);
            builder.Label(collectible);
            builder.CallSubroutine(Portable2DNesTileChanges.CollectKindOfLabel);
            builder.AndImmediate(WorldTileKinds.Mask);
            builder.BranchRelative(0xF0, cellNext); // BEQ: no kind
        }

        builder.Label(mark);
        if (entries.ChoosesAtRunTime)
        {
            var marks = builder.CreateLabel("nes_cell_rows_marks");
            builder.LoadAAbsolute(Col.ListOffset);
            builder.BranchRelative(0xF0, marks); // BEQ: the rows of Scene.TouchTiles
            builder.SetCarry();
            builder.JumpAbsolute(hit);
            builder.Label(marks);
        }
        else if (entries.EndsAtHit)
        {
            builder.SetCarry();
            builder.JumpAbsolute(hit);
        }

        if (entries.MarksRows)
        {
            builder.LoadAAbsolute(Col.KindBits);
            builder.OrAbsolute(Col.TileIndex);
            builder.StoreAAbsolute(Col.KindBits);
            builder.LoadAAbsolute(Col.SourceLow);
            builder.SetCarry();
            builder.SubtractAbsolute(Col.SourceHigh);
            NesCellRowsEntries.EmitFirstColumn(builder, RowsRead.FirstColumn);
            builder.JumpAbsolute(rowNext);
        }

        builder.Label(cellNext);
        builder.IncrementAbsolute(Col.Column);
        builder.BranchRelative(0xD0, sameColumnHigh);
        builder.IncrementAbsolute(Col.ColumnHigh);
        builder.Label(sameColumnHigh);
        builder.DecrementAbsolute(Col.SourceHigh);
        builder.JumpIf(0xD0, cell); // BNE
        builder.Label(rowNext);
        builder.ShiftLeftAbsolute(Col.TileIndex);
        builder.IncrementAbsolute(Col.YLow);
        builder.BranchRelative(0xD0, sameRowHigh);
        builder.IncrementAbsolute(Col.YHigh);
        builder.Label(sameRowHigh);
        builder.DecrementAbsolute(Col.Count);
        builder.JumpIf(0xD0, row); // BNE

        builder.ClearCarry();
        builder.Label(hit);
        if (banked)
        {
            builder.LoadAAbsolute(Col.Temp2);
            builder.CallSubroutine(context.Hardware.Mmc3SelectR6Label);
        }

        builder.LoadAAbsolute(Col.KindBits);
        builder.Return();
        if (packed)
        {
            return;
        }

        builder.Label(pointer);
        if (scenes is null || !WorldActivation.TryEmitLoadActiveSceneFlagRowPointer(Col.Tile, Col.Scratch, context))
        {
            EmitFlagRowPointer(builder, WorldMapFlagRowPointerLowLabel, WorldMapFlagRowPointerHighLabel);
        }
    }

    private void EmitFlagRowPointer(INesCodeBuilder builder, string low, string high)
    {
        builder.LdaAbsoluteX(low);
        builder.StoreAZeroPage(Rt.IndexScratch);
        builder.LdaAbsoluteX(high);
        builder.StoreAAbsolute(Col.Scratch);
        builder.StoreAZeroPage(Rt.ExpressionScratch);
        builder.Return();
    }

    private readonly record struct CellRowsRead(string Rows, string BoxEntry, NesCellRowsBox Box, ushort Known, ushort FirstColumn);
}
