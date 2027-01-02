namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DGameBoyCamera
{
    // A tile crossing queues an edge and waits while its axis queue is full (EmitHoldCrossingWhileQueueFull), so the
    // unpacked camera that moves one axis in a call crosses as many edges a frame on each axis as the queue holds.
    private static readonly SdkCameraStepTarget CameraStepTarget = new()
    {
        HorizontalEdgesPerFrame = QueuedEdgesPerAxis,
        VerticalEdgesPerFrame = QueuedEdgesPerAxis,
    };

    // An unpacked vertical blank commits the columns or the rows, never both. Where the camera moves both axes in one
    // call, a column and a row wait together, in a queue per axis, and take turns (SdkCameraStepPlan.EdgesTakeTurns,
    // EmitCommitStaggeredPendingStream), and a row waits alone in its queue (EmitHoldCrossingUntilItsTurn), so the
    // camera crosses one row a frame.
    private static readonly SdkCameraStepTarget DiagonalCameraStepTarget = CameraStepTarget with
    {
        VerticalEdgesPerFrame = 1,
        ColumnAndRowWaitTogether = true,
    };

    // The packed camera commits one edge crossing a vertical blank on each axis: walking farther would put the camera
    // that Sprite.DrawWorld subtracts a crossing ahead of the scroll the screen shows (#1576). Its edges are prepared
    // before the vertical blank, which holds only their copies, so a waiting column and a waiting row fit it together
    // and neither waits for the other (#1714).
    private static readonly SdkCameraStepTarget PackedCameraStepTarget = new()
    {
        HorizontalEdgesPerFrame = 1,
        VerticalEdgesPerFrame = 1,
        CommitsColumnAndRowTogether = true,
    };

    private SdkCameraStepPlan CameraStep(GameBoyCameraConfig config) => SdkCameraStepPlan.Create(
        config.Plan,
        config.StreamY,
        Streaming,
        usesPackedCameraRuntime ? PackedCameraStepTarget
            : Streaming.StreamsDiagonally ? DiagonalCameraStepTarget
            : CameraStepTarget);

    private bool ProgramQueuesRowStreaming() => Streaming.StreamsRows;

    // Whether the camera queues its column and its row apart: the packed camera always does, the unpacked one when
    // the program moves both axes in one call and streams rows.
    internal bool QueuesDiagonalEdges => QueuesBothAxes(Streaming, usesPackedCameraRuntime);

    private static bool QueuesBothAxes(SdkCameraStreamingFeatures streaming, bool packed) =>
        packed || streaming.StreamsDiagonally;

    private void EmitQueuePendingColumn(ushort backgroundColumnAddress, ushort sourceColumnAddress) =>
        EmitQueuePendingColumn(backgroundColumnAddress, sourceColumnAddress, QueuedSourceHigh(sourceColumnAddress));

    private void EmitQueuePendingColumn(ushort backgroundColumnAddress, ushort sourceColumnAddress, ushort? sourceHighAddress)
    {
        CameraEdges.EmitEnqueue(
            CameraEdgePrimitives.Columns,
            ColumnEdgeKind,
            QueuedEdgeFields(column: true, backgroundColumnAddress, sourceColumnAddress, sourceHighAddress));
        EmitCollectibleEdgeList(backgroundColumnAddress, sourceColumnAddress, sourceHighAddress);
    }

    private void EmitQueuePendingRow(ushort backgroundRowAddress, ushort sourceRowAddress)
    {
        CameraEdges.EmitEnqueue(
            CameraEdgePrimitives.Rows,
            RowEdgeKind,
            QueuedEdgeFields(column: false, backgroundRowAddress, sourceRowAddress, null));
        EmitCollectibleRowList(backgroundRowAddress, sourceRowAddress);
    }

    // The commit leaves an edge queued when the vertical blank cannot hold it, so a fast walk can reach a crossing
    // with the queue still full. The walk then stops at the tile's edge for this frame (Portable2DZ80FamilyCameraEdges).
    private void EmitHoldCrossingWhileQueueFull(bool column, string held) =>
        CameraEdges.EmitHoldWhileFull(
            column ? CameraEdgePrimitives.Columns : CameraEdgePrimitives.Rows,
            column ? ColumnEdgeKind : RowEdgeKind,
            () => builder.JumpAbsolute(held));

    // An Apply keeps the vertical scroll where it was while a row the vertical blank had no room for waits (#1898).
    // While the scroll lags the camera by 16 pixels or more (two tiles), the camera stops at the tile's edge
    // instead of running on while the screen stands still. The walks the tests cover, at most two rows a
    // frame, stay within 16 pixels of the scroll, so only a delayed row write reaches this.
    private void EmitHoldRowCrossingWhileScrollLags(string held)
    {
        if (PublishesCameraScroll)
        {
            builder.LoadA(GameBoyLoweringMemory.VBlankScroll.Y);
        }
        else
        {
            hardware.LoadHighRamA(0x42);
        }

        builder.LoadBFromA();
        builder.LoadA(Cam.YLow);
        builder.SubtractB();
        builder.AddAImmediate(16);
        builder.CompareImmediate(32);
        builder.JumpAbsolute(0xD2, held); // JP NC,held: 16 or more pixels past the scroll, or more than 16 before it
    }

    // Where the column and the row take turns, the scroll a vertical blank applies waits on the column only
    // (EmitApplyUnpackedCamera): the rows waiting then are the ones that vertical blank writes, so each must be one it
    // can write. A row crossing therefore holds the camera at its tile's edge while a row waits, and a column crossing
    // while its queue is full or a row waits for the next vertical blank, its turn: the column it queued would leave
    // the scroll waiting on both edges again (#1791).
    private void EmitHoldCrossingUntilItsTurn(bool column, string held)
    {
        if (!column)
        {
            builder.LoadA(Stream.PendingDiagonalRowKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xC2, held); // JP NZ,held: a row waits
            return;
        }

        EmitHoldCrossingWhileQueueFull(column: true, held);
        var crosses = builder.CreateLabel("camera_cross_column_turn");
        builder.LoadA(Stream.PendingDiagonalRowKind);
        builder.CompareImmediate(PendingStreamNone);
        builder.JumpAbsolute(0xCA, crosses); // JP Z,crosses: no row waits
        builder.LoadA(Stream.PendingDiagonalNextStreamKind);
        builder.CompareImmediate(PendingStreamRow);
        builder.JumpAbsolute(0xCA, held); // JP Z,held: the next vertical blank is the row's
        builder.Label(crosses);
    }

    internal SdkCameraStepPlan CameraStepPlan() => CameraStep(SetupCamera());

    internal void EmitCameraMoveInsideTileForSetup(bool horizontal, bool forward) =>
        EmitCameraMoveInsideTile(SetupCamera(), horizontal, forward);

    internal void EmitCameraCrossForSetup(bool horizontal, bool forward, string held) =>
        EmitCameraCross(SetupCamera(), horizontal, forward, held);

    // Moves the camera A pixels inside its tile on an axis, for the shared walk.
    private void EmitCameraMoveInsideTile(GameBoyCameraConfig config, bool horizontal, bool forward)
    {
        var (low, high, fine) = horizontal ? (Cam.XLow, Cam.XHigh, Cam.FineX) : (Cam.YLow, Cam.YHigh, Cam.FineY);
        builder.LoadCFromA();
        builder.LoadA(low);
        if (forward)
        {
            builder.AddAFromC();
        }
        else
        {
            builder.SubtractAFromC();
        }

        builder.StoreA(low);
        builder.LoadA(high);
        if (forward)
        {
            builder.AdcAImmediate(0);
        }
        else
        {
            builder.SbcAImmediate(0);
        }

        builder.StoreA(high);
        builder.LoadA(fine);
        if (forward)
        {
            builder.AddAFromC();
        }
        else
        {
            builder.SubtractAFromC();
        }

        builder.StoreA(fine);
        if (horizontal && usesPackedCameraRuntime)
        {
            EmitPrefetchPackedDiagonalColumn(config, forward);
        }
    }

    // The camera at its tile's edge crosses it by one pixel, for the shared walk: the cursors follow and the edge it
    // brought into view waits for the commit. A full queue holds the camera at the edge.
    private void EmitCameraCross(GameBoyCameraConfig config, bool horizontal, bool forward, string held)
    {
        if (usesPackedCameraRuntime)
        {
            if (horizontal)
            {
                EmitPackedCameraCrossColumn(config, forward, held);
            }
            else
            {
                EmitPackedCameraCrossRow(config, forward, held);
            }

            return;
        }

        if (CameraStep(config).EdgesTakeTurns)
        {
            EmitHoldCrossingUntilItsTurn(column: horizontal, held);
        }
        else
        {
            EmitHoldCrossingWhileQueueFull(column: horizontal, held);
            if (!horizontal)
            {
                EmitHoldRowCrossingWhileScrollLags(held);
            }
        }

        EmitCameraOntoNextTile(horizontal, forward);
        if (horizontal)
        {
            EmitQueuePendingColumn(
                forward ? Cam.RightBackgroundColumn : Cam.LeftBackgroundColumn,
                forward ? Cam.RightSourceColumn : Cam.LeftSourceColumn);

            EmitStepColumnCursors(config, forward);
            return;
        }

        EmitStepRowCursors(config, forward);
        // After a downward tile crossing, the fine-scroll-exposed bottom row is the advanced row.
        var (targetRow, sourceRow) = forward
            ? (Cam.BottomBackgroundRow, Cam.BottomSourceRow)
            : (Cam.TopBackgroundRow, Cam.TopSourceRow);
        if (!BlanksRowsPastScene)
        {
            EmitQueuePendingRow(targetRow, sourceRow);
            return;
        }

        var sourceRowHigh = forward ? RowWords.BottomSourceRowHigh : RowWords.TopSourceRowHigh;
        // A row outside the scene waits with bit 7 of its tilemap row set, for the commit to write it blank, and takes no
        // collected or changed cell (#3640).
        var outside = builder.CreateLabel("camera_cross_row_outside");
        var queued = builder.CreateLabel("camera_cross_row_queued");
        EmitJumpIfRowOutsideScene(config, sourceRow, sourceRowHigh, outside);
        EmitQueuePendingRow(targetRow, sourceRow);
        builder.JumpAbsolute(queued);
        builder.Label(outside);
        builder.LoadA(targetRow);
        builder.OrImmediate(OutsideSceneRow);
        builder.StoreA(Stream.StreamBackgroundRowScratch);
        CameraEdges.EmitEnqueue(
            CameraEdgePrimitives.Rows,
            RowEdgeKind,
            QueuedEdgeFields(column: false, Stream.StreamBackgroundRowScratch, sourceRow, null));
        builder.Label(queued);
        EmitColumnSpanUpdate();
    }

    // The camera's position one pixel on, onto the next tile's first pixel going forward or the last tile's last going
    // back.
    private void EmitCameraOntoNextTile(bool horizontal, bool forward)
    {
        var (low, high, fine) = horizontal ? (Cam.XLow, Cam.XHigh, Cam.FineX) : (Cam.YLow, Cam.YHigh, Cam.FineY);
        if (forward)
        {
            EmitIncrement16(low, high);
        }
        else
        {
            EmitDecrement16(low, high);
        }

        builder.LoadAImmediate(forward ? 0 : 7);
        builder.StoreA(fine);
    }

    // A step moves every column cursor one column, wrapping the background ones in the plan's ring and the source
    // ones, with the camera's own column, in the world (SdkCameraStreamPlan.Columns): over worlds that activate, in
    // the active one; over a scene the screen shows once, the source ones never wrap.
    private void EmitStepColumnCursors(GameBoyCameraConfig config, bool forward)
    {
        if (CameraWalksActiveWorld)
        {
            EmitStepColumnCursorsInActiveWorld(config, forward);
            return;
        }

        if (ShowsSceneOnce)
        {
            EmitStepSourceWords(CameraEdgePrimitives.Columns, config.Plan.Columns.RingCells, forward);
            return;
        }

        CameraEdges.EmitStepColumns(config.Plan, forward);
    }

    // A step moves every row cursor one row, wrapping the background ones in the plan's ring and the source ones in
    // the world (SdkCameraStreamPlan.Rows).
    private void EmitStepRowCursors(GameBoyCameraConfig config, bool forward)
    {
        if (BlanksRowsPastScene)
        {
            EmitStepSourceWords(CameraEdgePrimitives.Rows, config.Plan.Rows.RingCells, forward);
            return;
        }

        CameraEdges.EmitStepRows(config.Plan, forward);
    }

    private void EmitInitializePackedCameraRuntime()
    {
        var loop = builder.CreateLabel("packed_camera_state_clear_loop");
        builder.LoadHl(Packed.Start);
        builder.Emit(0x06, checked((byte)Packed.Length)); // LD B,length
        builder.XorA();
        builder.Label(loop);
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ,loop
    }

    private void EmitPrefetchPackedDiagonalRow(GameBoyCameraConfig config)
    {
        var xMovesRight = builder.CreateLabel("packed_camera_row_prefetch_x_moves_right");
        var xMovesLeft = builder.CreateLabel("packed_camera_row_prefetch_x_moves_left");
        var xMoves = builder.CreateLabel("packed_camera_row_prefetch_x_moves");
        var yLow = builder.CreateLabel("packed_camera_row_prefetch_y_low");
        var down = builder.CreateLabel("packed_camera_row_prefetch_down");
        var up = builder.CreateLabel("packed_camera_row_prefetch_up");
        var done = builder.CreateLabel("packed_camera_row_prefetch_done");

        builder.LoadA(Packed.DiagonalTargetXHigh);
        builder.LoadBFromA();
        builder.LoadA(Cam.XHigh);
        builder.CompareB();
        builder.JumpAbsolute(0xC2, done);
        builder.LoadA(Packed.DiagonalTargetXLow);
        builder.LoadBFromA();
        builder.LoadA(Cam.XLow);
        builder.CompareB();
        builder.JumpAbsolute(0xCA, done);
        builder.JumpAbsolute(0xDA, xMovesRight);
        builder.JumpAbsolute(xMovesLeft);

        builder.Label(xMovesRight);
        builder.LoadA(Cam.XLow);
        builder.LoadBFromA();
        builder.LoadA(Packed.DiagonalTargetXLow);
        builder.SubtractB();
        builder.CompareImmediate(CameraStep(config).Horizontal.MaxPixels + 1);
        builder.JumpAbsolute(0xD2, done);
        builder.JumpAbsolute(xMoves);

        builder.Label(xMovesLeft);
        builder.LoadA(Packed.DiagonalTargetXLow);
        builder.LoadBFromA();
        builder.LoadA(Cam.XLow);
        builder.SubtractB();
        builder.CompareImmediate(CameraStep(config).Horizontal.MaxPixels + 1);
        builder.JumpAbsolute(0xD2, done);
        builder.Label(xMoves);
        builder.LoadA(Packed.DiagonalTargetYHigh);
        builder.XorImmediate(0x80); // above the scene the position is below zero
        builder.LoadBFromA();
        builder.LoadA(Cam.YHigh);
        builder.XorImmediate(0x80);
        builder.CompareB();
        builder.JumpAbsolute(0xDA, down); // current high < target high
        builder.JumpAbsolute(0xC2, up);   // current high > target high
        builder.Label(yLow);
        builder.LoadA(Packed.DiagonalTargetYLow);
        builder.LoadBFromA();
        builder.LoadA(Cam.YLow);
        builder.CompareB();
        builder.JumpAbsolute(0xCA, done);
        builder.JumpAbsolute(0xDA, down); // current low < target low

        builder.Label(up);
        EmitPrefetchPackedRow(
            GameBoyPackedCameraRuntime.Negative,
            GameBoyPackedCameraRuntime.Positive,
            Cam.TopSourceRow,
            RowWords.TopSourceRowHigh,
            Cam.TopBackgroundRow,
            config,
            cursorDelta: -1,
            done);
        builder.JumpAbsolute(done);

        builder.Label(down);
        EmitPrefetchPackedRow(
            GameBoyPackedCameraRuntime.Positive,
            GameBoyPackedCameraRuntime.Negative,
            Cam.BottomSourceRow,
            RowWords.BottomSourceRowHigh,
            Cam.BottomBackgroundRow,
            config,
            cursorDelta: 1,
            done);
        builder.Label(done);
    }

    private void EmitPrefetchPackedRow(
        byte direction,
        byte reverseDirection,
        ushort sourceRow,
        ushort sourceRowHigh,
        ushort targetRow,
        GameBoyCameraConfig config,
        int cursorDelta,
        string done)
    {
        var request = builder.CreateLabel("packed_camera_row_prefetch_request");
        builder.LoadA(Packed.DiagonalRowPrefetchLatch);
        builder.CompareImmediate(direction);
        builder.JumpAbsolute(0xCA, done);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, request);
        builder.LoadAImmediate(0);
        builder.StoreA(Packed.DiagonalRowPrefetchLatch);
        EmitTryCancelPackedReverse(GameBoyPackedCameraRuntime.Row, reverseDirection);
        builder.Label(request);
        EmitRequestPackedRow(
            direction,
            sourceRow,
            sourceRowHigh,
            targetRow,
            config,
            cursorDelta,
            useDiagonalTargetX: true);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.JumpAbsolute(0xCA, done);
        EmitQueuePreparedPackedRow(direction, config);
        builder.LoadAImmediate(direction);
        builder.StoreA(Packed.DiagonalRowPrefetchLatch);
    }

    // A packed camera, a couple of pixels into a tile while it also moves vertically,
    // prepares the column edge the next crossing on its side shows, once a tile, so its decode and commit finish before
    // that crossing reveals it. A = the new fine X.
    private void EmitPrefetchPackedDiagonalColumn(GameBoyCameraConfig config, bool forward)
    {
        var requestPrefetch = builder.CreateLabel("packed_camera_column_prefetch_request");
        var end = builder.CreateLabel("packed_camera_column_prefetch_end");
        var (direction, reverse) = forward
            ? (GameBoyPackedCameraRuntime.Positive, GameBoyPackedCameraRuntime.Negative)
            : (GameBoyPackedCameraRuntime.Negative, GameBoyPackedCameraRuntime.Positive);
        if (forward)
        {
            builder.CompareImmediate(DiagonalColumnPrefetchFineOffset);
            builder.JumpAbsolute(0xDA, end); // JP C: fine-X below the prefetch offset, not yet
        }
        else
        {
            builder.CompareImmediate((7 - DiagonalColumnPrefetchFineOffset) + 1);
            builder.JumpAbsolute(0xD2, end); // JP NC: fine-X above the prefetch offset, not yet
        }

        // Skip the prefetch when the camera has not scrolled vertically recently; a purely
        // horizontal crossing is handled reactively without an early ~full-frame edge decode.
        builder.LoadA(Packed.DiagonalVerticalMotionCountdown);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, end); // no recent vertical motion -> skip the prefetch
        builder.LoadA(Packed.DiagonalColumnPrefetchLatch);
        builder.CompareImmediate(direction);
        builder.JumpAbsolute(0xCA, end); // already prefetched an edge on this side for this tile
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, requestPrefetch);
        builder.LoadAImmediate(0);
        builder.StoreA(Packed.DiagonalColumnPrefetchLatch);
        EmitTryCancelPackedReverse(GameBoyPackedCameraRuntime.Column, reverse);
        builder.Label(requestPrefetch);
        EmitJumpUnlessBothSlotsFree(end);
        EmitRequestPackedColumnEdge(config, forward);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.JumpAbsolute(0xCA, end); // no free slot yet, retry next frame
        EmitQueuePreparedPackedColumnEdge(config, forward);
        builder.LoadAImmediate(direction);
        builder.StoreA(Packed.DiagonalColumnPrefetchLatch);
        if (Streaming.StreamsRows)
        {
            builder.LoadA(Cam.TopSourceRow);
            builder.StoreA(Packed.DiagonalColumnPrefetchRow);
            builder.LoadA(RowWords.TopSourceRowHigh);
            builder.StoreA(Packed.DiagonalColumnPrefetchRowHigh);
        }

        builder.Label(end);
    }

    // A diagonal step crosses a column and a row in one frame, each with a slot of its own, so the column prefetch
    // takes a slot only while both are free: a prefetch for the next frame's crossing, made after this frame's,
    // would otherwise take the slot the row crossing needs and hold the camera at the row's edge (#1714).
    private void EmitJumpUnlessBothSlotsFree(string end)
    {
        var slot0Free = builder.CreateLabel("packed_camera_prefetch_slot0_free");
        var bothFree = builder.CreateLabel("packed_camera_prefetch_slots_free");
        GameBoyWorldPackVisualLookupEmitter.EmitJumpIfSlotAvailable(builder, Packed.Slot0, slot0Free);
        builder.JumpAbsolute(end);
        builder.Label(slot0Free);
        GameBoyWorldPackVisualLookupEmitter.EmitJumpIfSlotAvailable(builder, Packed.Slot1, bothFree);
        builder.JumpAbsolute(end);
        builder.Label(bothFree);
    }

    // A packed crossing into the next column: a pending edge of the other side is cancelled instead, a diagonal
    // prefetch may already hold it, or it is requested; with no slot, the camera holds at the edge.
    private void EmitPackedCameraCrossColumn(GameBoyCameraConfig config, bool forward, string held)
    {
        var advance = builder.CreateLabel("packed_camera_column_advance");
        var (direction, reverse) = forward
            ? (GameBoyPackedCameraRuntime.Positive, GameBoyPackedCameraRuntime.Negative)
            : (GameBoyPackedCameraRuntime.Negative, GameBoyPackedCameraRuntime.Positive);
        EmitTryCancelPackedReverse(GameBoyPackedCameraRuntime.Column, reverse);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, advance); // reverse cancelled the pending edge -> advance
        builder.LoadA(Packed.DiagonalColumnPrefetchLatch);
        builder.CompareImmediate(direction);
        if (Streaming.StreamsRows)
        {
            EmitJumpIfPrefetchedColumnHoldsRows(config, advance);
        }
        else
        {
            builder.JumpAbsolute(0xCA, advance);
        }

        EmitRequestPackedColumnEdge(config, forward);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.JumpAbsolute(0xCA, held);
        EmitQueuePreparedPackedColumnEdge(config, forward);

        builder.Label(advance);
        EmitCameraOntoNextTile(horizontal: true, forward);
        EmitStepColumnCursors(config, forward);
        builder.LoadAImmediate(0);
        builder.StoreA(Packed.DiagonalColumnPrefetchLatch);
    }

    // Z set when the prefetch latch names the crossing's side: jumps to `advance` when the prefetched column still holds
    // the rows the screen shows, the camera's top row within the column's slack of the one it was prefetched at. A camera
    // that walked farther vertically since, as up a ladder between two diagonal steps, requests the column again (#3644).
    private void EmitJumpIfPrefetchedColumnHoldsRows(GameBoyCameraConfig config, string advance)
    {
        var request = builder.CreateLabel("packed_camera_column_prefetch_stale");
        var slack = config.Plan.ColumnRows(GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack).SlackRows;
        builder.JumpAbsolute(0xC2, request); // JP NZ

        // The top row is a signed word, which a walk of 256 rows leaves with the same low byte. A column prefetched
        // across a change of the high byte is requested again, as one past the slack is.
        builder.LoadA(Packed.DiagonalColumnPrefetchRowHigh);
        builder.LoadBFromA();
        builder.LoadA(RowWords.TopSourceRowHigh);
        builder.CompareB();
        builder.JumpAbsolute(0xC2, request); // JP NZ

        builder.LoadA(Cam.TopSourceRow);
        builder.LoadBFromA();
        builder.LoadA(Packed.DiagonalColumnPrefetchRow);
        builder.SubtractB();
        builder.AddAImmediate((byte)slack);
        builder.CompareImmediate((byte)((2 * slack) + 1));
        builder.JumpAbsolute(0xDA, advance); // JP C
        builder.Label(request);
    }

    private void EmitRequestPackedColumnEdge(GameBoyCameraConfig config, bool forward) =>
        EmitRequestPackedColumn(
            forward ? GameBoyPackedCameraRuntime.Positive : GameBoyPackedCameraRuntime.Negative,
            forward ? Cam.RightSourceColumn : Cam.LeftSourceColumn,
            ColumnWord(config) ? forward ? Ext.RightSourceColumnHigh : Ext.LeftSourceColumnHigh : null,
            forward ? Cam.RightBackgroundColumn : Cam.LeftBackgroundColumn,
            config);

    private void EmitQueuePreparedPackedColumnEdge(GameBoyCameraConfig config, bool forward) =>
        EmitQueuePreparedPackedColumn(
            forward ? GameBoyPackedCameraRuntime.Positive : GameBoyPackedCameraRuntime.Negative,
            forward ? Cam.RightBackgroundColumn : Cam.LeftBackgroundColumn,
            forward ? Cam.RightSourceColumn : Cam.LeftSourceColumn,
            ColumnWord(config) ? forward ? Ext.RightSourceColumnHigh : Ext.LeftSourceColumnHigh : null);

    // A packed crossing into the next row, as a column's (EmitPackedCameraCrossColumn).
    private void EmitPackedCameraCrossRow(GameBoyCameraConfig config, bool forward, string held)
    {
        var advance = builder.CreateLabel("packed_camera_row_advance");
        var (direction, reverse) = forward
            ? (GameBoyPackedCameraRuntime.Positive, GameBoyPackedCameraRuntime.Negative)
            : (GameBoyPackedCameraRuntime.Negative, GameBoyPackedCameraRuntime.Positive);
        EmitTryCancelPackedReverse(GameBoyPackedCameraRuntime.Row, reverse);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, advance);
        builder.LoadA(Packed.DiagonalRowPrefetchLatch);
        builder.CompareImmediate(direction);
        builder.JumpAbsolute(0xCA, advance);

        EmitRequestPackedRow(
            direction,
            forward ? Cam.BottomSourceRow : Cam.TopSourceRow,
            forward ? RowWords.BottomSourceRowHigh : RowWords.TopSourceRowHigh,
            forward ? Cam.BottomBackgroundRow : Cam.TopBackgroundRow,
            config,
            cursorDelta: forward ? 1 : -1);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.JumpAbsolute(0xCA, held);
        EmitQueuePreparedPackedRow(direction, config);

        builder.Label(advance);
        EmitStepRowCursors(config, forward);
        if (WorksOutColumnSpan)
        {
            EmitColumnSpanUpdate();
        }

        builder.LoadAImmediate(0);
        builder.StoreA(Packed.DiagonalRowPrefetchLatch);
        EmitCameraOntoNextTile(horizontal: false, forward);
    }

    private void EmitTryCancelPackedReverse(byte axis, byte pendingDirection)
    {
        var kindAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Stream.PendingDiagonalColumnKind
            : Stream.PendingDiagonalRowKind;
        var countAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Ext.PendingDiagonalColumnCount
            : Ext.PendingDiagonalRowCount;
        var firstDirectionAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Packed.PendingDiagonalColumnDirection
            : Packed.PendingDiagonalRowDirection;
        var secondDirectionAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Packed.PendingDiagonalColumnSecondDirection
            : Packed.PendingDiagonalRowSecondDirection;
        var firstSlotAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Packed.PendingDiagonalColumnSlot
            : Packed.PendingDiagonalRowSlot;
        var secondSlotAddress = axis == GameBoyPackedCameraRuntime.Column
            ? Packed.PendingDiagonalColumnSecondSlot
            : Packed.PendingDiagonalRowSecondSlot;

        var checkFirst = builder.CreateLabel("packed_camera_reverse_check_first");
        var cancelFirst = builder.CreateLabel("packed_camera_reverse_cancel_first");
        var cancelSecond = builder.CreateLabel("packed_camera_reverse_cancel_second");
        var cancelledFirst = builder.CreateLabel("packed_camera_reverse_cancelled_first");
        var cancelledSecond = builder.CreateLabel("packed_camera_reverse_cancelled_second");
        var notCancelled = builder.CreateLabel("packed_camera_reverse_not_cancelled");
        var done = builder.CreateLabel("packed_camera_reverse_done");

        builder.LoadA(kindAddress);
        builder.CompareImmediate(PendingStreamNone);
        builder.JumpAbsolute(0xCA, notCancelled);
        builder.LoadA(countAddress);
        builder.CompareImmediate(PendingStreamDouble);
        builder.JumpAbsolute(0xC2, checkFirst);
        builder.LoadA(secondDirectionAddress);
        builder.CompareImmediate(pendingDirection);
        builder.JumpAbsolute(0xCA, cancelSecond);
        builder.JumpAbsolute(notCancelled);

        builder.Label(checkFirst);
        builder.LoadA(firstDirectionAddress);
        builder.CompareImmediate(pendingDirection);
        builder.JumpAbsolute(0xCA, cancelFirst);
        builder.JumpAbsolute(notCancelled);

        builder.Label(cancelSecond);
        EmitReleasePackedQueuedSlot(secondSlotAddress, cancelledSecond, notCancelled);
        builder.Label(cancelledSecond);
        builder.LoadAImmediate(PendingStreamSingle);
        builder.StoreA(countAddress);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(done);

        builder.Label(cancelFirst);
        EmitReleasePackedQueuedSlot(firstSlotAddress, cancelledFirst, notCancelled);
        builder.Label(cancelledFirst);
        builder.LoadAImmediate(PendingStreamNone);
        builder.StoreA(kindAddress);
        builder.StoreA(countAddress);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(done);

        builder.Label(notCancelled);
        builder.LoadAImmediate(0);
        builder.Label(done);
    }

    private void EmitReleasePackedQueuedSlot(ushort slotAddress, string released, string notReleased)
    {
        var slot0 = builder.CreateLabel("packed_camera_reverse_release_slot_0");
        var slot1 = builder.CreateLabel("packed_camera_reverse_release_slot_1");
        builder.LoadA(slotAddress);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, slot0);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, slot1);
        builder.JumpAbsolute(notReleased);

        builder.Label(slot0);
        EmitReleasePackedSlotIfMutable(Packed.Slot0, released, notReleased);
        builder.Label(slot1);
        EmitReleasePackedSlotIfMutable(Packed.Slot1, released, notReleased);
    }

    private void EmitReleasePackedSlotIfMutable(ushort metadata, string released, string notReleased)
    {
        var state = checked((ushort)(metadata + GameBoyPackedCameraRuntime.StateOffset));
        builder.LoadA(state);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Resident);
        builder.JumpAbsolute(0xC2, notReleased);
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.Released);
        builder.StoreA(state);
        builder.JumpAbsolute(released);
    }
}
