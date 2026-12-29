namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DGameBoyCamera
{
    private const string BankedMapRowCopyLabel = "banked_map_row_copy";

    private void EmitBankedMapRowCopyHelper()
    {
        if (setup.MapDataPlacement is not { } placement || !Streaming.StreamsRows)
        {
            return;
        }

        var noSourceWrapLabel = builder.CreateLabel("banked_map_row_no_source_wrap");
        var noSourceWrapLoopLabel = builder.CreateLabel("banked_map_row_no_source_wrap_loop");
        var noSourceWrapRemainingLabel = builder.CreateLabel("banked_map_row_no_source_wrap_remaining");
        var wrappedFirstLoopLabel = builder.CreateLabel("banked_map_row_wrapped_first_loop");
        var wrappedSecondLoopLabel = builder.CreateLabel("banked_map_row_wrapped_second_loop");
        var restoreLabel = builder.CreateLabel("banked_map_row_restore");

        // Private ABI: A=logical source wrap span capped to 255,
        // DE=first source tile, HL=first VRAM tile, B=source tiles before row
        // wrap capped to 255, C=tile count. The helper runs in bank 0
        // so the switchable window may expose data. The caller splits target wrap.
        builder.Label(BankedMapRowCopyLabel);
        builder.StoreA(Ext.StreamLogicalSourceColumnLow);
        builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
        builder.PushAf();
        builder.LoadAImmediate(placement.Bank);
        hardware.EmitSelectRomBankFromA();

        builder.LoadAFromC();
        builder.CompareB();
        builder.JumpAbsolute(0xDA, noSourceWrapLabel); // JP C,noSourceWrapLabel
        builder.JumpAbsolute(0xCA, noSourceWrapLabel); // JP Z,noSourceWrapLabel

        builder.SubtractB();
        builder.StoreA(Stream.StreamColumnsRemaining);
        builder.LoadAFromB();
        builder.LoadCFromA();
        builder.Label(wrappedFirstLoopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, wrappedFirstLoopLabel); // JR NZ,wrappedFirstLoopLabel
        builder.LoadA(Stream.PendingStreamRowDataLow);
        builder.LoadEFromA();
        builder.LoadA(Stream.PendingStreamRowDataHigh);
        builder.LoadDFromA();
        builder.LoadA(Stream.StreamColumnsRemaining);
        builder.LoadCFromA();
        builder.LoadA(Ext.StreamLogicalSourceColumnLow);
        builder.SubtractAFromC();
        builder.LoadBFromA();
        builder.Label(wrappedSecondLoopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, wrappedSecondLoopLabel); // JR NZ,wrappedSecondLoopLabel
        builder.JumpAbsolute(restoreLabel);

        builder.Label(noSourceWrapLabel);
        builder.LoadAFromB();
        builder.SubtractAFromC();
        builder.LoadBFromA();
        builder.Label(noSourceWrapLoopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, noSourceWrapLoopLabel); // JR NZ,noSourceWrapLoopLabel
        builder.LoadAFromB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, noSourceWrapRemainingLabel); // JP NZ,noSourceWrapRemainingLabel
        builder.LoadA(Ext.StreamLogicalSourceColumnLow);
        builder.LoadBFromA();
        builder.LoadA(Stream.PendingStreamRowDataLow);
        builder.LoadEFromA();
        builder.LoadA(Stream.PendingStreamRowDataHigh);
        builder.LoadDFromA();
        builder.Label(noSourceWrapRemainingLabel);

        builder.Label(restoreLabel);
        builder.PopAf();
        hardware.EmitSelectRomBankFromA();
        builder.Emit(0xC9); // RET
    }

    private void EmitCopyByte(ushort source, ushort target)
    {
        builder.LoadA(source);
        builder.StoreA(target);
    }

    // The entry of the copy routine that copies the last `rows` rows of its column.
    private string MapColumnCopyLabel(int rows) =>
        rows >= 1 && rows <= MapColumnCopyRows
            ? $"copy_map_column_rows_{rows}"
            : throw new InternalCompilerError(
                $"A streamed Game Boy column of {rows} rows exceeds the {MapColumnCopyRows} the column copy routine holds.");

    // The most rows a column streamed through the copy routine holds, known before the program is
    // emitted: the visible-world rows of an unbanked, non-repeating map, at most one more than the
    // screen shows and never more than the world's rows (camera_init names no more), with the rows above it.
    private int MapColumnCopyRows
    {
        get
        {
            if (setup.MapColumnHeight > 0
                && !setup.RepeatsWorldVertically
                && setup.MapDataPlacement is null)
            {
                var height = Math.Max(
                    setup.MapColumnHeight + setup.MapRowPadding,
                    setup.MultiMap?.CompositeHeight ?? 0);
                return Math.Min(height, VisibleScreenTileHeight + 1);
            }

            return 0;
        }
    }

    /// <summary>
    /// The unpacked camera streams its visible-world columns of an unbanked, non-repeating map through the column
    /// copy routine, in its vertical blank: a column it stages before the vertical blank takes the loop instead.
    /// </summary>
    internal bool UsesMapColumnCopyRoutine => CommitsUnpackedCamera && Streaming.StreamsColumns && MapColumnCopyRows > 0 && !StagesUnpackedColumns;

    /// <summary>
    /// The column copy routine, emitted once in the fixed bank. Private ABI: HL = first source
    /// tile, BC = source row stride, DE = first tilemap address; the caller enters at
    /// <see cref="MapColumnCopyLabel"/> for the row count it copies, so the routine holds only the
    /// <see cref="MapColumnCopyRows"/> rows the program's columns may copy. Each row writes one tile and
    /// steps HL by the stride and DE by a tilemap row, carrying into D every eighth row and wrapping
    /// $9C back to $98 (RES 2,D leaves $98 to $9B as they are). Fully unrolled, it costs
    /// <see cref="MapColumnCopyTCycles"/>: changes A, DE and HL.
    /// </summary>
    internal void EmitMapColumnCopyRoutine()
    {
        if (!UsesMapColumnCopyRoutine)
        {
            return;
        }

        for (var rows = MapColumnCopyRows; rows > 1; rows--)
        {
            var start = builder.CurrentOffset;
            builder.Label(MapColumnCopyLabel(rows));
            builder.LoadAFromHl();
            builder.Emit(0x12); // LD (DE),A
            builder.AddHlBc();
            builder.LoadAFromE();
            builder.AddAImmediate(BackgroundTileMapWidth);
            builder.LoadEFromA();
            builder.Emit(0x30, 0x03); // JR NC,+3: the row stays in the same 256-byte page
            builder.Emit(0x14); // INC D
            builder.Emit(0xCB, 0x92); // RES 2,D: $9C wraps to $98
            RequireMapColumnCopyRowBytes(start);
        }

        builder.Label(MapColumnCopyLabel(1));
        builder.LoadAFromHl();
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0xC9); // RET
    }

    // The column's first world row and its tilemap row: the camera's top rows, or, where the column would run past
    // the world's last row, the last top row that keeps it inside, with the tilemap row moved up by as much. At the
    // camera's lowest position the column otherwise reads past the map and writes the tilemap row below the world.
    private void EmitColumnTopRowsInsideTheWorld(int lastTopRow)
    {
        var keepLabel = builder.CreateLabel("map_stream_column_top_row");
        builder.LoadA(Cam.TopBackgroundRow);
        builder.LoadBFromA();
        builder.LoadA(Cam.TopSourceRow);
        builder.CompareImmediate(lastTopRow + 1);
        builder.JumpRelative(0x38, keepLabel); // JR C,keepLabel
        builder.SubtractAImmediate(lastTopRow); // the rows it would run past
        builder.LoadCFromA();
        builder.LoadAFromB();
        builder.SubtractAFromC();
        builder.AndImmediate(BackgroundTileMapHeight - 1);
        builder.LoadBFromA();
        builder.LoadAImmediate(lastTopRow);
        builder.Label(keepLabel);
        builder.StoreA(Stream.StreamSourceRowScratch);
        builder.LoadAFromB();
        builder.StoreA(Stream.StreamBackgroundRowScratch);
    }

    // A queued column: the world's, or over a scene the screen shows once, the blank tile when it lies outside the
    // scene, in the same rows: the single scene, or the active one (ShownOnceScene). It goes to the tilemap, in the
    // vertical blank, or into `stage`, the slot that stages it, with the tilemap row of its first tile and its length.
    private void EmitVisibleWorldStreamColumnFromAddresses(
        ushort targetColumnAddress,
        ushort sourceColumnAddress,
        ushort sourceColumnHighAddress,
        GameBoyCameraConfig config,
        GameBoyStagedEdge? stage)
    {
        if (ShownOnceScene is not { } shownOnce)
        {
            EmitWorldStreamColumn(targetColumnAddress, sourceColumnAddress, sourceColumnHighAddress, config, stage);
            return;
        }

        var outside = builder.CreateLabel("map_stream_column_outside");
        var done = builder.CreateLabel("map_stream_column_done");
        shownOnce.EmitJumpIfWordOutside(builder, sourceColumnAddress, sourceColumnHighAddress, outside);
        EmitWorldStreamColumn(targetColumnAddress, sourceColumnAddress, sourceColumnHighAddress, config, stage);
        builder.JumpAbsolute(done);
        builder.Label(outside);
        EmitBlankStreamColumn(targetColumnAddress, config, stage);
        builder.Label(done);
    }

    // The blank tile in the column at `targetColumnAddress`, in the rows a column writes from the camera's top one
    // (every visible row when rows outside the scene are blank, so short scenes leave no stale cells below their height).
    private void EmitBlankStreamColumn(ushort targetColumnAddress, GameBoyCameraConfig config, GameBoyStagedEdge? stage)
    {
        var loop = builder.CreateLabel("map_stream_blank_column_loop");
        var stepped = builder.CreateLabel("map_stream_blank_column_stepped");
        var rows = BlanksRowsPastScene ? VisibleScreenTileHeight + 1 : VisibleWorldStreamColumnRows(config);
        if (stage is { } edge)
        {
            builder.LoadAImmediate(rows);
            EmitStagedEdgeSpan(edge, Cam.TopBackgroundRow);
            builder.LoadHl(edge.Payload);
            builder.Emit(0x06, (byte)rows); // LD B,rows
            builder.XorA();
            builder.Label(loop);
            builder.StoreAToHlIncrement(); // LD (HL+),A
            builder.Emit(0x05); // DEC B
            builder.JumpRelative(0x20, loop); // JR NZ
            return;
        }

        builder.LoadA(targetColumnAddress);
        builder.LoadCFromA();
        EmitBackgroundTileAddressToHl(Cam.TopBackgroundRow);
        builder.Emit(0x06, (byte)rows); // LD B,rows
        builder.Label(loop);
        builder.Emit(0x36, 0x00); // LD (HL),0
        builder.AddAImmediate(BackgroundTileMapWidth); // A holds L: EmitBackgroundTileAddressToHl ends with LD L,A
        builder.LoadLFromA();
        builder.JumpRelative(0x30, stepped); // JR NC: the same 256-byte page
        builder.Emit(0x24); // INC H
        builder.Emit(0xCB, 0x94); // RES 2,H: $9C wraps to $98
        builder.Label(stepped);
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ
    }

    private void EmitWorldStreamColumn(
        ushort targetColumnAddress,
        ushort sourceColumnAddress,
        ushort sourceColumnHighAddress,
        GameBoyCameraConfig config,
        GameBoyStagedEdge? stage)
    {
        // A column covers every row the screen shows, however short the band (#1800); a repeating world shows its
        // rows in turn down the whole screen, so its source row wraps at the world height.
        var repeats = config.Plan.RepeatsVertically;
        var streamRows = VisibleWorldStreamColumnRows(config);

        Portable2DChecks.ValidateStreamMapColumn(
            GameBoyTarget.Capabilities,
            streamRows);

        var sourceRow = Cam.TopSourceRow;
        var backgroundRow = Cam.TopBackgroundRow;

        // Over a scene whose rows outside it show the blank tile, the column writes the rows its span shares with the
        // scene, which camera_column_span keeps (#3640).
        var noSceneRows = BlanksRowsPastScene ? builder.CreateLabel("map_stream_column_no_scene_rows") : null;
        if (noSceneRows is not null)
        {
            sourceRow = RowWords.ColumnSpanSourceRow;
            backgroundRow = RowWords.ColumnSpanTilemapRow;
            builder.LoadA(RowWords.ColumnSpanRows);
            if (stage is { } spanEdge)
            {
                // A staged column with no row in the scene has no tile, which its length says.
                EmitStagedEdgeSpan(spanEdge, backgroundRow);
                builder.LoadA(RowWords.ColumnSpanRows);
            }

            builder.OrAFromA();
            builder.JumpAbsolute(0xCA, noSceneRows); // JP Z
        }
        else
        {
            if (!repeats)
            {
                EmitColumnTopRowsInsideTheWorld(config.Plan.MapHeight - streamRows);
                sourceRow = Stream.StreamSourceRowScratch;
                backgroundRow = Stream.StreamBackgroundRowScratch;
            }

            if (stage is { } edge)
            {
                builder.LoadAImmediate(streamRows);
                EmitStagedEdgeSpan(edge, backgroundRow);
            }
        }

        // In the vertical blank, a column of an unbanked map that does not repeat takes the unrolled copy; a staged one
        // takes the loop below, whose target is its slot.
        if (stage is null && !repeats && setup.MapDataPlacement is null)
        {
            EmitLoadMapRowPointerToHl(sourceRow);
            EmitAddSourceColumnToHl(sourceColumnAddress, sourceColumnHighAddress, config);
            EmitTilemapColumnAddressToDe(backgroundRow, targetColumnAddress);
            if (noSceneRows is not null)
            {
                builder.LoadA(RowWords.ColumnSpanRows);
                builder.JumpAbsolute(0xCD, MapColumnCopyCountLabel); // CALL nn
                builder.Label(noSceneRows);
                return;
            }

            builder.LoadBc(checked((ushort)config.MapWidth));
            builder.JumpAbsolute(0xCD, MapColumnCopyLabel(streamRows)); // CALL nn
            return;
        }

        var loopLabel = builder.CreateLabel("map_stream_column_loop");
        var sourceNoCarryLabel = builder.CreateLabel("map_stream_column_source_no_carry");
        var targetNoCarryLabel = builder.CreateLabel("map_stream_column_target_no_carry");
        var targetNoWrapLabel = builder.CreateLabel("map_stream_column_target_no_wrap");
        var endLabel = builder.CreateLabel("map_stream_column_end");

        GameBoyBankedLocation? bankedMap = null;
        if (repeats)
        {
            builder.LoadA(Cam.TopSourceRow);
            builder.StoreA(Stream.StreamSourceRowScratch);
            sourceRow = Stream.StreamSourceRowScratch;
        }

        if (setup.MapDataPlacement is { } placement)
        {
            bankedMap = placement;
            EmitLoadBankedMapRowPointerToHl(sourceRow, placement.Address, setup.MapDataStride);
        }
        else
        {
            EmitLoadMapRowPointerToHl(sourceRow);
        }
        builder.LoadA(sourceColumnAddress);
        builder.LoadEFromA();
        if (!config.Plan.WideColumnCursor)
        {
            builder.LoadDImmediate(0);
        }
        else
        {
            builder.LoadA(sourceColumnHighAddress);
            builder.LoadDFromA();
        }
        builder.AddHlDe();
        EmitLoadDeFromHl();
        if (stage is { } payload)
        {
            builder.LoadHl(payload.Payload);
        }
        else
        {
            builder.LoadA(targetColumnAddress);
            builder.LoadCFromA();
            EmitBackgroundTileAddressToHl(backgroundRow);
        }

        if (noSceneRows is not null)
        {
            builder.LoadA(RowWords.ColumnSpanRows);
            builder.LoadCFromA();
        }
        else
        {
            builder.Emit(0x0E, (byte)streamRows); // LD C,streamRows
        }

        if (bankedMap is not null)
        {
            if (repeats)
            {
                throw SdkVerticalRepeat.Unsupported("gb", background.StaticSetup.VerticalRepeatAt,
                    "its map data lives in a ROM bank and its camera also scrolls horizontally; keep the camera fixed horizontally");
            }

            builder.JumpAbsolute(0xCD, hardware.BankedMapColumnCopyLabel); // CALL nn
            if (noSceneRows is not null)
            {
                builder.Label(noSceneRows);
            }

            return;
        }

        if (repeats)
        {
            // B counts the rows left before the source wraps back to the world's first row.
            builder.LoadA(Cam.TopSourceRow);
            builder.LoadBFromA();
            builder.LoadAImmediate(config.SourceHeight);
            builder.SubtractB();
            builder.LoadBFromA();
        }

        builder.Label(loopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        if (stage is null)
        {
            builder.StoreHlA();
        }
        else
        {
            builder.StoreAToHlIncrement(); // LD (HL+),A: a slot's tiles lie one after the other
        }

        if (!config.Plan.WideColumnCursor)
        {
            builder.LoadAFromE();
            builder.AddAImmediate(config.MapWidth);
            builder.LoadEFromA();
            builder.JumpAbsolute(0xD2, sourceNoCarryLabel); // JP NC,sourceNoCarryLabel
            builder.Emit(0x14); // INC D
            builder.Label(sourceNoCarryLabel);
        }
        else
        {
            EmitAddConstantToDe(config.MapWidth);
        }

        if (repeats)
        {
            var sourceNoWrapLabel = builder.CreateLabel("map_stream_column_source_no_wrap");
            var worldBytes = config.SourceHeight * config.MapWidth;
            builder.Emit(0x05); // DEC B
            builder.JumpAbsolute(0xC2, sourceNoWrapLabel); // JP NZ,sourceNoWrapLabel
            builder.LoadAFromE();
            builder.SubtractAImmediate(worldBytes & 0xFF);
            builder.LoadEFromA();
            builder.LoadAFromD();
            builder.SbcAImmediate((worldBytes >> 8) & 0xFF);
            builder.LoadDFromA();
            builder.Emit(0x06, (byte)config.SourceHeight); // LD B,height
            builder.Label(sourceNoWrapLabel);
        }

        if (stage is null)
        {
            builder.LoadAFromL();
            builder.AddAImmediate(BackgroundTileMapWidth);
            builder.LoadLFromA();
            builder.JumpAbsolute(0xD2, targetNoCarryLabel); // JP NC,targetNoCarryLabel
            builder.Emit(0x24); // INC H
            builder.LoadAFromH();
            builder.CompareImmediate(0x9C);
            builder.JumpAbsolute(0xC2, targetNoWrapLabel); // JP NZ,targetNoWrapLabel
            builder.LoadHImmediate(0x98);
            builder.Label(targetNoWrapLabel);
            builder.Label(targetNoCarryLabel);
        }

        builder.Emit(0x0D); // DEC C
        builder.JumpAbsolute(0xC2, loopLabel); // JP NZ,loopLabel
        builder.Label(endLabel);
        if (noSceneRows is not null)
        {
            builder.Label(noSceneRows);
        }
    }

    // A queued row of ResidentColumns tiles from the camera's left column: to the tilemap, in the vertical blank, or
    // into `stage`, the slot that stages it, with the tilemap column of its first tile and its length.
    private void EmitMapStreamRowFromSourceRowAddress(ushort targetRowAddress, ushort sourceRowAddress, GameBoyCameraConfig config, GameBoyStagedEdge? stage)
    {
        Portable2DChecks.ValidateStreamMapRow(
            GameBoyTarget.Capabilities,
            ResidentColumns);

        GameBoyBankedLocation? bankedMap = null;
        if (setup.MapDataPlacement is { } placement)
        {
            bankedMap = placement;
            EmitLoadBankedMapRowPointerToHl(
                sourceRowAddress,
                placement.Address,
                setup.MapDataStride);
        }
        else
        {
            EmitLoadMapRowPointerToHl(sourceRowAddress);
        }

        builder.LoadAFromL();
        builder.StoreA(Stream.PendingStreamRowDataLow);
        builder.LoadAFromH();
        builder.StoreA(Stream.PendingStreamRowDataHigh);
        EmitMapStreamRowFromSelectedSourceRow(targetRowAddress, config.MapWidth, bankedMap, stage);
    }

    private void EmitMapStreamRowFromSelectedSourceRow(
        ushort targetRowAddress,
        int mapWidth,
        GameBoyBankedLocation? bankedMap,
        GameBoyStagedEdge? stage)
    {
        if (stage is { } edge)
        {
            builder.LoadA(Cam.LeftBackgroundColumn);
            builder.IncrementA();
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.StoreA(edge.Field(PackedCameraSlotField.TargetStart));
            builder.LoadAImmediate(ResidentColumns);
            builder.StoreA(edge.Field(PackedCameraSlotField.PayloadLength));
        }

        // Over scenes that activate, of more than one kind, the active one's width chooses: a narrow scene's row, or the
        // row of a scene that repeats, below.
        var repeatingRowEnd = builder.CreateLabel("map_stream_row_repeating_end");
        if (ShownOnceScene is { } shownOnce)
        {
            var repeating = builder.CreateLabel("map_stream_row_repeating_scene");
            var narrow = builder.CreateLabel("map_stream_row_narrow_scene");
            if (ActivatesSceneThatRepeats)
            {
                GameBoySceneShownOnce.EmitJumpIfActiveSceneShowsOnce(builder, Activation, narrow);
                builder.JumpAbsolute(repeating);
            }

            builder.Label(narrow);
            if (stage is { } narrowEdge)
            {
                builder.LoadHl(narrowEdge.Payload);
            }
            else
            {
                builder.LoadA(targetRowAddress);
            }

            builder.JumpAbsolute(0xCD, ShownOnceRowLabel); // CALL
            if (!ActivatesSceneThatRepeats)
            {
                return;
            }

            builder.JumpAbsolute(repeatingRowEnd);
            builder.Label(repeating);
        }

        if (stage is { } rowEdge)
        {
            // A slot's tiles lie one after the other: the row is one run.
            EmitRowFirstTile(mapWidth);
            builder.LoadHl(rowEdge.Payload);
            builder.Emit(0x0E, (byte)ResidentColumns); // LD C,n
            EmitMapStreamRowCopyVisibleSegment(mapWidth, bankedMap);
            builder.Label(repeatingRowEnd);
            return;
        }

        var targetInitialReadyLabel = builder.CreateLabel("map_stream_row_initial_target_ready");
        var firstCountReadyLabel = builder.CreateLabel("map_stream_row_first_count_ready");
        var secondSegmentLabel = builder.CreateLabel("map_stream_row_second_segment");
        var endLabel = builder.CreateLabel("map_stream_row_copy_end");

        builder.LoadA(Cam.ScreenLeftColumn);
        builder.LoadBFromA();
        builder.LoadA(Cam.LeftBackgroundColumn);
        builder.AddAImmediate(1);
        builder.CompareImmediate(BackgroundTileMapWidth);
        builder.JumpAbsolute(0xDA, targetInitialReadyLabel); // JP C,targetInitialReadyLabel
        builder.SubtractAImmediate(BackgroundTileMapWidth);
        builder.Label(targetInitialReadyLabel);
        builder.StoreA(Stream.StreamTargetColumnScratch);
        builder.LoadBFromA();
        builder.LoadAImmediate(BackgroundTileMapWidth);
        builder.SubtractB();
        builder.CompareImmediate(ResidentColumns + 1);
        builder.JumpAbsolute(0xDA, firstCountReadyLabel); // JP C,firstCountReadyLabel
        builder.LoadAImmediate(ResidentColumns);
        builder.Label(firstCountReadyLabel);
        builder.StoreA(Stream.StreamColumnsRemaining);
        builder.LoadBFromA();
        builder.LoadAImmediate(ResidentColumns);
        builder.SubtractB();
        builder.StoreA(Stream.StreamSourceColumnScratch);
        EmitRowFirstTile(mapWidth);
        builder.LoadA(Stream.StreamTargetColumnScratch);
        builder.LoadCFromA();
        EmitBackgroundTileAddressToHl(targetRowAddress);
        builder.LoadA(Stream.StreamColumnsRemaining);
        builder.LoadCFromA();
        EmitMapStreamRowCopyVisibleSegment(mapWidth, bankedMap);

        builder.LoadA(Stream.StreamSourceColumnScratch);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, endLabel); // JP Z,endLabel
        builder.Label(secondSegmentLabel);
        builder.Emit(0x0E, 0x00); // LD C,0
        EmitBackgroundTileAddressToHl(targetRowAddress);
        builder.LoadA(Stream.StreamSourceColumnScratch);
        builder.LoadCFromA();
        EmitMapStreamRowCopyVisibleSegment(mapWidth, bankedMap);
        builder.Label(endLabel);
        builder.Label(repeatingRowEnd);
    }

    // DE = the row's tile at the camera's left column, and B the tiles left before the source row wraps.
    private void EmitRowFirstTile(int mapWidth)
    {
        if (CameraWalksActiveWorld)
        {
            EmitActiveWorldRowFirstTile(mapWidth > byte.MaxValue);
        }
        else
        {
            EmitMapRowFirstTile(mapWidth, Cam.ScreenLeftColumn);
        }
    }

    // DE = the row's tile at the column the byte at columnAddress holds, the camera's, or the first of a scene the screen
    // shows once (EmitNarrowSceneRow), and B the tiles left before the source row wraps. A map wider than 255 columns
    // takes the camera's column word.
    private void EmitMapRowFirstTile(int mapWidth, ushort columnAddress)
    {
        builder.LoadA(columnAddress);
        builder.LoadBFromA();

        EmitLoadSourceRowPointerToDe();
        EmitLoadHlFromDe();
        if (mapWidth <= byte.MaxValue)
        {
            builder.LoadAFromB();
            builder.LoadEFromA();
            builder.LoadDImmediate(0);
        }
        else
        {
            builder.LoadA(Cam.ScreenLeftColumn);
            builder.StoreA(Ext.StreamLogicalSourceColumnLow);
            builder.LoadEFromA();
            builder.LoadA(Ext.ScreenLeftColumnHigh);
            builder.StoreA(Ext.StreamLogicalSourceColumnHigh);
            builder.LoadDFromA();
        }

        builder.AddHlDe();
        EmitLoadDeFromHl();
        // Once DE points at the first tile, B counts the tiles left before the source row wraps,
        // so the VBlank-critical row streamer tests no logical column per tile. A map wider than
        // 255 columns caps the count at 255: a row is far shorter, so the cap never wraps early.
        if (mapWidth <= byte.MaxValue)
        {
            builder.LoadAImmediate(mapWidth);
            builder.SubtractB();
            builder.LoadBFromA();
        }
        else
        {
            EmitLoadWideSourceTilesBeforeWrapToB(mapWidth);
        }
    }

    // The same over worlds that activate (#1786): the row is the active world's, from its origin, and wraps at its
    // width, as its columns do (camera_active_world_column). The row pointer moves to the world's first column, so a
    // wrap reloads it; Ext.StreamLogicalSourceColumnLow keeps the width, capped at 255, for the reload of B.
    private void EmitActiveWorldRowFirstTile(bool wide)
    {
        var widthFits = builder.CreateLabel("map_stream_row_world_width_fits");
        var tilesFit = builder.CreateLabel("map_stream_row_world_tiles_fit");
        EmitActiveWorldWidthToDe();
        builder.LoadAFromD();
        builder.OrAFromA();
        builder.LoadAFromE();
        builder.JumpRelative(0x28, widthFits); // JR Z
        builder.LoadAImmediate(byte.MaxValue);
        builder.Label(widthFits);
        builder.StoreA(Ext.StreamLogicalSourceColumnLow);
        builder.PushDe();

        // The row pointer moves to the world's first column.
        LoadHl(Activation.OriginTileXLow, Activation.OriginTileXHigh);
        EmitLoadSourceRowPointerToDe();
        builder.AddHlDe();
        StoreHl(Stream.PendingStreamRowDataLow, Stream.PendingStreamRowDataHigh);

        // DE = the camera's column from the origin, and HL its tile.
        builder.LoadA(Activation.OriginTileXLow);
        builder.LoadEFromA();
        builder.LoadA(Cam.ScreenLeftColumn);
        builder.Emit(0x93); // SUB E
        builder.LoadEFromA();
        builder.LoadA(Activation.OriginTileXHigh);
        builder.LoadDFromA();
        if (wide)
        {
            builder.LoadA(Ext.ScreenLeftColumnHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.Emit(0x9A); // SBC A,D
        builder.LoadDFromA();
        builder.AddHlDe();

        // B = the width less that column, capped at 255.
        builder.PopBc();
        builder.LoadAFromC();
        builder.Emit(0x93); // SUB E
        builder.LoadCFromA();
        builder.LoadAFromB();
        builder.Emit(0x9A); // SBC A,D
        builder.LoadAFromC();
        builder.JumpRelative(0x28, tilesFit); // JR Z
        builder.LoadAImmediate(byte.MaxValue);
        builder.Label(tilesFit);
        builder.LoadBFromA();
        builder.LoadDeFromHl();
    }

    private void EmitLoadWideSourceTilesBeforeWrapToB(int logicalMapWidth)
    {
        var fitsByteLabel = builder.CreateLabel("map_stream_row_wide_wrap_fits_byte");
        var endLabel = builder.CreateLabel("map_stream_row_wide_wrap_ready");

        builder.LoadA(Ext.StreamLogicalSourceColumnLow);
        builder.LoadBFromA();
        builder.LoadAImmediate(logicalMapWidth & 0xFF);
        builder.SubtractB();
        builder.LoadCFromA();
        builder.LoadA(Ext.StreamLogicalSourceColumnHigh);
        builder.LoadBFromA();
        builder.LoadAImmediate((logicalMapWidth >> 8) & 0xFF);
        builder.SbcB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, fitsByteLabel); // JP Z,fitsByteLabel
        builder.Emit(0x06, 0xFF); // LD B,255
        builder.JumpAbsolute(endLabel);
        builder.Label(fitsByteLabel);
        builder.LoadAFromC();
        builder.LoadBFromA();
        builder.Label(endLabel);
    }

    private void EmitMapStreamRowCopyVisibleSegment(
        int mapWidth,
        GameBoyBankedLocation? bankedMap)
    {
        if (bankedMap is not null)
        {
            EmitRowWrapWidthToA(mapWidth);
            builder.JumpAbsolute(0xCD, BankedMapRowCopyLabel); // CALL nn
            return;
        }

        var loopLabel = builder.CreateLabel("map_stream_row_segment_loop");
        var sourceReadyLabel = builder.CreateLabel("map_stream_row_segment_source_ready");

        // After a wrap the source restarts at column 0, so B reloads with the map width, capped
        // like the first count.
        builder.Label(loopLabel);
        builder.Emit(0x1A); // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, sourceReadyLabel); // JR NZ,sourceReadyLabel
        if (CameraWalksActiveWorld)
        {
            EmitRowWrapWidthToA(mapWidth);
            builder.LoadBFromA();
        }
        else
        {
            builder.Emit(0x06, (byte)Math.Min(mapWidth, byte.MaxValue)); // LD B,width
        }

        EmitLoadSourceRowPointerToDe();

        builder.Label(sourceReadyLabel);
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, loopLabel); // JR NZ,loopLabel
    }

    // A = the tiles of a source row, capped at 255: the map's, or over worlds that activate the active world's.
    private void EmitRowWrapWidthToA(int mapWidth)
    {
        if (CameraWalksActiveWorld)
        {
            builder.LoadA(Ext.StreamLogicalSourceColumnLow);
        }
        else
        {
            builder.LoadAImmediate(Math.Min(mapWidth, byte.MaxValue));
        }
    }

    private void EmitLoadSourceRowPointerToDe()
    {
        builder.LoadA(Stream.PendingStreamRowDataLow);
        builder.LoadEFromA();
        builder.LoadA(Stream.PendingStreamRowDataHigh);
        builder.LoadDFromA();
    }

    // HL = the address of the map row whose index the byte at sourceRowAddress holds, from the low
    // and high row pointer tables. Changes A, DE and HL.
    private void EmitLoadMapRowPointerToHl(ushort sourceRowAddress)
    {
        builder.LoadA(sourceRowAddress);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(hardware.MapRowPointerLowLabel);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.LoadHl(hardware.MapRowPointerHighLabel);
        builder.AddHlDe();
        builder.Emit(0x66); // LD H,(HL)
        builder.LoadLFromA();
    }

    // HL += the source column at sourceColumnAddress (and its high byte for a map wider than 255
    // columns). Changes A and HL.
    private void EmitAddSourceColumnToHl(ushort sourceColumnAddress, ushort sourceColumnHighAddress, GameBoyCameraConfig config)
    {
        builder.LoadA(sourceColumnAddress);
        builder.Emit(0x85); // ADD A,L
        builder.LoadLFromA();
        if (config.Plan.WideColumnCursor)
        {
            builder.LoadA(sourceColumnHighAddress);
            builder.Emit(0x8C); // ADC A,H
            builder.LoadHFromA();
            return;
        }

        var noCarry = builder.CreateLabel("map_column_source_no_carry");
        builder.JumpRelative(0x30, noCarry); // JR NC,noCarry
        builder.Emit(0x24); // INC H
        builder.Label(noCarry);
    }

    // DE = the tilemap address of the background row at rowAddress and the column at
    // columnAddress: $9800 + row * 32 + column, the row's low three bits rotated into the top of E
    // and its high two bits into D. Changes A, B, D and E.
    private void EmitTilemapColumnAddressToDe(ushort rowAddress, ushort columnAddress)
    {
        builder.LoadA(rowAddress);
        for (var i = 0; i < 3; i++)
        {
            builder.Emit(0x0F); // RRCA: after three, row bits 2-0 are bits 7-5 and bits 4-3 bits 1-0
        }

        builder.LoadBFromA();
        builder.AndImmediate(0x03);
        builder.OrImmediate(0x98);
        builder.LoadDFromA();
        builder.LoadAFromB();
        builder.AndImmediate(0xE0);
        builder.LoadBFromA();
        builder.LoadA(columnAddress);
        builder.OrAFromB();
        builder.LoadEFromA();
    }

    private void EmitLoadBankedMapRowPointerToHl(
        ushort sourceRowAddress,
        ushort baseAddress,
        int physicalRowStride)
    {
        builder.LoadA(sourceRowAddress);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.Emit(0x62); // LD H,D
        builder.LoadLFromE();

        var mask = 1;
        while (mask <= physicalRowStride / 2)
        {
            mask <<= 1;
        }

        for (mask >>= 1; mask > 0; mask >>= 1)
        {
            builder.Emit(0x29); // ADD HL,HL
            if ((physicalRowStride & mask) != 0)
            {
                builder.AddHlDe();
            }
        }

        builder.LoadDe(baseAddress);
        builder.AddHlDe();
    }

    private void EmitLoadDeFromHl()
    {
        builder.Emit(0x54); // LD D,H
        builder.Emit(0x5D); // LD E,L
    }

    private void EmitLoadHlFromDe()
    {
        builder.Emit(0x62); // LD H,D
        builder.LoadLFromE();
    }

    private void EmitAddConstantToDe(int value)
    {
        builder.LoadAFromE();
        builder.AddAImmediate(value & 0xFF);
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.Emit(0xCE, (byte)((value >> 8) & 0xFF)); // ADC A,high(value)
        builder.LoadDFromA();
    }

    private void EmitBackgroundTileAddressToHl(ushort rowAddress)
    {
        EmitBackgroundTileAddressHighToH(rowAddress);

        builder.LoadA(rowAddress);
        for (var i = 0; i < 5; i++)
        {
            builder.AddAFromA();
        }

        builder.AddAFromC();
        builder.LoadLFromA();
    }

    private void EmitBackgroundTileAddressHighToH(ushort rowAddress)
    {
        var high98Label = builder.CreateLabel("camera_row_high_98");
        var high99Label = builder.CreateLabel("camera_row_high_99");
        var high9ALabel = builder.CreateLabel("camera_row_high_9a");
        var endLabel = builder.CreateLabel("camera_row_high_end");

        builder.LoadA(rowAddress);
        builder.CompareImmediate(8);
        builder.JumpAbsolute(0xDA, high98Label); // JP C,high98Label
        builder.CompareImmediate(16);
        builder.JumpAbsolute(0xDA, high99Label); // JP C,high99Label
        builder.CompareImmediate(24);
        builder.JumpAbsolute(0xDA, high9ALabel); // JP C,high9ALabel

        builder.LoadHImmediate(0x9B);
        builder.JumpAbsolute(endLabel);
        builder.Label(high98Label);
        builder.LoadHImmediate(0x98);
        builder.JumpAbsolute(endLabel);
        builder.Label(high99Label);
        builder.LoadHImmediate(0x99);
        builder.JumpAbsolute(endLabel);
        builder.Label(high9ALabel);
        builder.LoadHImmediate(0x9A);
        builder.Label(endLabel);
    }

    private void EmitIncrement16(ushort lowAddress, ushort highAddress)
    {
        var endLabel = builder.CreateLabel("increment16_end");

        builder.LoadA(lowAddress);
        builder.AddAImmediate(1);
        builder.StoreA(lowAddress);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, endLabel); // JP NZ,endLabel

        builder.LoadA(highAddress);
        builder.AddAImmediate(1);
        builder.StoreA(highAddress);
        builder.Label(endLabel);
    }

    private void EmitDecrement16(ushort lowAddress, ushort highAddress)
    {
        var noBorrowLabel = builder.CreateLabel("decrement16_no_borrow");

        builder.LoadA(lowAddress);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, noBorrowLabel); // JP NZ,noBorrowLabel

        builder.LoadA(highAddress);
        builder.SubtractAImmediate(1);
        builder.StoreA(highAddress);

        builder.Label(noBorrowLabel);
        builder.LoadA(lowAddress);
        builder.SubtractAImmediate(1);
        builder.StoreA(lowAddress);
    }
}
