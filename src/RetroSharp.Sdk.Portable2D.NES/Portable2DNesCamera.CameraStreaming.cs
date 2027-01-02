namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DNesCamera
{
    internal void EmitTrackCameraXPosition(NesCameraConfig config)
    {
        EmitStreamColumnForCameraPosition(config, streamColumns: false);
    }

    // A packed camera that streams columns keeps a lead and walks only inside its window
    // (EmitCameraXStepInsideTheWindow). Any other camera tracks its tile column here, and one that
    // streams raw columns queues the column each tile crossing brings into view. A packed camera
    // without a lead has a band that is not static, on four-screen nametables: camera_init refuses
    // one the program moves horizontally, so the camera that remains only tracks its column.
    internal void EmitStreamColumnForCameraPosition(NesCameraConfig config, bool streamColumns = true)
    {
        if (streamColumns && usePackedColumns)
        {
            if (KeepsColumnLead(config))
            {
                EmitCameraXStepInsideTheWindow(config);
                return;
            }

            streamColumns = false;
        }

        var moveRightLabel = builder.CreateLabel("nes_camera_move_right");
        var moveLeftLabel = builder.CreateLabel("nes_camera_move_left");
        var fallbackLabel = builder.CreateLabel("nes_camera_move_fallback");
        var changedLabel = builder.CreateLabel("nes_camera_changed");
        var rightCrossedTileLabel = builder.CreateLabel("nes_camera_right_crossed_tile");
        var leftCrossedTileLabel = builder.CreateLabel("nes_camera_left_crossed_tile");
        var storeOnlyLabel = builder.CreateLabel("nes_camera_store_only");
        var storeAndStreamRightLabel = builder.CreateLabel("nes_camera_store_stream_right");
        var storeAndStreamLeftLabel = builder.CreateLabel("nes_camera_store_stream_left");
        var storeOnlyRightLabel = builder.CreateLabel("nes_camera_store_only_right");
        var storeOnlyLeftLabel = builder.CreateLabel("nes_camera_store_only_left");
        var publishPackedLabel = builder.CreateLabel("nes_packed_camera_publish_x");
        var endLabel = builder.CreateLabel("nes_camera_stream_end");
        var storedLabel = usePackedColumns ? publishPackedLabel : endLabel;

        builder.LoadAZeroPage(CameraRam.NewX);
        builder.CompareZeroPage(CameraRam.X);
        builder.BranchRelative(0xD0, changedLabel); // BNE changedLabel
        builder.JumpAbsolute(endLabel);

        builder.Label(changedLabel);

        builder.LoadAZeroPage(CameraRam.X);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareZeroPage(CameraRam.NewX);
        builder.BranchRelative(0xF0, moveRightLabel); // BEQ moveRightLabel

        builder.LoadAZeroPage(CameraRam.NewX);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareZeroPage(CameraRam.X);
        builder.BranchRelative(0xF0, moveLeftLabel); // BEQ moveLeftLabel

        builder.JumpAbsolute(fallbackLabel);

        builder.Label(moveRightLabel);
        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        builder.CompareImmediate(0x07);
        builder.BranchRelative(0xF0, rightCrossedTileLabel); // BEQ rightCrossedTileLabel
        builder.JumpAbsolute(storeOnlyRightLabel);
        builder.Label(rightCrossedTileLabel);
        EmitIncrementCameraTile();
        builder.JumpAbsolute(storeAndStreamRightLabel);

        builder.Label(moveLeftLabel);
        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        builder.TestA();
        builder.BranchRelative(0xF0, leftCrossedTileLabel); // BEQ leftCrossedTileLabel
        builder.JumpAbsolute(storeOnlyLeftLabel);

        builder.Label(leftCrossedTileLabel);
        EmitDecrementCameraTile();
        builder.JumpAbsolute(storeAndStreamLeftLabel);

        builder.Label(fallbackLabel);
        builder.LoadAZeroPage(CameraRam.NewX);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(CameraRam.TileColumn);
        builder.JumpAbsolute(storeOnlyLabel);

        builder.Label(storeAndStreamRightLabel);
        builder.LoadAZeroPage(CameraRam.NewX);
        builder.StoreAZeroPage(CameraRam.X);
        if (streamColumns)
        {
            EmitPrepareStreamColumn(config, config.Plan.Columns.LeadingEdge);
            EmitQueuePendingCameraColumn();
        }

        builder.JumpAbsolute(storedLabel);

        builder.Label(storeAndStreamLeftLabel);
        builder.LoadAZeroPage(CameraRam.NewX);
        builder.StoreAZeroPage(CameraRam.X);
        if (streamColumns)
        {
            EmitPrepareStreamColumn(config, config.Plan.Columns.TrailingEdge);
            EmitQueuePendingCameraColumn();
        }

        builder.JumpAbsolute(storedLabel);

        builder.Label(storeOnlyRightLabel);
        builder.Label(storeOnlyLeftLabel);
        builder.Label(storeOnlyLabel);
        builder.LoadAZeroPage(CameraRam.NewX);
        builder.StoreAZeroPage(CameraRam.X);
        if (usePackedColumns)
        {
            builder.Label(publishPackedLabel);
            EmitPublishVisibleCameraX();
        }
        builder.Label(endLabel);
    }

    internal void EmitTrackCameraYPosition(NesCameraConfig config)
    {
        var moveDownLabel = builder.CreateLabel("nes_camera_move_down");
        var moveUpLabel = builder.CreateLabel("nes_camera_move_up");
        var fallbackMoveDownLabel = builder.CreateLabel("nes_camera_y_fallback_down");
        var fallbackLabel = builder.CreateLabel("nes_camera_y_fallback");
        var changedLabel = builder.CreateLabel("nes_camera_y_changed");
        var downCrossedTileLabel = builder.CreateLabel("nes_camera_down_crossed_tile");
        var upCrossedTileLabel = builder.CreateLabel("nes_camera_up_crossed_tile");
        var storeOnlyLabel = builder.CreateLabel("nes_camera_y_store_only");
        var storeAfterTileChangeLabel = builder.CreateLabel("nes_camera_y_store_after_tile");
        var endLabel = builder.CreateLabel("nes_camera_y_end");

        builder.LoadAZeroPage(CameraRam.NewY);
        builder.CompareZeroPage(CameraRam.Y);
        builder.BranchRelative(0xD0, changedLabel); // BNE changedLabel
        builder.JumpAbsolute(endLabel);

        builder.Label(changedLabel);

        builder.LoadAZeroPage(CameraRam.Y);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareZeroPage(CameraRam.NewY);
        builder.BranchRelative(0xF0, moveDownLabel); // BEQ moveDownLabel

        builder.LoadAZeroPage(CameraRam.NewY);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareZeroPage(CameraRam.Y);
        builder.BranchRelative(0xF0, moveUpLabel); // BEQ moveUpLabel

        builder.JumpAbsolute(fallbackLabel);

        builder.Label(moveDownLabel);
        builder.LoadAZeroPage(CameraRam.Y);
        builder.AndImmediate(0x07);
        builder.CompareImmediate(0x07);
        builder.BranchRelative(0xF0, downCrossedTileLabel); // BEQ downCrossedTileLabel
        builder.JumpAbsolute(storeOnlyLabel);
        builder.Label(downCrossedTileLabel);
        EmitIncrementCameraRow(config.CameraRowCount);
        builder.JumpAbsolute(storeAfterTileChangeLabel);

        builder.Label(moveUpLabel);
        builder.LoadAZeroPage(CameraRam.Y);
        builder.AndImmediate(0x07);
        builder.TestA();
        builder.BranchRelative(0xF0, upCrossedTileLabel); // BEQ upCrossedTileLabel
        builder.JumpAbsolute(storeOnlyLabel);
        builder.Label(upCrossedTileLabel);
        EmitDecrementCameraRow(config.CameraRowCount);
        builder.JumpAbsolute(storeAfterTileChangeLabel);

        builder.Label(fallbackLabel);
        builder.LoadAZeroPage(CameraRam.NewY);
        builder.SetCarry();
        builder.SubtractZeroPage(CameraRam.Y);
        builder.CompareImmediate(0x80);
        builder.BranchRelative(0x90, fallbackMoveDownLabel); // BCC fallbackMoveDownLabel
        builder.JumpAbsolute(moveUpLabel);
        builder.Label(fallbackMoveDownLabel);
        builder.JumpAbsolute(moveDownLabel);

        builder.Label(storeAfterTileChangeLabel);
        builder.JumpAbsolute(storeOnlyLabel);

        builder.Label(storeOnlyLabel);
        builder.LoadAZeroPage(CameraRam.NewY);
        builder.StoreAZeroPage(CameraRam.Y);
        if (usePackedColumns)
        {
            EmitPublishVisibleCameraY();
        }
        builder.Label(endLabel);
    }

    private void EmitIncrementCameraTile()
    {
        cameraIncrementTileSubroutineReferenced = true;
        builder.CallSubroutine(CameraIncrementTileSubroutineLabel);
    }

    private void EmitIncrementCameraTileSubroutine()
    {
        builder.Label(CameraIncrementTileSubroutineLabel);
        EmitIncrementCameraTileBody(ConfiguredCamera().MapWidth);
        builder.Return();
    }

    private void EmitIncrementCameraTileBody(int mapWidth)
    {
        if (!KeepsColumnWord())
        {
            if (Repetition() == NesRepetitionMode.ShowOnce)
            {
                builder.IncrementZeroPage(CameraRam.TileColumn);
                return;
            }

            var noWrapLabel = builder.CreateLabel("nes_camera_tile_inc_no_wrap");
            builder.LoadAZeroPage(CameraRam.TileColumn);
            builder.ClearCarry();
            builder.AddImmediate(1);
            EmitKeepColumnPastAnActiveSceneShownOnce(noWrapLabel);
            EmitWidthOperand(mapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.BranchRelative(0x90, noWrapLabel);  // BCC noWrapLabel
            builder.LoadAImmediate(0);
            builder.Label(noWrapLabel);
            builder.StoreAZeroPage(CameraRam.TileColumn);
            return;
        }

        EmitIncrementLogicalCell(CameraRam.TileColumn, CameraRam.TileColumnHigh, mapWidth, "nes_camera_tile");
    }

    private void EmitDecrementCameraTile()
    {
        cameraDecrementTileSubroutineReferenced = true;
        builder.CallSubroutine(CameraDecrementTileSubroutineLabel);
    }

    private void EmitDecrementCameraTileSubroutine()
    {
        builder.Label(CameraDecrementTileSubroutineLabel);
        EmitDecrementCameraTileBody(ConfiguredCamera().MapWidth);
        builder.Return();
    }

    private void EmitDecrementCameraTileBody(int mapWidth)
    {
        if (!KeepsColumnWord())
        {
            if (Repetition() == NesRepetitionMode.ShowOnce)
            {
                builder.DecrementZeroPage(CameraRam.TileColumn);
                return;
            }

            var decrementLabel = builder.CreateLabel("nes_camera_tile_dec");
            var storeLabel = builder.CreateLabel("nes_camera_tile_dec_store");

            builder.LoadAZeroPage(CameraRam.TileColumn);
            builder.TestA();
            builder.BranchRelative(0xD0, decrementLabel); // BNE decrementLabel
            EmitKeepColumnPastAnActiveSceneShownOnce(decrementLabel);
            EmitLoadWidthMinusOne(mapWidth, high: false);
            builder.JumpAbsolute(storeLabel);
            builder.Label(decrementLabel);
            builder.LoadAZeroPage(CameraRam.TileColumn);
            builder.SetCarry();
            builder.SubtractImmediate(1);
            builder.Label(storeLabel);
            builder.StoreAZeroPage(CameraRam.TileColumn);
            return;
        }

        EmitDecrementLogicalCell(CameraRam.TileColumn, CameraRam.TileColumnHigh, mapWidth, "nes_camera_tile");
    }

    private void EmitIncrementCameraRow(int ringRows)
    {
        var noWrapLabel = builder.CreateLabel("nes_camera_row_inc_no_wrap");
        builder.LoadAZeroPage(CameraRam.TileRow);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareImmediate(ringRows);
        builder.BranchRelative(0x90, noWrapLabel);  // BCC noWrapLabel
        builder.LoadAImmediate(0);
        builder.Label(noWrapLabel);
        builder.StoreAZeroPage(CameraRam.TileRow);
    }

    private void EmitDecrementCameraRow(int ringRows)
    {
        var decrementLabel = builder.CreateLabel("nes_camera_row_dec");
        var storeLabel = builder.CreateLabel("nes_camera_row_dec_store");

        builder.LoadAZeroPage(CameraRam.TileRow);
        builder.TestA();
        builder.BranchRelative(0xD0, decrementLabel); // BNE decrementLabel
        builder.LoadAImmediate(ringRows - 1);
        builder.JumpAbsolute(storeLabel);
        builder.Label(decrementLabel);
        builder.LoadAZeroPage(CameraRam.TileRow);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.Label(storeLabel);
        builder.StoreAZeroPage(CameraRam.TileRow);
    }

    private void EmitIncrementLogicalCell(byte lowAddress, ushort highAddress, int modulo, string labelPrefix)
    {
        var noCarryLabel = builder.CreateLabel(labelPrefix + "_inc_no_carry");

        builder.IncrementZeroPage(lowAddress);
        builder.BranchRelative(0xD0, noCarryLabel); // BNE noCarryLabel
        builder.LoadAAbsolute(highAddress);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsolute(highAddress);
        builder.Label(noCarryLabel);

        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            return;
        }

        var noWrapLabel = builder.CreateLabel(labelPrefix + "_inc_no_wrap");
        EmitKeepColumnPastAnActiveSceneShownOnce(noWrapLabel);
        builder.LoadAAbsolute(highAddress);
        EmitWidthOperand(modulo, high: true, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0xD0, noWrapLabel); // BNE noWrapLabel
        builder.LoadAZeroPage(lowAddress);
        EmitWidthOperand(modulo, high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0xD0, noWrapLabel); // BNE noWrapLabel
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(lowAddress);
        builder.StoreAAbsolute(highAddress);
        builder.Label(noWrapLabel);
    }

    private void EmitDecrementLogicalCell(byte lowAddress, ushort highAddress, int modulo, string labelPrefix)
    {
        var noBorrowLabel = builder.CreateLabel(labelPrefix + "_dec_no_borrow");
        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            builder.LoadAZeroPage(lowAddress);
            builder.BranchRelative(0xD0, noBorrowLabel); // BNE noBorrowLabel
            builder.LoadAAbsolute(highAddress);
            builder.SetCarry();
            builder.SubtractImmediate(1);
            builder.StoreAAbsolute(highAddress);
            builder.Label(noBorrowLabel);
            builder.DecrementZeroPage(lowAddress);
            return;
        }

        var decrementLabel = builder.CreateLabel(labelPrefix + "_dec_value");
        var doneLabel = builder.CreateLabel(labelPrefix + "_dec_done");

        EmitKeepColumnPastAnActiveSceneShownOnce(decrementLabel);
        builder.LoadAAbsolute(highAddress);
        builder.BranchRelative(0xD0, decrementLabel); // BNE decrementLabel
        builder.LoadAZeroPage(lowAddress);
        builder.BranchRelative(0xD0, decrementLabel); // BNE decrementLabel
        EmitLoadWidthMinusOne(modulo, high: false);
        builder.StoreAZeroPage(lowAddress);
        EmitLoadWidthMinusOne(modulo, high: true);
        builder.StoreAAbsolute(highAddress);
        builder.JumpAbsolute(doneLabel);

        builder.Label(decrementLabel);
        builder.LoadAZeroPage(lowAddress);
        builder.BranchRelative(0xD0, noBorrowLabel); // BNE noBorrowLabel
        builder.LoadAAbsolute(highAddress);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(highAddress);
        builder.Label(noBorrowLabel);
        builder.DecrementZeroPage(lowAddress);
        builder.Label(doneLabel);
    }

    // A 16-bit camera wrap operand.
    private static void EmitModuloOperand(int modulo, bool high, Action<int> immediate) =>
        immediate(high ? (modulo >> 8) & 0xFF : modulo & 0xFF);

    // Whether the camera's columns wrap at the active world's width, which the activation keeps in RAM because the
    // worlds the program streams differ in width (#2267); otherwise at the one width every world has.
    internal bool WrapsAtActiveWorldWidth => setup.VariableWidth;

    // A 16-bit operand of the world width the camera's columns wrap at.
    internal void EmitWidthOperand(int width, bool high, Action<int> immediate, Action<ushort> absolute)
    {
        if (WrapsAtActiveWorldWidth)
        {
            absolute(high ? Activation.ActiveWidthHigh : Activation.ActiveWidthLow);
            return;
        }

        EmitModuloOperand(width, high, immediate);
    }

    // A = the width less one, its low byte or, after the low byte's with its borrow kept, its high byte.
    private void EmitLoadWidthMinusOne(int width, bool high)
    {
        if (!WrapsAtActiveWorldWidth)
        {
            builder.LoadAImmediate(high ? ((width - 1) >> 8) & 0xFF : (width - 1) & 0xFF);
            return;
        }

        if (high)
        {
            builder.LoadAAbsolute(Activation.ActiveWidthHigh);
            builder.SubtractImmediate(0);
            return;
        }

        builder.LoadAAbsolute(Activation.ActiveWidthLow);
        builder.SetCarry();
        builder.SubtractImmediate(1);
    }

    // On a scene that never repeats horizontally (ShowOnce), Camera.TileColumn never wraps modulo MapWidth and stays
    // congruent to (X / 8) mod 64; only a repeating scene needs to derive the ring column from Camera.X / XHigh (#2297).
    internal bool RingColumnDiffersFromTileColumn => Repetition() != NesRepetitionMode.ShowOnce;

    // A = the 64-column nametable ring column the camera stands on: (X / 8) mod 64.
    // Bit 0 of Camera.XHigh supplies bit 5 (the nametable select) so the ring column stays aligned with PPUSCROLL
    // even when Camera.TileColumn wraps modulo a repeating scene's width (#2297).
    internal void EmitCameraRingColumnToA()
    {
        builder.LoadAAbsolute(CameraRam.XHigh);
        builder.ShiftRightA();
        builder.LoadAZeroPage(CameraRam.X);
        builder.RotateRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
    }

    // A = the camera's tile column; a program without a camera keeps it at the world's origin, column 0.
    internal void EmitCameraTileColumnToA()
    {
        if (ram.Camera is null)
        {
            builder.LoadAImmediate(0);
            return;
        }

        builder.LoadAZeroPage(CameraRam.TileColumn);
    }

    // The camera's tile has just stepped: the column at its tile plus the plan's edge came into view. Its nametable
    // column wraps in the ring (from Camera.X / Camera.XHigh when TileColumn wraps modulo MapWidth) and its source
    // column wraps in the world.
    private void EmitPrepareStreamColumn(NesCameraConfig config, int edge)
    {
        var columns = config.Plan.Columns;
        if (RingColumnDiffersFromTileColumn)
        {
            EmitCameraRingColumnToA();
            if (edge != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(edge);
                builder.AndImmediate(columns.RingCells - 1);
            }
        }
        else
        {
            builder.LoadAZeroPage(CameraRam.TileColumn);
            if (edge != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(edge);
            }

            builder.AndImmediate(columns.RingCells - 1);
        }

        builder.StoreAZeroPage(CameraRam.TargetColumn);

        builder.LoadAZeroPage(CameraRam.TileColumn);
        if (!KeepsColumnWord(config))
        {
            if (edge == 0)
            {
                builder.StoreAZeroPage(CameraRam.SourceColumn);
                return;
            }

            builder.ClearCarry();
            builder.AddImmediate(edge);
            builder.StoreAZeroPage(CameraRam.SourceColumn);
            if (Repetition() != NesRepetitionMode.ShowOnce)
            {
                var sourceNoWrapLabel = builder.CreateLabel("nes_camera_source_no_wrap");
                builder.CompareImmediate(columns.SourceCells);
                builder.BranchRelative(0x90, sourceNoWrapLabel); // BCC sourceNoWrapLabel
                builder.SetCarry();
                builder.SubtractImmediate(columns.SourceCells);
                builder.StoreAZeroPage(CameraRam.SourceColumn);
                builder.Label(sourceNoWrapLabel);
            }

            return;
        }

        builder.StoreAZeroPage(CameraRam.SourceColumn);
        builder.LoadAAbsolute(CameraRam.TileColumnHigh);
        builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
        if (edge != 0)
        {
            if (Repetition() == NesRepetitionMode.ShowOnce)
            {
                builder.LoadAZeroPage(CameraRam.SourceColumn);
                builder.ClearCarry();
                builder.AddImmediate(edge & 0xFF);
                builder.StoreAZeroPage(CameraRam.SourceColumn);
                builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
                builder.AddImmediate((edge >> 8) & 0xFF);
                builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
            }
            else
            {
                EmitAddImmediateToLogicalCellModulo(
                    CameraRam.SourceColumn,
                    CameraRam.SourceColumnHigh,
                    edge,
                    columns.SourceCells,
                    "nes_camera_source");
            }
        }
    }

    private void EmitAddImmediateToLogicalCellModulo(
        byte lowAddress,
        ushort highAddress,
        int addend,
        int modulo,
        string labelPrefix)
    {
        var subtractLabel = builder.CreateLabel(labelPrefix + "_subtract_modulo");
        var doneLabel = builder.CreateLabel(labelPrefix + "_add_done");

        builder.LoadAZeroPage(lowAddress);
        builder.ClearCarry();
        builder.AddImmediate(addend & 0xFF);
        builder.StoreAZeroPage(lowAddress);
        builder.LoadAAbsolute(highAddress);
        builder.AddImmediate((addend >> 8) & 0xFF);
        builder.StoreAAbsolute(highAddress);

        EmitModuloOperand(modulo, high: true, builder.CompareImmediate);
        builder.BranchRelative(0x90, doneLabel); // BCC doneLabel: high < modulo high
        builder.BranchRelative(0xD0, subtractLabel); // BNE subtractLabel: high > modulo high
        builder.LoadAZeroPage(lowAddress);
        EmitModuloOperand(modulo, high: false, builder.CompareImmediate);
        builder.BranchRelative(0x90, doneLabel); // BCC doneLabel: low < modulo low

        builder.Label(subtractLabel);
        builder.LoadAZeroPage(lowAddress);
        builder.SetCarry();
        EmitModuloOperand(modulo, high: false, builder.SubtractImmediate);
        builder.StoreAZeroPage(lowAddress);
        builder.LoadAAbsolute(highAddress);
        EmitModuloOperand(modulo, high: true, builder.SubtractImmediate);
        builder.StoreAAbsolute(highAddress);

        builder.Label(doneLabel);
    }

    // A = A modulo <paramref name="modulo"/>, by subtraction.
    private void EmitRowModuloOfA(int modulo, string labelPrefix)
    {
        var loopLabel = builder.CreateLabel(labelPrefix + "_loop");
        var doneLabel = builder.CreateLabel(labelPrefix + "_done");

        builder.Label(loopLabel);
        builder.CompareImmediate(modulo);
        builder.BranchRelative(0x90, doneLabel); // BCC doneLabel
        builder.SetCarry();
        builder.SubtractImmediate(modulo);
        builder.JumpAbsolute(loopLabel);
        builder.Label(doneLabel);
    }

    internal void EmitPublishVisibleCameraX(bool mainThread = true)
    {
        // The main thread's publication asks the animation commit to refresh the animated runs it brings onto the
        // screen from a lead (#1588); the vertical blank's, after a column the walk waited for, publishes only.
        if (mainThread && RefreshesEnteringAnimatedRuns())
        {
            publishVisibleCameraXRefreshingReferenced = true;
            builder.CallSubroutine(PublishVisibleCameraXRefreshingLabel);
        }
        else
        {
            publishVisibleCameraXSubroutineReferenced = true;
            builder.CallSubroutine(PublishVisibleCameraXSubroutineLabel);
        }
    }

    private void EmitPublishVisibleCameraXSubroutine()
    {
        builder.Label(PublishVisibleCameraXSubroutineLabel);
        EmitPublishVisibleCameraXBody();
        builder.Return();
    }

    private bool PublishesVisibleTileColumnHigh => setup.NeedsVisibleTileColumnHigh;

    private void EmitPublishVisibleCameraXBody()
    {
        builder.LoadAZeroPage(CameraRam.X);
        builder.StoreAAbsolute(Packed.VisibleCameraXLow);
        EmitLoadCameraXHigh();
        builder.StoreAAbsolute(Packed.VisibleCameraXHigh);
        builder.LoadAZeroPage(CameraRam.TileColumn);
        builder.StoreAAbsolute(Packed.VisibleCameraTileColumn);
        if (PublishesVisibleTileColumnHigh)
        {
            builder.LoadAAbsolute(CameraRam.TileColumnHigh);
            builder.StoreAAbsolute(Packed.VisibleCameraTileColumnHigh);
        }
    }

    // A = the camera x's high byte: always maintained in Camera.XHigh when X is a word (and zeroed on packed starts).
    private void EmitLoadCameraXHigh()
    {
        builder.LoadAAbsolute(CameraRam.XHigh);
    }

    private void EmitPublishVisibleCameraY()
    {
        publishVisibleCameraYSubroutineReferenced = true;
        builder.CallSubroutine(PublishVisibleCameraYSubroutineLabel);
    }

    private void EmitPublishVisibleCameraYSubroutine()
    {
        builder.Label(PublishVisibleCameraYSubroutineLabel);
        builder.LoadAZeroPage(CameraRam.Y);
        builder.StoreAAbsolute(Packed.VisibleCameraYLow);
        if (cameraConfig is { } config && KeepsYInAByte(config))
        {
            builder.LoadAImmediate(0);
        }
        else
        {
            builder.LoadAAbsolute(CameraRam.YHigh);
        }
        builder.StoreAAbsolute(Packed.VisibleCameraYHigh);
        builder.LoadAZeroPage(CameraRam.TileRow);
        builder.StoreAAbsolute(Packed.VisibleCameraTileRow);
        builder.Return();
    }

    private void EmitPublishCommittedPackedCameraColumn()
    {
        var doneLabel = builder.CreateLabel("nes_packed_camera_publish_done");
        builder.LoadAImmediate(NesPackedCameraRuntime.Column);
        builder.Emit(
            0x2C,
            (byte)(CameraRam.PendingStreamFlags & 0xFF),
            (byte)(CameraRam.PendingStreamFlags >> 8)); // BIT pending stream flags
        builder.BranchRelative(0xF0, doneLabel); // BEQ doneLabel: the column was not pending
        builder.Emit(
            0x2C,
            (byte)(Packed.PendingAxes & 0xFF),
            (byte)(Packed.PendingAxes >> 8)); // BIT pending axes
        builder.BranchRelative(0xD0, doneLabel); // BNE doneLabel: commit is incomplete
        // Preparation can yield across frames and the bounded walk can advance farther inside the
        // newly resident tile before the pending camera commit drains it. Publish that latest safe fine-scroll
        // position; restoring the older edge snapshot leaves the visible camera stranded up to seven
        // pixels behind once the requested position has already been reached.
        EmitPublishVisibleCameraX(mainThread: false);
        // The branch above proves the column bit is set. With the two-bit axis mask,
        // decrementing maps Column -> None and Column|Row -> Row in three bytes.
        builder.DecrementAbsolute(CameraRam.PendingStreamFlags);
        builder.Label(doneLabel);
    }

    // A program that waits for frames shows each frame the camera's scroll as the previous camera application
    // captured it (EmitCaptureCameraScroll), which is the camera the sprites this boundary copies to OAM were
    // drawn with: a camera application right after a frame wait moves the camera the next Draw uses, and the
    // scroll it computes reaches the screen with that Draw's sprites (#1566). Only a frame wait writes the PPU:
    // a camera application outside one captures and nothing more (#1575). The edge a frame wait commits is written no
    // later than the vertical blank whose scroll shows it; the off-screen nametable columns and rows hold it
    // meanwhile.
    internal bool DefersCameraScroll => Frame.Boundary.PublishesCameraScroll;

    // A program that does not wait for frames writes the camera's scroll after its vertical blank's writes; with a split
    // it captures it first and writes it as a frame wait does, so the split keeps it and re-arms (#1226). Only the vertical
    // blank's last scroll write (lastWrite) arms the split and keeps the scroll: the frame plan
    // prices that once (NesScrollSchedule.VideoSafeCycles), and a job's rewrite before the boundary's last costs what it did.
    private void EmitRestoreScroll(NesCameraConfig config, bool lastWrite)
    {
        if (!DefersCameraScroll && !HasBands)
        {
            EmitCameraScroll(config, toShadow: setup.KeepsScroll);
        }

        if (DefersCameraScroll || setup.KeepsScroll)
        {
            hardware.EmitWriteShownScroll(armSplit: lastWrite, frameWrite: true);
        }
    }

    /// <summary>
    /// Captures the scroll registers' values for the camera as it stands, for the next frame boundary to write
    /// (<see cref="EmitWriteShownCameraScroll"/>). Pure RAM work: it runs after the boundary's OAM DMA, out of
    /// the vertical blank's budget.
    /// </summary>
    internal void EmitCaptureCameraScroll()
    {
        if (!DefersCameraScroll && !HasBands)
        {
            return;
        }

        captureCameraScrollSubroutineReferenced = true;
        builder.CallSubroutine(CaptureCameraScrollSubroutineLabel);
    }

    private void EmitCaptureCameraScrollSubroutine()
    {
        builder.Label(CaptureCameraScrollSubroutineLabel);
        if (ShowsPage)
        {
            // While the background's page shows (#3747) the shown scroll is the page's.
            var scene = builder.CreateLabel("nes_camera_capture_scene");
            builder.LoadAZeroPage(ScenePage.Shown);
            builder.BranchRelative(0xF0, scene); // BEQ
            builder.Return();
            builder.Label(scene);
        }

        EmitCameraScroll(cameraConfig, toShadow: true);
        EmitStageBands();
        builder.Return();
        EmitPlaceBandsRoutines();
    }

    // The camera's PPUCTRL and PPUSCROLL values, written to the registers or kept in the shown scroll.
    private void EmitCameraScroll(NesCameraConfig? config, bool toShadow)
    {
        if (config?.UseFourScreenNametables == true)
        {
            EmitFourScreenCameraScroll(toShadow);
        }
        else
        {
            EmitTwoScreenCameraScroll(toShadow);
        }
    }

    private void EmitStoreCameraScrollValue(ushort register, ushort shadow, bool toShadow) =>
        builder.StoreAAbsolute(toShadow ? shadow : register);

    private void EmitTwoScreenCameraScroll(bool toShadow)
    {
        if (!toShadow)
        {
            builder.LoadAAbsolute(0x2002);              // reset PPU scroll latch
        }

        var axisX = CameraRamAxis(ScrollAxes.Horizontal, visible: true);
        if (AxisHighAddress(axisX) is { } xHigh)
        {
            EmitLoadAxisByte(xHigh);
            builder.AndImmediate(0x01);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.OrImmediate(PpuControlBase);
        EmitStoreCameraScrollValue(0x2000, NesLoweringMemory.VBlankScroll.Control, toShadow);
        EmitLoadAxisByte(AxisLowAddress(axisX));
        EmitStoreCameraScrollValue(0x2005, NesLoweringMemory.VBlankScroll.X, toShadow);
        builder.LoadAImmediate(BottomOverscanInset());
        EmitStoreCameraScrollValue(0x2005, NesLoweringMemory.VBlankScroll.Y, toShadow);
    }

    // The rows of vertical scroll the bottom overscan crops (Target2DCapabilities.CroppedBottomRows), in pixels, when a
    // screen-tall world's streamed background reaches the bottom visible row, so its bottom tile row would otherwise be
    // lost to bottom overscan; zero otherwise.
    // Scoped to camera windows that do not scroll vertically (the configured stream height fits the
    // screen) so scrolling windows keep their framing even when both use the same taller backing world.
    // Sprites apply the same offset so they stay aligned with the shifted background.
    public int BottomOverscanInset() => (cameraConfig?.InsetRows ?? 0) * setup.TileHeight;

    private void EmitFourScreenCameraScroll(bool toShadow)
    {
        var noBottomNameTableLabel = builder.CreateLabel("nes_camera_apply_no_bottom_nt");

        if (!toShadow)
        {
            builder.LoadAAbsolute(0x2002);              // reset PPU scroll latch
        }

        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        // The bottom overscan's inset is whole rows, which move the ring row the scroll starts from before it counts
        // round the ring and picks its name table: added in pixels, it would pass the name table's last row (#3601).
        var insetRows = cameraConfig?.InsetRows ?? 0;
        if (usePackedColumns)
        {
            builder.LoadAAbsolute(Packed.VisibleCameraTileRow);
        }
        else
        {
            builder.LoadAZeroPage(CameraRam.TileRow);
        }

        if (insetRows > 0)
        {
            builder.ClearCarry();
            builder.AddImmediate(insetRows);
        }

        EmitRowModuloOfA(NesHardwareGeometry.FourScreenRows, "nes_camera_row_mod");
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);

        var axisX = CameraRamAxis(ScrollAxes.Horizontal, visible: true);
        if (AxisHighAddress(axisX) is { } xHigh)
        {
            EmitLoadAxisByte(xHigh);
            builder.AndImmediate(0x01);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        }

        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.CompareImmediate(30);
        builder.BranchRelative(0x90, noBottomNameTableLabel); // BCC noBottomNameTableLabel
        builder.SubtractImmediate(30);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.OrImmediate(0x02);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.Label(noBottomNameTableLabel);

        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.OrImmediate(PpuControlBase);
        EmitStoreCameraScrollValue(0x2000, NesLoweringMemory.VBlankScroll.Control, toShadow);
        EmitLoadAxisByte(AxisLowAddress(axisX));
        EmitStoreCameraScrollValue(0x2005, NesLoweringMemory.VBlankScroll.X, toShadow);

        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        var axisY = CameraRamAxis(ScrollAxes.Vertical, visible: true);
        EmitLoadAxisByte(AxisLowAddress(axisY));
        builder.AndImmediate(0x07);
        builder.ClearCarry();
        builder.AddZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        EmitStoreCameraScrollValue(0x2005, NesLoweringMemory.VBlankScroll.Y, toShadow);
    }

    private static ushort AxisLowAddress(NesScreenAxisStorage storage) => storage switch
    {
        NesScreenAxisStorage.Byte low => low.Address,
        NesScreenAxisStorage.Word word => word.Address,
        NesScreenAxisStorage.SplitWord split => split.LowAddress,
        _ => throw new InternalCompilerError($"Expected RAM axis storage, got {storage.GetType().Name}."),
    };

    private static ushort? AxisHighAddress(NesScreenAxisStorage storage) => storage switch
    {
        NesScreenAxisStorage.Word word => checked((ushort)(word.Address + 1)),
        NesScreenAxisStorage.SplitWord split => split.HighAddress,
        _ => null,
    };

}
