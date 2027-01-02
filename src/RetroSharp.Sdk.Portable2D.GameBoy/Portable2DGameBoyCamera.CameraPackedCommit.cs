namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DGameBoyCamera
{
    /// <summary>The routine that commits the packed camera's waiting edges in one vertical blank (EmitPackedCommitRoutine).</summary>
    internal const string PackedCommitLabel = "packed_camera_commit";

    // A program that applies the packed camera commits its waiting edges in one routine: every frame wait calls it with
    // an edge waiting, and a program without frame waits calls it where it applies the camera (#2089).
    internal bool CommitsPackedCamera { get; }

    // The packed camera's application. In a program that waits for frames it only shows the camera: it keeps the
    // scroll for the frame wait, which publishes it with the sprites drawn under that camera and commits the edges the
    // step brought into view in the same vertical blank (EmitWaitFramePublication), whatever the loop does between
    // them (#1566, #2089). In a program that never waits, it commits a waiting edge itself, in the vertical blank its
    // commit enters (EmitApplyCamera), and writes the scroll there.
    private void EmitApplyPackedCamera()
    {
        // Publish the logical camera to the visible camera every frame. The column edge is prefetched a full tile
        // ahead and the reactive row edge commits before its 1px sliver is revealed, so the freshly revealed edges are
        // always resident and the camera never needs to freeze on the last resident viewport. Verified in SameBoy:
        // without this the hardware scroll freezes for a frame at every tile boundary and then jumps two pixels (the
        // diagonal stutter). Nothing in the commit reads it.
        EmitCopyWord(Cam.XLow, Cam.XHigh, Packed.VisibleCameraXLow, Packed.VisibleCameraXHigh);
        EmitCopyWord(Cam.YLow, Cam.YHigh, Packed.VisibleCameraYLow, Packed.VisibleCameraYHigh);
        if (setup.WaitsForFrames)
        {
            EmitPublishCameraScroll();
            return;
        }

        var done = builder.CreateLabel("packed_camera_apply_done");
        EmitCallCommitIfEdgeWaits(done);
        EmitShowCameraInVBlank();
        builder.Label(done);
    }

    // In a program that never waits for frames, in the vertical blank its application entered: the camera's scroll, or the
    // picture with bands that EmitApplyCamera composed.
    private void EmitShowCameraInVBlank()
    {
        if (HasBands)
        {
            EmitUnlessDisplayHeld(hardware.EmitPublishRaster);
        }
        else
        {
            EmitPublishCameraScroll();
        }
    }

    // packed_camera_commit: commits the packed camera's waiting column and its waiting row in the same vertical blank,
    // so both axes walk at their full step together (#1714): each edge is prepared while the screen still draws, and
    // the vertical blank holds only the publication and their copies. A program that waits for frames publishes its
    // sprites and the scroll it kept there, in the frame wait's place; one that never waits writes the camera's scroll.
    // Changes every register.
    internal void EmitPackedCommitRoutine()
    {
        if (!CommitsPackedCamera)
        {
            return;
        }

        builder.Label(PackedCommitLabel);
        EmitCollectiblePatchSlots(); // before the wait for the vertical blank (#1444)
        EmitPreparePackedPendingEdge(
            GameBoyPackedCameraRuntime.Column,
            Stream.PendingDiagonalColumnKind,
            Ext.PendingDiagonalColumnCount,
            Stream.PendingDiagonalColumnTarget,
            Stream.PendingDiagonalColumnSource,
            Ext.PendingDiagonalColumnSourceHigh,
            Ext.PendingDiagonalColumnSecondTarget,
            Ext.PendingDiagonalColumnSecondSource,
            Ext.PendingDiagonalColumnSecondSourceHigh,
            Packed.PendingDiagonalColumnDirection,
            Packed.PendingDiagonalColumnSecondDirection,
            Packed.PendingDiagonalColumnSlot,
            Packed.PendingDiagonalColumnSecondSlot);
        if (CommitsRows)
        {
            EmitPreparePackedPendingEdge(
                GameBoyPackedCameraRuntime.Row,
                Stream.PendingDiagonalRowKind,
                Ext.PendingDiagonalRowCount,
                Stream.PendingDiagonalRowTarget,
                Stream.PendingDiagonalRowSource,
                null,
                Ext.PendingDiagonalRowSecondTarget,
                Ext.PendingDiagonalRowSecondSource,
                null,
                Packed.PendingDiagonalRowDirection,
                Packed.PendingDiagonalRowSecondDirection,
                Packed.PendingDiagonalRowSlot,
                Packed.PendingDiagonalRowSecondSlot);
        }

        // A program without frame waits writes the scroll at the start of the vertical blank, whatever the copies cost.
        // From the entry's read of LY to the last tilemap write the commit lies in one bank: its bound counts its
        // instructions, and a bank continuation among them would take the copies past the vertical blank (#1823).
        builder.InOneBank("the packed camera's commit in the vertical blank", () =>
        {
            EmitEnterCommitVBlank(bands is null ? PackedDiagonalCommitTCycleBound(PublishesCameraScroll) : BandCommitTCycleBound(Streaming, bands));
            if (!setup.WaitsForFrames)
            {
                EmitShowCameraInVBlank();
            }

            // The row went on the stack last.
            if (CommitsRows)
            {
                EmitCopyPreparedPackedEdge(GameBoyPackedCameraRuntime.Row);
            }

            if (HasBands)
            {
                builder.Call(WriteBandCellsLabel);
            }
            else
            {
                EmitCopyPreparedPackedEdge(GameBoyPackedCameraRuntime.Column);
            }
        });
        builder.Emit(0xC9); // RET
    }

    // Without bands a program whose camera queues no row commits none, at the cost of looking (#1714).
    private bool CommitsRows => !HasBands || Streaming.StreamsRows;

    // Everything the commit of an axis's waiting edge does but its copy, before the vertical blank: the edge's slot
    // validates and is released, the edge leaves its queue, and the registers of its copy go on the stack
    // (EmitLoadEdgeCopy, EmitCopyPreparedPackedEdge): HL its first tilemap cell, DE its payload, B its tiles and, for a
    // row, C the tiles after the tilemap row wraps. Without an edge to copy, it pushes a B of 0, and the commit still takes the vertical
    // blank and publishes the frame there. The slot is released before its copy: nothing runs between them that could
    // write it.
    private void EmitPreparePackedPendingEdge(
        byte axis,
        ushort kindAddress,
        ushort countAddress,
        ushort targetAddress,
        ushort sourceAddress,
        ushort? sourceHighAddress,
        ushort secondTargetAddress,
        ushort secondSourceAddress,
        ushort? secondSourceHighAddress,
        ushort directionAddress,
        ushort secondDirectionAddress,
        ushort slotAddress,
        ushort secondSlotAddress)
    {
        var validateSlot0 = builder.CreateLabel("packed_camera_commit_validate_slot_0");
        var validateSlot1 = builder.CreateLabel("packed_camera_commit_validate_slot_1");
        var commit = builder.CreateLabel("packed_camera_commit_edge");
        var noEdge = builder.CreateLabel("packed_camera_commit_no_edge");
        var single = builder.CreateLabel("packed_camera_commit_single");
        var done = builder.CreateLabel("packed_camera_commit_done");

        builder.LoadA(kindAddress);
        builder.CompareImmediate(PendingStreamNone);
        builder.JumpAbsolute(0xCA, noEdge);
        builder.LoadA(slotAddress);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, validateSlot0);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, validateSlot1);
        builder.JumpAbsolute(noEdge);

        builder.Label(validateSlot0);
        EmitValidatePackedSlot(
            Packed.Slot0,
            setup.PackedEdgeSlotStarts[0],
            axis,
            targetAddress,
            sourceAddress,
            sourceHighAddress,
            directionAddress,
            commit,
            noEdge);

        builder.Label(validateSlot1);
        EmitValidatePackedSlot(
            Packed.Slot1,
            setup.PackedEdgeSlotStarts[1],
            axis,
            targetAddress,
            sourceAddress,
            sourceHighAddress,
            directionAddress,
            commit,
            noEdge);

        builder.Label(commit);
        var lists = HasBands && axis == GameBoyPackedCameraRuntime.Column;
        if (lists)
        {
            EmitListSceneCells();
        }
        else
        {
            EmitLoadEdgeCopy(
                axis,
                Packed.CommitTarget,
                Packed.CommitTargetStart,
                Packed.PayloadRemaining);
            EmitPushPackedEdgeCopy();
        }

        if (axis == GameBoyPackedCameraRuntime.Column)
        {
            EmitCollectibleEdgeFree(
                Packed.CommitWorldEdgeLow,
                Packed.CommitWorldEdgeHigh);
        }
        else
        {
            EmitCollectibleRowFree(Packed.CommitWorldEdgeLow);
        }

        builder.LoadA(countAddress);
        builder.CompareImmediate(PendingStreamDouble);
        builder.JumpAbsolute(0xC2, single);
        EmitCopyByte(secondTargetAddress, targetAddress);
        EmitCopyByte(secondSourceAddress, sourceAddress);
        if (sourceHighAddress is { } firstHigh && secondSourceHighAddress is { } secondHigh)
        {
            EmitCopyByte(secondHigh, firstHigh);
        }

        EmitCopyByte(secondDirectionAddress, directionAddress);
        EmitCopyByte(secondSlotAddress, slotAddress);
        builder.LoadAImmediate(PendingStreamSingle);
        builder.StoreA(countAddress);
        builder.JumpAbsolute(done);

        builder.Label(single);
        builder.LoadAImmediate(PendingStreamNone);
        builder.StoreA(kindAddress);
        builder.StoreA(countAddress);
        builder.JumpAbsolute(done);

        builder.Label(noEdge);
        if (!lists)
        {
            builder.Emit(0x06, 0x00); // LD B,0: nothing to copy
            EmitPushPackedEdgeCopy();
        }

        builder.Label(done);
    }

    private void EmitPushPackedEdgeCopy()
    {
        builder.Emit(0xE5); // PUSH HL
        builder.Emit(0xD5); // PUSH DE
        builder.Emit(0xC5); // PUSH BC
    }

    private void EmitValidatePackedSlot(
        ushort metadata,
        ushort payloadStart,
        byte expectedAxis,
        ushort targetAddress,
        ushort sourceAddress,
        ushort? sourceHighAddress,
        ushort directionAddress,
        string valid,
        string invalid)
    {
        var slotMap = GameBoyPackedCameraRuntime.SlotMap;
        EmitCompareAddressToImmediate(metadata + slotMap.OffsetOf(PackedCameraSlotField.State), GameBoyPackedCameraRuntime.Resident, invalid);
        foreach (var field in slotMap.ValidatedFields)
        {
            var address = metadata + slotMap.OffsetOf(field);
            switch (field)
            {
                case PackedCameraSlotField.Axis:
                    EmitCompareAddressToImmediate(address, expectedAxis, invalid);
                    break;
                case PackedCameraSlotField.Direction:
                    EmitCompareAddresses(address, directionAddress, invalid);
                    break;
                case PackedCameraSlotField.WorldEdgeLow:
                    EmitCompareAddresses(address, sourceAddress, invalid);
                    break;
                case PackedCameraSlotField.WorldEdgeHigh when sourceHighAddress is { } high:
                    EmitCompareAddresses(address, high, invalid);
                    break;
                case PackedCameraSlotField.WorldEdgeHigh:
                    EmitCompareAddressToImmediate(address, 0, invalid);
                    break;
                case PackedCameraSlotField.Target:
                    EmitCompareAddresses(address, targetAddress, invalid);
                    break;
                default:
                    throw new InternalCompilerError($"Game Boy packed-camera commit has no live value for slot field {field}.");
            }
        }

        builder.LoadAImmediate(GameBoyPackedCameraRuntime.Released);
        builder.StoreA(checked((ushort)(metadata + slotMap.OffsetOf(PackedCameraSlotField.State))));
        builder.LoadDe(payloadStart);
        foreach (var field in GameBoyPackedCameraRuntime.CommitReadBackFields)
        {
            EmitCopyByte(checked((ushort)(metadata + slotMap.OffsetOf(field))), GameBoyPackedCameraRuntime.StagingAddress(Packed, field));
        }

        builder.LoadAImmediate(expectedAxis);
        builder.StoreA(Packed.CommitAxis);
        builder.JumpAbsolute(valid);
    }

    // The registers of a staged edge's copy but DE, its payload, from the bytes that hold its slot's fields: the
    // tilemap column or row it goes to, its first place along it and its length. A column: HL its top cell and B its
    // tiles. A row: HL its first cell, B the tiles up to tilemap column 31 and C the rest, which wrap to the row's
    // start: the row wraps at most once, so each run copies as a straight block.
    private void EmitLoadEdgeCopy(byte axis, ushort target, ushort targetStart, ushort length)
    {
        if (axis == GameBoyPackedCameraRuntime.Column)
        {
            builder.LoadA(target);
            builder.LoadCFromA();
            EmitBackgroundTileAddressToHl(targetStart);
            builder.LoadA(length);
            builder.LoadBFromA();
            return;
        }

        var runsReady = builder.CreateLabel("camera_row_runs_ready");
        builder.LoadA(targetStart);
        builder.LoadCFromA();
        EmitBackgroundTileAddressToHl(target);
        builder.LoadAImmediate(32);
        builder.Emit(0x91); // SUB C
        builder.LoadBFromA();
        builder.LoadA(length);
        builder.Emit(0xB8); // CP B
        builder.JumpRelative(0x30, runsReady); // JR NC
        builder.LoadBFromA();
        builder.Label(runsReady);
        builder.Emit(0x90); // SUB B
        builder.LoadCFromA();
    }

    // Inside the vertical blank: the copy an edge's preparation left on the stack, none when its B is 0.
    private void EmitCopyPreparedPackedEdge(byte axis)
    {
        var done = builder.CreateLabel("packed_camera_commit_copy_done");
        builder.Emit(0xC1); // POP BC
        builder.Emit(0xD1); // POP DE
        builder.Emit(0xE1); // POP HL
        builder.Emit(0x78); // LD A,B
        builder.Emit(0xB7); // OR A
        builder.JumpAbsolute(0xCA, done); // JP Z,done
        EmitEdgeCopyLoop(axis, done);
        builder.Label(done);
    }

    // Inside the vertical blank, with the registers EmitLoadEdgeCopy leaves, DE the staged tiles and B not 0: the
    // tiles go to the tilemap, a column down its rows, round the tilemap's last, and a row in its two runs, the second
    // only when C is not 0, else it jumps to `done`.
    private void EmitEdgeCopyLoop(byte axis, string done)
    {
        if (axis == GameBoyPackedCameraRuntime.Column)
        {
            var loop = builder.CreateLabel("camera_commit_copy_loop");
            var noCarry = builder.CreateLabel("camera_column_target_no_carry");
            var noWrap = builder.CreateLabel("camera_column_target_no_wrap");
            builder.Label(loop);
            builder.Emit(0x1A); // LD A,(DE)
            builder.StoreHlA();
            builder.Emit(0x13); // INC DE
            builder.LoadAFromL();
            builder.AddAImmediate(32);
            builder.LoadLFromA();
            builder.JumpRelative(0x30, noCarry); // JR NC
            builder.Emit(0x24); // INC H
            builder.LoadAFromH();
            builder.CompareImmediate(0x9C);
            builder.JumpRelative(0x20, noWrap); // JR NZ
            builder.LoadHImmediate(0x98);
            builder.Label(noWrap);
            builder.Label(noCarry);
            builder.Emit(0x05); // DEC B
            builder.JumpRelative(0x20, loop); // JR NZ
            return;
        }

        var noBorrow = builder.CreateLabel("camera_row_start_no_borrow");
        builder.CopyBBytesFromDeToHl();
        builder.LoadAFromC();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, done); // JR Z,done
        builder.LoadBFromA();
        // HL is one tilemap row past the run's start: back to it.
        builder.LoadAFromL();
        builder.SubtractAImmediate(32);
        builder.LoadLFromA();
        builder.JumpRelative(0x30, noBorrow); // JR NC
        builder.Emit(0x25); // DEC H
        builder.Label(noBorrow);
        builder.CopyBBytesFromDeToHl();
    }

    private void EmitCompareAddressToImmediate(int address, byte expected, string mismatch)
    {
        builder.LoadA(checked((ushort)address));
        builder.CompareImmediate(expected);
        builder.JumpAbsolute(0xC2, mismatch);
    }

    private void EmitCompareAddresses(int left, ushort right, string mismatch)
    {
        builder.LoadA(right);
        builder.LoadBFromA();
        builder.LoadA(checked((ushort)left));
        builder.CompareB();
        builder.JumpAbsolute(0xC2, mismatch);
    }

    private void EmitCopyWord(ushort sourceLow, ushort sourceHigh, ushort targetLow, ushort targetHigh)
    {
        EmitCopyByte(sourceLow, targetLow);
        EmitCopyByte(sourceHigh, targetHigh);
    }

    // The packed commit's entry into the vertical blank, admitted only while the work after it, bounded at
    // workTCycleBound up to its last tilemap write, still ends inside it (#1512). In a program that waits for frames
    // the commit takes a frame wait's vertical blank, so it makes the frame wait's publication there.
    private void EmitEnterCommitVBlank(int workTCycleBound) =>
        hardware.EmitEnterVBlank(
            PackedCommitLatestStartLine(workTCycleBound),
            setup.HoldsDisplay,
            setup.WaitsForFrames ? EmitFrameWaitPublication : null);
}
