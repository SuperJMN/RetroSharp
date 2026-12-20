namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

internal sealed partial class Portable2DGameBoyTileChanges
{
    private const string CollectVramLabel = "collect_vram";
    private const string CollectCursorLabel = "collect_cursor";
    private const string CollectCursorNextLabel = "collect_cursor_next";

    private WorldCollectiblePlan? collectPlan;
    private Z80FamilyCollectibles? collectibleEmitter;
    private Z80FamilyColumnLists? columnListEmitter;
    private Z80FamilyRowLists? rowListEmitter;

    /// <summary>Whether the program collects tiles with Scene.Collect, so the collectible runtime is emitted.</summary>
    internal bool CollectsTiles => background.CollectsTiles;

    private WorldCollectiblePlan CollectPlan => collectPlan ??= BuildCollectPlan();

    private WorldCollectiblePlan BuildCollectPlan()
    {
        var sources = new List<WorldCollectibleSource>();
        if (CollectsTiles)
        {
            foreach (var map in setup.Maps)
            {
                if (background.Map(map.RuntimeId).Collectibles is not { } collectibles)
                {
                    continue;
                }

                sources.Add(new WorldCollectibleSource(map.RuntimeId, collectibles, (column, row) => map.TileIds[row * map.Width + column]));
            }
        }

        return WorldCollectiblePlan.Create(sources, RedrawTarget, tileChangeProgram.EachOnce());
    }

    // The shared collectible emission (ADR 0016 D3.2), over the tile-change emitter and the Game Boy's primitives.
    private Z80FamilyCollectibles Collectibles =>
        collectibleEmitter ??= new Z80FamilyCollectibles(TileChanges, CollectPlan, background.CollectibleCodes);

    // The shared column edge-list emission (ADR 0016 D3.2), over the Game Boy's primitives and the tile-change and
    // collectible emitters; when the camera streams rows, each column's list also updates the queued rows' lists.
    private Z80FamilyColumnLists ColumnLists =>
        columnListEmitter ??= new(Primitives, TileChanges, CollectsTiles ? Collectibles : null, SetsTiles, Primitives, rows: CollectStreamsRows ? RowLists : null);

    // The shared row edge-list emission (ADR 0016 D3.2), over the Game Boy's primitives and the tile-change and
    // collectible emitters.
    private Z80FamilyRowLists RowLists =>
        rowListEmitter ??= new(Primitives, TileChanges, CollectsTiles ? Collectibles : null, SetsTiles);

    private GameBoyTileChangePrimitives Primitives => new(this);

    // The shared redraw queue (ADR 0016 D3.2), over the Game Boy's primitives and the collectible plan.
    private Z80FamilyRedrawQueue RedrawQueue => new(Primitives, CollectPlan);

    // The upper bound, in T-cycles, of the queue's drain once admitted: its setup and every entry's
    // validation and write; under a camera that streams rows each entry also checks its row (#1503).
    internal static int CollectDrainWriteTCycles(bool streamsRows) => streamsRows ? 200 : 136;

    // The drain's own setup before it reads the entries: the mode test (LD A,(nn); OR A; JR NZ) before the writes.
    private const int CollectDrainHoldsTestTCycles = 16 + 4 + 12;

    internal void EmitStartup(GameBoyLoweringContext context)
    {
        AttachLoweringContext(context);
        if (!ChangesTiles)
        {
            return;
        }

        EmitClearCollectibleState();
        Primitives.EmitBootCameraState();
    }

    internal void EmitClearCollectibleState()
    {
        var primitives = Primitives;
        var rowLists = CollectStreamsRows;
        Z80FamilyRedrawQueue.EmitClear(
            Builder,
            primitives.QueueState(rowLists),
            SetsTiles ? ram.TileChanges!.Count : null,
            CollectsTiles ? primitives.CollectibleState : null);
        Z80FamilyColumnLists.EmitClear(Builder, primitives.ColumnListState);
        if (rowLists)
        {
            Z80FamilyRowLists.EmitClear(Builder, primitives.RowListState, (byte)Portable2DGameBoyRam.CollectiblesBlock.FreeEdgeList);
        }
    }

    // The rows the static startup tilemap holds from the map: at most the tilemap rows below the map's first row.
    private int StaticCollectRows() =>
        CameraSetup.SingleWorldHeight is { } height
            ? Math.Min(height, BackgroundTileMapWidth - StaticCollectStreamY())
            : 0;

    // The first tilemap row the static startup tilemap holds the map on: its StreamY less the image row the tilemap
    // starts at.
    private int StaticCollectStreamY() =>
        (!HasMultiMap && setup.Maps.Count == 1 ? setup.Maps[0].StreamY : CameraSetup.MapRowPadding)
        - background.Start.ImageRow;

    // Camera setup calls this once the camera's mode, streamed rows and width are settled.
    internal void EmitCollectibleCameraInit(bool streams, int columnRows, int mapWidth) =>
        Primitives.EmitCameraState(Builder, streams, columnRows, mapWidth);

    // An activated world resets its collectible camera state to the composite map's streaming geometry before
    // transfers publish its initial tilemap.
    internal void EmitActivationCollectibleCameraState()
    {
        if (!ChangesTiles || !camera.Streaming.UsesCamera || CameraSetup.MultiMap is not { } multiMap)
        {
            return;
        }

        var plan = camera.CreateCameraStreamPlan(multiMap.CompositeWidth, 0, multiMap.CompositeHeight);
        var streams = plan.CanStreamColumns || camera.HasShownOnceScene;
        Primitives.EmitCameraState(
            Builder,
            streams,
            streams ? plan.CameraColumnRows : Math.Min(multiMap.CompositeHeight, BackgroundTileMapWidth),
            multiMap.CompositeWidth);
    }

    internal void EmitCollectWorldTiles(SdkCollectWorldTilesCall operation) =>
        Collectibles.EmitCollect(operation);

    internal void EmitCollectibleDrainCall()
    {
        if (ChangesTiles)
        {
            Z80FamilyRedrawQueue.EmitDrainCall(Builder);
        }
    }

    internal void EmitCollectibleEdgeList(ushort targetAddress, ushort sourceAddress, ushort? sourceHighAddress)
    {
        if (ChangesTiles)
        {
            ColumnLists.EmitQueued(targetAddress, sourceAddress, sourceHighAddress);
        }
    }

    internal void EmitCollectibleEdgeFree(ushort sourceAddress, ushort? sourceHighAddress)
    {
        if (CollectPlan.PatchesQueuedColumnsFor(ChangesTiles))
        {
            ColumnLists.EmitPackedCommitted(sourceAddress, sourceHighAddress);
        }
    }

    internal void EmitCollectiblePatchSlots()
    {
        if (CollectPlan.PatchesQueuedColumnsFor(ChangesTiles))
        {
            ColumnLists.EmitPatch();
        }
    }

    internal void EmitCollectibleRedrawColumns(int count, Action? targetOfSource) =>
        ColumnLists.EmitRedrawColumns(count, targetOfSource: targetOfSource);

    internal void EmitCollectibleRoutines()
    {
        if (CollectsTiles)
        {
            Collectibles.EmitRoutines();
        }

        ColumnLists.EmitCollectFillRoutines();
        RedrawQueue.EmitEnqueueRoutine(ColumnLists, CollectStreamsRows ? RowLists : null);
        Primitives.EmitVramRoutine();
        Primitives.EmitCursorRoutine();
        ColumnLists.EmitListRoutines(camera.RestartsCamera);
        RedrawQueue.EmitDrainRoutine();
        ColumnLists.EmitPackedRoutines();
        if (SetsTiles)
        {
            TileChanges.EmitRoutines(Collectibles.KindFixup);
            ColumnLists.EmitRoomRoutine(
                SetTileRoomLabel, CollectPlan.MaxColumnTiles + ColumnChangedTiles, Primitives.EmitRoomPrelude);
            ColumnLists.EmitChangeFillRoutines();
        }

        if (CollectStreamsRows)
        {
            RowLists.EmitRoutines(camera.StagedSlots is not null);
        }
    }

    // Over an active world narrower than the columns the cursors hold, a repeating world's columns appear more than
    // once on screen (#1786).
    private WorldRedrawCopies? CollectColumnCopyPlan => camera.CameraWalksActiveWorld && CameraSetup.MultiMap is { } multiMap
        ? WorldRedrawCopies.Of(
            multiMap.Maps.Select(world => (world.Width, world.RepeatsHorizontally)),
            ResidentColumns)
        : null;

    private bool CursorsHoldCopies => CollectColumnCopyPlan is not null;

    private int CollectColumnCopies => CollectColumnCopyPlan?.Places ?? 1;

    // A world wider than 255 columns, or a scene shown once whose cursors walk outside the world (#1714), keeps a
    // 16-bit column cursor.
    internal bool CollectWideCursor => camera.HasShownOnceScene ||
        (CameraSetup.MultiMap?.CompositeWidth ?? CameraSetup.SingleWorldWidth ?? 0) > byte.MaxValue;

    private sealed partial class GameBoyTileChangePrimitives
    {
        public void EmitResidentPlaceToHl()
        {
            var builder = owner.Builder;
            var cameraLabel = builder.CreateLabel("collect_enqueue_camera");
            var place = builder.CreateLabel("collect_enqueue_place");
            builder.LoadA(Col.Mode);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, cameraLabel); // JR NZ
            builder.LoadA(Col.StreamRows);
            builder.LoadBFromA();
            builder.LoadAFromE();
            builder.CompareB();
            builder.Emit(0xD0); // RET NC: a row the background does not hold
            builder.LoadAFromH();
            builder.Emit(0xB7); // OR A
            builder.Emit(0xC0); // RET NZ
            builder.LoadAFromL();
            builder.CompareImmediate(BackgroundTileMapWidth);
            builder.Emit(0xD0); // RET NC
            owner.camera.EmitWorldColumnToImageColumn();
            builder.StoreA(Col.TargetColumn);
            if (owner.HasMultiMap)
            {
                var activation = owner.ram.WorldActivation.Required();
                builder.LoadA(activation.StreamY);
                if (owner.camera is { CameraStartRowInRam: true, CameraStartImageHoldsStartRow: true })
                {
                    owner.camera.EmitLessActiveStart(activation.StartRow);
                }
            }
            else
            {
                builder.LoadAImmediate(owner.StaticCollectStreamY());
            }

            builder.Emit(0x83); // ADD A,E
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.LoadEFromA();
            builder.JumpRelative(0x18, place); // JR

            builder.Label(cameraLabel);
            if (owner.CollectRowPadding != 0)
            {
                builder.LoadAFromE();
                builder.AddAImmediate(owner.CollectRowPadding);
                builder.LoadEFromA();
            }

            if (owner.CollectStreamsRows || owner.camera.BlanksRowsPastScene)
            {
                builder.LoadA(owner.camera.ColumnFirstSourceRowAddress);
                builder.LoadBFromA();
                builder.LoadAFromE();
                builder.SubtractB();
                builder.LoadEFromA();
            }

            builder.LoadA(owner.camera.ColumnRowCountAddress);
            builder.LoadBFromA();
            builder.LoadAFromE();
            builder.CompareB();
            builder.Emit(0xD0); // RET NC: a row the background does not hold
            if (owner.CursorsHoldCopies)
            {
                EmitEveryCopyPlace();
            }
            else
            {
                builder.LoadA(Col.SourceLow);
                builder.LoadLFromA();
                builder.LoadA(Col.SourceHigh);
                builder.LoadHFromA();
                builder.JumpAbsolute(0xCD, CollectCursorLabel); // CALL
                builder.Emit(0xD8); // RET C: the background does not hold its column
                builder.StoreA(Col.TargetColumn);
                builder.LoadA(owner.camera.ColumnFirstTilemapRowAddress);
                builder.Emit(0x83); // ADD A,E
                builder.AndImmediate(BackgroundTileMapWidth - 1);
                builder.LoadEFromA();
            }

            builder.Label(place);
            builder.JumpAbsolute(0xCD, CollectVramLabel); // CALL
        }

        private void EmitEveryCopyPlace()
        {
            var builder = owner.Builder;
            var copy = builder.CreateLabel("collect_enqueue_copy");
            builder.LoadA(owner.camera.ColumnFirstTilemapRowAddress);
            builder.Emit(0x83); // ADD A,E
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.LoadEFromA();
            builder.LoadA(Col.SourceLow);
            builder.LoadLFromA();
            builder.LoadA(Col.SourceHigh);
            builder.LoadHFromA();
            builder.JumpAbsolute(0xCD, CollectCursorLabel); // CALL
            builder.Emit(0xD8); // RET C: the background does not hold its column
            builder.Label(copy);
            builder.StoreA(Col.TargetColumn);
            builder.PushHl();
            builder.JumpAbsolute(0xCD, CollectVramLabel); // CALL
            builder.PushDe();
            builder.JumpAbsolute(0xCD, Z80FamilyRedrawQueue.AppendLabel); // CALL
            builder.PopDe();
            builder.PopHl();
            builder.JumpAbsolute(0xCD, CollectCursorNextLabel); // CALL
            builder.JumpRelative(0x30, copy); // JR NC
            builder.Emit(0xC9); // RET
        }

        internal void EmitBootCameraState()
        {
            var builder = owner.Builder;
            builder.LoadAImmediate(owner.StaticCollectRows());
            builder.StoreA(Col.StreamRows);
        }

        internal void EmitCameraState(IZ80FamilyCodeBuilder target, bool streamsColumns, int streamRows, int mapWidth)
        {
            target.LoadAImmediate(streamsColumns ? 1 : 0);
            target.StoreA(Col.Mode);
            target.LoadAImmediate(streamRows);
            target.StoreA(Col.StreamRows);
            target.LoadAImmediate(mapWidth & 0xFF);
            target.StoreA(Col.MapWidthLow);
            target.LoadAImmediate(mapWidth >> 8);
            target.StoreA(Col.MapWidthHigh);
        }

        internal void EmitRoomPrelude(string noRoom)
        {
            var builder = owner.Builder;
            builder.LoadA(Col.Mode);
            builder.Emit(0xB7); // OR A: clears carry
            builder.Emit(0xC8); // RET Z: no camera streams columns
        }

        internal void EmitVramRoutine()
        {
            var builder = owner.Builder;
            builder.Label(CollectVramLabel);
            builder.Emit(0x6B); // LD L,E
            builder.LoadHImmediate(0);
            for (var shift = 0; shift < 5; shift++)
            {
                builder.Emit(0x29); // ADD HL,HL
            }

            builder.LoadA(Col.TargetColumn);
            builder.Emit(0xB5); // OR L
            builder.LoadLFromA();
            builder.LoadAFromH();
            builder.AddAImmediate(0x98);
            builder.LoadHFromA();
            builder.Emit(0xC9); // RET
        }

        private ushort WrapWidthLow => owner.camera.CameraWalksActiveWorld ? owner.ram.WorldActivation.Required().WidthLow : Col.MapWidthLow;

        private ushort WrapWidthHigh => owner.camera.CameraWalksActiveWorld ? owner.ram.WorldActivation.Required().WidthHigh : Col.MapWidthHigh;

        private void EmitWrappedCursorDistance(string positive)
        {
            var cam = owner.ram.Camera.Required();
            var ext = owner.ram.ExtendedCameraStreaming.Required();
            var builder = owner.Builder;
            var narrow = builder.CreateLabel("collect_cursor_narrow");
            var subtracted = builder.CreateLabel("collect_cursor_subtracted");

            builder.LoadA(Col.MapWidthHigh);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x28, narrow); // JR Z
            builder.LoadA(cam.RightSourceColumn);
            builder.Emit(0x95); // SUB L
            builder.LoadLFromA();
            builder.LoadA(ext.RightSourceColumnHigh);
            builder.Emit(0x9C); // SBC A,H
            builder.JumpRelative(0x18, subtracted);
            builder.Label(narrow);
            builder.LoadA(cam.RightSourceColumn);
            builder.Emit(0x95); // SUB L
            builder.LoadLFromA();
            builder.LoadAImmediate(0); // keeps the borrow
            builder.Emit(0x9C); // SBC A,H

            builder.Label(subtracted);
            builder.LoadHFromA();
            builder.Emit(0x2B); // DEC HL
            builder.Emit(0xCB, 0x7C); // BIT 7,H
            builder.JumpRelative(0x28, positive); // JR Z
            EmitAddWrapWidth();
        }

        private void EmitAddWrapWidth()
        {
            var builder = owner.Builder;
            builder.LoadA(WrapWidthLow);
            builder.Emit(0x85); // ADD A,L
            builder.LoadLFromA();
            builder.LoadA(WrapWidthHigh);
            builder.Emit(0x8C); // ADC A,H
            builder.LoadHFromA();
        }

        // collect_cursor: HL = a world column. When the camera's cursors hold it, returns its tilemap column in A with
        // carry clear and its distance before the right cursor (less one) in L; else carry set.
        // Over a scene shown once (#1714), the cursors hold world columns that never wrap, so a column right of the
        // right cursor's, negative here, is not held. Over scenes that activate, one that repeats counts it round its
        // width, as its cursors do (#3596).
        internal void EmitCursorRoutine()
        {
            var cam = owner.ram.Camera.Required();
            var ext = owner.ram.ExtendedCameraStreaming.Required();
            var builder = owner.Builder;
            var positive = builder.CreateLabel("collect_cursor_positive");
            var outside = builder.CreateLabel("collect_cursor_outside");
            builder.Label(CollectCursorLabel);
            if (owner.camera.HasShownOnceScene)
            {
                builder.LoadA(cam.RightSourceColumn);
                builder.Emit(0x95); // SUB L
                builder.LoadLFromA();
                builder.LoadA(ext.RightSourceColumnHigh);
                builder.Emit(0x9C); // SBC A,H
                builder.LoadHFromA();
                builder.Emit(0x2B); // DEC HL
                if (owner.camera.ActivatesSceneThatRepeats)
                {
                    builder.Emit(0xCB, 0x7C); // BIT 7,H
                    builder.JumpRelative(0x28, positive); // JR Z
                    owner.camera.EmitJumpIfActiveSceneShowsOnce(outside);
                    EmitAddWrapWidth();
                }
            }
            else
            {
                EmitWrappedCursorDistance(positive);
            }

            builder.Label(positive);
            builder.LoadAFromH();
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, outside); // JR NZ
            builder.LoadAFromL();
            builder.CompareImmediate(owner.ResidentColumns);
            builder.JumpRelative(0x30, outside); // JR NC
            EmitScreenColumn();
            builder.Label(outside);
            builder.Emit(0x37); // SCF
            builder.Emit(0xC9); // RET
            EmitCursorNextRoutine();
        }

        // collect_cursor_next, over an active world narrower than the columns the cursors hold (#1786): L = how many
        // columns a place of a column lies before the right cursor's, less one, below ResidentColumns. The column's
        // next place lies a world's width further: carry set when the screen does not show it, else L = that count and
        // A = its tilemap column. A world is active while a write is queued, so its width is not 0. Keeps C and E.
        private void EmitCursorNextRoutine()
        {
            if (!owner.CursorsHoldCopies)
            {
                return;
            }

            var activation = owner.ram.WorldActivation.Required();
            var builder = owner.Builder;
            builder.Label(CollectCursorNextLabel);
            builder.LoadA(activation.WidthHigh);
            builder.Emit(0xB7); // OR A
            builder.Emit(0x37); // SCF
            builder.Emit(0xC0); // RET NZ: a world 256 columns wide or wider
            if (owner.camera.ActivatesSceneShownOnce)
            {
                builder.LoadA(activation.RepeatsHorizontally);
                builder.Emit(0xB7); // OR A
                builder.Emit(0x37); // SCF
                builder.Emit(0xC8); // RET Z: a world the screen shows once has no other place (#3596, #3901)
            }

            builder.LoadA(activation.WidthLow);

            builder.Emit(0x85); // ADD A,L
            builder.Emit(0xD8); // RET C
            builder.LoadLFromA();
            var screen = builder.CreateLabel("collect_cursor_next_screen");
            builder.CompareImmediate(owner.ResidentColumns);
            builder.JumpRelative(0x38, screen); // JR C
            builder.Emit(0x37); // SCF: past the screen
            builder.Emit(0xC9); // RET
            builder.Label(screen);
            EmitScreenColumn();
        }

        // A = how many columns the cell's column lies before the right cursor's, less one, below ResidentColumns:
        // its tilemap column, with carry clear.
        private void EmitScreenColumn()
        {
            var builder = owner.Builder;
            builder.LoadBFromA();
            builder.LoadA(owner.ram.Camera.Required().RightBackgroundColumn);
            builder.DecrementA();
            builder.SubtractB();
            builder.AndImmediate(BackgroundTileMapWidth - 1); // clears carry
            builder.Emit(0xC9); // RET
        }
    }
}
