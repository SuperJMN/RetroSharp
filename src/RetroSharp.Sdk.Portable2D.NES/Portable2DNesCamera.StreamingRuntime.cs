namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DNesCamera
{
    // A raw camera's column for the next vertical blank's stream.
    private void EmitQueuePendingCameraColumn()
    {
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.StoreAAbsolute(CameraRam.PendingColumnTarget);
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.StoreAAbsolute(CameraRam.PendingColumnSource);
        if (KeepsColumnWord())
        {
            builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
            builder.StoreAAbsolute(CameraRam.PendingColumnSourceHigh);
        }
        builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
        builder.OrImmediate(PendingCameraStreamColumn);
        builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
        EmitCollectibleEdgeList();
        EmitForgetColumnPrints(() => builder.LoadAAbsolute(CameraRam.PendingColumnTarget));
    }

    // Leaves carry clear when Camera.SourceColumn is a world column the nametable ring holds. The
    // committed-window subroutines are emitted with the column request, which keeps the window.
    private void EmitCallPackedColumnCommitted()
    {
        packedColumnRequestSubroutineReferenced = true;
        builder.CallSubroutine(PackedColumnCommittedSubroutineLabel);
    }

    private void RegisterPackedColumnRuntime(NesCameraConfig config, SourceSpan at)
    {
        // A streamed column is prepared whole, reading the pack through an R6 bank: mapper 0 has none, so the
        // selector moves the program to MMC3.
        if (!setup.IsPackedWorldPlaced)
        {
            throw setup.Mapper0BankedStreamingFailure(
                "NES packed camera that streams columns reads its WorldPack through an MMC3 R6 bank; mapper 0 has none.");
        }

        RequireSupportedFourScreenPackedCamera(config, at);
        var wrappedAttributes = SplitsWrappedAttributes
            ? new NesPackedWrappedAttributes(Repetition() == NesRepetitionMode.ActiveEntry, WrapsAtActiveWorldWidth ? null : config.MapWidth)
            : null;
        ConfigurePackedColumnBand(
            config,
            PackedBlankColumns(config),
            tracksWindowColumn: RingColumnDiffersFromTileColumn,
            wrappedAttributes: wrappedAttributes);
    }

    private void RequireSupportedFourScreenPackedCamera(NesCameraConfig config, SourceSpan at)
    {
        // The runtime is registered only for a camera that streams columns, so one over a world the ring holds whole
        // never comes here; a band is never taller than the world's buffer, so only a world that streams rows is refused.
        if (!Streaming.StreamsColumns || config.UsesStaticColumnBand)
        {
            return;
        }

        throw Diagnostics.Error(
            at,
            DiagnosticCodes.TargetConstructUnsupported,
            $"NES camera over a {config.MapWidth}x{config.MapHeight}-tile scene is not supported: it is a packed camera on four-screen nametables that " +
            $"moves horizontally over a scene of {config.MapHeight} rows, more than the {NesCameraConfig.FourScreenRows} the nametables hold. " +
            "Such a camera shows tiles and palettes of other world positions. " +
            $"Keep the scene at most {NesCameraConfig.FourScreenRows} rows tall, split it into several scenes or levels, or never move the camera horizontally.");
    }

    private void EmitPackedColumnRequestSubroutine()
    {
        var config = ConfiguredCamera();
        var pendingExists = builder.CreateLabel("nes_packed_column_pending_exists");
        var canRequest = builder.CreateLabel("nes_packed_column_can_request");
        var done = builder.CreateLabel("nes_packed_column_request_done");

        builder.Label(PackedColumnRequestSubroutineLabel);
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.BranchRelative(0xF0, canRequest);

        builder.Label(pendingExists);
        builder.LoadAAbsolute(
            checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.DirectionOffset)));
        builder.CompareAbsolute(Packed.CommitDirection);
        builder.BranchRelative(0xD0, canRequest);
        builder.LoadAImmediate(NesPackedCameraRuntime.NoSlot);
        builder.Return();

        builder.Label(canRequest);
        builder.LoadAImmediate(NesPackedCameraRuntime.Column);
        builder.StoreAAbsolute(Packed.CommitAxis);
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.WorldPackReleaseReversedEdgeLabel);
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
        if (KeepsColumnWord(config))
        {
            builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.StoreAAbsolute(Packed.CommitTarget);
        // The static band holds the world's rows from its first, so the column starts there (#1615); where the
        // nametables put it is fixed while emitting.
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Packed.CommitTargetStart);
        builder.StoreAAbsolute(Packed.CommitOrthogonalLow);
        builder.StoreAAbsolute(Packed.CommitOrthogonalHigh);
        builder.LoadAImmediate(config.ColumnPayloadLength);
        builder.StoreAAbsolute(Packed.CommitPayloadLength);
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xD0, done);
        // The previous pending column is about to be overwritten: count it if it was committed.
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
        EmitStorePackedPendingColumn();
        // The prepared column's collected and changed cells, which the frame boundary writes into it (#1504).
        EmitCollectibleEdgeList();
        EmitForgetColumnPrints(() => builder.LoadAAbsolute(Packed.CommitTarget));
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Label(done);
        builder.Return();

        EmitPackedColumnWindowSubroutines(config);
    }

    // The low byte of the pending column as the committed window counts it: linear (unwrapped) column space when a
    // scene may repeat horizontally (#4035), else the world edge's own low byte.
    internal ushort PendingWindowColumn => checked((ushort)(Packed.PendingColumn
        + (RingColumnDiffersFromTileColumn ? NesPackedCameraRuntime.WindowColumnOffset : NesPackedCameraRuntime.WorldEdgeLowOffset)));

    // The committed window is a run of world columns, kept as the low byte of its first column
    // and its width. A commit can only follow the camera, which walks a pixel at a time and
    // requests columns at most a screen away from it, so the window never strays far enough
    // from the column a crossing asks about for the low byte to name another column.
    //
    // The window is folded on the main thread, from the last pending column descriptor once
    // the NMI has committed it (its pending bit is clear), so the NMI pays nothing for it.
    // Folding the same committed descriptor again leaves the window unchanged; a pending
    // column a reversal replaces before its commit is never folded.
    //
    // A commit writes the whole attribute byte of its column's 4-column block, and the ring
    // block it lands in also holds the world block 64 columns away (ADR 0015). Growing the
    // window by a column therefore drops that whole world block from the far end, so the
    // window never lists a column whose palette another block's commit repainted: once full it
    // spans 61 to 64 columns.
    //
    // The lead commits only world columns, at most its 16 columns past the screen or before the
    // camera, and the window spans at most 64 columns, so the low byte of a committed column tells
    // where it lies against the window, in a world wider than 256 columns too.
    private void EmitPackedColumnWindowSubroutines(NesCameraConfig config)
    {
        var foldDone = builder.CreateLabel("nes_packed_column_window_fold_done");
        var foldPopDone = builder.CreateLabel("nes_packed_column_window_fold_pop_done");
        var extendHigh = builder.CreateLabel("nes_packed_column_window_extend_high");
        var reset = builder.CreateLabel("nes_packed_column_window_reset");
        var pendingEdge = PendingWindowColumn;
        var windowLow = Packed.ColumnWindowLow;
        var windowWidth = Packed.ColumnWindowWidth;

        // Carry clear when Camera.SourceColumn lies in the window.
        builder.Label(PackedColumnCommittedSubroutineLabel);
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
        EmitLoadNegatedWindowLow(windowLow);
        builder.AddZeroPage(CameraRam.SourceColumn);
        builder.CompareAbsolute(windowWidth);
        builder.Return();

        builder.Label(PackedColumnWindowFoldSubroutineLabel);
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xD0, foldDone); // still pending: not in the nametable yet
        if (KeepsColumnLead(config))
        {
            // A trim of the lead folded the descriptor and then took columns away (ADR 0015, migration step 6).
            builder.LoadAAbsolute(checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.AxisOffset)));
            builder.CompareImmediate(NesPackedCameraRuntime.Column);
            builder.JumpIf(0xD0, foldDone);
        }

        // The committed column c, kept on the stack for the branches below.
        builder.LoadAAbsolute(pendingEdge);
        builder.PushA();
        builder.SetCarry();
        builder.SubtractAbsolute(windowLow);
        builder.CompareAbsolute(windowWidth);
        builder.JumpIf(0x90, foldPopDone); // already inside the window
        builder.JumpIf(0xF0, extendHigh); // the column after the window
        builder.CompareImmediate(0xFF);
        builder.JumpIf(0xD0, reset); // not the column before the window either
        // The column c before the window: the window ends before the world block 64 columns to
        // the right of c's, so it keeps at most 64 - (c & 3) columns.
        builder.DecrementAbsolute(windowLow);
        builder.IncrementAbsolute(windowWidth);
        builder.PullA();
        builder.AndImmediate(NesPackedCameraRuntime.AttributeBlockColumns - 1);
        builder.XorImmediate(0xFF);
        builder.ClearCarry();
        builder.AddImmediate(NesPackedCameraRuntime.RingColumns + 1);
        builder.CompareAbsolute(windowWidth);
        builder.JumpIf(0xB0, foldDone); // the window already fits
        builder.StoreAAbsolute(windowWidth);
        builder.Return();
        // The column c after the window: the window starts after the world block 64 columns to
        // the left of c's, at (c & ~3) - 60, so it keeps at most 61 + (c & 3) columns.
        builder.Label(extendHigh);
        builder.IncrementAbsolute(windowWidth);
        builder.PullA();
        builder.PushA();
        builder.AndImmediate(NesPackedCameraRuntime.AttributeBlockColumns - 1);
        builder.ClearCarry();
        builder.AddImmediate(NesPackedCameraRuntime.RingColumns - NesPackedCameraRuntime.AttributeBlockColumns + 1);
        builder.CompareAbsolute(windowWidth);
        builder.JumpIf(0xB0, foldPopDone); // the window already fits
        builder.StoreAAbsolute(windowWidth);
        builder.PullA();
        builder.AndImmediate(0xFF ^ (NesPackedCameraRuntime.AttributeBlockColumns - 1));
        builder.SetCarry();
        builder.SubtractImmediate(NesPackedCameraRuntime.RingColumns - NesPackedCameraRuntime.AttributeBlockColumns);
        builder.StoreAAbsolute(windowLow);
        builder.Return();
        // A column apart from the window: only it is known to be there.
        builder.Label(reset);
        builder.PullA();
        builder.StoreAAbsolute(windowLow);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(windowWidth);
        builder.Return();
        builder.Label(foldPopDone);
        builder.PullA();
        builder.Label(foldDone);
        builder.Return();
    }

    // The one's complement of the window's first column with carry set: adding a column then
    // leaves its offset from the window's start.
    internal void EmitLoadNegatedWindowLow(ushort windowLow)
    {
        builder.LoadAAbsolute(windowLow);
        builder.XorImmediate(0xFF);
        builder.SetCarry();
    }

    private void EmitStorePackedPendingColumn()
    {
        var destination = Packed.PendingColumn;
        var copyTag = builder.CreateLabel("nes_packed_pending_copy_tag");
        NesPackedCameraRuntime.RequireIndexedDescriptorRun(Packed);
        var slotMap = NesPackedCameraRuntime.SlotMap;
        var run = NesPackedCameraRuntime.IndexedDescriptorRun;
        builder.LoadXImmediate(0);
        builder.Label(copyTag);
        builder.LoadAAbsoluteX(Packed.StagingAddress(run[0]));
        builder.StoreAAbsoluteX(checked((ushort)(destination + slotMap.OffsetOf(run[0]))));
        builder.IncrementX();
        builder.CompareXImmediate(run.Count);
        builder.JumpIf(0xD0, copyTag);
        builder.LoadAAbsolute(Packed.StagingAddress(PackedCameraSlotField.TargetStart));
        builder.StoreAAbsolute(checked((ushort)(destination + slotMap.OffsetOf(PackedCameraSlotField.TargetStart))));
        if (RingColumnDiffersFromTileColumn)
        {
            builder.LoadAAbsolute(Packed.CommitWindowColumn);
            builder.StoreAAbsolute(checked((ushort)(destination + NesPackedCameraRuntime.WindowColumnOffset)));
        }

        builder.LoadAZeroPage(CameraRam.X);
        builder.StoreAAbsolute(checked((ushort)(destination + NesPackedCameraRuntime.StateOffset)));
        EmitLoadCameraXHigh();
        builder.StoreAAbsolute(checked((ushort)(destination + NesPackedCameraRuntime.CommitPhaseOffset)));

        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.OrImmediate(NesPackedCameraRuntime.Column);
        builder.StoreAAbsolute(Packed.PendingAxes);
    }

    // Without a label the commit goes through the commit edge, which stages, commits and settles a static band's
    // pending column in one call; with one, a static band's unrolled commit writes the columns the main thread readied.
    private void EmitBeginPackedCameraCommit(string? staticColumnsLabel)
    {
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
        builder.CallSubroutine(staticColumnsLabel ?? NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel);
    }

    private void EmitPendingCameraColumn(NesCameraConfig config)
    {
        EmitLoadPendingCameraColumnToStreamAddresses();
        EmitStreamPendingColumn(config);
        EmitClearPendingCameraColumn();
    }

    private const string CameraStageColumnLabel = "nes_camera_stage_column";

    // Whether the plain camera builds the column it queued in RAM before the vertical blank (#4717): in a program whose
    // tiles change, so the column takes its collected and changed cells there and the vertical blank only copies it. A
    // program that changes no tile has nothing for a column to take, and commits it straight from ROM, as does a camera
    // the program never moves horizontally, which queues no column.
    internal bool StagesPendingColumn => setup.StagesPlainColumns && Reader == NesBackgroundReaderKind.PlainColumns;

    // Where the staged plain column keeps the tile of its row `row`: the slot's bytes are the name tables' rows, as a
    // band's staged column has them (EmitStageSingleColumn).
    private ushort StagedPlainTile(NesCameraConfig config, int row) =>
        checked((ushort)(SingleSceneSlotStart + ((config.StreamY + row) % SceneRingRows)));

    // Before each place that commits the plain camera's pending column, on the main thread: the column is staged again,
    // so its commit copies the cells as they are at that vertical blank.
    internal void EmitStagePendingCameraColumn()
    {
        if (StagesPendingColumn)
        {
            builder.CallSubroutine(CameraStageColumnLabel);
        }
    }

    // nes_camera_stage_column: while a column is pending, its tiles from the scene's rows in ROM into the scene column
    // slot, blank for a column outside a scene shown once; then, over them, the column's collected cells, from its edge
    // list, which goes free there, and its changed cells, from the change list (nes_settile_patch); then its
    // attribute bytes, with the cells' palettes, where the commit writes staged ones (#3996).
    internal void EmitCameraStageColumnRoutine()
    {
        var config = ConfiguredCamera();
        var done = builder.CreateLabel("nes_camera_stage_column_done");
        var outside = RawStreamsPastShownOnceScene(config) ? builder.CreateLabel("nes_camera_stage_column_outside") : null;
        builder.Label(CameraStageColumnLabel);
        builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
        builder.AndImmediate(PendingCameraStreamColumn);
        builder.JumpIf(0xF0, done); // BEQ: no column is pending
        EmitLoadPendingCameraColumnToStreamAddresses();
        if (outside is not null)
        {
            EmitJumpIfRawSourceColumnOutsideScene(config.MapWidth, outside);
        }

        EmitForEachRawTile(config, beforeRead: null, afterRead: row => builder.StoreAAbsolute(StagedPlainTile(config, row)));

        // The column as its edge list names it (EmitCollectEdgeListRoutine).
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.StoreAAbsolute(Col.SourceLow);
        builder.StoreAAbsolute(Col.Column);
        if (config.Plan.WideColumnCursor)
        {
            builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreAAbsolute(Col.SourceHigh);
        builder.StoreAAbsolute(Col.ColumnHigh);
        // The list goes free here: the vertical blank this stage precedes always commits the column (no frame of the
        // raw camera leaves its pending column for a later one; a Tiled animation, whose frames would, takes the
        // packed camera), and a cell collected or changed after it finds no list and takes the queue.
        var listed = builder.CreateLabel("nes_camera_stage_column_listed");
        builder.CallSubroutine(CollectFindListLabel);
        builder.JumpIf(0xB0, listed); // BCS: no list names the column
        if (CollectsTiles)
        {
            builder.StoreXAbsolute(Col.ListOffset);
            EmitPatchEdgeListToSingleSlot();
        }
        else
        {
            builder.LoadAImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
            builder.StoreAAbsoluteX(checked((ushort)(Redraws.EdgeList0 + 3)));
        }

        builder.Label(listed);

        if (SetsTiles)
        {
            EmitPatchSingleSlotChanges();
        }

        if (setup.StagesPlainCellPalettes && setup.ColumnAttributeRowOffsets is { } attributes)
        {
            EmitStageRawColumnAttributeRows(config, attributes.Count);
            EmitStageCellPalettes(CameraRam.SourceColumn, KeepsColumnWord(config) ? CameraRam.SourceColumnHigh : null, zeroPageLow: true);
        }

        builder.Label(done);
        builder.Return();
        if (outside is not null)
        {
            builder.Label(outside);
            EmitClearPlainSlotBand(config);
            builder.Return();
        }
    }

    // Writes the pending column's tiles and attributes. When a raw camera walks past a non-repeating scene, a source
    // column outside [0, MapWidth) writes blank tile 0 runs and skips attribute writes (preserving any odd-width last
    // partial 4-column attribute block, #1563, #3902). A staged column's tiles are the slot's, blank already where the
    // column lies outside the scene.
    private void EmitStreamPendingColumn(NesCameraConfig config)
    {
        if (StagesPendingColumn)
        {
            EmitStreamPendingColumnTiles(config, outsideBlankLabel: null);
            if (setup.ColumnAttributeRowOffsets is null)
            {
                return;
            }

            var staged = builder.CreateLabel("nes_stream_column_staged_done");
            if (RawStreamsPastShownOnceScene(config))
            {
                EmitJumpIfRawSourceColumnOutsideScene(config.MapWidth, staged);
            }

            EmitStreamColumnAttributes(config);
            builder.Label(staged);
            return;
        }

        if (!RawStreamsPastShownOnceScene(config))
        {
            EmitStreamPendingColumnTiles(config, outsideBlankLabel: null);
            EmitStreamColumnAttributes(config);
            return;
        }

        var blankLabel = builder.CreateLabel("nes_stream_column_blank");
        var doneLabel = builder.CreateLabel("nes_stream_column_done");
        EmitStreamPendingColumnTiles(config, blankLabel);
        EmitStreamColumnAttributes(config);
        builder.JumpAbsolute(doneLabel);
        builder.Label(blankLabel);
        var runs = NesRawColumnCommit.NameTableRuns(config).ToArray();
        foreach (var run in runs)
        {
            EmitStartColumnTileRun(runs, run.PayloadIndex);
            var blankLoop = builder.CreateLabel("nes_stream_column_blank_loop");
            builder.LoadXImmediate(run.Rows);
            builder.LoadAImmediate(0);
            builder.Label(blankLoop);
            builder.StoreAAbsolute(0x2007);
            builder.DecrementX();
            builder.BranchRelative(0xD0, blankLoop); // BNE
        }

        builder.Label(doneLabel);
    }

    // The camera's pending column, read from the world map kept whole in ROM: one PPUADDR pair at the band's top
    // row, then PPUDATA steps 32 bytes down the nametable column, so each row costs only its read and store, a
    // word cursor's included (#1579). It writes every world row the nametables hold from the band's top (#1800), so
    // no row the screen shows keeps another column's tiles. A band that goes past a nametable's 30 rows, which only
    // four-screen nametables hold, takes a second PPUADDR pair at row 30 of the nametable below (#1585): stepping on
    // would write its rows into the attribute table. A staged column (StagesPendingColumn) is copied from the slot the
    // main thread built it in, with the same addresses and runs.
    // NesRawColumnCommit prices what this emits.
    private void EmitStreamPendingColumnTiles(NesCameraConfig config, string? outsideBlankLabel)
    {
        // The column is the camera's own commit, not a streamed map column, so the target's per-column tile
        // budget does not bound it (NesTarget.Capabilities): RawColumnRows keeps it inside the nametables, and
        // NesRawColumnCommit prices its VBlank cost against the frame's budget, which the build checks.
        var leftNameTable = builder.CreateLabel("nes_stream_column_left_nt");
        var address = builder.CreateLabel("nes_stream_column_address");
        var runs = NesRawColumnCommit.NameTableRuns(config).ToArray();
        var top = NameTableRowAddress(runs[0].Row);

        builder.LoadAAbsolute(0x2002);              // reset PPU address latch
        builder.LoadAImmediate(PpuControlBase | 0x04);
        builder.StoreAAbsolute(0x2000);             // PPUDATA increments by 32
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.CompareImmediate(32);
        builder.BranchRelative(0x90, leftNameTable); // BCC: the left nametable
        builder.SubtractImmediate(32);              // carry is set
        builder.LoadXImmediate((top >> 8) + 4);
        builder.JumpAbsolute(address);
        builder.Label(leftNameTable);
        builder.LoadXImmediate(top >> 8);
        builder.Label(address);
        builder.StoreXAbsolute(0x2006);
        builder.ClearCarry();
        builder.AddImmediate(top & 0xFF);           // the band's top row and the column within it never carry
        builder.StoreAAbsolute(0x2006);

        if (outsideBlankLabel is not null)
        {
            EmitJumpIfRawSourceColumnOutsideScene(config.MapWidth, outsideBlankLabel);
        }

        if (StagesPendingColumn)
        {
            for (var row = 0; row < config.RawColumnRows; row++)
            {
                EmitStartColumnTileRun(runs, row);
                builder.LoadAAbsolute(StagedPlainTile(config, row));
                builder.StoreAAbsolute(0x2007);
            }
        }
        else
        {
            EmitForEachRawTile(
                config,
                beforeRead: row => EmitStartColumnTileRun(runs, row),
                afterRead: _ => builder.StoreAAbsolute(0x2007));
        }

        // PPUDATA keeps stepping by 32: the attribute bytes after the column set their own address for each byte,
        // and the camera's scroll restore, which follows the commit, writes PPUCTRL.
    }

    // Walks RawColumnRows of Camera.SourceColumn in ROM, leaving each tile in A for `afterRead`.
    private void EmitForEachRawTile(NesCameraConfig config, Action<int>? beforeRead, Action<int> afterRead)
    {
        if (config.Plan.WideColumnCursor)
        {
            // Y = the source column's low byte; each row's pointer is its row label with the high byte added.
            builder.LoadYZeroPage(CameraRam.SourceColumn);
            builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
            builder.ClearCarry(); // no row's high byte carries, so it stays clear
            for (var row = 0; row < config.RawColumnRows; row++)
            {
                beforeRead?.Invoke(row);
                var label = NesWorldMapDataEmitter.WorldMapRowLabel(row);
                builder.LoadAImmediateLabelLowByte(label);
                builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
                builder.LoadAImmediateLabelHighByte(label);
                builder.AddZeroPage(NesLoweringMemory.Runtime.ByteScratch);
                builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
                builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
                afterRead(row);
            }
        }
        else
        {
            builder.LoadXZeroPage(CameraRam.SourceColumn);
            for (var row = 0; row < config.RawColumnRows; row++)
            {
                beforeRead?.Invoke(row);
                if (!WorldActivation.TryEmitReadActiveSceneTileRow(row, Context))
                {
                    builder.LdaAbsoluteX(NesWorldMapDataEmitter.WorldMapRowLabel(row));
                }

                afterRead(row);
            }
        }
    }

    private void EmitSetupRawAttributeBlock(NesCameraConfig config)
    {
        if (config.Plan.WideColumnCursor) { EmitLoadWideColumnAttributeBlock(); return; }
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.TransferAToX();
    }

    private void EmitLoadRawAttributeRowToA(NesCameraConfig config, int row)
    {
        if (config.Plan.WideColumnCursor) EmitLoadWideColumnAttributeToA(row);
        else if (!WorldActivation.TryEmitReadActiveSceneColumnAttributeRow(row, Context))
            builder.LdaAbsoluteX(NesWorldMapDataEmitter.WorldMapColumnAttributeRowLabel(row));
    }

    // Before the band's row `row`: when a run after the first starts there, its PPUADDR pair, the run's nametable
    // row in the target column's nametable. Keeps X, Y and carry: the shifts move out only zero bits.
    private void EmitStartColumnTileRun(IReadOnlyList<NesPackedColumnRun> runs, int row)
    {
        if (row == 0 || runs.FirstOrDefault(run => run.PayloadIndex == row) is not { Rows: > 0 } run)
        {
            return;
        }

        // A run after the first starts at a nametable's row 0 (row 30, or row 0 after a wrap), so the low byte is
        // the column alone.
        var start = NameTableRowAddress(run.Row);
        if ((start & 0xFF) != 0)
        {
            throw new InternalCompilerError($"A further column tile run starts at nametable row {run.Row}, not at a nametable's first row.");
        }

        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.AndImmediate(0x20);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();                      // 4 for the right nametable
        builder.OrImmediate(start >> 8);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.AndImmediate(0x1F);
        builder.StoreAAbsolute(0x2006);
    }

    // The address of a nametable row's first cell in the left nametables: rows 30 to 59 lie in the one below.
    private static int NameTableRowAddress(int nameTableRow) =>
        0x2000
        + (nameTableRow / NesPackedCameraRuntime.NameTableRows * 0x800)
        + (nameTableRow % NesPackedCameraRuntime.NameTableRows * 32);

    // Refreshes the NES attribute table for the column that was just streamed. Column tile streaming only
    // rewrites nametable tiles; without this the streamed tiles would inherit the palette slot the
    // initial upload left in that buffer position, corrupting background colors as the camera scrolls.
    private void EmitStreamColumnAttributes(NesCameraConfig config)
    {
        var attributes = setup.ColumnAttributeRowOffsets;
        if (attributes is null)
        {
            return;
        }

        var highRightLabel = builder.CreateLabel("nes_col_attr_high_right");
        var highStoreLabel = builder.CreateLabel("nes_col_attr_high_store");

        builder.LoadAAbsolute(0x2002);                          // reset the PPU address latch (w = 0)

        // A column past the world's right end wraps to its first columns, but its ring column follows
        // the last column's, so in a world whose width is not a multiple of 4 it shares the ring block of
        // the last columns, on screen at the right end, and block 0's bytes would repaint them (#1563).
        // Such a column, whose ring column is not its source's, writes no attribute bytes: the block
        // keeps those the last columns wrote. This camera never streams the column before the left end.
        var wrappedColumn = ChecksWrappedColumnAttributes(config)
            ? builder.CreateLabel("nes_col_attr_wrapped_column")
            : null;
        if (wrappedColumn is not null)
        {
            builder.LoadAZeroPage(CameraRam.TargetColumn);
            builder.XorZeroPage(CameraRam.SourceColumn);
            builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
            builder.JumpIf(0xD0, wrappedColumn);
        }

        var stagedAttributes = setup.StagesPlainCellPalettes;
        if (!stagedAttributes)
        {
            EmitSetupRawAttributeBlock(config);
        }

        // Base attribute address high byte: $23 for the left nametable, $27 for the right one.
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.CompareImmediate(32);
        builder.BranchRelative(0xB0, highRightLabel); // BCS highRightLabel
        builder.LoadAImmediate(0x23);
        builder.JumpAbsolute(highStoreLabel);
        builder.Label(highRightLabel);
        builder.LoadAImmediate(0x27);
        builder.Label(highStoreLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ByteScratch);

        // Base attribute address low byte: $C0 + (targetColumn % 32) / 4.
        builder.LoadAZeroPage(CameraRam.TargetColumn);
        builder.AndImmediate(0x1F);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.OrImmediate(0xC0);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);

        for (var row = 0; row < attributes.Count; row++)
        {
            var descriptor = attributes[row];

            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ByteScratch);
            if (descriptor.HighOffset != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(descriptor.HighOffset);
            }

            builder.StoreAAbsolute(0x2006);

            builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            if (descriptor.LowOffset != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(descriptor.LowOffset);
            }

            builder.StoreAAbsolute(0x2006);

            if (stagedAttributes)
            {
                builder.LoadAAbsolute(checked((ushort)(SingleSceneSlotStart + NesPackedCameraRuntime.AttributeStagingOffset + row)));
            }
            else
            {
                EmitLoadRawAttributeRowToA(config, row);
            }

            builder.StoreAAbsolute(0x2007);
        }

        if (wrappedColumn is not null)
        {
            builder.Label(wrappedColumn);
        }
    }

    // Jumps to outsideLabel when the signed 16-bit SourceColumn lies outside [0, mapWidth) (unsigned >= mapWidth).
    private void EmitJumpIfRawSourceColumnOutsideScene(int mapWidth, string outsideLabel)
    {
        var insideLabel = builder.CreateLabel("nes_raw_source_inside");
        builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
        builder.CompareImmediate((mapWidth >> 8) & 0xFF);
        builder.BranchRelative(0x90, insideLabel); // BCC: high < width high
        builder.JumpIf(0xD0, outsideLabel);        // BNE: high > width high (includes negative $FF)
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.CompareImmediate(mapWidth & 0xFF);
        builder.JumpIf(0xB0, outsideLabel);        // BCS: low >= width low
        builder.Label(insideLabel);
    }

    // The 16-bit attribute block index, source column / 4, once a column (#1579): its low byte in Y, preserved
    // across the row loop, and its high byte in TransferHigh.
    private void EmitLoadWideColumnAttributeBlock()
    {
        builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
        builder.ShiftRightA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferHigh);
        builder.LoadAZeroPage(CameraRam.SourceColumn);
        builder.RotateRightA();
        builder.ShiftRightZeroPage(NesLoweringMemory.Runtime.TransferHigh);
        builder.RotateRightA();
        builder.TransferAToY();
    }

    // A row's attribute byte of the block EmitLoadWideColumnAttributeBlock indexed: the row's label plus the
    // index's high byte, read at Y.
    private void EmitLoadWideColumnAttributeToA(int row)
    {
        var label = NesWorldMapDataEmitter.WorldMapColumnAttributeRowLabel(row);
        builder.LoadAImmediateLabelLowByte(label);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediateLabelHighByte(label);
        builder.ClearCarry();
        builder.AddZeroPage(NesLoweringMemory.Runtime.TransferHigh);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
    }

    private void EmitLoadPendingCameraColumnToStreamAddresses()
    {
        builder.LoadAAbsolute(CameraRam.PendingColumnTarget);
        builder.StoreAZeroPage(CameraRam.TargetColumn);
        builder.LoadAAbsolute(CameraRam.PendingColumnSource);
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        if (KeepsColumnWord())
        {
            builder.LoadAAbsolute(CameraRam.PendingColumnSourceHigh);
            builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
        }
    }

    private void EmitClearPendingCameraColumn()
    {
        builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
        builder.AndImmediate(0xFF ^ PendingCameraStreamColumn);
        builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
    }
}
