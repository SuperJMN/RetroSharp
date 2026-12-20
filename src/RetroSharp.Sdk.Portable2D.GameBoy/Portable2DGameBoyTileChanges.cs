namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// SetTile on the Game Boy (#1502). The program keeps its changes in a list of
/// <see cref="WorldTileChanges.Capacity"/> entries in WRAM (<c>Portable2DGameBoyRam.TileChanges</c>),
/// each an authored cell and the number of the tile it shows, and shares the queue, the edge lists and the scratch
/// of Scene.Collect (<c>Portable2DGameBoyRam.Collectibles</c>). Each world whose tilesets name the
/// program's tiles gets one ROM table: whether it has each tile, then each tile's picture, cell by cell, row by
/// row, as the tileset draws it, whether the map places it or not. One table gives every tile's flags byte.
/// <see cref="Z80FamilyTileChanges"/> emits the tables and the routines that read and change the list once for the
/// Z80 family (ADR 0016 D3.2); this lowering supplies Game Boy's primitives and the redraw behind the boundary.
///
/// A change redraws the cell's 8x8 tiles through Scene.Collect's enqueue: the edge list of a column the camera has
/// queued and not committed, else the queue the next frame wait writes behind the camera's LY guard, else nothing
/// for a cell the background does not hold. When the camera queues a column, its edge list also gets the changed
/// cells of that column, after its collected ones, so a changed cell stays changed as the camera scrolls away and
/// back. A change that does not fit the queue, the list or its column's room this frame changes nothing and
/// answers false.
///
/// A query reads the change list only while it holds a change: the world and camera box queries and the rows of
/// Scene.TouchTiles test the count, then whether a change lies under the box, and only then answer the box from its
/// parts (#4127): the runs of columns between its changed cells through world_box, and each changed cell from its
/// change; a camera box whose columns count round the scene's reads its probes one at a time.
/// Scene.TileKindAt, Scene.TileFlagsAt and Scene.Collect's probes read a changed cell from its change.
/// Activating a world clears the list.
/// </summary>
internal sealed partial class Portable2DGameBoyTileChanges
{
    private const int BackgroundTileMapWidth = 32;
    private const int VisibleScreenTileHeight = 18;
    private const string SetTileRoomLabel = "settile_room";
    private const string BoxWalkLabel = "world_box";

    private readonly GameBoyTileChangeSetup setup;
    private readonly SdkTileChangeProgram tileChangeProgram;
    private readonly Portable2DGameBoyRam ram;
    private readonly Portable2DGameBoyCamera camera;
    private readonly Portable2DGameBoyBackgroundSetup background;
    private Portable2DGameBoyCollision? collision;
    private GameBoyLoweringContext? loweringContext;
    private IReadOnlyList<WorldTileFlags>? setTileFlags;
    private WorldTileChangePlan? changePlan;
    private Z80FamilyTileChanges? tileChanges;

    internal Portable2DGameBoyTileChanges(
        GameBoyTileChangeSetup setup,
        SdkTileChangeProgram tileChangeProgram,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera camera,
        Portable2DGameBoyBackgroundSetup background)
    {
        this.tileChangeProgram = tileChangeProgram;
        this.background = background;
        this.setup = setup;
        this.ram = ram;
        this.camera = camera;
        ram.ReserveTileChanges(setup.Ram, ChangesTiles, SetsTiles, CollectStreamsRows);
    }

    internal void AttachCollision(Portable2DGameBoyCollision value) => collision = value;

    internal void AttachLoweringContext(GameBoyLoweringContext context) => loweringContext = context;

    private GameBoyLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2DGameBoyTileChanges was asked to emit before a lowering context was attached.");

    private IZ80FamilyCodeBuilder Builder => Context.Builder;

    private GameBoyCameraSetupContext CameraSetup => camera.Setup;

    private bool HasMultiMap => CameraSetup.MultiMap is not null;

    /// <summary>Whether the program changes tiles with SetTile, so the change runtime is emitted.</summary>
    internal bool SetsTiles => background.SetsTiles;

    /// <summary>The number of distinct SetTile names in the program.</summary>
    internal int SetTileCount => background.SetTileNames.Count;

    /// <summary>The RAM bytes Scene.Collect's bits take, or null when the program never collects.</summary>
    internal int? CollectibleStateBytes => CollectsTiles
        ? WorldCollectibles.StateBytesOf(setup.Maps.Select(map => background.Map(map.RuntimeId).Collectibles))
        : null;

    /// <summary>Whether the program changes world tiles at run time, so the shared queue and edge lists are emitted.</summary>
    internal bool ChangesTiles => camera.ChangesTiles;

    internal bool HasTileChangeMaps => SetsTiles && ChangePlan.Worlds.Count != 0;

    internal bool ReadsChangedCells => SetsTiles && TileChanges.ReadsChangedCells;

    internal string? KindFixupLabel => CollectsTiles ? Collectibles.KindFixup : null;

    internal void EmitJumpUnlessChangeOnRows(int heightLess1, string none) =>
        TileChanges.EmitJumpUnlessChangeOnRows(heightLess1, none);

    internal void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap) =>
        TileChanges.EmitJumpUnlessRangeOverlapsChangeColumns(none, overlap);

    internal void EmitLocateAndFlagRoutines()
    {
        TileChanges.EmitLocateRoutine();
        TileChanges.EmitWorldFlagsRoutine();
    }

    private IReadOnlyList<WorldTileFlags> SetTileFlags => setTileFlags ??= SetsTiles
        ? WorldTileChanges.ProgramFlags(
            background.SetTileNames,
            setup.Maps.Select(map => (HasMultiMap ? map.Name! : "scene", background.Map(map.RuntimeId).TileChanges)),
            tileChangeProgram.EachOnce())
        : [];

    private WorldTileChangePlan ChangePlan => changePlan ??= BuildChangePlan();

    // Whether the program's camera may stream columns, so a column's changed cells go into the column it stages.
    private bool ChangesStreamWithColumns => camera.Streaming.StreamsColumns;

    // The changed 8x8 tiles a streamed column's list keeps room for: one in each row a staged column holds at most.
    // Either camera builds a streamed column or row in WRAM before the vertical blank and copies the edge's list into
    // it there (collect_patch_slots): the list costs the vertical blank nothing, so it holds every changed cell the
    // edge shows and no change is refused for those its column or row holds (#4712).
    private int ColumnChangedTiles => ValidateColumnChangedTiles(GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles);

    private static int ValidateColumnChangedTiles(int tiles) =>
        tiles <= Portable2DGameBoyRam.CollectiblesBlock.MaximumColumnPayloadTiles
            ? tiles
            : throw new InternalCompilerError(
                $"Game Boy streamed column payload ({tiles} tiles) exceeds the {Portable2DGameBoyRam.CollectiblesBlock.MaximumColumnPayloadTiles} reserved in Collectibles.EdgeListEntries.");

    private WorldTileChangePlan BuildChangePlan()
    {
        var sources = new List<WorldTileChangeSource>();
        if (SetsTiles)
        {
            _ = SetTileFlags;
            foreach (var map in setup.Maps)
            {
                if (background.Map(map.RuntimeId).TileChanges is not { } changes)
                {
                    continue;
                }

                sources.Add(new WorldTileChangeSource(map.RuntimeId, changes, map.TilePictures));
            }
        }

        return WorldTileChangePlan.Create(sources, RedrawTarget, tileChangeProgram.EachOnce(), background.SetTileNames);
    }

    // What the Game Boy redraws of a world whose tiles change, which the SetTile and Collect plans check. A streamed
    // column's list has room for its collected tiles and its changed ones, and a streamed row's holds each place of the
    // row's span at most; neither costs the vertical blank anything (#4712).
    // A world taller than the tilemap keeps its rows apart only by the camera's top source row, which the redraws of a
    // camera that streams no column do not follow: they put each world row in a tilemap row of its own.
    // The redraw queue stamps each write with the camera's position, and its 32-column tilemap holds the 21 columns the
    // cursors hold and, under a camera that streams rows, its 32 rows the 21 a camera holds with its staged slack.
    private WorldRedrawTarget RedrawTarget => new(
        "Game Boy",
        Portable2DGameBoyRam.CollectiblesBlock.QueueCapacity,
        Portable2DGameBoyRam.CollectiblesBlock.CollectedTilesPerColumn)
    {
        RepeatsVertically = CameraSetup.RepeatsWorldVertically,
        ColumnChangedTiles = ChangesStreamWithColumns ? ColumnChangedTiles : null,
        Row = CollectStreamsRows
            ? new WorldRedrawRow(CollectRowWindow)
            : null,
        PatchesQueuedColumns = camera.StagedSlots is not null,
        TallestWorld = CollectStreamsRows && CollectCameraMapWidth <= BackgroundTileMapWidth ? BackgroundTileMapWidth : null,
        TallestWorldUpToWidth = BackgroundTileMapWidth,
        ActivatesWorlds = HasMultiMap,
        ColumnRing = new WorldRedrawRing(RingPlan.Columns.RingCells, ResidentColumns),
        RowRing = CollectStreamsRows ? new WorldRedrawRing(RingPlan.Rows.RingCells, CollectResidentRows) : null,
        ColumnCopies = CollectColumnCopyPlan,
    };

    private SdkCameraStreamPlan RingPlan => Portable2DGameBoyCamera.RingPlan;

    private int ResidentColumns => Portable2DGameBoyCamera.ResidentColumns;

    // The shared emission of the queries (ADR 0016 D3.2), over the Game Boy's primitives.
    private Z80FamilyTileChanges TileChanges =>
        tileChanges ??= new Z80FamilyTileChanges(new GameBoyTileChangePrimitives(this), ChangePlan, SetTileFlags, background.SetTileNames.Count);

    /// <summary>SetTile: the pixel into the change scratch, the tile's number, then the change.</summary>
    internal void EmitSetWorldTile(SdkSetWorldTileCall operation) => TileChanges.EmitSetTile(operation);

    /// <summary>Reads a cell's current entry in the change list: its tile number plus 1, or 0 (#4074).</summary>
    internal void EmitReadWorldTileChange(SdkReadWorldTileChangeCall operation) => TileChanges.EmitReadTileChange(operation);

    // Scene.Aabb* read a world box at a word corner plus its offset: in a program that sets
    // tiles, settile_box answers while a change lies under the box, evaluating coordinates at most once.
    internal void EmitSetTileWorldBoxGuard(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, WorldTileFlags flags, bool hitTop, Action emitWorldBoxCall) =>
        TileChanges.EmitWorldBoxGuard(x, xOffset, y, yOffset, probes, flags, hitTop, emitWorldBoxCall);

    // Camera.Aabb* read a box at a screen X over a world Y.
    internal void EmitSetTileCameraBoxGuard(SdkWordExpression screenX, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, SdkAabbBoxCoordinates coordinates, WorldTileFlags flags, bool hitTop, Action emitWorldQuery)
    {
        if (!SetsTiles)
        {
            emitWorldQuery();
            return;
        }

        TileChanges.EmitCameraBoxGuard(screenX, y, yOffset, probes, flags, hitTop, coordinates, emitWorldQuery);
    }

    // Scene.TileFlagsAt in a program that sets tiles: while the list holds a change, settile_read answers the cell's
    // flags.
    internal void EmitSetTileFlagsGuard(SdkByteExpression worldX, SdkByteExpression worldY, Action emitWorldRead)
    {
        if (!SetsTiles)
        {
            emitWorldRead();
            return;
        }

        TileChanges.EmitFlagsGuard(worldX, worldY, emitWorldRead);
    }

    private sealed partial class GameBoyTileChangePrimitives(Portable2DGameBoyTileChanges owner)
        : IZ80FamilyTileChangePrimitives, IZ80FamilyRowListPrimitives, IZ80FamilyPackedColumnListPrimitives, IZ80FamilyRedrawQueuePrimitives
    {
        private Portable2DGameBoyRam.CollectiblesBlock Col => owner.ram.Collectibles.Required();

        private Portable2DGameBoyRam.CollectibleEdgeListsBlock EdgeLists => owner.ram.CollectibleEdgeLists.Required();

        private Portable2DGameBoyRam.CollectibleRowsBlock Rows => owner.ram.CollectibleRows.Required();

        private Portable2DGameBoyRam.TileChangesBlock Tc => owner.ram.TileChanges.Required();

        internal Z80FamilyCollectibleLayout CollectibleState => new(
            Col.XLow,
            Col.YLow,
            Col.KindBits,
            Col.Count,
            Col.Index,
            Col.End,
            Col.Bits,
            Portable2DGameBoyRam.CollectiblesBlock.BitBytes);

        internal Z80FamilyColumnListLayout ColumnListState => new(
            EdgeLists.EdgeList0,
            EdgeLists.EdgeList1,
            Portable2DGameBoyRam.CollectiblesBlock.EdgeListEntries,
            (byte)Portable2DGameBoyRam.CollectiblesBlock.FreeEdgeList,
            Col.EdgeListLow,
            Col.SourceLow,
            Col.TargetColumn,
            Col.Scratch,
            Col.Tile,
            Tc.SubColumn,
            Tc.CellRow,
            Tc.Left);

        internal Z80FamilyRowListLayout RowListState => new(
            Rows.RowList0,
            Rows.RowList1,
            Rows.ListLow,
            Rows.SourceRow,
            Rows.TargetRow,
            Rows.SpanLow,
            Rows.LocalColumn,
            Rows.LocalColumnHigh,
            Rows.Joined,
            Rows.Capacity,
            Rows.CountLow,
            Rows.AddressLow,
            Rows.TilesLow,
            Rows.SubRow);

        internal Z80FamilyRedrawQueueLayout QueueState(bool rows, int writesPerTile = 1) => rows
            ? new(Col.QueueCount, Rows.Queue, Portable2DGameBoyRam.CollectibleRowsBlock.QueueEntryBytes, Portable2DGameBoyRam.CollectiblesBlock.QueueCapacity, writesPerTile)
            : new(Col.QueueCount, Col.Queue, Portable2DGameBoyRam.CollectiblesBlock.QueueEntryBytes, Portable2DGameBoyRam.CollectiblesBlock.QueueCapacity, writesPerTile);

        public IZ80FamilyCodeBuilder Builder => owner.Builder;

        public Z80FamilyRedrawQueueLayout Queue => Layout.Queue;

        public int EdgeListRowPadding => owner.CollectRowPadding;

        public ushort? HoldsAllWhileZero => Col.Mode;

        public void EmitStampEntry()
        {
            var cam = owner.ram.Camera.Required();
            var builder = owner.Builder;
            builder.LoadA(cam.ScreenLeftColumn);
            if (owner.CollectStreamsRows)
            {
                builder.StoreAToHlIncrement();
                builder.LoadA(cam.TopSourceRow);
            }

            builder.StoreHlA();
        }

        public bool DrainsWhatFits => true;

        public void EmitWritesWithRoomToA() =>
            owner.Context.Hardware.EmitWritesWithRoomToA(
                CollectDrainHoldsTestTCycles,
                CollectDrainWriteTCycles(owner.CollectStreamsRows),
                Portable2DGameBoyRam.CollectiblesBlock.QueueCapacity);

        public Z80FamilyQueueStamp ColumnStamp => new(owner.ram.Camera.Required().ScreenLeftColumn);

        public Z80FamilyQueueStamp? RowStamp => owner.CollectStreamsRows ? new(owner.ram.Camera.Required().TopSourceRow) : null;

        public Z80FamilyTileChangeLayout Layout => owner.ram.TileChanges is { } tc
            ? new(
                tc.Count,
                tc.Entries,
                tc.Tile,
                tc.Column,
                tc.Row,
                tc.BoxLeft,
                tc.BoxRight,
                tc.BoxTop,
                tc.BoxBottom,
                tc.WidthLess1,
                tc.HeightLess1,
                tc.Mask,
                tc.Mode,
                tc.TilesLow,
                tc.XLow,
                tc.YLow,
                tc.CornerXLow,
                tc.CornerYLow,
                owner.ram.TileChangeBounds?.ChangeTopLow,
                Col.ColumnLow,
                Col.Row,
                tc.Parts,
                QueueState(owner.CollectStreamsRows, owner.CollectColumnCopies),
                owner.ram.WorldActivation?.ActiveWorld,
                owner.ram.WorldActivation?.PendingWorld)
            : new(
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                owner.ram.TileTouchXLow,
                owner.ram.TileTouchYLow,
                null,
                null,
                null,
                owner.ram.TileTouchLocatedColumnLow,
                owner.ram.TileTouchLocatedRow,
                null,
                null,
                owner.ram.WorldActivation?.ActiveWorld,
                owner.ram.WorldActivation?.PendingWorld);

        public bool QueriesReadFlags => (owner.collision?.ReadsFlags ?? false) || owner.CollectsTiles;

        public bool ReadsTileChanges => owner.tileChangeProgram.ReadsTileChanges;

        public bool AsksBoxQueries => owner.collision?.AsksBoxQueries ?? false;

        public bool WalksBoxRows => owner.collision?.ReadsKindRows ?? false;

        public Z80FamilyCollectibleLayout CollectibleLayout => CollectibleState;

        public string? RoomLabel => SetTileRoomLabel;

        public void EmitJumpWhenActiveWorldHeldOnce(string once)
        {
            var activation = owner.ram.WorldActivation.Required();
            var builder = owner.Builder;
            builder.LoadA(activation.WidthLow);
            builder.SubtractAImmediate(owner.ResidentColumns);
            builder.LoadA(activation.WidthHigh);
            builder.SbcAImmediate(0);
            builder.JumpRelative(0x30, once); // JR NC
            if (owner.camera.ActivatesSceneShownOnce)
            {
                owner.camera.EmitJumpIfActiveSceneShowsOnce(once);
            }
        }

        public Z80FamilyColumnListLayout Lists => ColumnListState;

        public ushort? WorldOriginColumnLow =>
            owner.HasMultiMap ? owner.ram.WorldActivation.Required().OriginTileXLow : null;

        public bool QueuesColumnsPastWorld => owner.camera.ShowsSceneOnce;

        public Z80FamilyQueuedEdges? QueuedColumns => owner.camera.QueuedEdges(column: true, owner.CollectWideCursor);

        public Z80FamilyRowListLayout RowLists => RowListState;

        public Z80FamilyQueuedEdges? QueuedRows => owner.camera.QueuedEdges(column: false, owner.CollectWideCursor);

        public int RowListTiles => Portable2DGameBoyRam.CollectibleRowsBlock.RowListEntries;

        public int ColumnListTiles => owner.CollectColumnListTiles;

        public int TilemapColumns => BackgroundTileMapWidth;

        public bool SpanCountsRound => owner.camera.CameraWalksActiveWorld && owner.camera.Streaming.RepeatsAnySceneHorizontally;

        public void EmitCountColumnRound()
        {
            owner.camera.EmitCallActiveWorldColumnFrom();
            if (!owner.camera.ActivatesSceneThatRepeats)
            {
                return;
            }

            var builder = owner.Builder;
            var shownOnce = builder.CreateLabel("collect_span_shown_once");
            var counted = builder.CreateLabel("collect_span_counted");
            owner.camera.EmitJumpIfActiveSceneShowsOnce(shownOnce);
            builder.JumpRelative(0x18, counted); // JR
            builder.Label(shownOnce);
            builder.Emit(0x16, 0x01); // LD D,1: 256 columns or more
            builder.Label(counted);
        }

        public void EmitTilemapAddressToHl() => owner.Builder.JumpAbsolute(0xCD, CollectVramLabel); // CALL

        public void EmitJumpWhenCursorsHoldColumn(string join)
        {
            var builder = owner.Builder;
            var noCursors = builder.CreateLabel("collect_enqueue_row_no_cursors");
            builder.LoadA(Col.Mode);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x28, noCursors); // JR Z: no cursors
            builder.LoadA(Col.SourceLow);
            builder.LoadLFromA();
            builder.LoadA(Col.SourceHigh);
            builder.LoadHFromA();
            builder.JumpAbsolute(0xCD, CollectCursorLabel); // CALL
            if (!owner.CursorsHoldCopies)
            {
                builder.JumpRelative(0x30, join); // JR NC
                builder.Label(noCursors);
                return;
            }

            var copy = builder.CreateLabel("collect_enqueue_row_copy");
            builder.JumpRelative(0x38, noCursors); // JR C
            builder.Label(copy);
            builder.PushHl();
            builder.JumpAbsolute(0xCD, join); // CALL
            builder.PopHl();
            builder.JumpAbsolute(0xCD, CollectCursorNextLabel); // CALL
            builder.JumpRelative(0x30, copy); // JR NC
            builder.Emit(0xC9); // RET
            builder.Label(noCursors);
        }

        public Z80FamilyPackedColumnSlots? PackedSlots => owner.camera.StagedSlots;

        public void EmitColumnPlaceToHl(ushort firstRow, int y, string skip)
        {
            if (owner.CollectStreamsRows || owner.camera.BlanksRowsPastScene)
            {
                EmitCollectColumnRowPlace(firstRow, y, skip);
                return;
            }

            var builder = owner.Builder;
            builder.LoadA(Col.StreamRows);
            builder.LoadBFromA();
            builder.LoadA(firstRow);
            if (y != 0)
            {
                builder.AddAImmediate(y);
            }

            builder.CompareB();
            builder.JumpRelative(0x30, skip); // JR NC: a row the column does not hold
            builder.LoadEFromA();
            builder.LoadA(owner.ram.Camera.Required().TopBackgroundRow);
            builder.Emit(0x83); // ADD A,E
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.LoadEFromA();
            builder.JumpAbsolute(0xCD, CollectVramLabel); // CALL
        }

        public void EmitTilemapWriteAtDe() => owner.Builder.Emit(0x12); // LD (DE),A

        public void EmitTilemapRowFromDe()
        {
            var builder = owner.Builder;
            builder.LoadAFromE();
            builder.Emit(0x07, 0x07, 0x07); // RLCA three times: the row's low three bits
            builder.AndImmediate(7);
            builder.LoadBFromA();
            builder.LoadAFromD();
            builder.SubtractAImmediate(0x98);
            builder.AddAFromA();
            builder.AddAFromA();
            builder.AddAFromA();
            builder.OrAFromB();
        }

        public void EmitTilemapColumnFromAddressLow() => owner.Builder.AndImmediate(BackgroundTileMapWidth - 1);

        public void EmitByteExpressionToA(SdkByteExpression expression) => owner.Context.Expressions.EmitByteExpressionToA(expression);

        public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) =>
            owner.Context.Expressions.EmitWordExpressionToA(expression, highByte);

        public void EmitWordExpressionToDe(SdkWordExpression expression, int offset = 0) =>
            owner.Context.Expressions.EmitWordExpressionToDe(expression, offset);

        public void EmitWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false) =>
            owner.Context.Expressions.EmitWordExpressionToHl(expression, offset, keepDe);

        public void EmitWorldBoxCorner(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset)
        {
            owner.Context.Expressions.EmitWordExpressionToDe(y, yOffset);
            owner.Context.Expressions.EmitWordExpressionToHl(x, xOffset, keepDe: true);
        }

        public void EmitWorldBoxXWithYInDe(SdkWordExpression x, int xOffset) =>
            owner.Context.Expressions.EmitWordExpressionToHl(x, xOffset, keepDe: true);

        public void EmitWorldBoxYFromDe()
        {
        }

        public void EmitJumpUnlessBelowWorldSize(bool rows, string outside)
        {
            var builder = owner.Builder;
            if (owner.HasMultiMap)
            {
                var activation = owner.ram.WorldActivation.Required();
                builder.LoadA(rows ? activation.HeightLow : activation.WidthLow);
                builder.LoadCFromA();
                builder.LoadA(rows ? activation.HeightHigh : activation.WidthHigh);
                builder.LoadBFromA();
                builder.LoadAFromL();
                builder.Emit(0x91); // SUB C
                builder.LoadAFromH();
                builder.SbcB();
            }
            else
            {
                var call = owner.CollectsTiles ? "Scene.Collect" : WorldTileChanges.Call;
                var at = owner.CollectsTiles
                    ? WorldRedrawTarget.CollectCall(owner.tileChangeProgram.EachOnce())
                    : WorldRedrawTarget.SetTileCall(owner.tileChangeProgram.EachOnce(), owner.background.SetTileNames);
                var bound = (rows ? owner.CameraSetup.SingleWorldHeight : owner.CameraSetup.SingleWorldWidth)
                    ?? throw WorldTileChanges.Worldless(call, at);
                builder.LoadAFromL();
                builder.SubtractAImmediate(bound & 0xFF);
                builder.LoadAFromH();
                builder.SbcAImmediate(bound >> 8);
            }

            builder.JumpRelative(0x30, outside); // JR NC
        }

        public void EmitWorldFlags()
        {
            var builder = owner.Builder;
            var outside = builder.CreateLabel("world_cell_flags_outside");
            builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.LocateLabel); // CALL
            builder.JumpRelative(0x38, outside); // JR C
            builder.LoadHlAbsolute(owner.ram.TileTouchLocatedColumnLow);
            Z80FamilyEdgeLists.EmitAddOriginToHl(builder, WorldOriginColumnLow);
            builder.Emit(0x54); // LD D,H
            builder.Emit(0x5D); // LD E,L
            builder.LoadA(owner.ram.TileTouchLocatedRow);
            builder.LoadLFromA();
            (owner.collision
                ?? throw new InternalCompilerError("Game Boy tile changes require Portable2DGameBoyCollision."))
                .EmitWorldCellFlags(owner.Context);
            builder.Emit(0xC9); // RET
            builder.Label(outside);
            builder.XorA();
            builder.Emit(0xC9); // RET
        }

        public void EmitCallWorldBox() =>
            owner.Builder.JumpAbsolute(0xCD, BoxWalkLabel); // CALL

        public bool WorldBoxReturnsRelativeRow => false;

        public void EmitCameraLeftToHl()
        {
            var cam = owner.ram.Camera.Required();
            var builder = owner.Builder;
            builder.LoadA(cam.ScreenLeftColumn);
            builder.LoadLFromA();
            if (owner.CollectWideCursor)
            {
                builder.LoadA(owner.ram.ExtendedCameraStreaming.Required().ScreenLeftColumnHigh);
                builder.LoadHFromA();
            }
            else
            {
                builder.LoadHImmediate(0);
            }

            if (owner.HasMultiMap)
            {
                var activation = owner.ram.WorldActivation.Required();
                builder.LoadA(activation.OriginTileXLow);
                builder.LoadEFromA();
                builder.LoadA(activation.OriginTileXHigh);
                builder.LoadDFromA();
                builder.LoadAFromL();
                builder.Emit(0x93); // SUB E
                builder.LoadLFromA();
                builder.LoadAFromH();
                builder.Emit(0x9A); // SBC A,D
                builder.LoadHFromA();
            }

            builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the column's pixel
            builder.LoadA(cam.FineX);
            builder.Emit(0xB5); // OR L
            builder.LoadLFromA();
        }

        public SdkAabbColumnWrap BoxColumnWrap => owner.collision?.BoxColumnWrap ?? SdkAabbColumnWrap.Bounded;

        public void EmitWrapCornerXAndPixelWidthToDe(string? unwrappedLabel)
        {
            var builder = owner.Builder;
            if (unwrappedLabel is not null)
            {
                owner.camera.EmitJumpIfActiveSceneShowsOnce(unwrappedLabel);
            }

            if (owner.CameraSetup.MultiMap is { } multiMap)
            {
                var activation = owner.ram.WorldActivation.Required();
                var active = builder.CreateLabel("settile_round_width_active");
                builder.LoadA(activation.WidthLow);
                builder.LoadLFromA();
                builder.LoadA(activation.WidthHigh);
                builder.LoadHFromA();
                builder.Emit(0xB5); // OR L
                builder.JumpRelative(0x20, active); // JR NZ: a world is active
                builder.LoadHl(checked((ushort)multiMap.CompositeWidth));
                builder.Label(active);
            }
            else
            {
                builder.LoadA(Col.MapWidthLow);
                builder.LoadLFromA();
                builder.LoadA(Col.MapWidthHigh);
                builder.LoadHFromA();
            }

            builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: P = width * 8
            builder.Emit(0x54, 0x5D); // LD D,H; LD E,L -> DE = P
            builder.LoadHlAbsolute(Tc.CornerXLow);
            owner.camera.EmitWrapSignedHlByDe(
                builder.CreateLabel("settile_round_x_below"),
                builder.CreateLabel("settile_round_x_above"));
            builder.StoreHlAbsolute(Tc.CornerXLow);
        }
    }
}
