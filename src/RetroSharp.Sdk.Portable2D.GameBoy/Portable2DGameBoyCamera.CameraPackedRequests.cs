namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Parser;

// The packed camera's edge requests: the prepare request each crossing makes, and the queue of
// prepared edges the packed commit drains.
internal sealed partial class Portable2DGameBoyCamera
{
    private void EmitRequestPackedColumn(
        byte direction,
        ushort sourceLow,
        ushort? sourceHigh,
        ushort targetColumn,
        GameBoyCameraConfig config)
    {
        builder.LoadAImmediate(direction);
        builder.StoreA(Packed.CommitDirection);
        EmitCopyWordOrZeroHigh(sourceLow, sourceHigh, Packed.CommitWorldEdgeLow, Packed.CommitWorldEdgeHigh);
        EmitCopyByte(targetColumn, Packed.CommitTarget);
        EmitStagePackedColumnRows(config);
        builder.CallBanked(GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel);
        builder.StoreA(Packed.PreparedSlot);
    }

    // The request is a column's, over the rows the camera shows.
    private void EmitStagePackedColumnRows(GameBoyCameraConfig config)
    {
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.Column);
        builder.StoreA(Packed.CommitAxis);
        EmitCopyByte(Cam.TopBackgroundRow, Packed.CommitTargetStart);
        var slackRows = config.Plan.ColumnRows(GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack).SlackRows;
        if (BlanksRowsPastScene)
        {
            // Where the rows outside the scene are blank, the column starts at the top row's word less the slack rows,
            // a signed word the preparation reads cell by cell (#3644).
            EmitStageColumnStartWord(slackRows);
        }
        else
        {
            EmitCopyWordOrZeroHigh(
                Cam.TopSourceRow,
                null,
                Packed.IteratorLow,
                Packed.IteratorHigh);
        }

        if (slackRows > 0)
        {
            // A diagonal column becomes visible a few frames after it is prepared, so the camera can
            // cross up to DiagonalColumnRowSlack rows in either direction meanwhile. Anchoring the
            // span at the preparation-time top row leaves zero slack and strands a stale tile at the
            // leading corner, so anchor the span DiagonalColumnRowSlack rows above it instead.
            for (var i = 0; i < slackRows; i++)
            {
                CameraEdges.EmitStep(new(Packed.CommitTargetStart), config.Plan.Rows.RingCells, forward: false);
                if (!BlanksRowsPastScene)
                {
                    CameraEdges.EmitStep(new(Packed.IteratorLow), config.Plan.Rows.SourceCells, forward: false);
                }
            }
        }
    }

    private void EmitRequestPackedRow(
        byte direction,
        ushort sourceRow,
        ushort sourceRowHigh,
        ushort targetRow,
        GameBoyCameraConfig config,
        int cursorDelta,
        bool useDiagonalTargetX = false)
    {
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.Row);
        builder.StoreA(Packed.CommitAxis);
        builder.LoadAImmediate(direction);
        builder.StoreA(Packed.CommitDirection);
        EmitStagePackedRowWord(sourceRow, sourceRowHigh, cursorDelta);
        EmitStoreAddressWithDeltaModulo(targetRow, config.Plan.Rows.RingCells, cursorDelta, Packed.CommitTarget);
        var staged = builder.CreateLabel("packed_camera_row_staged");
        if (HasBands)
        {
            EmitStageBandRowStart(config, staged);
        }

        if (useDiagonalTargetX)
        {
            EmitStorePackedDiagonalRowStart(config);
        }
        else
        {
            var targetReady = builder.CreateLabel("packed_camera_row_target_start_ready");
            builder.LoadA(Cam.LeftBackgroundColumn);
            builder.AddAImmediate(1);
            builder.CompareImmediate(32);
            builder.JumpAbsolute(0xDA, targetReady);
            builder.SubtractAImmediate(32);
            builder.Label(targetReady);
            builder.StoreA(Packed.CommitTargetStart);
            EmitCopyWordOrZeroHigh(
                Cam.ScreenLeftColumn,
                ColumnWord(config) ? Ext.ScreenLeftColumnHigh : null,
                Packed.IteratorLow,
                Packed.IteratorHigh);
        }

        builder.Label(staged);
        builder.CallBanked(GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel);
        builder.StoreA(Packed.PreparedSlot);
    }

    // The row word one past the source row cursor at `sourceRow` and `sourceRowHigh`, signed: the preparation stages a
    // row above the scene or past its last one blank (#3644), as the unpacked camera's commit writes it (#3640). The
    // whole word is the slot's identity, which the commit validates. Changes A.
    private void EmitStagePackedRowWord(ushort sourceRow, ushort sourceRowHigh, int cursorDelta)
    {
        builder.LoadA(sourceRow);
        if (cursorDelta > 0)
        {
            builder.AddAImmediate(1);
        }
        else
        {
            builder.SubtractAImmediate(1);
        }

        builder.StoreA(Packed.CommitWorldEdgeLow);
        builder.LoadA(sourceRowHigh);
        if (cursorDelta > 0)
        {
            builder.AdcAImmediate(0);
        }
        else
        {
            builder.SbcAImmediate(0);
        }

        builder.StoreA(Packed.CommitWorldEdgeHigh);
    }

    // A diagonal row is prepared before the walk reaches the X target, and its payload carries
    // GameBoyWorldPackRuntimeEmitter.DiagonalRowColumnSlack columns of slack on each side, so it starts that slack left
    // of the target's column. Its tilemap column is that column in the ring, the picture's scroll being the camera's X.
    // Its source column is a column of the scene, which the target's pixels do not give left of the scene's origin or
    // past its width (#3597): it is the camera's own left column, which every step counts round the scene, moved back
    // the slack and the columns from the target's to the camera's. The prefetch asks for the row only while the target
    // is within one step's pixels of the camera, on the same high byte (EmitPrefetchPackedDiagonalRow), so the low
    // bytes give those columns, one at most either way, and the start lies 0 to 2 columns back. Arithmetic and not
    // steps of the cursor: a camera that walks diagonally asks every other frame, in the vertical blank its step
    // shares with the commit (samples/scrolling-hud with music has none to spare).
    private void EmitStorePackedDiagonalRowStart(GameBoyCameraConfig config)
    {
        const int slack = GameBoyWorldPackRuntimeEmitter.DiagonalRowColumnSlack;

        // B = the target's column in its 32, and the tilemap column the slack left of it.
        builder.LoadA(Packed.DiagonalTargetXLow);
        EmitPixelLowToColumn();
        builder.LoadBFromA();
        builder.SubtractAImmediate(slack);
        builder.AndImmediate(config.Plan.Columns.RingCells - 1);
        builder.StoreA(Packed.CommitTargetStart);

        // B = the columns back from the camera's: the slack, and the camera's column less the target's.
        builder.LoadA(Cam.XLow);
        EmitPixelLowToColumn();
        builder.SubtractB();
        builder.AddAImmediate(slack);
        builder.LoadBFromA();
        EmitStoreSourceColumnBack(
            config,
            new(Packed.IteratorLow, Packed.IteratorHigh));
    }

    // A = the column, in its 32, of the pixel whose low byte A holds.
    private void EmitPixelLowToColumn()
    {
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0x0F); // RRCA
        }

        builder.AndImmediate(0x1F);
    }

    // `target` = the camera's left source column moved B columns back, fewer than a scene holds, counted as the
    // camera's steps count it (EmitStepColumnCursors): round the active world over worlds that activate, or as a word
    // while it shows once (camera_active_world_column); as a signed word that never counts round over a scene the
    // screen shows once; else round the scene's columns. Changes A, DE and HL.
    private void EmitStoreSourceColumnBack(GameBoyCameraConfig config, Portable2DZ80FamilyCameraCursor target)
    {
        var columns = config.Plan.Columns.SourceCells;
        var word = ColumnWord(config);
        if (!word && !CameraWalksActiveWorld)
        {
            // A byte column of one scene that repeats.
            var inside = builder.CreateLabel("packed_camera_row_start_inside");
            builder.LoadA(Cam.ScreenLeftColumn);
            builder.SubtractB();
            builder.JumpRelative(0x30, inside); // JR NC
            builder.AddAImmediate(columns);
            builder.Label(inside);
            builder.StoreA(target.Low);
            builder.XorA();
            builder.StoreA(target.High!.Value);
            return;
        }

        var noBorrow = builder.CreateLabel("packed_camera_row_start_no_borrow");
        EmitLoadColumnToHl(Cam.ScreenLeftColumn, word ? Ext.ScreenLeftColumnHigh : null);
        builder.LoadAFromL();
        builder.SubtractB();
        builder.LoadLFromA();
        builder.JumpRelative(0x30, noBorrow); // JR NC
        builder.Emit(0x25); // DEC H
        builder.Label(noBorrow);
        if (CameraWalksActiveWorld)
        {
            EmitCallActiveWorldColumn();
        }
        else if (!ShowsSceneOnce)
        {
            // A word column of one scene that repeats: below 0, a scene's columns on.
            var inside = builder.CreateLabel("packed_camera_row_start_word_inside");
            builder.Emit(0xCB, 0x7C); // BIT 7,H
            builder.JumpRelative(0x28, inside); // JR Z
            builder.LoadDe(checked((ushort)columns));
            builder.AddHlDe();
            builder.Label(inside);
        }

        StoreHl(target.Low, target.High);
    }

    private void EmitStoreAddressWithDeltaModulo(ushort source, int modulo, int delta, ushort target)
    {
        var adjusted = builder.CreateLabel("packed_camera_cursor_delta_adjusted");
        builder.LoadA(source);
        if (delta > 0)
        {
            builder.AddAImmediate(1);
            builder.CompareImmediate(modulo);
            builder.JumpAbsolute(0xC2, adjusted);
            builder.LoadAImmediate(0);
        }
        else
        {
            builder.CompareImmediate(0);
            var decrement = builder.CreateLabel("packed_camera_cursor_delta_decrement");
            builder.JumpAbsolute(0xC2, decrement);
            builder.LoadAImmediate(modulo - 1);
            builder.JumpAbsolute(adjusted);
            builder.Label(decrement);
            builder.SubtractAImmediate(1);
        }

        builder.Label(adjusted);
        builder.StoreA(target);
    }

    // The packed camera queues an edge once a slot holds it prepared, with its direction and that slot.
    private void EmitQueuePreparedPackedColumn(
        byte direction,
        ushort target,
        ushort source,
        ushort? sourceHigh)
    {
        CameraEdges.EmitEnqueue(
            CameraEdgePrimitives.Columns,
            ColumnEdgeKind,
            QueuedEdgeFields(column: true, target, source, sourceHigh, direction));
        EmitCollectibleEdgeList(target, source, sourceHigh);
    }

    // The staged row, queued once its slot holds it prepared. A row outside the scene takes no collectible list: no cell
    // lies there (#3644).
    private void EmitQueuePreparedPackedRow(byte direction, GameBoyCameraConfig config)
    {
        var target = Packed.CommitTarget;
        var source = Packed.CommitWorldEdgeLow;
        CameraEdges.EmitEnqueue(
            CameraEdgePrimitives.Rows,
            RowEdgeKind,
            QueuedEdgeFields(column: false, target, source, null, direction));
        if (!CollectStreamsRows)
        {
            return;
        }

        var outside = builder.CreateLabel("packed_camera_row_outside_scene");
        EmitJumpIfRowOutsideScene(config, source, Packed.CommitWorldEdgeHigh, outside);
        EmitCollectiblePackedRowList(target, source);
        builder.Label(outside);
    }

    // The top row's word less `slackRows`, into the column's iterator. Changes A.
    private void EmitStageColumnStartWord(int slackRows)
    {
        builder.LoadA(Cam.TopSourceRow);
        builder.SubtractAImmediate(slackRows);
        builder.StoreA(Packed.IteratorLow);
        builder.LoadA(RowWords.TopSourceRowHigh);
        builder.SbcAImmediate(0);
        builder.StoreA(Packed.IteratorHigh);
    }

    private void EmitCopyWordOrZeroHigh(ushort sourceLow, ushort? sourceHigh, ushort targetLow, ushort targetHigh)
    {
        EmitCopyByte(sourceLow, targetLow);
        if (sourceHigh is { } high)
        {
            EmitCopyByte(high, targetHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.StoreA(targetHigh);
        }
    }
}
