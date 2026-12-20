namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// SetTile on the NES (#1502). The program keeps its changes in a list of <see cref="WorldTileChanges.Capacity"/>
/// entries (<see cref="Portable2DNesRam.TileChangesBlock"/>), each an authored cell and the number of the tile it
/// shows, in order of row, then column (#4125): a search of a cell finds the first change on or past its row by
/// unrolled fixed-step binary search (#4285), and a non-round box query or walk of Scene.TouchTiles over changed cells
/// splits the box into bands over the world's fast box entry (<c>nes_settile_split</c>, #4285), as on the Z80 targets.
/// It shares the queue, the edge lists and the scratch of Scene.Collect. Each world whose tilesets name the program's
/// tiles gets one ROM table in fixed PRG: whether it has each tile, then each tile's picture, cell by cell, row by
/// row, as the tileset draws it, whether the map places it or not. One table gives every tile's flags byte.
/// </summary>
/// <remarks>
/// <para>
/// A change redraws the cell's 8x8 tiles through Scene.Collect's enqueue, by an entry of its own: nothing for a cell
/// whose column the camera has queued and not committed, else the queue a frame boundary writes in the vertical
/// blank, else nothing for a cell the name tables do not hold. A column the camera prepares in RAM, the packed
/// camera's and the plain camera's alike, takes its changed cells from the change list itself, before each frame wait
/// (nes_settile_patch, #4714, #4717), so no list holds a changed tile and a column refuses no change. A changed cell
/// that is a quadrant of the attribute grid also writes its tile's palette there (#3709): the queue takes the quadrant
/// after the cell's tiles, and each staged column takes the palettes of the changes in its attribute block
/// (EmitSetTileStagedAttributes). A change that does not fit the queue or the list changes nothing and answers 0.
/// </para>
/// <para>
/// A query reads the change list only while it holds a change: the world and camera box queries and the rows of
/// Scene.TouchTiles test the count, then the inclusive Y and X pixel bounds of the changed cells, and only when a
/// change lies under the box answer it from its parts (<c>nes_settile_split</c>); a camera box whose columns count
/// round the scene's walks its probes instead. Scene.TileKindAt and Scene.Collect's probes read a changed cell from
/// its change. Activating a world empties the list.
/// </para>
/// </remarks>
internal sealed partial class Portable2DNesTileChanges
{
    private readonly Sdk2DProgram operations;
    private readonly NesCellRedrawSetup setup;
    private readonly Portable2DNesScenes scenes;
    private readonly Portable2DNesCamera camera;
    private readonly Portable2DNesRam ram;
    private Portable2DNesCollision? collision;
    private NesLoweringContext? loweringContext;

    internal Portable2DNesTileChanges(NesCellRedrawSetup setup, Sdk2DProgram operations, Portable2DNesScenes scenes, Portable2DNesCamera camera, Portable2DNesRam ram)
    {
        this.operations = operations;
        this.setup = setup ?? throw new ArgumentNullException(nameof(setup));
        this.scenes = scenes;
        this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
    }

    private Portable2DNesRam.CollectiblesBlock Collected => ram.Collectibles.Required();

    private Portable2DNesRam.TileChangeScratchBlock Col => ram.TileChangeScratch.Required();

    private Portable2DNesRam.TileChangeSplitBlock Tcs => ram.TileChangeSplit.Required();

    private Portable2DNesRam.PackedCameraBlock Packed => ram.PackedCamera.Required();

    private Portable2DNesRam.CameraState CameraRam => ram.CameraRam;

    private Portable2DNesRam.RedrawQueueBlock Redraws => ram.RedrawQueue.Required();

    private Portable2DNesRam.TileChangesBlock Tc => ram.TileChanges.Required();

    internal void AttachCollision(Portable2DNesCollision target) =>
        collision = target ?? throw new ArgumentNullException(nameof(target));

    internal void AttachLoweringContext(NesLoweringContext context) =>
        loweringContext = context ?? throw new ArgumentNullException(nameof(context));

    private NesLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2DNesTileChanges was asked to emit before a lowering context was attached.");

    private INesCodeBuilder builder => Context.Builder;

    internal static void EmitWordExpressionWithOffsetToAx(
        NesLoweringContext context,
        Action<bool> emitByteToA,
        int offset)
    {
        var builder = context.Builder;
        // Keep the low byte on the stack while evaluating the high byte: a runtime-indexed field whose array stride
        // is not a power of two multiplies its index through Runtime.IndexScratch (#4148).
        emitByteToA(false);
        builder.PushA();
        emitByteToA(true);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);

        builder.PullA();
        if (offset != 0)
        {
            builder.ClearCarry();
            builder.AddImmediate(offset & 0xFF);
        }

        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        if (offset != 0)
        {
            builder.AddImmediate((offset >> 8) & 0xFF);
        }

        builder.TransferAToX();
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
    }

    private void EmitSdkWordExpressionWithOffsetToAx(SdkWordExpression expression, int offset) =>
        EmitWordExpressionWithOffsetToAx(
            Context,
            highByte => Context.Expressions.EmitWordExpressionToA(expression, highByte),
            offset);

    private Portable2DNesCollision Collision =>
        collision ?? throw new InternalCompilerError("Portable2DNesTileChanges was asked to query collision before InitializeFlagQueries ran.");

    private const string SetTileLabel = "nes_settile_set";
    private const string SetTileChangeLabel = "nes_settile_change";
    private const string SetTileCellLabel = "nes_settile_cell";
    private const string SetTileLookupLabel = "nes_settile_lookup";
    private const string SetTileLookupRowLabel = "nes_settile_lookup_row";
    private const string SetTileReadLabel = "nes_settile_read";
    private const string SetTileReadWorldLabel = "nes_settile_read_world";
    internal const string SetTileKindAtLabel = "nes_settile_kind_at";
    private const string SetTileBoxLabel = "nes_settile_box";
    internal const string SetTileSplitLabel = "nes_settile_split";
    internal const string SetTileRowsLabel = "nes_settile_rows";
    private const string SetTileColumnsLabel = "nes_settile_columns";
    internal const string SetTileColumnsOverlapLabel = "nes_settile_columns_overlap";
    internal const string SetTilePatchLabel = "nes_settile_patch";
    private const string SetTileEnqueueLabel = "nes_settile_enqueue";
    private const string SetTileWorldLabel = "nes_settile_world";
    private const string SetTileFlagsLabel = "nes_settile_flags";
    // The modes nes_settile_split answers in.
    private const int BoxAnyMode = 0;
    private const int BoxHitTopMode = 1;
    private const int BoxRowsMode = 2;
    // A mode bit of a camera box whose columns count round the scene's width (SdkAabbBoxCoordinates.CountsColumnsRound).
    private const int BoxRoundMode = 0x80;

    // nes_settile_set's entry for a cell already found: Tc.Column, Tc.Row and the local cell of nes_settile_cell, and
    // Tc.Tile, as Scene.Collect's probe enters it for a changed cell it takes (#3710).
    private const string SetTileFoundCellLabel = "nes_settile_set_cell";

    private WorldTileChangePlan? changePlan;
    private IReadOnlyList<NesChangeWorld>? changeWorlds;
    private IReadOnlyList<WorldTileFlags>? setTileFlags;

    // A world whose tilesets name tiles SetTile draws: its activation index (-1 for a program's only world)
    // and its table, which holds each tile's background palette after the pictures where a change writes it (#3709).
    private sealed record NesChangeWorld(int Index, WorldTileChanges Changes, byte[] Table, string Prefix);

    private IReadOnlyList<WorldSetTileName> SetTileNames => camera.Background.Background.SetTileNames;

    /// <summary>Whether the program changes tiles with SetTile, so the change runtime is emitted.</summary>
    internal bool SetsTiles => setup.SetsTiles;

    /// <summary>Whether the program changes world tiles at run time, so the shared queue and edge lists are emitted.</summary>
    internal bool ChangesTiles => setup.CollectsTiles || setup.SetsTiles;

    private WorldTileChangePlan ChangePlan => changePlan ??= BuildChangePlan();

    private IReadOnlyList<NesChangeWorld> ChangeWorlds =>
        changeWorlds ??= ChangePlan.Worlds.Select(world => new NesChangeWorld(world.Id, world.Changes, world.Table.Bytes, world.Id < 0 ? "nes_settile_w" : $"nes_settile_w{world.Id}")).ToArray();

    // The offset of the palettes in a world's table, from the first picture, which nes_settile_set's pointer reads.
    private int SetTilePaletteOffset => SetTileNames.Count * ChangeCellWidth * ChangeCellHeight;

    private IReadOnlyList<WorldTileFlags> SetTileFlags => setTileFlags ??= BuildSetTileFlags();

    // Whether a change writes its cell's palette (#3709): a scene SetTile changes is drawn with several palettes. Its
    // changed cells are then quadrants of the attribute grid, 16x16 cells whose rows start on an even name-table row,
    // or the scene is refused (NesTiledWorldPack.RequireRedrawnTileChanges); one drawn with one palette writes none.
    private bool SetsCellPalettes => setup.SetsCellPalettes;

    // Whether a change or a collect writes its cell's palette (#3709, #4002), so the queue carries attribute writes.
    internal bool WritesCellPalettes => setup.WritesCellPalettes;

    private int ChangeCellWidth => ChangePlan.CellWidth;

    private int ChangeCellHeight => ChangePlan.CellHeight;

    private int ChangeShiftX => ChangePlan.ShiftX;

    private int ChangeShiftY => ChangePlan.ShiftY;

    // Whether a camera prepares a column in RAM that takes the program's changed cells, from the change list
    // (nes_settile_patch): one the camera streams, the packed camera's (#4714) or the plain camera's (#4717), or a
    // column of a band of the scene's rows written again.
    private bool PatchesChangedColumns => SetsTiles && (CollectStreamsColumns || camera.NeedsSceneRowsEngine) && ram.WorldPack.StagesColumns;

    private IReadOnlyList<WorldTileFlags> BuildSetTileFlags() =>
        SetsTiles
            ? WorldTileChanges.ProgramFlags(SetTileNames, scenes.ChangedMaps.Select(map => (map.Name, map.TileChanges)), operations.TileChangeProgram.EachOnce())
            : [];

    private WorldTileChangePlan BuildChangePlan()
    {
        var sources = new List<WorldTileChangeSource>();
        if (SetsTiles)
        {
            _ = SetTileFlags;
            foreach (var map in scenes.ChangedMaps)
            {
                if (map.TileChanges is not { } changes)
                {
                    continue;
                }

                map.RequireRedrawnTileChanges(map.Name, SetTileNames, CollectStreamY);
                sources.Add(new WorldTileChangeSource(map.Index, changes, map.SetTilePictures)
                {
                    Attributes = SetsCellPalettes ? map.SetTilePaletteSlots : null,
                });
            }
        }

        return WorldTileChangePlan.Create(sources, RedrawTarget, operations.TileChangeProgram.EachOnce(), SetTileNames);
    }

    // What the NES runtime redraws, which the SetTile and Collect plans check the program against. A column a camera
    // streams is prepared in RAM and takes every changed cell from the change list (PatchesChangedColumns), so it
    // redraws no changed tile beside its commit and its edge list is its collected tiles' alone; no row streams changed
    // cells. A camera that scrolls a world vertically through four-screen name tables holds it whole and streams no row,
    // so every streamed column writes its whole height and redraws the changed and collected cells of it (#1520); the
    // camera itself refuses a world it cannot hold, so the plans set no height limit.
    // The redraw queue stamps each write with the camera's tile column, and the 64-column name-table ring holds the
    // camera's 33 columns. A packed camera that streams columns either keeps a lead, whose stage drops the writes, or
    // never moves horizontally (RequireSupportedFourScreenPackedCamera), so it has no drift rule of its own.
    private WorldRedrawTarget RedrawTarget => new("NES", Portable2DNesRam.RedrawQueueBlock.QueueTiles, Portable2DNesRam.RedrawQueueBlock.EdgeListEntries)
    {
        RepeatsVertically = setup.RepeatsVertically,
        PatchesQueuedColumns = setup.UsePacked && CollectStreamsColumns,
        ActivatesWorlds = setup.ActivatesMaps,
        ColumnRing = CollectStreamsColumns && !CollectKeepsColumnLead
            ? new WorldRedrawRing(RingPlan.Columns.RingCells, CollectResidentColumns)
            : null,
    };

    // The world whose tiles Scene.Collect and SetTile (call) read and change, whichever is active, as the box queries read
    // it: no cell lies past the largest size an active world has, and a smaller active world's padding up to that size,
    // in the scenes a camera streams as one shape (#3328), carries no flag (SdkAabbActiveWorld).
    internal bool HasChangeMaps =>
        SetsTiles && scenes.ChangedMaps.Any(map => map.TileChanges is not null);

    internal void MarkTouchRowsSplit()
    {
        hasSetTileSplit = true;
        hasTouchRowsSplit = true;
        Collision.MarkBoxRowsEnded();
    }

    internal IReadOnlyList<SdkCollisionWorld> FlagMaps => scenes.FlagMaps;

    private SdkAabbActiveWorld ChangedWorld(string call, SourceSpan at) =>
        FlagMaps.Count == 0
            ? throw WorldTileChanges.Worldless(call, at)
            : SdkAabbActiveWorld.Of(
                new SdkAabbQueryTarget("nes", setup.ScreenWidth, Portable2DNesSpritePatterns.Of(setup.ObjectPatterns).LogicalWidth, WorldTileLimit: 256)
                {
                    RepeatsVertically = setup.RepeatsVertically,
                    CameraRowCycle = setup.RowCycle,
                    StartsWithoutWorld = setup.StartsWithoutActive,
                },
                FlagMaps);

    // Column, ColumnHigh and Row = a cell of the shared shape: jumps to outside when it lies past the active world's own
    // edges, in the padding of a world smaller than the others (#3328), which SetTile does not change. Worlds of one
    // size have no padding.
    private void EmitJumpUnlessCellInActiveWorld(string outside)
    {
        if (!ChangedWorld(WorldTileChanges.Call, WorldRedrawTarget.SetTileCall(operations.TileChangeProgram.EachOnce(), SetTileNames)).SizeVaries)
        {
            return;
        }

        foreach (var world in ChangeWorlds)
        {
            var map = scenes.ChangedMaps.Single(descriptor => descriptor.Index == world.Index);
            var next = builder.CreateLabel("nes_settile_own_edge_next");
            builder.LoadAAbsolute(camera.Activation.ActiveWorld);
            builder.CompareImmediate(world.Index);
            builder.BranchRelative(0xD0, next); // BNE
            EmitJumpUnlessColumnInWorld(map.Width, outside);
            builder.LoadAAbsolute(Col.Row);
            builder.CompareImmediate(map.Height);
            builder.JumpIf(0xB0, outside); // BCS: the row is the height or past it
            builder.Label(next);
        }
    }

    // Whether the queue's writes are dropped by the packed camera's stage, which flags each one the committed window no
    // longer holds or the column committed beside the drain repaints (ADR 0015), rather than by the camera's drift from
    // their stamps: the redraw target then names no ring.
    private bool CollectKeepsColumnLead => CollectStreamsColumns && camera.KeepsColumnLead();

    /// <summary>
    /// SetTile: the pixel into the change scratch, the tile's number, a constant or a run-time value (#3329), then the
    /// change; A = 1 or 0.
    /// </summary>
    internal void EmitSetWorldTile(SdkSetWorldTileCall operation)
    {
        if (operation.RuntimeTile is null)
        {
            WorldTileChangePlan.RequireNamedTile(operation.TileIndex, SetTileNames.Count);
        }

        if (ChangeWorlds.Count == 0)
        {
            builder.LoadAImmediate(0);
            return;
        }

        EmitCollectCorner(operation.WorldX, operation.WorldXOffset, operation.WorldY, operation.WorldYOffset);
        if (operation.RuntimeTile is not { } tile)
        {
            builder.LoadAImmediate(operation.TileIndex);
            builder.StoreAAbsolute(Tc.Tile);
            builder.CallSubroutine(SetTileLabel);
            return;
        }

        // A run-time number (#3329) whose low byte no name has changes nothing, as a change the list refuses.
        var named = builder.CreateLabel("nes_settile_named");
        var done = builder.CreateLabel("nes_settile_runtime_done");
        EmitSdkWordExpressionWithOffsetToAx(tile, 0);
        builder.CompareImmediate(checked((byte)SetTileNames.Count));
        builder.JumpIf(0x90, named); // BCC: a named tile
        builder.LoadAImmediate(0);
        builder.JumpAbsolute(done);
        builder.Label(named);
        builder.StoreAAbsolute(Tc.Tile);
        builder.CallSubroutine(SetTileLabel);
        builder.Label(done);
    }

    /// <summary>
    /// Reads the change list entry of one cell through <c>nes_settile_change</c> (#4074): A = its tile number plus 1,
    /// or 0 when the cell has no change or lies outside the active world.
    /// </summary>
    internal void EmitReadWorldTileChange(SdkReadWorldTileChangeCall operation)
    {
        if (!SetsTiles || ChangeWorlds.Count == 0)
        {
            builder.LoadAImmediate(0);
            return;
        }

        EmitCollectCorner(operation.WorldX, operation.WorldXOffset, operation.WorldY, operation.WorldYOffset);
        builder.CallSubroutine(SetTileChangeLabel);
    }

    // Whether any round camera box guard was emitted, so nes_settile_box emits its unified round split.
    private bool HasRoundCameraBox { get; set; }

    // Track which SetTile box routines are actually referenced by emitted code.
    private bool hasSetTileBoxQuery;
    private bool hasSetTileNonRoundBoxQuery;
    private bool hasMixedRoundCameraBox;
    private bool hasSetTileSplit;
    private bool hasTouchRowsSplit;

    // A box query in a program that sets tiles: while a change lies on the box's rows (and, for a non-round box, its
    // columns, #4285), the box's corner goes to the change scratch and nes_settile_box answers when a change lies under
    // it; otherwise, and with no change, the query reads the world as it does without SetTile.
    private void EmitSetTileBoxGuard(Action emitCornerX, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, WorldTileFlags flags, bool hitTop, bool round, Action emitWorldQuery)
    {
        if (!SetsTiles || ChangeWorlds.Count == 0)
        {
            emitWorldQuery();
            return;
        }

        hasSetTileBoxQuery = true;
        hasSetTileSplit = true;
        Collision.MarkBoxRowsEnded();
        if (!round)
        {
            hasSetTileNonRoundBoxQuery = true;
        }

        var world = builder.CreateLabel("nes_settile_box_world");
        var end = builder.CreateLabel("nes_settile_box_end");
        builder.LoadAAbsolute(Tc.Count);
        builder.JumpIf(0xF0, world); // BEQ: no change
        EmitSdkWordExpressionWithOffsetToAx(y, yOffset);
        builder.StoreAAbsolute(Tcs.CornerYLow);
        builder.StoreXAbsolute(Tcs.CornerYHigh);

        builder.LoadYImmediate(probes.Height - 1);
        builder.CallSubroutine(SetTileRowsLabel);
        builder.JumpIf(0xB0, world); // BCS: no change on the box's rows
        emitCornerX();
        if (!round)
        {
            builder.LoadYImmediate(probes.Width - 1);
            builder.CallSubroutine(SetTileColumnsLabel);
            builder.JumpIf(0xB0, world); // BCS: no change on the box's columns
        }

        builder.LoadAImmediate(probes.Width - 1);
        builder.StoreAAbsolute(Col.WidthLess1);
        builder.LoadAImmediate(probes.Height - 1);
        builder.StoreAAbsolute(Col.HeightLess1);
        builder.LoadAImmediate((int)flags);
        builder.StoreAAbsolute(Tcs.SplitMask);
        builder.LoadAImmediate((hitTop ? BoxHitTopMode : BoxAnyMode) | (round ? BoxRoundMode : 0));
        builder.StoreAAbsolute(Tcs.SplitMode);
        builder.CallSubroutine(SetTileBoxLabel);
        builder.JumpIf(0x90, end); // BCC: answered
        builder.Label(world);
        emitWorldQuery();
        builder.Label(end);
    }

    internal void EmitSetTileWorldBoxGuard(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, WorldTileFlags flags, bool hitTop, Action emitWorldQuery) =>
        EmitSetTileBoxGuard(
            () =>
            {
                EmitSdkWordExpressionWithOffsetToAx(x, xOffset);
                builder.StoreAAbsolute(Tcs.CornerXLow);
                builder.StoreXAbsolute(Tcs.CornerXHigh);
            },
            y,
            yOffset,
            probes,
            flags,
            hitTop,
            round: false,
            emitWorldQuery);

    // Camera.Aabb* read a box at a screen X over a world Y, using SdkAabbBoxCoordinates from SdkAabbQueryPlan:
    // over a bounded scene its world X is the camera's plus the signed screen X; over a repeating or mixed scene
    // (#4820), store the signed screen X word in Tcs.CornerXLow/High so nes_settile_box wraps it once through the
    // shared camera column step and splits into 1 or 2 pieces over nes_settile_split.
    internal void EmitSetTileCameraBoxGuard(SdkWordExpression screenX, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, SdkAabbBoxCoordinates coordinates, WorldTileFlags flags, bool hitTop, Action emitWorldQuery)
    {
        var round = coordinates.CountsColumnsRound;
        EmitSetTileBoxGuard(
            () =>
            {
                if (round)
                {
                    HasRoundCameraBox = true;
                    hasMixedRoundCameraBox |= coordinates.MixesColumnWrap;
                    if (screenX.IsWord(Context.Expressions.IsWordStorage))
                    {
                        Context.Expressions.EmitWordExpressionToA(screenX, highByte: true);
                        builder.StoreAAbsolute(Tcs.CornerXHigh);
                        Context.Expressions.EmitExpressionToA(screenX.LowByte);
                        builder.StoreAAbsolute(Tcs.CornerXLow);
                    }
                    else
                    {
                        Context.Expressions.EmitExpressionToA(screenX.LowByte);
                        builder.StoreAAbsolute(Tcs.CornerXLow);
                        builder.LoadAImmediate(0);
                        builder.StoreAAbsolute(Tcs.CornerXHigh);
                    }

                    return;
                }

                // The high bytes first: their reads may shift, which would lose the low byte's carry.
                camera.EmitCameraByteToA(NesCameraByte.XHigh);
                builder.StoreAAbsolute(Tc.ProbeY);
                if (screenX.IsWord(Context.Expressions.IsWordStorage))
                {
                    Context.Expressions.EmitWordExpressionToA(screenX, highByte: true);
                    builder.ClearCarry();
                    builder.AddAbsolute(Tc.ProbeY);
                    builder.StoreAAbsolute(Tc.ProbeY);
                }

                Context.Expressions.EmitExpressionToA(screenX.LowByte);
                builder.StoreAAbsolute(Tc.ProbeX);
                camera.EmitCameraByteToA(NesCameraByte.XLow);
                builder.ClearCarry();
                builder.AddAbsolute(Tc.ProbeX);
                builder.StoreAAbsolute(Tcs.CornerXLow);
                builder.LoadAAbsolute(Tc.ProbeY);
                builder.AddImmediate(0);
                builder.StoreAAbsolute(Tcs.CornerXHigh);
            },
            y,
            yOffset,
            probes,
            flags,
            hitTop,
            round,
            emitWorldQuery);
    }

    /// <summary>A world activation empties the change list (#1502), as boot's RAM clear does.</summary>
    internal void EmitClearTileChanges()
    {
        if (setup.SetsTiles)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Tc.Count);
        }
    }

    // The routine an edge list's fill jumps to: the collected cells', and none in a program that collects nothing.
    private string? EdgeFillLabel => CollectsTiles ? CollectFillLabel : null;

    // The change runtime's routines and tables, fixed-resident, after Scene.Collect's.
    private void EmitSetTileRoutines()
    {
        if (!SetsTiles)
        {
            return;
        }

        builder.Label(SetTileFlagsLabel);
        builder.Emit(SetTileFlags.Select(flags => (byte)flags).ToArray());
        foreach (var world in ChangeWorlds)
        {
            builder.Label(world.Prefix);
            builder.Emit(world.Table);
        }

        EmitSetTileWorldRoutine();
        EmitSetTileCellRoutine();
        EmitSetTileLookupRoutine();
        if (operations.TileChangeProgram.ReadsTileChanges)
        {
            EmitSetTileChangeRoutine();
        }

        // The routines that read a changed world's tiles one at a time read its flags, which only a program whose
        // queries read them keeps.
        if (operations.TileChangeProgram.ReadsWorldFlags
            || operations.CollisionProgram.ReadsWorldFlags)
        {
            EmitSetTileReadRoutine();
            EmitSetTileKindAtRoutine();
            if (hasSetTileBoxQuery)
            {
                EmitSetTileBoxRoutine();
            }
            else if (hasSetTileSplit)
            {
                EmitSetTileSplitRoutine();
            }

            if (hasSetTileBoxQuery || hasSetTileSplit)
            {
                EmitSetTileRowsRoutine();
            }

            if (hasSetTileNonRoundBoxQuery)
            {
                EmitSetTileColumnsRoutine();
            }

            if (hasTouchRowsSplit && ChangeWorlds.Count != 0)
            {
                EmitSetTileColumnsOverlapRoutine();
            }
        }

        EmitSetTileSetRoutine();
        if (PatchesChangedColumns)
        {
            EmitSetTilePatchRoutine();
        }
    }

    // Runtime.IndexScratch = the active world's table, low byte, and Runtime.ExpressionScratch its high byte (a zero-page
    // pointer the caller reads through), with carry clear; carry set when the active world has none.
    private void EmitSetTileWorldRoutine()
    {
        builder.Label(SetTileWorldLabel);
        if (ChangeWorlds.Count == 1 && ChangeWorlds[0].Index < 0)
        {
            EmitStoreWorldTable(ChangeWorlds[0]);
            return;
        }

        builder.LoadAAbsolute(camera.Activation.ActiveWorld);
        foreach (var world in ChangeWorlds)
        {
            var next = builder.CreateLabel("nes_settile_world_next");
            builder.CompareImmediate(world.Index);
            builder.BranchRelative(0xD0, next); // BNE
            EmitStoreWorldTable(world);
            builder.Label(next);
        }

        builder.SetCarry();
        builder.Return();
    }

    private void EmitStoreWorldTable(NesChangeWorld world)
    {
        builder.LoadAImmediateLabelLowByte(world.Prefix);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediateLabelHighByte(world.Prefix);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.ClearCarry();
        builder.Return();
    }

    // X, Y = offsets from the corner in the change scratch: Column and Row = the local 8x8 cell, Tc.Column and Tc.Row
    // its authored cell; carry set when the pixel is outside the world.
    private void EmitSetTileCellRoutine()
    {
        var outside = builder.CreateLabel("nes_settile_cell_outside");
        var world = ChangedWorld(WorldTileChanges.Call, WorldRedrawTarget.SetTileCall(operations.TileChangeProgram.EachOnce(), SetTileNames));
        builder.Label(SetTileCellLabel);
        builder.StoreYAbsolute(Col.Scratch);
        builder.TransferXToA();
        EmitCollectColumn(outside);
        builder.LoadAAbsolute(Col.Scratch);
        EmitCollectCoordinate(Col.YLow, Col.YHigh, Col.Row, outside);
        EmitJumpUnlessColumnInWorld(world.Width, outside);
        EmitAuthoredColumnToA(Col.Column, Col.ColumnHigh, ChangeShiftX);
        builder.StoreAAbsolute(Tc.Column);
        builder.LoadAAbsolute(Col.Row);
        if (WorldCollectiblePlan.CellRows.EndsBeforeLimit(world.Height))
        {
            builder.CompareImmediate(world.Height);
            builder.JumpIf(0xB0, outside); // BCS
        }

        for (var shift = 0; shift < ChangeShiftY; shift++)
        {
            builder.ShiftRightA();
        }

        builder.StoreAAbsolute(Tc.Row);
        builder.ClearCarry();
        builder.Return();
        builder.Label(outside);
        builder.SetCarry();
        builder.Return();
    }

    // nes_settile_lookup_row: Tc.Row = an authored row: X = the offset in Tc.Entries of the first change with
    // entry.row >= Tc.Row (or Tcs.ListEnd when every change lies above it), and Tcs.ListEnd = Count * 3. Uses unrolled
    // fixed-step binary search (steps of 48, 24, 12, 6, 3 bytes) for constant O(log N) lookup regardless of world
    // position (#4285). Clobbers A and Y.
    // nes_settile_lookup: Tc.Column, Tc.Row = an authored cell: X = the offset of its change and carry clear, or carry
    // set when it has none, with X = the place a change of the cell takes, the first change past it.
    private void EmitSetTileLookupRoutine()
    {
        var rowRet = builder.CreateLabel("nes_settile_lookup_row_ret");
        var columns = builder.CreateLabel("nes_settile_lookup_columns");
        var at = builder.CreateLabel("nes_settile_lookup_at");
        var none = builder.CreateLabel("nes_settile_lookup_none");

        builder.Label(SetTileLookupRowLabel);
        builder.LoadXImmediate(0);
        builder.LoadAAbsolute(Tc.Count);
        builder.ShiftLeftA();
        builder.ClearCarry();
        builder.AddAbsolute(Tc.Count);
        builder.StoreAAbsolute(Tcs.ListEnd);
        builder.BranchRelative(0xF0, rowRet); // BEQ: list is empty (X = 0 == ListEnd)
        builder.LoadAAbsolute((ushort)(Tc.Entries + 1)); // entry[0].row
        builder.CompareAbsolute(Tc.Row);
        builder.BranchRelative(0xB0, rowRet); // BCS: entry[0].row >= Tc.Row

        // Invariant: entry[X].row < Tc.Row and X < Tcs.ListEnd. Advance X by powers-of-two multiples of 3.
        var stepEntries = 1;
        while (stepEntries * 2 < WorldTileChanges.Capacity)
        {
            stepEntries *= 2;
        }

        for (; stepEntries >= 1; stepEntries >>= 1)
        {
            var skip = builder.CreateLabel($"nes_settile_lookup_step_{stepEntries}");
            var stepBytes = checked((byte)(stepEntries * 3));
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddImmediate(stepBytes);
            builder.CompareAbsolute(Tcs.ListEnd);
            builder.BranchRelative(0xB0, skip); // BCS: cand >= ListEnd
            builder.TransferAToY();
            builder.LoadAAbsoluteY((ushort)(Tc.Entries + 1)); // entry[cand].row
            builder.CompareAbsolute(Tc.Row);
            builder.BranchRelative(0xB0, skip); // BCS: entry[cand].row >= Tc.Row
            builder.TransferYToA();
            builder.TransferAToX();
            builder.Label(skip);
        }

        // X is the largest entry with entry.row < Tc.Row, so X + 3 is the first entry >= Tc.Row (or ListEnd).
        EmitNextChange();
        builder.Label(rowRet);
        builder.Return();

        builder.Label(SetTileLookupLabel);
        builder.CallSubroutine(SetTileLookupRowLabel);
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.BranchRelative(0xF0, none); // BEQ: every entry lies above Tc.Row
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 1));
        builder.CompareAbsolute(Tc.Row);
        builder.BranchRelative(0xD0, none); // BNE: past Tc.Row
        builder.Label(columns);
        builder.LoadAAbsoluteX(Tc.Entries);
        builder.CompareAbsolute(Tc.Column);
        builder.BranchRelative(0xB0, at); // BCS: on or past Tc.Column
        EmitNextChange();
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.BranchRelative(0xF0, none); // BEQ: the list's end
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 1));
        builder.CompareAbsolute(Tc.Row);
        builder.BranchRelative(0xF0, columns); // BEQ: Tc.Row still
        builder.BranchRelative(0xD0, none); // BNE: always
        builder.Label(at);
        builder.BranchRelative(0xD0, none); // BNE: past Tc.Column
        builder.ClearCarry(); // the cell's change
        builder.Return();
        builder.Label(none);
        builder.SetCarry();
        builder.Return();
    }

    // X = the offset of a change: X = the next's.
    private void EmitNextChange()
    {
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
    }

    // X = the offset of a change: A = the flags byte of its tile, X = its tile.
    private void EmitSetTileChangeFlags()
    {
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 2));
        builder.TransferAToX();
        builder.LdaAbsoluteX(SetTileFlagsLabel);
    }

    // Corner in Col.XLow/YLow: A = the change's tile number plus 1 when the cell under it holds a change, else 0 (#4074).
    private void EmitSetTileChangeRoutine()
    {
        var zero = builder.CreateLabel("nes_settile_change_zero");
        builder.Label(SetTileChangeLabel);
        builder.LoadAAbsolute(Tc.Count);
        builder.BranchRelative(0xF0, zero); // BEQ: no change
        builder.LoadXImmediate(0);
        builder.LoadYImmediate(0);
        builder.CallSubroutine(SetTileCellLabel);
        builder.BranchRelative(0xB0, zero); // BCS: outside the world
        builder.CallSubroutine(SetTileLookupLabel);
        builder.BranchRelative(0xB0, zero); // BCS: unchanged
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 2));
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.Return();
        builder.Label(zero);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    // X, Y = offsets from the corner in Col.XLow/YLow: A = the flags byte of the cell under it, its change's when it
    // has one, 0 outside the world. Emitted only when CollectsTiles calls it; SetTileReadWorldLabel is always emitted
    // for SetTileKindAtLabel and CollectsTiles.
    private void EmitSetTileReadRoutine()
    {
        if (CollectsTiles)
        {
            var outside = builder.CreateLabel("nes_settile_read_outside");
            builder.Label(SetTileReadLabel);
            builder.CallSubroutine(SetTileCellLabel);
            builder.BranchRelative(0xB0, outside); // BCS
            builder.CallSubroutine(SetTileLookupLabel);
            builder.JumpIf(0xB0, SetTileReadWorldLabel); // BCS: no change
            EmitSetTileChangeFlags();
            builder.Return();
            builder.Label(outside);
            builder.LoadAImmediate(0);
            builder.Return();
        }

        // Column, ColumnHigh, Row = a local cell inside the world: A = its flags byte as the world holds it.
        builder.Label(SetTileReadWorldLabel);
        EmitCollectFlagsAtColumnAndRow(ChangedWorld(WorldTileChanges.Call, WorldRedrawTarget.SetTileCall(operations.TileChangeProgram.EachOnce(), SetTileNames)).Width);
        builder.Return();
    }

    // Scene.TileKindAt while the list holds a change: A = the flags byte of the cell under the corner, its change's,
    // else as Scene.Collect reads it (a collected cell's replacement kind), else the world's.
    private void EmitSetTileKindAtRoutine()
    {
        var outside = builder.CreateLabel("nes_settile_kind_at_outside");
        var unchanged = builder.CreateLabel("nes_settile_kind_at_unchanged");
        builder.Label(SetTileKindAtLabel);
        builder.LoadXImmediate(0);
        builder.LoadYImmediate(0);
        builder.CallSubroutine(SetTileCellLabel);
        builder.BranchRelative(0xB0, outside); // BCS
        builder.CallSubroutine(SetTileLookupLabel);
        builder.BranchRelative(0xB0, unchanged); // BCS
        EmitSetTileChangeFlags();
        builder.Return();
        builder.Label(unchanged);
        if (CollectsTiles)
        {
            builder.LoadXImmediate(0);
            builder.LoadYImmediate(0);
            builder.JumpAbsolute(CollectKindAtLabel);
        }
        else
        {
            builder.JumpAbsolute(SetTileReadWorldLabel);
        }

        builder.Label(outside);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    // nes_settile_rows: Tcs.CornerYLow/High = the first world pixel row of a box, signed, Y = its height less one:
    // carry set unless a changed cell may lie on its rows. Uses Col.Temp.
    private void EmitSetTileRowsRoutine() =>
        EmitSetTileAxisRangeRoutine(SetTileRowsLabel, Tcs.CornerYLow, Tcs.CornerYHigh, Tc.ChangeTopLow, Tc.ChangeTopHigh, Tc.ChangeBottomLow, Tc.ChangeBottomHigh);

    // nes_settile_columns: Tcs.CornerXLow/High = the first world pixel column of a box, signed, Y = its width less one:
    // carry set unless a changed cell may lie on its columns (#4285). Uses Col.Temp.
    private void EmitSetTileColumnsRoutine() =>
        EmitSetTileAxisRangeRoutine(SetTileColumnsLabel, Tcs.CornerXLow, Tcs.CornerXHigh, Tcs.ChangeLeftLow, Tcs.ChangeLeftHigh, Tcs.ChangeRightLow, Tcs.ChangeRightHigh);

    // Tests whether [coord .. coord + Y] (signed word + byte) overlaps [min .. max]: carry set when disjoint, carry
    // clear when they may overlap. Uses Col.Temp.
    private void EmitSetTileAxisRangeRoutine(string label, ushort coordLow, ushort coordHigh, ushort minLow, ushort minHigh, ushort maxLow, ushort maxHigh)
    {
        var pastMin = builder.CreateLabel($"{label}_past_min");
        var on = builder.CreateLabel($"{label}_on");
        var none = builder.CreateLabel($"{label}_none");
        builder.Label(label);
        builder.StoreYAbsolute(Col.Temp);
        builder.SetCarry();
        builder.LoadAAbsolute(minLow);
        builder.SubtractAbsolute(coordLow);
        builder.TransferAToY();
        builder.LoadAAbsolute(minHigh);
        builder.SubtractAbsolute(coordHigh);
        builder.BranchRelative(0x30, pastMin); // BMI: box starts past min
        builder.BranchRelative(0xD0, none); // BNE: min is 256+ pixels past box start
        builder.TransferYToA();
        builder.CompareAbsolute(Col.Temp);
        builder.BranchRelative(0xF0, on); // BEQ: at box end
        builder.Return(); // carry set past end, clear before it
        builder.Label(pastMin);
        builder.SetCarry();
        builder.LoadAAbsolute(maxLow);
        builder.SubtractAbsolute(coordLow);
        builder.LoadAAbsolute(maxHigh);
        builder.SubtractAbsolute(coordHigh);
        builder.ShiftLeftA(); // carry = sign: all changes end before box start
        builder.Return();
        builder.Label(on);
        builder.ClearCarry();
        builder.Return();
        builder.Label(none);
        builder.SetCarry();
        builder.Return();
    }

    // nes_settile_columns_overlap: Tcs.CornerXLow/High and Tcs.EndXLow/High = a signed pixel range of arbitrary width
    // (for Scene.TouchTiles): carry set when disjoint from [ChangeLeft .. ChangeRight], carry clear when they overlap.
    private void EmitSetTileColumnsOverlapRoutine()
    {
        var none = builder.CreateLabel("nes_settile_col_ov_none");
        var overlap = builder.CreateLabel("nes_settile_col_ov_yes");
        builder.Label(SetTileColumnsOverlapLabel);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.BranchRelative(0x30, none); // BMI: box ends before pixel 0
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.CompareAbsolute(Tcs.ChangeLeftLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.SubtractAbsolute(Tcs.ChangeLeftHigh);
        builder.BranchRelative(0x90, none); // BCC: EndX < ChangeLeft
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.BranchRelative(0x30, overlap); // BMI: CornerX < 0 and EndX >= ChangeLeft >= 0
        builder.LoadAAbsolute(Tcs.ChangeRightLow);
        builder.CompareAbsolute(Tcs.CornerXLow);
        builder.LoadAAbsolute(Tcs.ChangeRightHigh);
        builder.SubtractAbsolute(Tcs.CornerXHigh);
        builder.BranchRelative(0x90, none); // BCC: ChangeRight < CornerX
        builder.Label(overlap);
        builder.ClearCarry();
        builder.Return();
        builder.Label(none);
        builder.SetCarry();
        builder.Return();
    }

    // nes_settile_box: Tcs.CornerXLow/High, Tcs.CornerYLow/High = box corner (or signed screen X for round camera box),
    // Col.WidthLess1, Col.HeightLess1, Tcs.SplitMask, Tcs.SplitMode: carry set when no change lies under the box, else
    // nes_settile_split's answer, carry clear. A camera box whose columns count round the scene's wraps into 1 or 2
    // pieces over nes_settile_split (#4820).
    private void EmitSetTileBoxRoutine()
    {
        var round = HasRoundCameraBox ? builder.CreateLabel("nes_settile_box_round") : null;
        var unwrapped = hasMixedRoundCameraBox ? builder.CreateLabel("nes_settile_box_unwrapped") : null;
        builder.Label(SetTileBoxLabel);
        if (round is not null)
        {
            builder.BitAbsolute(Tcs.SplitMode);
            builder.JumpIf(0x30, round); // BMI: wrap repeating-scene camera box into 1 or 2 pieces over settile_split
            if (unwrapped is not null)
            {
                builder.Label(unwrapped);
            }
        }

        EmitWordPlusByte(Tcs.CornerXLow, Tcs.CornerXHigh, Col.WidthLess1, Tcs.EndXLow, Tcs.EndXHigh);
        EmitWordPlusByte(Tcs.CornerYLow, Tcs.CornerYHigh, Col.HeightLess1, Tcs.EndYLow, Tcs.EndYHigh);
        EmitSetTileSplitRoutine();
        if (round is not null)
        {
            EmitSetTileRoundSplit(round, unwrapped);
        }
    }

    // nes_settile_split: Tc.CornerX/Y..Tc.EndX/Y, Tcs.SplitMask, Tcs.SplitMode: carry set when no change lies under the
    // box, else the answer of its parts in authored-row bands over RowsRead.BoxEntry (#4285), carry clear.
    private void EmitSetTileSplitRoutine()
    {
        var none = builder.CreateLabel("nes_settile_split_none");
        var scan = builder.CreateLabel("nes_settile_split_scan");
        var scanNext = builder.CreateLabel("nes_settile_split_scan_next");
        var parts = builder.CreateLabel("nes_settile_parts");
        builder.Label(SetTileSplitLabel);
        EmitCellRange(Tcs.CornerYLow, Tcs.CornerYHigh, Tcs.EndYLow, Tcs.EndYHigh, 3 + ChangeShiftY, Tc.BoxTop, Tc.BoxBottom, none);
        builder.LoadAAbsolute(Tc.BoxTop);
        builder.StoreAAbsolute(Tc.Row);
        builder.CallSubroutine(SetTileLookupRowLabel);
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.JumpIf(0xF0, none); // BEQ: every change lies above the box
        builder.LoadAAbsolute(Tc.BoxBottom);
        builder.CompareAbsoluteX((ushort)(Tc.Entries + 1));
        builder.JumpIf(0x90, none); // BCC: first entry >= BoxTop is already below BoxBottom
        builder.StoreXAbsolute(Tc.PartChange);
        EmitCellRange(Tcs.CornerXLow, Tcs.CornerXHigh, Tcs.EndXLow, Tcs.EndXHigh, 3 + ChangeShiftX, Tc.BoxLeft, Tc.BoxRight, none);
        builder.LoadXAbsolute(Tc.PartChange);

        builder.Label(scan);
        builder.LoadAAbsolute(Tc.BoxBottom);
        builder.CompareAbsoluteX((ushort)(Tc.Entries + 1));
        builder.BranchRelative(0x90, none); // BCC: below the box
        builder.LoadAAbsoluteX(Tc.Entries);
        builder.CompareAbsolute(Tc.BoxLeft);
        builder.BranchRelative(0x90, scanNext); // BCC: left of the box
        builder.LoadAAbsolute(Tc.BoxRight);
        builder.CompareAbsoluteX(Tc.Entries);
        builder.BranchRelative(0xB0, parts); // BCS: under the box
        builder.Label(scanNext);
        EmitNextChange();
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.BranchRelative(0xD0, scan); // BNE
        builder.Label(none);
        builder.SetCarry();
        builder.Return();

        EmitSetTilePartsRoutine(parts);
    }

    // The parts of a box over changed cells on the NES (#4285), with X at the first change under the box: goes in
    // bands, one an authored row, cutting each band at its changed cells into runs answered by RowsRead.BoxEntry and
    // changed cells answered by nes_settile_flags. All state lives in Tc.* outside Col.* and Wp.* so RowsRead.BoxEntry
    // never clobbers it.
    private void EmitSetTilePartsRoutine(string parts)
    {
        var bandHeight = (8 << ChangeShiftY) - 1;
        var cellWidth = 8 << ChangeShiftX;
        if (bandHeight > 0xFF)
        {
            throw new InternalCompilerError("A box's split takes an authored cell of at most 256 pixel rows.");
        }

        var (boxEntry, box) = Collision.FlagRowsBoxTarget;
        var xKept = builder.CreateLabel("nes_settile_parts_x_kept");
        var yKept = builder.CreateLabel("nes_settile_parts_y_kept");
        var band = builder.CreateLabel("nes_settile_parts_band");
        var endKept = builder.CreateLabel("nes_settile_parts_end_kept");
        var changes = builder.CreateLabel("nes_settile_parts_changes");
        var cell = builder.CreateLabel("nes_settile_parts_cell");
        var decOk = builder.CreateLabel("nes_settile_parts_dec_ok");
        var changed = builder.CreateLabel("nes_settile_parts_changed");
        var changedFromList = builder.CreateLabel("nes_settile_parts_changed_list");
        var notAtRight = builder.CreateLabel("nes_settile_parts_not_right");
        var restFromCellLeft = builder.CreateLabel("nes_settile_parts_rest_cell");
        var next = builder.CreateLabel("nes_settile_parts_next");
        var hit = builder.CreateLabel("nes_settile_parts_hit");
        var notAny = builder.CreateLabel("nes_settile_parts_not_any");
        var fill = builder.CreateLabel("nes_settile_parts_fill");
        var fillBit = builder.CreateLabel("nes_settile_parts_bit");
        var fillShift = builder.CreateLabel("nes_settile_parts_shift");
        var fillShifted = builder.CreateLabel("nes_settile_parts_shifted");
        var rest = builder.CreateLabel("nes_settile_parts_rest");
        var restAfterSave = builder.CreateLabel("nes_settile_parts_rest_after");
        var nextBand = builder.CreateLabel("nes_settile_parts_next_band");
        var nextBandCont = builder.CreateLabel("nes_settile_parts_next_band_cont");
        var sameBandHigh = builder.CreateLabel("nes_settile_parts_same_band_hi");
        var bandRowReady = builder.CreateLabel("nes_settile_parts_band_row_ready");
        var bandsDone = builder.CreateLabel("nes_settile_parts_bands_done");
        var notAnyMiss = builder.CreateLabel("nes_settile_parts_not_any_miss");
        var rowsDone = builder.CreateLabel("nes_settile_parts_rows_done");
        var world = builder.CreateLabel("nes_settile_parts_world");
        var startRow = builder.CreateLabel("nes_settile_parts_start_row");
        var wide = builder.CreateLabel("nes_settile_parts_wide");
        var wideHit = builder.CreateLabel("nes_settile_parts_wide_hit");

        builder.Label(parts);
        builder.StoreXAbsolute(Tc.PartChange);
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.BranchRelative(0x10, xKept); // BPL: CornerX >= 0
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.Label(xKept);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.Found);
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.BranchRelative(0x10, yKept); // BPL: CornerY >= 0
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.BandTopLow);
        builder.StoreAAbsolute(Tcs.BandTopHigh);
        builder.JumpAbsolute(startRow);
        builder.Label(yKept);
        builder.StoreAAbsolute(Tcs.BandTopHigh);
        builder.LoadAAbsolute(Tcs.CornerYLow);
        builder.StoreAAbsolute(Tcs.BandTopLow);
        builder.Label(startRow);
        builder.LoadAAbsolute(Tc.BoxTop);
        builder.StoreAAbsolute(Tc.Row);

        // A band: BandEnd = min(BandTop | bandHeight, EndY), PartX = CornerX.
        builder.Label(band);
        builder.LoadAAbsolute(Tcs.BandTopLow);
        builder.OrImmediate(bandHeight);
        builder.StoreAAbsolute(Tcs.BandEndLow);
        builder.LoadAAbsolute(Tcs.BandTopHigh);
        builder.StoreAAbsolute(Tcs.BandEndHigh);
        builder.LoadAAbsolute(Tcs.EndYLow);
        builder.CompareAbsolute(Tcs.BandEndLow);
        builder.LoadAAbsolute(Tcs.EndYHigh);
        builder.SubtractAbsolute(Tcs.BandEndHigh);
        builder.BranchRelative(0xB0, endKept); // BCS: EndY >= BandEnd
        builder.LoadAAbsolute(Tcs.EndYLow);
        builder.StoreAAbsolute(Tcs.BandEndLow);
        builder.LoadAAbsolute(Tcs.EndYHigh);
        builder.StoreAAbsolute(Tcs.BandEndHigh);
        builder.Label(endKept);
        builder.LoadAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.PartXLow);
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.StoreAAbsolute(Tcs.PartXHigh);
        builder.LoadXAbsolute(Tc.PartChange);

        // Scan changes until Tc.Row.
        builder.Label(changes);
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.JumpIf(0xF0, rest); // BEQ: list end
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 1));
        builder.CompareAbsolute(Tc.Row);
        builder.BranchRelative(0xF0, cell); // BEQ: on this band's row
        builder.JumpIf(0xB0, rest); // BCS: past this band's row
        EmitNextChange();
        builder.BranchRelative(0xD0, changes); // BNE: always (X <= 96)

        // A change on this band's row.
        builder.Label(cell);
        builder.LoadAAbsoluteX(Tc.Entries);
        builder.CompareAbsolute(Tc.BoxLeft);
        builder.JumpIf(0x90, next); // BCC: left of box
        builder.LoadAAbsolute(Tc.BoxRight);
        builder.CompareAbsoluteX(Tc.Entries);
        builder.JumpIf(0x90, rest); // BCC: right of box
        builder.StoreXAbsolute(Tc.PartChange);

        // CellLeft = entry.col << (3 + ChangeShiftX).
        builder.LoadAAbsoluteX(Tc.Entries);
        EmitByteShiftedLeftToWord(3 + ChangeShiftX, Tcs.CellLeftLow, Tcs.CellLeftHigh);

        // If PartX < CellLeft, query the unchanged run [PartX .. CellLeft - 1].
        builder.LoadAAbsolute(Tcs.PartXLow);
        builder.CompareAbsolute(Tcs.CellLeftLow);
        builder.LoadAAbsolute(Tcs.PartXHigh);
        builder.SubtractAbsolute(Tcs.CellLeftHigh);
        builder.BranchRelative(0xB0, changed); // BCS: PartX >= CellLeft
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xD0, decOk); // BNE
        builder.DecrementAbsolute(Tcs.CellLeftHigh);
        builder.Label(decOk);
        builder.DecrementAbsolute(Tcs.CellLeftLow);
        builder.CallSubroutine(world);
        builder.JumpIf(0xB0, hit); // BCS: world hit
        builder.IncrementAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xD0, changed); // BNE
        builder.IncrementAbsolute(Tcs.CellLeftHigh);

        // Changed cell: check Flags[tile] & SplitMask; fast-path adjacent changed cells on the same band.
        builder.Label(changed);
        builder.LoadXAbsolute(Tc.PartChange);
        builder.Label(changedFromList);
        builder.LoadAAbsoluteX(Tc.Entries); // prevCol
        builder.TransferAToY();
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 2)); // tile
        EmitNextChange();
        builder.StoreXAbsolute(Tc.PartChange);
        builder.TransferAToX();
        builder.LdaAbsoluteX(SetTileFlagsLabel);
        builder.And(Tcs.SplitMask);
        builder.JumpIf(0xD0, hit); // BNE: changed cell matches mask

        // Fast check: prevCol (Y) == BoxRight (< 255) ends this band immediately.
        builder.CompareYAbsolute(Tc.BoxRight);
        builder.BranchRelative(0xD0, notAtRight); // BNE: prevCol < BoxRight
        builder.CompareYImmediate(0xFF);
        builder.JumpIf(0xD0, nextBand); // BNE: BoxRight < 255 -> exact end of band
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.ClearCarry();
        builder.AddImmediate(cellWidth & 0xFF);
        builder.StoreAAbsolute(Tcs.CellLeftLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.AddImmediate(cellWidth >> 8);
        builder.StoreAAbsolute(Tcs.CellLeftHigh);
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.CompareAbsolute(Tcs.CellLeftLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.SubtractAbsolute(Tcs.CellLeftHigh);
        builder.JumpIf(0x90, nextBand); // BCC: past EndX
        builder.JumpAbsolute(restFromCellLeft);

        builder.Label(notAtRight);
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.ClearCarry();
        builder.AddImmediate(cellWidth & 0xFF);
        builder.StoreAAbsolute(Tcs.CellLeftLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.AddImmediate(cellWidth >> 8);
        builder.StoreAAbsolute(Tcs.CellLeftHigh);
        builder.LoadXAbsolute(Tc.PartChange);
        builder.CompareXAbsolute(Tcs.ListEnd);
        builder.BranchRelative(0xF0, restFromCellLeft); // BEQ: list end
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 1));
        builder.CompareAbsolute(Tc.Row);
        builder.BranchRelative(0xD0, restFromCellLeft); // BNE: later row
        builder.IncrementY(); // prevCol + 1
        builder.TransferYToA();
        builder.CompareAbsoluteX(Tc.Entries);
        builder.JumpIf(0xF0, changedFromList); // BEQ: adjacent changed cell!
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.StoreAAbsolute(Tcs.PartXLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.StoreAAbsolute(Tcs.PartXHigh);
        builder.JumpAbsolute(cell);

        builder.Label(restFromCellLeft);
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.StoreAAbsolute(Tcs.PartXLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.StoreAAbsolute(Tcs.PartXHigh);
        builder.JumpAbsolute(restAfterSave);

        builder.Label(next);
        EmitNextChange();
        builder.JumpAbsolute(changes);

        // Hit in the current band.
        builder.Label(hit);
        builder.LoadAAbsolute(Tcs.SplitMode);
        builder.BranchRelative(0xD0, notAny); // BNE
        builder.LoadAImmediate(1);
        builder.ClearCarry();
        builder.Return();
        builder.Label(notAny);
        builder.CompareImmediate(BoxHitTopMode);
        builder.BranchRelative(0xD0, fill); // BNE: BoxRowsMode
        builder.LoadXAbsolute(Tcs.BandTopHigh);
        builder.LoadAAbsolute(Tcs.BandTopLow);
        builder.AndImmediate(0xF8);
        builder.ClearCarry();
        builder.Return();

        // BoxRowsMode: mark the band's 8x8 rows relative to CornerYLow into Found, then advance to nextBand.
        builder.Label(fill);
        builder.LoadAAbsolute(Tcs.BandEndLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.BandTopLow);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.TransferAToX(); // rows in band, 1..8
        builder.LoadAImmediate(0);
        builder.Label(fillBit);
        builder.SetCarry();
        builder.RotateLeftA();
        builder.DecrementX();
        builder.BranchRelative(0xD0, fillBit); // BNE
        builder.TransferAToY(); // Y = band bits
        builder.LoadAAbsolute(Tcs.BandTopLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.CornerYLow);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.TransferAToX(); // shift offset, 0..7
        builder.TransferYToA();
        builder.Label(fillShift);
        builder.CompareXImmediate(0);
        builder.BranchRelative(0xF0, fillShifted); // BEQ
        builder.ShiftLeftA();
        builder.DecrementX();
        builder.BranchRelative(0xD0, fillShift); // BNE
        builder.Label(fillShifted);
        builder.OrAbsolute(Tcs.Found);
        builder.StoreAAbsolute(Tcs.Found);
        builder.JumpAbsolute(nextBand);

        // Trailing run [PartX .. EndX] of the current band.
        builder.Label(rest);
        builder.StoreXAbsolute(Tc.PartChange);
        builder.Label(restAfterSave);
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.CompareAbsolute(Tcs.PartXLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.SubtractAbsolute(Tcs.PartXHigh);
        builder.BranchRelative(0x90, nextBand); // BCC: none left
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.StoreAAbsolute(Tcs.CellLeftLow);
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.StoreAAbsolute(Tcs.CellLeftHigh);
        builder.CallSubroutine(world);
        builder.JumpIf(0xB0, hit); // BCS: world hit

        // Next band, with fast exit when Row == BoxBottom < 255.
        builder.Label(nextBand);
        builder.LoadAAbsolute(Tc.Row);
        builder.CompareAbsolute(Tc.BoxBottom);
        builder.BranchRelative(0xD0, nextBandCont); // BNE
        builder.CompareImmediate(0xFF);
        builder.BranchRelative(0xD0, bandsDone); // BNE: BoxBottom < 255 -> done
        builder.Label(nextBandCont);
        builder.LoadAAbsolute(Tcs.BandEndLow);
        builder.StoreAAbsolute(Tcs.BandTopLow);
        builder.LoadAAbsolute(Tcs.BandEndHigh);
        builder.StoreAAbsolute(Tcs.BandTopHigh);
        builder.IncrementAbsolute(Tcs.BandTopLow);
        builder.BranchRelative(0xD0, sameBandHigh); // BNE
        builder.IncrementAbsolute(Tcs.BandTopHigh);
        builder.Label(sameBandHigh);
        builder.LoadAAbsolute(Tcs.EndYLow);
        builder.CompareAbsolute(Tcs.BandTopLow);
        builder.LoadAAbsolute(Tcs.EndYHigh);
        builder.SubtractAbsolute(Tcs.BandTopHigh);
        builder.BranchRelative(0x90, bandsDone); // BCC: past EndY
        builder.IncrementAbsolute(Tc.Row);
        builder.BranchRelative(0xD0, bandRowReady); // BNE: still <= 255
        builder.LoadAAbsolute(Tcs.ListEnd);
        builder.StoreAAbsolute(Tc.PartChange); // past row 255: no change lies here
        builder.Label(bandRowReady);
        builder.JumpAbsolute(band);

        // No band matched (or all bands processed for BoxRowsMode).
        builder.Label(bandsDone);
        builder.LoadAAbsolute(Tcs.SplitMode);
        builder.BranchRelative(0xD0, notAnyMiss); // BNE
        builder.ClearCarry();
        builder.Return(); // A = 0
        builder.Label(notAnyMiss);
        builder.CompareImmediate(BoxHitTopMode);
        builder.BranchRelative(0xD0, rowsDone); // BNE
        builder.LoadAImmediate(0xFF);
        builder.TransferAToX();
        builder.ClearCarry();
        builder.Return();
        builder.Label(rowsDone);
        builder.LoadXAbsolute(Tcs.Found);
        builder.LoadAImmediate(0); // conservative first column 0
        builder.ClearCarry();
        builder.Return();

        // Part routine: queries [PartX .. CellLeft] x [BandTop .. BandEnd] through RowsRead.BoxEntry, 256 px at a time.
        // Returns carry set on hit.
        builder.Label(world);
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.PartXLow);
        builder.StoreAAbsolute(box.Columns);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.SubtractAbsolute(Tcs.PartXHigh);
        builder.BranchRelative(0xD0, wide); // BNE: wider than 256 pixels
        builder.LoadAAbsolute(Tcs.PartXLow);
        builder.StoreAAbsolute(box.ColumnLow);
        builder.LoadAAbsolute(Tcs.PartXHigh);
        builder.StoreAAbsolute(box.ColumnHigh);
        builder.LoadAAbsolute(Tcs.BandTopLow);
        builder.StoreAAbsolute(box.RowLow);
        builder.LoadAAbsolute(Tcs.BandTopHigh);
        builder.StoreAAbsolute(box.RowHigh);
        builder.LoadAAbsolute(Tcs.BandEndLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.BandTopLow);
        builder.StoreAAbsolute(box.Rows);
        builder.LoadAAbsolute(Tcs.SplitMask);
        builder.JumpAbsolute(boxEntry);

        builder.Label(wide);
        builder.LoadAAbsolute(Tcs.PartXLow);
        builder.StoreAAbsolute(box.ColumnLow);
        builder.LoadAAbsolute(Tcs.PartXHigh);
        builder.StoreAAbsolute(box.ColumnHigh);
        builder.LoadAAbsolute(Tcs.BandTopLow);
        builder.StoreAAbsolute(box.RowLow);
        builder.LoadAAbsolute(Tcs.BandTopHigh);
        builder.StoreAAbsolute(box.RowHigh);
        builder.LoadAAbsolute(Tcs.BandEndLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.BandTopLow);
        builder.StoreAAbsolute(box.Rows);
        builder.LoadAImmediate(0xFF);
        builder.StoreAAbsolute(box.Columns);
        builder.LoadAAbsolute(Tcs.SplitMask);
        builder.CallSubroutine(boxEntry);
        builder.BranchRelative(0xB0, wideHit); // BCS
        builder.IncrementAbsolute(Tcs.PartXHigh);
        builder.JumpAbsolute(world);
        builder.Label(wideHit);
        builder.Return();
    }

    // Unified changed-cell split for a repeating-scene camera box (#4820): maps signed screen X once through the shared
    // camera column step (falling back to unwrapped nes_settile_split when a mixed program's active scene shows once).
    // If the wrapped span fits within [0, P - 1] (or covers the whole scene width P), answers through a single
    // nes_settile_split call. If it crosses the wrap seam, splits into two contiguous unwrapped boxes
    // Piece 1 = [xStart .. P - 1] and Piece 2 = [0 .. wrapEnd], answering changed pieces via nes_settile_split and
    // unchanged pieces via boxEntry (or returning carry set when neither piece holds a change).
    private void EmitSetTileRoundSplit(string round, string? unwrapped)
    {
        var (boxEntry, box) = Collision.FlagRowsBoxTarget;
        var twoPieces = builder.CreateLabel("nes_settile_round_two");
        var endYNonNeg = builder.CreateLabel("nes_settile_round_endy_ok");
        var yReady = builder.CreateLabel("nes_settile_round_y_ready");
        var p1NoChange = builder.CreateLabel("nes_settile_round_p1_none");
        var p1HitTop = builder.CreateLabel("nes_settile_round_p1_top");
        var p1AnyMiss = builder.CreateLabel("nes_settile_round_p1_any_miss");
        var p1TopNotFirst = builder.CreateLabel("nes_settile_round_p1_top_not_first");
        var p1TopUncapped = builder.CreateLabel("nes_settile_round_p1_top_uncapped");
        var p2TopWorld = builder.CreateLabel("nes_settile_round_p2_top_world");
        var p2TopCheck = builder.CreateLabel("nes_settile_round_p2_top_check");
        var p2HadChange = builder.CreateLabel("nes_settile_round_p2_change");
        var p2HitTop = builder.CreateLabel("nes_settile_round_p2_top");
        var p2AnyMiss = builder.CreateLabel("nes_settile_round_p2_any_miss");
        var p2TopNotFirst = builder.CreateLabel("nes_settile_round_p2_top_not_first");
        var p2TopUncapped = builder.CreateLabel("nes_settile_round_p2_top_uncapped");
        var returnSavedHit = builder.CreateLabel("nes_settile_round_ret_saved");
        var returnCellLeft = builder.CreateLabel("nes_settile_round_ret_cellleft");
        var evalWorldHitTop = builder.CreateLabel("nes_settile_round_world_top");
        var evalWorldAny = builder.CreateLabel("nes_settile_round_world_any");
        var callWorldBoxPiece = builder.CreateLabel("nes_settile_round_world_box");

        builder.Label(round);
        builder.LoadAAbsolute(Tcs.SplitMode);
        builder.AndImmediate(~BoxRoundMode & 0xFF);
        builder.StoreAAbsolute(Tcs.SplitMode);

        // Save sub-pixel ((Camera.X & 7) + CornerXLow) & 7 on the stack, then map signed screen X once.
        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        builder.ClearCarry();
        builder.AddAbsolute(Tcs.CornerXLow);
        builder.AndImmediate(0x07);
        builder.PushA();

        builder.LoadAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Collision.CellQuery.HardwareXLow);
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.StoreAAbsolute(Collision.CellQuery.HardwareXHigh);
        Collision.EmitCallScrollWordColumn(Context);

        // Reconstruct CornerX = (HardwareX << 3) | subPixel in Tcs.CornerXLow/High.
        builder.LoadAAbsolute(Collision.CellQuery.HardwareXHigh);
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.LoadAAbsolute(Collision.CellQuery.HardwareXLow);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftAbsolute(Tcs.CornerXHigh);
        }

        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.PullA();
        builder.OrAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.CornerXLow);

        if (unwrapped is not null)
        {
            camera.EmitJumpIfActiveSceneShowsOnce(unwrapped);
        }

        // Compute P = activeWidth * 8 into Col.Temp (low) / Col.Temp2 (high).
        var mapWidth = camera.ConfiguredCamera().MapWidth;
        camera.EmitWidthOperand(mapWidth, high: true, builder.LoadAImmediate, builder.LoadAAbsolute);
        builder.StoreAAbsolute(Col.Temp2);
        camera.EmitWidthOperand(mapWidth, high: false, builder.LoadAImmediate, builder.LoadAAbsolute);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftAbsolute(Col.Temp2);
        }

        builder.StoreAAbsolute(Col.Temp);

        EmitWordPlusByte(Tcs.CornerXLow, Tcs.CornerXHigh, Col.WidthLess1, Tcs.EndXLow, Tcs.EndXHigh);
        EmitWordPlusByte(Tcs.CornerYLow, Tcs.CornerYHigh, Col.HeightLess1, Tcs.EndYLow, Tcs.EndYHigh);

        // Compare EndX against P: Y = low(EndX - P). RS1602 + RS1700 guarantee boxWidth <= P, so when EndX >= P the
        // wrapped tail always ends strictly before CornerX (two disjoint pieces).
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Col.Temp);
        builder.TransferAToY();
        builder.LoadAAbsolute(Tcs.EndXHigh);
        builder.SubtractAbsolute(Col.Temp2);
        builder.JumpIf(0xB0, twoPieces); // BCS: EndX >= P -> two disjoint pieces
        builder.JumpAbsolute(SetTileSplitLabel);

        // Two disjoint pieces: Piece 1 = [xStart .. P - 1], Piece 2 = [0 .. wrapEnd].
        builder.Label(twoPieces);
        builder.LoadAAbsolute(Tcs.EndYHigh);
        builder.BranchRelative(0x10, endYNonNeg); // BPL: EndY >= 0
        builder.SetCarry(); // box completely above row 0: let world query return no-hit
        builder.Return();
        builder.Label(endYNonNeg);
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.BranchRelative(0x10, yReady); // BPL: CornerY >= 0
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.CornerYLow);
        builder.StoreAAbsolute(Tcs.CornerYHigh);
        builder.Label(yReady);

        // Set EndX = P - 1 and push [width1Less1, xStartHigh, xStartLow, wrapEnd] on the stack (4 bytes).
        builder.LoadAAbsolute(Col.Temp);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Tcs.EndXLow);
        builder.LoadAAbsolute(Col.Temp2);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(Tcs.EndXHigh);

        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.CornerXLow);
        builder.PushA(); // width1Less1
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.PushA(); // xStartHigh
        builder.LoadAAbsolute(Tcs.CornerXLow);
        builder.PushA(); // xStartLow
        builder.TransferYToA();
        builder.PushA(); // wrapEnd

        // Piece 1: [xStart .. P - 1].
        builder.CallSubroutine(SetTileSplitLabel);
        builder.JumpIf(0xB0, p1NoChange); // BCS: Piece 1 had no change

        // Case A: Piece 1 had a change under it; answer is in (X, A).
        builder.StoreAAbsolute(Tcs.CellLeftLow);
        builder.StoreXAbsolute(Tcs.CellLeftHigh);
        builder.PullA(); // wrapEnd
        builder.StoreAAbsolute(Tcs.EndXLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.EndXHigh);
        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.PullA(); // discard xStartLow
        builder.PullA(); // discard xStartHigh
        builder.PullA(); // discard width1Less1

        builder.LoadAAbsolute(Tcs.SplitMode);
        builder.JumpIf(0xD0, p1HitTop); // BNE: BoxHitTopMode
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xF0, p1AnyMiss); // BEQ: Piece 1 missed
        builder.LoadAImmediate(1);
        builder.ClearCarry();
        builder.Return();
        builder.Label(p1AnyMiss);
        builder.CallSubroutine(SetTileSplitLabel); // Piece 2: [0 .. wrapEnd]
        builder.JumpIf(0xB0, evalWorldAny); // BCS: Piece 2 unchanged -> query world box
        builder.Return(); // carry clear, A = 0 or 1

        // Case A HitTop: Piece 1 returned hit1 in CellLeftLow/High.
        builder.Label(p1HitTop);
        builder.LoadAAbsolute(Tcs.CornerYLow);
        builder.AndImmediate(0xF8);
        builder.CompareAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xD0, p1TopNotFirst); // BNE
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.CompareAbsolute(Tcs.CellLeftHigh);
        builder.JumpIf(0xF0, returnCellLeft); // BEQ: hit on box's top row -> cannot be beaten
        builder.Label(p1TopNotFirst);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.BranchRelative(0x30, p1TopUncapped); // BMI: hit1 == 0xFFFF (miss)
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Tcs.EndYLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(Tcs.EndYHigh);
        builder.Label(p1TopUncapped);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.PushA();
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.PushA();
        builder.CallSubroutine(SetTileSplitLabel); // Piece 2: [0 .. wrapEnd]
        builder.JumpIf(0xB0, p2TopWorld); // BCS: Piece 2 unchanged -> query world box
        // Piece 2 answered hit2 in (X, A); if hit2 == 0xFFFF keep hit1, else return hit2.
        builder.Label(p2TopCheck);
        builder.PushA();
        builder.TransferXToA();
        builder.BranchRelative(0x30, returnSavedHit); // BMI: hit2 == 0xFFFF -> keep saved hit1
        builder.PullA(); // hit2Low
        builder.TransferAToY();
        builder.PullA(); // discard hit1Low
        builder.PullA(); // discard hit1High
        builder.TransferYToA();
        builder.ClearCarry();
        builder.Return();
        builder.Label(returnSavedHit);
        builder.PullA(); // discard hit2Low
        builder.PullA(); // hit1Low
        builder.TransferAToY();
        builder.PullA(); // hit1High
        builder.TransferAToX();
        builder.TransferYToA();
        builder.ClearCarry();
        builder.Return();

        builder.Label(p2TopWorld);
        builder.JumpAbsolute(evalWorldHitTop);

        // Case B: Piece 1 had no change under it; stack holds [width1Less1, xStartHigh, xStartLow, wrapEnd].
        builder.Label(p1NoChange);
        builder.PullA(); // wrapEnd
        builder.StoreAAbsolute(Tcs.EndXLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tcs.EndXHigh);
        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.CallSubroutine(SetTileSplitLabel); // Piece 2: [0 .. wrapEnd]
        builder.BranchRelative(0x90, p2HadChange); // BCC: Piece 2 had a change
        builder.PullA(); // discard xStartLow
        builder.PullA(); // discard xStartHigh
        builder.PullA(); // discard width1Less1
        builder.SetCarry(); // neither piece had any change: let world query answer
        builder.Return();

        // Piece 2 had a change (answer in (X, A)); restore Piece 1 into CornerX/EndX for world box fallback.
        builder.Label(p2HadChange);
        builder.StoreAAbsolute(Tcs.CellLeftLow);
        builder.StoreXAbsolute(Tcs.CellLeftHigh);
        builder.PullA(); // xStartLow
        builder.StoreAAbsolute(Tcs.CornerXLow);
        builder.PullA(); // xStartHigh
        builder.StoreAAbsolute(Tcs.CornerXHigh);
        builder.PullA(); // width1Less1
        builder.ClearCarry();
        builder.AddAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(Tcs.EndXLow);

        builder.LoadAAbsolute(Tcs.SplitMode);
        builder.BranchRelative(0xD0, p2HitTop); // BNE: BoxHitTopMode
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xF0, p2AnyMiss); // BEQ: Piece 2 missed -> check Piece 1 via world box
        builder.LoadAImmediate(1);
        builder.ClearCarry();
        builder.Return();
        builder.Label(p2AnyMiss);
        builder.Label(evalWorldAny);
        builder.CallSubroutine(callWorldBoxPiece);
        builder.LoadAImmediate(0);
        builder.RotateLeftA(); // carry -> 0 or 1
        builder.ClearCarry();
        builder.Return();

        // Case B HitTop: Piece 2 returned hit2 in CellLeftLow/High; check Piece 1 via world box.
        builder.Label(p2HitTop);
        builder.LoadAAbsolute(Tcs.CornerYLow);
        builder.AndImmediate(0xF8);
        builder.CompareAbsolute(Tcs.CellLeftLow);
        builder.BranchRelative(0xD0, p2TopNotFirst); // BNE
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.CompareAbsolute(Tcs.CellLeftHigh);
        builder.BranchRelative(0xF0, returnCellLeft); // BEQ: hit on box's top row -> cannot be beaten
        builder.Label(p2TopNotFirst);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.BranchRelative(0x30, p2TopUncapped); // BMI: hit2 == 0xFFFF (miss)
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Tcs.EndYLow);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(Tcs.EndYHigh);
        builder.Label(p2TopUncapped);
        builder.LoadAAbsolute(Tcs.CellLeftHigh);
        builder.PushA();
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.PushA();

        // Shared world-box HitTop fallback: stack holds [savedHitHigh, savedHitLow]; Piece in CornerX/EndX x CornerY/EndY.
        builder.Label(evalWorldHitTop);
        builder.CallSubroutine(callWorldBoxPiece);
        var worldHit = builder.CreateLabel("nes_settile_round_world_hit");
        builder.BranchRelative(0xB0, worldHit); // BCS: world box hit strictly above savedHit
        builder.PullA(); // savedHitLow
        builder.TransferAToY();
        builder.PullA(); // savedHitHigh
        builder.TransferAToX();
        builder.TransferYToA();
        builder.ClearCarry();
        builder.Return();
        builder.Label(worldHit);
        builder.PullA(); // discard savedHitLow
        builder.PullA(); // discard savedHitHigh
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAAbsolute(box.RowLow);
        for (var shift = 0; shift < SdkAabbWorldTiles.Shift; shift++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        }

        builder.LoadXZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.ClearCarry();
        builder.Return();

        builder.Label(returnCellLeft);
        builder.LoadXAbsolute(Tcs.CellLeftHigh);
        builder.LoadAAbsolute(Tcs.CellLeftLow);
        builder.ClearCarry();
        builder.Return();

        // Helper: queries [CornerX .. EndX] (width <= 255) x [CornerY .. EndY] (height <= 255) via boxEntry.
        builder.Label(callWorldBoxPiece);
        builder.LoadAAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(box.ColumnLow);
        builder.LoadAAbsolute(Tcs.CornerXHigh);
        builder.StoreAAbsolute(box.ColumnHigh);
        builder.LoadAAbsolute(Tcs.CornerYLow);
        builder.StoreAAbsolute(box.RowLow);
        builder.LoadAAbsolute(Tcs.CornerYHigh);
        builder.StoreAAbsolute(box.RowHigh);
        builder.LoadAAbsolute(Tcs.EndXLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.CornerXLow);
        builder.StoreAAbsolute(box.Columns);
        builder.LoadAAbsolute(Tcs.EndYLow);
        builder.SetCarry();
        builder.SubtractAbsolute(Tcs.CornerYLow);
        builder.StoreAAbsolute(box.Rows);
        builder.LoadAAbsolute(Tcs.SplitMask);
        builder.JumpAbsolute(boxEntry);
    }

    // sumLow/High = wordLow/High + byteAtOffset.
    private void EmitWordPlusByte(ushort wordLow, ushort wordHigh, ushort offset, ushort sumLow, ushort sumHigh)
    {
        builder.LoadAAbsolute(wordLow);
        builder.ClearCarry();
        builder.AddAbsolute(offset);
        builder.StoreAAbsolute(sumLow);
        builder.LoadAAbsolute(wordHigh);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(sumHigh);
    }

    // A = byte value: low/high = A << shift (unsigned 16-bit). Fast nibble split when shift == 4.
    private void EmitByteShiftedLeftToWord(int shift, ushort low, ushort high)
    {
        if (shift == 4)
        {
            builder.TransferAToX();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.StoreAAbsolute(low);
            builder.TransferXToA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.StoreAAbsolute(high);
            return;
        }

        builder.StoreAAbsolute(low);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(high);
        builder.LoadAAbsolute(low);
        for (var step = 0; step < shift; step++)
        {
            builder.ShiftLeftA();
            builder.RotateLeftAbsolute(high);
        }

        builder.StoreAAbsolute(low);
    }

    // startLow/High = the first and endLow/High = the last position a box covers on one axis, signed words: first and
    // last = the authored cells they lie in, each shifted right by `shift`, a position before the world counting as its
    // first and one past 255 cells as the 255th. Jumps to `none` when the box ends before the world or starts past 255
    // cells. Uses Tc.ProbeX/ProbeY and Col.Temp/Temp2 (never touching RowsRead.Box).
    private void EmitCellRange(ushort startLow, ushort startHigh, ushort endLow, ushort endHigh, int shift, ushort first, ushort last, string none)
    {
        var started = builder.CreateLabel("nes_settile_box_started");
        var positive = builder.CreateLabel("nes_settile_box_positive");
        var ends = builder.CreateLabel("nes_settile_box_ends");
        builder.LoadAAbsolute(endHigh);
        builder.BranchRelative(0x10, started); // BPL
        builder.JumpAbsolute(none); // the box ends before the world
        builder.Label(started);
        builder.LoadAAbsolute(startLow);
        builder.StoreAAbsolute(Tc.ProbeX);
        builder.LoadAAbsolute(startHigh);
        builder.StoreAAbsolute(Tc.ProbeY);
        builder.BranchRelative(0x10, positive); // BPL
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tc.ProbeX);
        builder.StoreAAbsolute(Tc.ProbeY);
        builder.Label(positive);
        if (shift == 4)
        {
            var clampLast = builder.CreateLabel("nes_settile_box_clamp_last");
            builder.LoadAAbsolute(Tc.ProbeY);
            builder.CompareImmediate(16);
            builder.JumpIf(0xB0, none); // BCS: start >= 4096 (past 255 cells)
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.StoreAAbsolute(Tc.ProbeY);
            builder.LoadAAbsolute(Tc.ProbeX);
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.OrAbsolute(Tc.ProbeY);
            builder.StoreAAbsolute(first);
            builder.LoadAAbsolute(endHigh);
            builder.CompareImmediate(16);
            builder.BranchRelative(0xB0, clampLast); // BCS: end >= 4096
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.StoreAAbsolute(Tc.ProbeY);
            builder.LoadAAbsolute(endLow);
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.OrAbsolute(Tc.ProbeY);
            builder.JumpAbsolute(ends);
            builder.Label(clampLast);
            builder.LoadAImmediate(0xFF);
            builder.Label(ends);
            builder.StoreAAbsolute(last);
            return;
        }

        builder.LoadAAbsolute(endLow);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(endHigh);
        builder.StoreAAbsolute(Col.Temp2);
        for (var step = 0; step < shift; step++)
        {
            builder.ShiftRightAbsolute(Tc.ProbeY);
            builder.RotateRightAbsolute(Tc.ProbeX);
            builder.ShiftRightAbsolute(Col.Temp2);
            builder.RotateRightAbsolute(Col.Temp);
        }

        builder.LoadAAbsolute(Tc.ProbeY);
        builder.JumpIf(0xD0, none); // BNE: it starts past every change
        builder.LoadAAbsolute(Tc.ProbeX);
        builder.StoreAAbsolute(first);
        builder.LoadAAbsolute(Col.Temp);
        builder.LoadXAbsolute(Col.Temp2);
        builder.BranchRelative(0xF0, ends); // BEQ: X was 0 (LDX sets Z)
        builder.LoadAImmediate(0xFF);
        builder.Label(ends);
        builder.StoreAAbsolute(last);
    }

    // SetTile with the corner in the change scratch and Tc.Tile = the tile's number: A = 1 after the cell takes
    // the tile and its redraw is queued, or 0, changing nothing, when the pixel is outside the world, the world lacks
    // the tile, the queue has no room or the list is full.
    private void EmitSetTileSetRoutine()
    {
        var zero = builder.CreateLabel("nes_settile_set_zero");
        var found = builder.CreateLabel("nes_settile_set_found");
        var draw = builder.CreateLabel("nes_settile_set_draw");
        var move = builder.CreateLabel("nes_settile_set_move");
        var put = builder.CreateLabel("nes_settile_set_put");
        var cells = ChangeCellWidth * ChangeCellHeight;
        builder.Label(SetTileLabel);
        builder.LoadXImmediate(0);
        builder.LoadYImmediate(0);
        builder.CallSubroutine(SetTileCellLabel);
        builder.JumpIf(0xB0, zero); // BCS: outside the world
        builder.Label(SetTileFoundCellLabel);
        if (ChangePlan.RefusedWhileActivating)
        {
            // Refused while a world activation is pending, as the plan says (#1694): here the activation empties the
            // list when it begins and the old world stays active until its commit, so a change in between would
            // outlive the activation.
            builder.LoadAAbsolute(camera.Activation.NextNameTableChunk);
            builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
            builder.JumpIf(0xD0, zero); // BNE: an activation is pending
        }

        EmitJumpUnlessCellInActiveWorld(zero);
        builder.CallSubroutine(SetTileWorldLabel);
        builder.JumpIf(0xB0, zero); // BCS: the world has no tile SetTile draws
        builder.LoadYAbsolute(Tc.Tile);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.JumpIf(0xF0, zero); // BEQ: not this one
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.ClearCarry();
        builder.AddImmediate(SetTileNames.Count);
        builder.StoreAAbsolute(Col.VramLow);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Col.VramHigh);
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.QueueTiles - cells + 1);
        builder.JumpIf(0xB0, zero); // BCS: no room for its redraw this frame, its tiles and the attribute beside them
        builder.CallSubroutine(SetTileLookupLabel);
        builder.JumpIf(0x90, found); // BCC: the cell changed already

        builder.LoadAAbsolute(Tc.Count);
        builder.CompareImmediate(WorldTileChanges.Capacity);
        builder.JumpIf(0xB0, zero); // BCS: the list is full

        // A new change in its place in the list's order (#4125), on rows and columns the changes then cover (#4285):
        // the changes past it move one place on, from the last.
        EmitWidenChangeBounds();
        builder.CallSubroutine(SetTileLookupLabel); // X = its place, Tcs.ListEnd = the list's end
        builder.StoreXAbsolute(Col.Temp);
        builder.LoadYAbsolute(Tcs.ListEnd);
        builder.Label(move);
        builder.CompareYAbsolute(Col.Temp);
        builder.BranchRelative(0xF0, put); // BEQ: the bytes past its place have moved
        builder.LoadAAbsoluteY((ushort)(Tc.Entries - 1));
        builder.StoreAAbsoluteY((ushort)(Tc.Entries + 2));
        builder.DecrementY();
        builder.BranchRelative(0xD0, move); // BNE: else its place is the first
        builder.Label(put);
        builder.LoadAAbsolute(Tc.Column);
        builder.StoreAAbsoluteX(Tc.Entries);
        builder.LoadAAbsolute(Tc.Row);
        builder.StoreAAbsoluteX((ushort)(Tc.Entries + 1));
        builder.LoadAAbsolute(Tc.Tile);
        builder.StoreAAbsoluteX((ushort)(Tc.Entries + 2));
        builder.IncrementAbsolute(Tc.Count);
        builder.JumpAbsolute(draw);

        builder.Label(found);
        builder.LoadAAbsolute(Tc.Tile);
        builder.StoreAAbsoluteX((ushort)(Tc.Entries + 2));

        // Each 8x8 tile of the cell, through Scene.Collect's enqueue, by the entry that joins no edge list: a prepared
        // column takes its changes from the list of changes. The tiles' table is in VramLow/High, which the
        // enqueue overwrites, so it moves to the pointer scratch first.
        builder.Label(draw);
        for (var y = 0; y < ChangeCellHeight; y++)
        {
            for (var x = 0; x < ChangeCellWidth; x++)
            {
                if (y == 0 && x == 0)
                {
                    builder.LoadAAbsolute(Col.VramLow);
                    builder.StoreAAbsolute(Col.SourceLow);
                    builder.LoadAAbsolute(Col.VramHigh);
                    builder.StoreAAbsolute(Col.TileIndex);
                }

                builder.LoadAAbsolute(Col.SourceLow);
                builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
                builder.LoadAAbsolute(Col.TileIndex);
                builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
                builder.LoadAAbsolute(Tc.Tile);
                for (var shift = 0; shift < ChangeShiftX + ChangeShiftY; shift++)
                {
                    builder.ShiftLeftA();
                }

                if (y * ChangeCellWidth + x != 0)
                {
                    builder.ClearCarry();
                    builder.AddImmediate(y * ChangeCellWidth + x);
                }

                builder.TransferAToY();
                builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
                builder.StoreAAbsolute(Col.Tile);
                builder.LoadAAbsolute(Tc.Row);
                for (var shift = 0; shift < ChangeShiftY; shift++)
                {
                    builder.ShiftLeftA();
                }

                if (y != 0)
                {
                    builder.ClearCarry();
                    builder.AddImmediate(y);
                }

                builder.StoreAAbsolute(Col.EnqueueRow);
                builder.LoadAAbsolute(Tc.Column);
                EmitCellColumnFromAuthored(ChangeShiftX, x, Col.EnqueueColumn, Col.EnqueueColumnHigh);
                builder.LoadAAbsolute(Col.SourceLow);
                builder.PushA();
                builder.LoadAAbsolute(Col.TileIndex);
                builder.PushA();
                var last = SetsCellPalettes && y == ChangeCellHeight - 1 && x == ChangeCellWidth - 1;
                if (last)
                {
                    builder.LoadAAbsolute(Redraws.QueueCount);
                    builder.PushA();
                }

                builder.CallSubroutine(SetTileEnqueueLabel);
                if (last)
                {
                    builder.PullA();
                    builder.StoreAAbsolute(Col.Temp2);
                }

                builder.PullA();
                builder.StoreAAbsolute(Col.TileIndex);
                builder.PullA();
                builder.StoreAAbsolute(Col.SourceLow);
            }
        }

        // The cell's attribute follows its last tile into the queue (#3709); a cell whose tiles a column's commit
        // writes takes its palette there (EmitCellPaletteStaging). Its palette follows the pictures in the world's table.
        if (SetsCellPalettes)
        {
            var drawn = builder.CreateLabel("nes_settile_set_drawn");
            builder.LoadAAbsolute(Col.Temp2);
            builder.CompareAbsolute(Redraws.QueueCount);
            builder.JumpIf(0xF0, drawn); // BEQ: its last tile did not join the queue
            builder.LoadAAbsolute(Col.SourceLow);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.LoadAAbsolute(Col.TileIndex);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.LoadAAbsolute(Tc.Tile);
            builder.ClearCarry();
            builder.AddImmediate(SetTilePaletteOffset);
            builder.TransferAToY();
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsolute(Col.Tile);
            builder.CallSubroutine(CellAttributeLabel);
            builder.Label(drawn);
        }

        builder.LoadAImmediate(1);
        builder.Return();
        builder.Label(zero);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    private const string CellAttributeLabel = "nes_cell_attribute";
    internal const string CellPaletteStageLabel = "nes_cell_palette_stage";
    private const string CellAttributeGroupsLabel = "nes_cell_attribute_groups";
    private const string CellAttributeHalvesLabel = "nes_cell_attribute_halves";
    private const string CellAttributeMasksLabel = "nes_cell_attribute_masks";
    private const string CellAttributeValuesLabel = "nes_cell_attribute_values";

    private bool StagesCellPalettes => WritesCellPalettes && (PatchesPackedColumns || camera.NeedsSceneRowsEngine || setup.StagesPlainCellPalettes);

    private void EmitImageHalfShiftToA()
    {
        if (camera.ConstantStartColumn is { } start) { builder.LoadAImmediate((-start) / 2); return; }
        builder.LoadAImmediate(0);
        builder.SetCarry();
        builder.SubtractAbsolute(camera.Activation.StartColumn);
        builder.ShiftRightA();
    }

    // After the enqueue of a changed or collected cell's last tile into the queue, which leaves the tile's NameRow and
    // TargetColumn, with the cell's new palette in Tile (#3709, #4002): the queue's next entry writes the cell's quadrant
    // of the attribute byte over that tile, its byte the quadrant times 4 plus the palette (the drain's read, modify and
    // write), stamped as the tile is, so the drain keeps or drops both alike.
    private void EmitCellAttributeRoutine()
    {
        var entries = Redraws.Queue;
        builder.Label(CellAttributeLabel);
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.TransferAToX();

        // Temp = the tile's row in its name table, Y = the high byte of the name table's attribute bytes: from background
        // row 30 those of the lower four-screen name tables.
        builder.LoadYImmediate(0x23);
        builder.LoadAAbsolute(Col.NameRow);
        if (CollectReachesLowerNameTables)
        {
            var upper = builder.CreateLabel("nes_cell_attribute_upper");
            builder.CompareImmediate(NesHardwareGeometry.NameTableRows);
            builder.BranchRelative(0x90, upper); // BCC
            builder.SubtractImmediate(NesHardwareGeometry.NameTableRows); // the carry is set
            builder.LoadYImmediate(0x2B);
            builder.Label(upper);
        }

        builder.StoreAAbsolute(Col.Temp);

        // The address: the right name table's from ring column 32; the byte of the tile's four rows and four columns.
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.AndImmediate(0x20);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAAbsolute(Col.Temp2);
        builder.TransferYToA();
        builder.OrAbsolute(Col.Temp2);
        builder.StoreAAbsoluteX(entries);
        builder.LoadAAbsolute(Col.Temp);
        builder.AndImmediate(0x1C);
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Col.Temp2);
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.AndImmediate(0x1F);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.OrAbsolute(Col.Temp2);
        builder.OrImmediate(0xC0);
        builder.StoreAAbsoluteX((ushort)(entries + 1));

        // The quadrant, the lower pair of rows' and the right pair of columns', times 4.
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.AndImmediate(0x02);
        builder.ShiftRightA();
        builder.StoreAAbsolute(Col.Temp2);
        builder.LoadAAbsolute(Col.Temp);
        builder.AndImmediate(0x02);
        builder.OrAbsolute(Col.Temp2);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Col.Temp2);

        // Plus the palette.
        builder.LoadAAbsolute(Col.Tile);
        builder.OrAbsolute(Col.Temp2);
        builder.StoreAAbsoluteX((ushort)(entries + 2));
        builder.LoadAAbsoluteX((ushort)(entries - 1));
        builder.StoreAAbsoluteX((ushort)(entries + 3));
        builder.IncrementAbsolute(Redraws.QueueCount);
        builder.Return();
    }

    // Whether staged cell palettes must stage each 2-column half of a ring attribute block independently because a
    // horizontally repeating packed scene's width is not a multiple of 4 (#1563, #4035).
    private bool SplitsStagedCellPalettes => CollectKeepsColumnLead && camera.SplitsWrappedAttributes;

    /// <summary>
    /// In nes_collect_patch_slots, after the edge lists' tiles (#3709, #4002, #3996): each resident column slot's staged
    /// attribute bytes take the quadrant of every collected cell, then of every change, in the slot's attribute block,
    /// the band's staged slot included.
    /// </summary>
    private void EmitCellPaletteStaging(IReadOnlyList<ushort> slots)
    {
        if (!StagesCellPalettes)
        {
            return;
        }

        var slotLayout = camera.StagedSlotLayout;
        for (var slot = 0; slot < slotLayout.SlotCount; slot++)
        {
            var metadata = slotLayout.SlotMetadata(slot);
            var nextSlot = builder.CreateLabel("nes_cell_staged_next_slot");
            builder.LoadAAbsolute((ushort)(metadata + slotLayout.StateOffset));
            builder.CompareImmediate(slotLayout.ResidentState);
            builder.JumpIf(0xD0, nextSlot); // BNE
            builder.LoadAAbsolute((ushort)(metadata + slotLayout.AxisOffset));
            builder.CompareImmediate(slotLayout.ColumnAxis);
            builder.JumpIf(0xD0, nextSlot); // BNE

            builder.LoadAImmediate(checked((byte)(slots[slot] - slots[0])));
            builder.StoreAAbsolute(Col.Scratch);
            if (SplitsStagedCellPalettes)
            {
                EmitStageSplitBlockCellPalettes(metadata);
            }
            else
            {
                EmitShiftRightTwoToSubColumn(
                    (ushort)(metadata + slotLayout.WorldEdgeLowOffset),
                    (ushort)(metadata + slotLayout.WorldEdgeHighOffset),
                    zeroPageLow: false);
                builder.CallSubroutine(CellPaletteStageLabel);
            }

            builder.Label(nextSlot);
        }
    }

    // For a repeating packed scene whose width is not a multiple of 4 (#1563, #4035): calls the shared
    // WrappedBlockHalvesLabel routine to obtain s_L (left half, quadrantX = 0) and s_R (right half, quadrantX = 1),
    // then stages each authored 16x16 column's cell palettes into its half of the slot's attribute bytes.
    private void EmitStageSplitBlockCellPalettes(ushort metadata)
    {
        var slotLayout = camera.StagedSlotLayout;
        var afterLeft = builder.CreateLabel("nes_cell_split_after_left");
        var afterRight = builder.CreateLabel("nes_cell_split_after_right");
        // Safe to stage through CommitWorldEdge*/CommitTarget here: nes_collect_patch_slots runs synchronously on the
        // main thread after prepare, and nothing reads those request fields until the next fill or stage sets them.
        builder.LoadAAbsolute((ushort)(metadata + slotLayout.WorldEdgeLowOffset));
        builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
        builder.LoadAAbsolute((ushort)(metadata + slotLayout.WorldEdgeHighOffset));
        builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
        builder.LoadAAbsolute((ushort)(metadata + slotLayout.TargetOffset));
        builder.StoreAAbsolute(Packed.CommitTarget);
        builder.CallSubroutine(slotLayout.WrappedBlockHalvesLabel);

        // Save s_R across CellPaletteStageLabel, then stage left half (camera.TrimSideAddress = 0, Col.SubColumn = s_L / 2).
        builder.LoadAAbsolute(slotLayout.WrappedRightColumnLow);
        builder.PushA();
        builder.LoadAAbsolute(slotLayout.WrappedRightColumnHigh);
        builder.PushA();

        builder.LoadAAbsolute(slotLayout.WrappedLeftColumnHigh);
        builder.BranchRelative(0x30, afterLeft); // BMI: negative column on a shown-once active scene
        builder.ShiftRightA();
        builder.LoadAAbsolute(slotLayout.WrappedLeftColumnLow);
        builder.RotateRightA();
        builder.StoreAAbsolute(Col.SubColumn);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(camera.TrimSideAddress);
        builder.CallSubroutine(CellPaletteStageLabel);
        builder.Label(afterLeft);

        // Restore s_R and stage right half (camera.TrimSideAddress = 1, Col.SubColumn = s_R / 2).
        builder.PullA();
        builder.StoreAAbsolute(Col.ColumnHigh);
        builder.PullA();
        builder.StoreAAbsolute(Col.Column);
        builder.LoadAAbsolute(Col.ColumnHigh);
        builder.BranchRelative(0x30, afterRight); // BMI: negative column on a shown-once active scene
        builder.ShiftRightA();
        builder.LoadAAbsolute(Col.Column);
        builder.RotateRightA();
        builder.StoreAAbsolute(Col.SubColumn);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(camera.TrimSideAddress);
        builder.CallSubroutine(CellPaletteStageLabel);
        builder.Label(afterRight);
    }

    // Col.SubColumn = column / 4 (16-bit when `high` is given).
    internal void EmitShiftRightTwoToSubColumn(ushort low, ushort? high, bool zeroPageLow)
    {
        if (high is { } hi)
        {
            builder.LoadAAbsolute(hi);
            builder.StoreAAbsolute(Col.Temp2);
        }

        if (zeroPageLow) builder.LoadAZeroPage((byte)low); else builder.LoadAAbsolute(low);
        for (var i = 0; i < 2; i++)
        {
            if (high is not null) { builder.ShiftRightAbsolute(Col.Temp2); builder.Emit(0x6A); } else builder.ShiftRightA();
        }

        builder.StoreAAbsolute(Col.SubColumn);
    }

    // Col.SubColumn = a staged column's attribute block, Col.Scratch = its byte offset from camera.SingleSceneSlotStart:
    // overlays the quadrants of every collected cell, then of every changed cell, in that block (#3996).
    private void EmitCellPaletteStageRoutine()
    {
        var collects = CollectsCellPalettes;
        var sets = SetsTiles && SetsCellPalettes && ChangeWorlds.Count != 0;
        var done = builder.CreateLabel("nes_cell_palette_stage_done");
        builder.Label(CellPaletteStageLabel);
        if (collects)
        {
            if (sets)
            {
                builder.LoadAAbsolute(Col.SubColumn);
                builder.PushA();
            }

            builder.CallSubroutine(CollectStagedLabel);
            if (sets)
            {
                builder.PullA();
                builder.StoreAAbsolute(Col.SubColumn);
            }
        }

        if (sets)
        {
            builder.LoadAAbsolute(Tc.Count);
            builder.JumpIf(0xF0, done); // BEQ: no change
            builder.CallSubroutine(SetTileWorldLabel);
            builder.JumpIf(0xB0, done); // BCS: the world has no tile SetTile draws
            EmitSetTileStagedAttributes(camera.SingleSceneSlotStart);
        }

        builder.Label(done);
        builder.Return();
    }

    // The changes of the slot's attribute block, Col.SubColumn, into the staged attribute bytes from `staged` + Col.Scratch,
    // with the world's table at the pointer scratch.
    private void EmitSetTileStagedAttributes(ushort staged)
    {
        var loop = builder.CreateLabel("nes_settile_staged_loop");
        var next = builder.CreateLabel("nes_settile_staged_next");
        var kept = builder.CreateLabel("nes_settile_staged_kept");
        var shiftsImage = camera.BackgroundReader == NesBackgroundReaderKind.Image && camera.ImageStartsLeft;
        builder.LoadAAbsolute(Tc.Count);
        builder.StoreAAbsolute(Col.Left);
        builder.LoadXImmediate(0);
        builder.Label(loop);
        if (shiftsImage)
        {
            EmitImageHalfShiftToA();
            builder.StoreAAbsolute(Col.Temp2);
            builder.LoadAAbsoluteX(Tc.Entries);
            builder.ClearCarry();
            builder.AddAbsolute(Col.Temp2);
        }
        else
        {
            builder.LoadAAbsoluteX(Tc.Entries);
        }

        builder.StoreAAbsolute(Col.Temp2);
        if (!SplitsStagedCellPalettes)
        {
            builder.ShiftRightA();
        }

        builder.CompareAbsolute(Col.SubColumn);
        builder.JumpIf(0xD0, next); // BNE: another block
        // The merge takes X, so the entry's index waits on the stack, whichever way the merge ends.
        builder.TransferXToA();
        builder.PushA();
        builder.LoadYAbsoluteX((ushort)(Tc.Entries + 1));
        EmitMergeCellPalette(staged, SplitsStagedCellPalettes ? camera.TrimSideAddress : Col.Temp2, kept, () =>
        {
            // Plus the tile's palette, past the world's availability bytes and pictures.
            builder.StoreAAbsolute(Col.Temp2);
            builder.LoadAAbsoluteX((ushort)((ushort)(Tc.Entries + 2)));
            builder.ClearCarry();
            builder.AddImmediate(SetTileNames.Count + SetTilePaletteOffset);
            builder.TransferAToY();
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.OrAbsolute(Col.Temp2);
        });
        builder.Label(kept);
        builder.PullA();
        builder.TransferAToX();
        builder.Label(next);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.DecrementAbsolute(Col.Left);
        builder.JumpIf(0xD0, loop); // BNE
    }

    // Y = a cell's row of 16x16 cells, `column` its column: merges its palette into its staged attribute byte, from
    // `staged` + Col.Scratch, or branches to `skip` for a row the column does not stage. `orPalette` runs with A = the
    // cell's quadrant times 4 and X as the caller left it, after `column` is read, so it may reuse that slot, and leaves
    // A = that plus the palette. Takes Col.Temp, X and Y.
    private void EmitMergeCellPalette(ushort staged, ushort column, string skip, Action orPalette)
    {
        builder.LdaAbsoluteY(CellAttributeGroupsLabel);
        builder.JumpIf(0x30, skip); // BMI: a row the column does not stage
        builder.ClearCarry();
        builder.AddAbsolute(Col.Scratch);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(column);
        builder.AndImmediate(0x01);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.OrAbsoluteY(CellAttributeHalvesLabel);
        orPalette();
        builder.TransferAToX();
        builder.LoadYAbsolute(Col.Temp);
        builder.LoadAAbsoluteY(staged);
        builder.AndAbsoluteX(CellAttributeMasksLabel);
        builder.OrAbsoluteX(CellAttributeValuesLabel);
        builder.StoreAAbsoluteY(staged);
    }

    // By the quadrant times 4 plus the palette: the bits the other quadrants keep, and the palette in the quadrant's.
    // The staged merge and the vertical blank's attribute write read them.
    private void EmitCellAttributeMergeTables()
    {
        builder.Label(CellAttributeMasksLabel);
        builder.Emit(Enumerable.Range(0, 16).Select(index => (byte)~(0x03 << (index >> 2 << 1))).ToArray());
        builder.Label(CellAttributeValuesLabel);
        builder.Emit(Enumerable.Range(0, 16).Select(index => (byte)((index & 0x03) << (index >> 2 << 1))).ToArray());
    }

    // By row of 16x16 cells: the staged attribute byte of the cell's rows, from the slot's first byte, or $FF past the
    // rows a column stages; and the lower pair of rows' quadrants, times 8, as the attribute write's index takes them.
    private void EmitCellPaletteStagingRows()
    {
        var collects = CollectsCellPalettes;
        var sets = SetsTiles && SetsCellPalettes && ChangeWorlds.Count != 0;
        if (!(collects || sets))
        {
            return;
        }

        var bandStart = camera.BackgroundReader == NesBackgroundReaderKind.Lead ? camera.CameraConfig!.Value.ColumnCommit!.Value.Start : CollectStreamY;
        var bandLength = camera.BackgroundReader == NesBackgroundReaderKind.Lead ? camera.CameraConfig!.Value.ColumnCommit!.Value.Length : CollectRows;
        var groups = camera.SceneAttributeGroups();
        var rows = Math.Max(
            sets ? ChangeWorlds.Max(world => world.Changes.Rows) : 0,
            collects ? CollectWorlds.Where(world => world.Palettes is not null).Max(world => world.Collectibles.Height / 2) : 0);
        var cells = Enumerable.Range(0, rows).Select(row => row * 2).ToArray();
        builder.Label(CellAttributeGroupsLabel);
        builder.Emit(cells.Select(row =>
        {
            if (row + 2 > bandLength)
            {
                return (byte)0xFF;
            }

            var nameRow = (bandStart + row) % NesHardwareGeometry.FourScreenRows;
            var group = groups.Single(group => nameRow >= group.Row && nameRow < group.Row + group.Rows);
            return checked((byte)(NesPackedCameraRuntime.AttributeStagingOffset + group.PayloadIndex));
        }).ToArray());
        builder.Label(CellAttributeHalvesLabel);
        builder.Emit(cells.Select(row => (byte)(((bandStart + row) % NesHardwareGeometry.NameTableRows & 0x02) << 2)).ToArray());
    }

    // The inclusive world-pixel Y and X bounds of the changed cells take in (Tc.Column, Tc.Row): those of the cell
    // alone for the list's first change (#3933, #4285). Uses Col.Temp and Col.Temp2.
    private void EmitWidenChangeBounds()
    {
        var count = builder.CreateLabel("nes_settile_bounds_count");
        builder.LoadAAbsolute(Tc.Count);
        builder.BranchRelative(0xD0, count); // BNE: the list holds a change
        builder.LoadAImmediate(0xFF);
        builder.StoreAAbsolute(Tc.ChangeTopLow);
        builder.StoreAAbsolute(Tc.ChangeTopHigh);
        builder.StoreAAbsolute(Tcs.ChangeLeftLow);
        builder.StoreAAbsolute(Tcs.ChangeLeftHigh);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Tc.ChangeBottomLow);
        builder.StoreAAbsolute(Tc.ChangeBottomHigh);
        builder.StoreAAbsolute(Tcs.ChangeRightLow);
        builder.StoreAAbsolute(Tcs.ChangeRightHigh);
        builder.Label(count);

        EmitWidenChangeAxis(Tc.Row, ChangeShiftY, Tc.ChangeTopLow, Tc.ChangeTopHigh, Tc.ChangeBottomLow, Tc.ChangeBottomHigh);
        EmitWidenChangeAxis(Tc.Column, ChangeShiftX, Tcs.ChangeLeftLow, Tcs.ChangeLeftHigh, Tcs.ChangeRightLow, Tcs.ChangeRightHigh);
    }

    private void EmitWidenChangeAxis(ushort cellCoord, int shift, ushort minLow, ushort minHigh, ushort maxLow, ushort maxHigh)
    {
        var minKept = builder.CreateLabel("nes_settile_bounds_min_kept");
        var maxKept = builder.CreateLabel("nes_settile_bounds_max_kept");
        builder.LoadAAbsolute(cellCoord);
        EmitByteShiftedLeftToWord(3 + shift, Col.Temp, Col.Temp2);
        builder.LoadAAbsolute(Col.Temp);
        builder.CompareAbsolute(minLow);
        builder.LoadAAbsolute(Col.Temp2);
        builder.SubtractAbsolute(minHigh);
        builder.BranchRelative(0xB0, minKept); // BCS: at or past min
        builder.LoadAAbsolute(Col.Temp);
        builder.StoreAAbsolute(minLow);
        builder.LoadAAbsolute(Col.Temp2);
        builder.StoreAAbsolute(minHigh);
        builder.Label(minKept);

        // Its last pixel on this axis: the cell starts on a multiple of its span.
        builder.LoadAAbsolute(Col.Temp);
        builder.OrImmediate((8 << shift) - 1);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(maxLow);
        builder.CompareAbsolute(Col.Temp);
        builder.LoadAAbsolute(maxHigh);
        builder.SubtractAbsolute(Col.Temp2);
        builder.BranchRelative(0xB0, maxKept); // BCS: at or before max
        builder.LoadAAbsolute(Col.Temp);
        builder.StoreAAbsolute(maxLow);
        builder.LoadAAbsolute(Col.Temp2);
        builder.StoreAAbsolute(maxHigh);
        builder.Label(maxKept);
    }

    // Column and ColumnHigh = a world column of 8x8 cells a camera prepared, Col.PatchRows = the rows its staged
    // bytes hold, from the scene's first row, and Col.PatchBase = where that row's byte lies from camera.SingleSceneSlotStart:
    // each changed cell of the column writes its tiles into the staged bytes, from the change list and the scene's
    // table (#4714), as EmitSetTileStagedAttributes stages their palettes. It runs before each frame wait while the
    // column waits for its commit, so a cell that changes meanwhile shows its latest tile. Uses Col.Temp and Col.Temp2.
    private void EmitSetTilePatchRoutine()
    {
        var loop = builder.CreateLabel("nes_settile_patch_loop");
        var next = builder.CreateLabel("nes_settile_patch_next");
        var done = builder.CreateLabel("nes_settile_patch_done");
        builder.Label(SetTilePatchLabel);
        builder.LoadAAbsolute(Tc.Count);
        builder.JumpIf(0xF0, done); // BEQ
        builder.CallSubroutine(SetTileWorldLabel);
        builder.JumpIf(0xB0, done); // BCS
        builder.LoadAAbsolute(Col.Column);
        builder.AndImmediate(ChangeCellWidth - 1);
        builder.StoreAAbsolute(Col.SubColumn);
        EmitAuthoredColumnToA(Col.Column, Col.ColumnHigh, ChangeShiftX);
        builder.StoreAAbsolute(Tc.Column);
        builder.LoadAAbsolute(Tc.Count);
        builder.StoreAAbsolute(Col.Left);
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.LoadAAbsoluteX(Tc.Entries);
        builder.CompareAbsolute(Tc.Column);
        builder.JumpIf(0xD0, next); // BNE: another column
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 1));
        for (var shift = 0; shift < ChangeShiftY; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAAbsolute(Col.CellRow);

        // The tile of the column's first row: the tile's number times its cells, plus the column within it, after
        // the world's availability bytes.
        builder.LoadAAbsoluteX((ushort)(Tc.Entries + 2));
        for (var shift = 0; shift < ChangeShiftX + ChangeShiftY; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.ClearCarry();
        builder.AddAbsolute(Col.SubColumn);
        builder.ClearCarry();
        builder.AddImmediate(SetTileNames.Count);
        builder.StoreAAbsolute(Col.TileIndex);
        for (var y = 0; y < ChangeCellHeight; y++)
        {
            var skip = builder.CreateLabel("nes_settile_patch_skip");
            builder.LoadAAbsolute(Col.CellRow);
            if (y != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(y);
            }

            builder.CompareImmediate(CollectRows);
            builder.JumpIf(0xB0, skip); // BCS: a row the band does not hold
            builder.CompareAbsolute(Col.PatchRows);
            builder.JumpIf(0xB0, skip); // BCS: a row the staged column does not hold
            builder.ClearCarry();
            builder.AddAbsolute(Col.PatchBase);
            builder.StoreAAbsolute(Col.Temp2);
            builder.LoadAAbsolute(Col.TileIndex);
            if (y != 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(y * ChangeCellWidth);
            }

            builder.TransferAToY();
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.LoadYAbsolute(Col.Temp2);
            builder.StoreAAbsoluteY(camera.SingleSceneSlotStart);
            builder.Label(skip);
        }

        builder.Label(next);
        EmitNextChange();
        builder.DecrementAbsolute(Col.Left);
        builder.JumpIf(0xD0, loop); // BNE
        builder.Label(done);
        builder.Return();
    }
}
