namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

// A scene that does not declare Scene.RepeatHorizontally shows once, with the blank tile beside it (#3523, #3901):
// the camera's columns are the world columns themselves, signed words that do not count round at the scene's width,
// and every column, row cell and box probe outside the scene shows or finds nothing. A streamed column outside the
// scene takes no collected or changed cell: the shared edge lists bound its word by the scene's width
// (QueuesColumnsPastWorld), or under activation by the active scene's. In a program that activates scenes it is the
// active scene's, while that scene does not declare horizontal repeat (#3596, #3901): the one routine that counts a
// column round the active scene leaves it as it is then (camera_active_world_local_column), and the sites below test
// it against the active scene's bounds (GameBoySceneShownOnce.Active).
internal sealed partial class Portable2DGameBoyCamera
{
    // Where the camera starts over a scene: left of one narrower than the screen, which then shows centred (#3603).
    internal GameBoyCameraStart CameraStart => new(setup, ram, background.Start, Streaming);

    // The program shows one scene that does not declare horizontal repeat (GameBoyBackgroundWorld.ShowsSceneOnce).
    internal bool ShowsSceneOnce => setup.ShowsSceneOnce;

    // A camera over scenes that activate, at least one of which does not declare horizontal repeat.
    internal bool ActivatesSceneShownOnce =>
        CameraWalksActiveWorld && setup.MultiMap!.Maps.Any(world => !world.RepeatsHorizontally);

    // ... and at least one that declares horizontal repeat: Activation.RepeatsHorizontally chooses at run time (#3901).
    internal bool ActivatesSceneThatRepeats =>
        ActivatesSceneShownOnce && setup.MultiMap!.Maps.Any(world => world.RepeatsHorizontally);

    // The scene the screen shows once, whose columns and cells outside it the camera writes blank and the box probes find
    // nothing in: the single scene, or the active one; null when every scene repeats.
    internal GameBoySceneShownOnce? ShownOnceScene =>
        ShowsSceneOnce ? GameBoySceneShownOnce.Single(setup.SingleWorldWidth!.Value)
        : ActivatesSceneShownOnce ? GameBoySceneShownOnce.Active
        : null;

    // The camera keeps its columns words: over a scene wider than 255 columns, and as signed words, which a negative X
    // or a shown-once active scene's origin less one takes below 0, over a scene the screen shows once.
    private bool ColumnWord(GameBoyCameraConfig config) => config.Plan.WideColumnCursor || ShownOnceScene is not null;

    // The columns the camera stands at, for SdkCameraBoxColumn: a scene's own, or none where its column is a word: one
    // the camera keeps (ColumnWord), or under activation, where a column counts round the active world through a
    // routine that takes a word (camera_active_world_column).
    private (int First, int Last)? CameraColumns(GameBoyCameraConfig config) =>
        ColumnWord(config) || CameraWalksActiveWorld ? null : (0, config.MapWidth - 1);

    // A step whose source cursors are words that never count round: the columns over a scene the screen shows once, the
    // camera's own column with them, and the rows over a scene whose rows outside it are blank (#3640). The ring cursors
    // wrap in the ring.
    private void EmitStepSourceWords(Portable2DZ80FamilyCameraAxis axis, int ringCells, bool forward)
    {
        foreach (var cursor in axis.Ring)
        {
            CameraEdges.EmitStep(cursor, ringCells, forward);
        }

        foreach (var cursor in axis.Source)
        {
            if (forward)
            {
                EmitIncrement16(cursor.Low, cursor.High!.Value);
            }
            else
            {
                EmitDecrement16(cursor.Low, cursor.High!.Value);
            }
        }
    }

    internal const string ShownOnceRowLabel = "camera_shown_once_row";

    // Emits the shared fixed-bank routine `camera_shown_once_row` once per program when the unpacked camera streams
    // rows over a shown-once scene. Private ABI: A = target tilemap row (0..31), Cam.PendingStreamRowDataLow/High =
    // source row base pointer; writes ResidentColumns (21) tiles starting at (LeftBackgroundColumn + 1) & 31, splitting
    // them into `before` blank tiles left of column 0, `run` unwrapped source tiles inside [0, width), and `after` blank
    // tiles past column width - 1. Computes the initial VRAM address once and rewinds HL by 32 bytes on the at-most-one
    // wrap across column 32 (#3901). In a program that stages its rows, HL = the slot's tiles instead of A, and the
    // tiles go there one after the other; the two bytes the tilemap row and its wrap take otherwise keep HL meanwhile.
    private void EmitShownOnceSceneRowRoutine(GameBoyCameraConfig config)
    {
        if (ShownOnceScene is not { } scene)
        {
            return;
        }

        if (!CameraStep(config).EdgesTakeTurns && !ProgramQueuesRowStreaming())
        {
            return;
        }

        GameBoyBankedLocation? bankedMap = setup.MapDataPlacement;
        builder.Label(ShownOnceRowLabel);
        if (StagesUnpackedRows)
        {
            builder.LoadAFromL();
            builder.StoreA(Stream.StreamTargetColumnScratch);
            builder.LoadAFromH();
        }

        builder.StoreA(Stream.StreamBackgroundRowScratch);
        EmitShownOnceSceneRowBody(Stream.StreamBackgroundRowScratch, bankedMap, scene);
        builder.Emit(0xC9); // RET
    }

    private void EmitShownOnceSceneRowBody(ushort targetRowAddress, GameBoyBankedLocation? bankedMap, GameBoySceneShownOnce scene)
    {
        var fromScene = builder.CreateLabel("shown_once_row_from_scene");
        var allBlankPop = builder.CreateLabel("shown_once_row_all_blank_pop");
        var allBlank = builder.CreateLabel("shown_once_row_all_blank");
        var useRem = builder.CreateLabel("shown_once_row_use_rem");
        var fullRun = builder.CreateLabel("shown_once_row_full_run");
        var storeRun = builder.CreateLabel("shown_once_row_store_run");
        var countsReady = builder.CreateLabel("shown_once_row_counts_ready");
        var skipSource = builder.CreateLabel("shown_once_row_skip_source");
        var afterBefore = builder.CreateLabel("shown_once_row_after_before");
        var afterRun = builder.CreateLabel("shown_once_row_after_run");
        var done = builder.CreateLabel("shown_once_row_done");
        var activeScene = scene.Width is null;

        // DE = scene width (16-bit, or composite width before any activation), HL = camera left column relative to the
        // scene's first column (signed 16-bit).
        if (scene.Width is { } width)
        {
            builder.LoadDe(checked((ushort)width));
        }
        else
        {
            EmitActiveWorldWidthToDe();
        }

        builder.LoadA(Cam.ScreenLeftColumn);
        builder.LoadLFromA();
        builder.LoadA(Ext.ScreenLeftColumnHigh);
        builder.LoadHFromA();
        if (activeScene)
        {
            builder.LoadA(Activation.OriginTileXLow);
            builder.LoadCFromA();
            builder.LoadAFromL();
            builder.Emit(0x91); // SUB C
            builder.LoadLFromA();
            builder.LoadA(Activation.OriginTileXHigh);
            builder.LoadCFromA();
            builder.LoadAFromH();
            builder.Emit(0x99); // SBC A,C
            builder.LoadHFromA();
        }

        // Compute before -> StreamSourceColumnScratch, run -> StreamColumnsRemaining, firstSceneCol -> HL (when run > 0).
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, fromScene); // JR Z: camera is not left of the scene

        // HL < 0: screen reaches the scene only if HL >= -(ResidentColumns - 1), i.e. H == 0xFF and L + ResidentColumns > 0x100.
        builder.LoadAFromH();
        builder.IncrementA();
        builder.JumpRelative(0x20, allBlank); // JR NZ: HL <= -256
        builder.LoadAFromL();
        builder.AddAImmediate(ResidentColumns);
        builder.JumpRelative(0x30, allBlank); // JR NC: L + ResidentColumns < 256 -> HL < -ResidentColumns
        builder.JumpRelative(0x28, allBlank); // JR Z: HL == -ResidentColumns
        builder.LoadBFromA(); // B = rem = ResidentColumns + HL (1..20)
        builder.LoadAImmediate(ResidentColumns);
        builder.SubtractB();
        builder.StoreA(Stream.StreamSourceColumnScratch); // before = ResidentColumns - rem
        builder.LoadAFromD();
        builder.OrAFromA();
        builder.JumpRelative(0x20, useRem); // JR NZ: width >= 256 > rem
        builder.LoadAFromE();
        builder.CompareB();
        builder.JumpRelative(0x30, useRem); // JR NC: width >= rem
        builder.LoadBFromA(); // run = width
        builder.Label(useRem);
        builder.LoadAFromB();
        builder.StoreA(Stream.StreamColumnsRemaining);
        builder.LoadHl(0); // firstSceneCol = 0
        builder.JumpRelative(0x18, countsReady); // JR

        // HL >= 0: before = 0, avail = DE - HL, run = min(avail, ResidentColumns), firstSceneCol = HL.
        builder.Label(fromScene);
        builder.XorA();
        builder.StoreA(Stream.StreamSourceColumnScratch);
        builder.PushHl();
        builder.LoadAFromE();
        builder.Emit(0x95); // SUB L
        builder.LoadCFromA();
        builder.LoadAFromD();
        builder.Emit(0x9C); // SBC A,H
        builder.JumpRelative(0x38, allBlankPop); // JR C: HL > width
        builder.OrAFromA();
        builder.JumpRelative(0x20, fullRun); // JR NZ: avail >= 256
        builder.LoadAFromC();
        builder.CompareImmediate(ResidentColumns);
        builder.JumpRelative(0x30, fullRun); // JR NC: avail >= ResidentColumns
        builder.JumpRelative(0x18, storeRun); // JR: A = avail (0..20)
        builder.Label(fullRun);
        builder.LoadAImmediate(ResidentColumns);
        builder.Label(storeRun);
        builder.StoreA(Stream.StreamColumnsRemaining);
        builder.PopHl();
        builder.JumpRelative(0x18, countsReady); // JR

        builder.Label(allBlankPop);
        builder.PopHl();
        builder.Label(allBlank);
        builder.LoadAImmediate(ResidentColumns);
        builder.StoreA(Stream.StreamSourceColumnScratch);
        builder.XorA();
        builder.StoreA(Stream.StreamColumnsRemaining);

        builder.Label(countsReady);
        // after = ResidentColumns - before - run -> StreamLogicalSourceColumnHigh (preserved by BankedMapRowCopyLabel).
        builder.LoadA(Stream.StreamSourceColumnScratch);
        builder.LoadBFromA();
        builder.LoadA(Stream.StreamColumnsRemaining);
        builder.AddAFromB();
        builder.LoadBFromA();
        builder.LoadAImmediate(ResidentColumns);
        builder.SubtractB();
        builder.StoreA(Ext.StreamLogicalSourceColumnHigh);

        // When run > 0, compute source tile pointer HL = PendingStreamRowData + (activeScene ? OriginTileX : 0) + firstSceneCol
        // and preserve it on the stack across the VRAM address lookup and any leading blanks.
        builder.LoadA(Stream.StreamColumnsRemaining);
        builder.OrAFromA();
        builder.JumpRelative(0x28, skipSource); // JR Z
        if (activeScene)
        {
            builder.LoadA(Activation.OriginTileXLow);
            builder.LoadEFromA();
            builder.LoadA(Activation.OriginTileXHigh);
            builder.LoadDFromA();
            builder.AddHlDe();
        }

        EmitLoadSourceRowPointerToDe();
        builder.AddHlDe();
        builder.PushHl(); // source pointer for the run
        builder.Label(skipSource);

        if (StagesUnpackedRows)
        {
            // HL = the slot's tiles, which the routine's entry kept.
            builder.LoadA(Stream.StreamTargetColumnScratch);
            builder.LoadLFromA();
            builder.LoadA(targetRowAddress);
            builder.LoadHFromA();
        }
        else
        {
            // Compute the starting VRAM address in HL once, and store tiles-before-column-32-wrap (1..32) in StreamTargetColumnScratch.
            builder.LoadA(Cam.LeftBackgroundColumn);
            builder.IncrementA();
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.LoadCFromA();
            builder.LoadAImmediate(BackgroundTileMapWidth);
            builder.SubtractAFromC();
            builder.StoreA(Stream.StreamTargetColumnScratch);
            EmitBackgroundTileAddressToHl(targetRowAddress);
        }

        // Leading blanks (before).
        builder.LoadA(Stream.StreamSourceColumnScratch);
        builder.OrAFromA();
        builder.JumpRelative(0x28, afterBefore); // JR Z
        EmitWriteShownOnceSegment(() => EmitWriteBlankLoop());
        builder.Label(afterBefore);

        // Source tiles (run).
        builder.LoadA(Stream.StreamColumnsRemaining);
        builder.OrAFromA();
        builder.JumpRelative(0x28, afterRun); // JR Z
        builder.PopDe(); // source pointer
        EmitWriteShownOnceSegment(() => EmitWriteShownOnceTileLoop(bankedMap));
        builder.Label(afterRun);

        // Trailing blanks (after).
        builder.LoadA(Ext.StreamLogicalSourceColumnHigh);
        builder.OrAFromA();
        builder.JumpRelative(0x28, done); // JR Z
        EmitWriteShownOnceSegment(() => EmitWriteBlankLoop());
        builder.Label(done);
    }

    // Writes A (1..21) contiguous cells to HL, wrapping HL back by 32 bytes (to column 0 of the same 32-column tilemap
    // row) if it reaches or crosses column 32. Stream.StreamTargetColumnScratch holds the remaining tiles before column 32
    // (1..32) and is updated accordingly. Preserves DE into `emitSegment`, which writes C cells to HL (advancing HL, and
    // DE for source tiles).
    private void EmitWriteShownOnceSegment(Action emitSegment)
    {
        if (StagesUnpackedRows)
        {
            // A slot's tiles lie one after the other.
            builder.LoadCFromA();
            emitSegment();
            return;
        }

        var wrapsMid = builder.CreateLabel("shown_once_seg_wraps");
        var exactWrap = builder.CreateLabel("shown_once_seg_exact");
        var done = builder.CreateLabel("shown_once_seg_done");
        builder.LoadBFromA(); // B = count (1..21)
        builder.LoadA(Stream.StreamTargetColumnScratch); // A = tilWrap (1..32)
        builder.CompareB();
        builder.JumpRelative(0x38, wrapsMid); // JR C: tilWrap < B -> wraps mid-segment
        builder.SubtractB();
        builder.JumpRelative(0x28, exactWrap); // JR Z: tilWrap == B -> ends at col 32
        builder.StoreA(Stream.StreamTargetColumnScratch); // tilWrap - B (1..31)
        builder.Emit(0x48); // LD C,B
        emitSegment();
        builder.JumpRelative(0x18, done); // JR

        builder.Label(exactWrap);
        builder.LoadAImmediate(BackgroundTileMapWidth);
        builder.StoreA(Stream.StreamTargetColumnScratch);
        builder.Emit(0x48); // LD C,B
        emitSegment();
        EmitRewindTilemapRowHl();
        builder.JumpRelative(0x18, done); // JR

        builder.Label(wrapsMid);
        builder.LoadCFromA(); // C = first segment count = tilWrap
        builder.LoadAFromB();
        builder.SubtractAFromC();
        builder.LoadBFromA(); // B = second segment count = count - tilWrap
        builder.LoadAImmediate(BackgroundTileMapWidth);
        builder.SubtractB();
        builder.StoreA(Stream.StreamTargetColumnScratch); // next tilWrap = 32 - second
        builder.PushBc();
        emitSegment();
        builder.PopBc();
        EmitRewindTilemapRowHl();
        builder.Emit(0x48); // LD C,B
        emitSegment();
        builder.Label(done);
    }

    // Rewinds HL by 32 bytes after writing column 31 of a 32-column tilemap row, landing on column 0 of the same row.
    // Keeps BC and DE; changes A.
    private void EmitRewindTilemapRowHl()
    {
        var ok = builder.CreateLabel("shown_once_rewind_ok");
        builder.LoadAFromL();
        builder.SubtractAImmediate(BackgroundTileMapWidth);
        builder.LoadLFromA();
        builder.JumpRelative(0x30, ok); // JR NC
        builder.Emit(0x25); // DEC H
        builder.Label(ok);
    }

    // Writes C blank tiles (0) to HL.
    private void EmitWriteBlankLoop()
    {
        var loop = builder.CreateLabel("shown_once_blank_loop");
        builder.XorA();
        builder.Label(loop);
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, loop); // JR NZ
    }

    // Copies C tiles from DE to HL without wrapping the source row.
    private void EmitWriteShownOnceTileLoop(GameBoyBankedLocation? bankedMap)
    {
        if (bankedMap is not null)
        {
            builder.Emit(0x06, 0xFF); // LD B,255: never wraps within <= 21 tiles
            builder.LoadAImmediate(0xFF);
            builder.JumpAbsolute(0xCD, BankedMapRowCopyLabel); // CALL nn
            return;
        }

        var loop = builder.CreateLabel("shown_once_tile_loop");
        builder.Label(loop);
        builder.Emit(0x1A); // LD A,(DE)
        builder.StoreAToHlIncrement(); // LD (HL+),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, loop); // JR NZ
    }

    // GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast on its slowest path: LD A,(nn), CP n, JP C and JP NZ falling
    // through, LD A,(nn), CP n and the JP NC taken.
    private const int OutsideSceneTestTCycles = WramAccessTCycles + 8 + 12 + 12 + WramAccessTCycles + 8 + 16;

    // The test against the active scene: the word into HL (two LD A,(nn) and LD r,A), the CALL, camera_active_world_outside
    // (up to six LD A,(nn), sixteen one-byte instructions, two JR not taken, and the RET) and the JP C taken.
    private const int ActiveOutsideTestTCycles = 2 * (WramAccessTCycles + 4) + 24 + 6 * WramAccessTCycles + 16 * 4 + 2 * 8 + 16 + 16;

    // GameBoySceneShownOnce.EmitJumpIfActiveSceneShowsOnce (LD A,(nn), OR A, JP Z) plus the JP past the other row.
    private const int ActiveSceneRepeatTestTCycles = WramAccessTCycles + 4 + 16 + 16;

    // A committed column over a scene the screen shows once: the outside test, then the world's column and the jump
    // past the blank one, or the blank column (LD A,(nn), LD C,A, its count and LD B,A, the tile address, then per row LD (HL),n 12,
    // the step 24 and DEC B/JR NZ 16, and a page carry's 8 more once every eight rows).
    private int NarrowSceneColumnTCycleBound(GameBoyCameraConfig config, GameBoySceneShownOnce scene)
    {
        int? constant = BlanksRowsPastScene ? VisibleScreenTileHeight + 1 : ConstantColumnRows;
        var rows = constant ?? VisibleScreenTileHeight + 1;
        var blank = WramAccessTCycles + 4 + BackgroundTileAddressTCycles + (constant is null ? WramAccessTCycles : 8) + 4 + rows * 52 + (rows / 8 + 1) * 8;
        return (scene.Width is null ? ActiveOutsideTestTCycles : OutsideSceneTestTCycles)
               + Math.Max(VisibleWorldStreamColumnTCycleBound(config) + 16, blank);
    }

    // camera_shown_once_row's cycles past the row pointer: call/return & target row scratch (72), width & signed column
    // load (52, +116 active for EmitActiveWorldWidthToDe and OriginTileX subtraction), splitting ResidentColumns into
    // before/run/after and computing the source pointer (336, +48 active), one tilemap address lookup
    // (60 + BackgroundTileAddressTCycles), up to three segment checks/headers with at most one column-32 HL-=32 wrap
    // (396), and ResidentColumns (21) tiles at 40 T-cycles each (blanks take 24; banked rows add at most 2 calls to
    // BankedMapRowCopyLabel at 340 each).
    private static int ShownOnceRowTCycleBound(bool banked, GameBoySceneShownOnce scene) =>
        BackgroundTileAddressTCycles
        + 916 + (scene.Width is null ? 164 : 0)
        + ResidentColumns * 40
        + (banked ? 2 * 340 : 0);

    // The source column's high byte a crossing queues: a word's over a scene wider than 255 columns or one the screen
    // shows once.
    private ushort? QueuedSourceHigh(ushort sourceColumnAddress) =>
        ColumnWord(SetupCamera())
            ? sourceColumnAddress == Cam.RightSourceColumn ? Ext.RightSourceColumnHigh : Ext.LeftSourceColumnHigh
            : null;
}
