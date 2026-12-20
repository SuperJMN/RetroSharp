namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Scene.Collect on the NES (#1444). Each world with collectibles gets ROM tables in fixed PRG: for each
/// authored column the index of its first collectible, the authored row of each collectible, which kind
/// each one is when it holds more than one, and the replacement tiles of each kind. A collectible's bit
/// lives in RAM (<see cref="Portable2DNesRam.CollectiblesBlock"/>).
/// </summary>
/// <remarks>
/// <para>
/// A collect call probes its box one 8x8 cell at a time: a cell of the kind whose collectible is still there
/// gets its bit set, and each of the collectible's cells the name tables hold gets the replacement tile. A
/// cell of a column the camera has queued and not committed joins that column's edge list, which the commit
/// writes right after the column; any other cell joins the queue that the next frame boundary writes in the
/// vertical blank, on a frame that commits no camera edge. The queue drops a write whose column the camera
/// has since scrolled more than 30 columns past, as the column is then streamed again; beside a static band's
/// lead (ADR 0015, migration step 6) it drops one whose column the committed window no longer holds, or whose
/// attribute block the column committed beside the drain repaints.
/// </para>
/// <para>
/// When the camera queues a column, the column's edge list is filled with the replacement tiles of its
/// collected cells, so a collected cell stays collected as the camera scrolls away and back. A world
/// activation clears every bit, and a collect takes nothing while an activation is pending. A replacement
/// drawn with another palette than its collectible writes its palette as a changed cell does (#4002).
/// </para>
/// <para>
/// The packed camera (#1504) fills a column's edge list when it has prepared the column, and the frame
/// boundary writes the list into the prepared column on the main thread before it waits for the vertical
/// blank, so the commit carries the collected cells and the vertical blank pays nothing for them; the list
/// goes free once the column is committed. Its queue drains on a frame with no edge pending. Columns are
/// words: a world may be wider than 256 columns of 8x8 cells.
/// </para>
/// </remarks>
internal sealed partial class Portable2DNesTileChanges
{
    internal const string CollectReadLabel = "nes_collect_read";
    private const string CollectProbeLabel = "nes_collect_probe";
    internal const string CollectKindAtLabel = "nes_collect_kind_at";
    internal const string CollectKindOfLabel = "nes_collect_kind_of";
    private const string CollectCellLabel = "nes_collect_cell";
    private const string CollectLookupLabel = "nes_collect_lookup";
    private const string CollectFillLabel = "nes_collect_fill";
    private const string CollectBitLabel = "nes_collect_bit";
    private const string CollectEnqueueLabel = "nes_collect_enqueue";
    private const string CollectVramLabel = "nes_collect_vram";
    internal const string CollectFindListLabel = "nes_collect_find_list";
    private const string CollectListAddLabel = "nes_collect_list_add";
    private const string CollectEdgeListLabel = "nes_collect_edge_list";

    // Entries past the loads of the column the camera queued or committed: Col.SourceLow/High, and Col.TargetColumn
    // for the list's, already hold the column.
    internal const string CollectEdgeListSourceLabel = "nes_collect_edge_list_source";
    internal const string CollectDrainLabel = "nes_collect_drain";
    private const string CollectMasksLabel = "nes_collect_masks";
    internal const string CollectPatchSlotsLabel = "nes_collect_patch_slots";
    // The loop of the patch that writes an edge list into a prepared column; a cost probe tells a working patch by it.
    internal const string CollectPatchLoopLabelPrefix = "nes_collect_patch_loop";
    internal const string CollectEdgeReleaseLabel = "nes_collect_edge_release";
    private const string CollectStagedLabel = "nes_collect_staged";

    // The camera's ring and edges as the plan states them, whatever the world: the world here is the ring itself.
    // The column facts hold for every NES camera (the ring is 64 columns either way); Rows.RingCells
    // (60) is the four-screen ring only, so a mirrored camera (30 rows) never reads RingPlan.Rows.
    private static readonly SdkCameraStreamPlan RingPlan =
        new NesCameraConfig(NesHardwareGeometry.RingColumns, NesCameraConfig.FourScreenRows, 0, NesCameraConfig.FourScreenRows, true).Plan;

    // The columns the name-table ring holds: from the camera's tile column to its leading one.
    private static int CollectResidentColumns => RingPlan.Columns.LeadingEdge + 1;

    // The mask that wraps a column in the name-table ring.
    private static int RingColumnMask => RingPlan.Columns.RingCells - 1;

    // The columns a write may reach: the plain camera's, or the packed camera's, one more on each side, whose
    // committed window then decides (#1504).
    private int CollectResidentSpan => setup.UsePacked ? CollectResidentColumns + 2 : CollectResidentColumns;

    // Upper bounds, in CPU cycles, of the collectible work inside the video-safe window: an edge list's
    // writes beside the column commit, and the queue's drain on a frame without one.
    // A static band's frame boundary shares the vertical blank between the drain and a column where they fit.
    // Its queue holds at most QueueTiles tiles beside, in a program whose changes write their cells' palettes
    // (`writesAttributes`), a changed cell's attribute, whose read, modify and write takes CollectDrainAttributeCycles.
    internal static int DrainCycles(bool writesAttributes) =>
        40 + (Portable2DNesRam.RedrawQueueBlock.QueueTiles * 70) + (writesAttributes ? CollectDrainAttributeCycles : 0);

    private const int CollectDrainAttributeCycles = 120;

    private WorldCollectiblePlan? collectPlan;
    private IReadOnlyList<NesCollectWorld>? collectWorlds;

    // A world with collectibles: its activation index (-1 for a program's only world), its tables, its kinds'
    // replacement tiles, cell by cell, row by row, and, where a collected cell writes its palette, each kind's
    // replacement palette (#4002).
    private sealed record NesCollectWorld(int Index, WorldCollectibles Collectibles, byte[] Tiles, int Width, string Prefix, byte[]? Palettes)
    {
        public int Cells => Collectibles.CellWidth * Collectibles.CellHeight;
    }

    /// <summary>Whether the program collects tiles with Scene.Collect, so the collectible runtime is emitted.</summary>
    internal bool CollectsTiles => setup.CollectsTiles;

    private WorldCollectiblePlan CollectPlan => collectPlan ??= BuildCollectPlan();

    internal IReadOnlyList<byte> CollectibleKindCodes =>
        CollectsTiles
            ? scenes.ChangedMaps
                .Select(map => map.Items)
                .Where(items => items is not null)
                .SelectMany(items => items!.Kinds)
                .Select(kind => (byte)kind.Code)
                .Distinct()
                .ToArray()
            : [];

    private IReadOnlyList<NesCollectWorld> CollectWorlds => collectWorlds ??= CollectPlan.Worlds
        .Select(world => new NesCollectWorld(
            world.Id,
            world.Collectibles,
            world.Replacements.Bytes,
            scenes.ChangedMaps.Single(source => source.Index == world.Id).Width,
            world.Id < 0 ? "nes_collect_w" : $"nes_collect_w{world.Id}",
            world.Palettes?.ToArray()))
        .ToArray();

    // Whether a collect writes its cell's palette (#4002): a scene draws a replacement with another palette than its
    // collectible. Its collected cells are then quadrants of the attribute grid beside the packed camera's lead, or the
    // scene is refused (NesTiledWorldPack.RequireRedrawnCollectibles).
    private bool CollectsCellPalettes => setup.CollectsCellPalettes;

    private WorldCollectiblePlan BuildCollectPlan()
    {
        var sources = new List<WorldCollectibleSource>();
        var tileChangeOps = operations.TileChangeProgram.EachOnce();
        if (setup.CollectsTiles)
        {
            foreach (var map in scenes.ChangedMaps)
            {
                if (map.Items is not { } collectibles)
                {
                    continue;
                }

                map.RequireRedrawnItems(collectibles, CollectStreamY, tileChangeOps);
                sources.Add(new WorldCollectibleSource(map.Index, collectibles, map.TileAt)
                {
                    PaletteAt = map.CollectsCellPalettes ? map.PaletteAt : null,
                });
            }
        }

        return WorldCollectiblePlan.Create(sources, RedrawTarget, tileChangeOps);
    }

    internal int CollectRows => camera.CollectRows;

    internal int CollectStreamY => camera.CollectStreamY;

    internal bool CollectStreamsColumns => camera.CollectStreamsColumns;

    // Raw streaming camera over a scene that may repeat horizontally: Camera.TileColumn wraps modulo MapWidth
    // while the 64-column nametable ring follows Camera.X / Camera.XHigh. Packed cameras without a lead add +1 to
    // Col.Temp and stay on their EnqueueColumn addressing (#2297).
    private bool CollectsOnRawRepeatingStream =>
        !setup.UsePacked && CollectStreamsColumns && camera.Repetition() != NesRepetitionMode.ShowOnce;

    /// <summary>
    /// The limits of the program's collectibles and changes, with what it uses of them, for the capacity report: the bits
    /// of the kinds it collects, and the tiles it names in its changes.
    /// </summary>
    internal IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits =>
    [
        .. CollectsTiles
            ? [(WorldCollectibles.Reserve, WorldCollectibles.StateBytesOf(scenes.ChangedMaps.Select(map => map.Items)))]
            : Array.Empty<(CapacityLimit, int)>(),
        .. SetsTiles ? [(TileChangesLimit(), SetTileNames.Count)] : Array.Empty<(CapacityLimit, int)>(),
    ];

    /// <summary>What the capacity report says of the program's collectibles and changes.</summary>
    internal IReadOnlyList<string> CapacityNotes =>
    [
        .. CollectsTiles ? [WorldCollectibles.Reserve.Note] : Array.Empty<string>(),
        .. SetsTiles ? [TileChangesLimit().Note] : Array.Empty<string>(),
    ];

    // The tile-changes limit, with what the change list takes of the RAM its blocks hold and costs a box query.
    private CapacityLimit TileChangesLimit() => WorldTileChanges.Limit(
        Tc.Count,
        Tc.Length,
        "with its scratch",
        "beside the redraw queue, the edge lists and the scratch it shares with Scene.Collect, all in libraryRam",
        "With no change kept a box query tests the count, about 10 cycles; while one is kept it tests the rows the changes cover, about 100 cycles more, and only when one lies on its rows looks for a change under its box, about 450 cycles, passing the changes of the rows above it, about 25 cycles each, in the list's order of row and column, and reads a box over a change one tile at a time, about 100 cycles a tile, each tile's search starting at the first change of its row.");

    /// <summary>Boot state of the collectible runtime: no bit set, nothing queued, no edge list.</summary>
    internal void EmitCollectibleInitialization()
    {
        if (ChangesTiles)
        {
            EmitClearCollectibleState();
        }
    }

    /// <summary>Clears every collectible bit, the queue and the edge lists, as a world activation starts the world again.</summary>
    internal void EmitClearCollectibleState()
    {
        var loop = builder.CreateLabel("nes_collect_clear_loop");
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Redraws.QueueCount);
        if (setup.UsePacked)
        {
            builder.StoreAAbsolute(Packed.DrainWait);
        }

        builder.LoadXImmediate(Portable2DNesRam.CollectiblesBlock.BitBytes);
        builder.Label(loop);
        builder.StoreAAbsoluteX((ushort)(Collected.Bits - 1));
        builder.DecrementX();
        builder.BranchRelative(0xD0, loop); // BNE
        builder.LoadAImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
        builder.StoreAAbsolute((ushort)(Redraws.EdgeList0 + 3));
        builder.StoreAAbsolute((ushort)(Redraws.EdgeList1 + 3));
    }

    /// <summary>Scene.Collect: the box's corner, then one probe per covered cell; A = how many it took.</summary>
    internal void EmitCollectWorldTiles(SdkCollectWorldTilesCall operation)
    {
        WorldCollectiblePlan.RequireCollected(operation.KindCode, setup.CollectedKinds);
        EmitCollectCorner(operation.WorldX, operation.WorldXOffset, operation.WorldY, operation.WorldYOffset);
        builder.LoadAImmediate(operation.KindCode << WorldTileKinds.Shift);
        builder.StoreAAbsolute(Col.KindBits);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Col.Count);
        var step = CollectPlan.ProbeStep(ChangePlan);
        foreach (var y in SdkCollectWorldTilesCall.ProbeOffsets(operation.Height, step.Height))
        {
            foreach (var x in SdkCollectWorldTilesCall.ProbeOffsets(operation.Width, step.Width))
            {
                builder.LoadXImmediate(x);
                builder.LoadYImmediate(y);
                builder.CallSubroutine(CollectProbeLabel);
                builder.ClearCarry();
                builder.AddAbsolute(Col.Count);
                builder.StoreAAbsolute(Col.Count);
            }
        }

        builder.LoadAAbsolute(Col.Count);
    }

    internal void EmitCollectCorner(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset)
    {
        EmitSdkWordExpressionWithOffsetToAx(x, xOffset);
        builder.StoreAAbsolute(Col.XLow);
        builder.StoreXAbsolute(Col.XHigh);
        EmitSdkWordExpressionWithOffsetToAx(y, yOffset);
        builder.StoreAAbsolute(Col.YLow);
        builder.StoreXAbsolute(Col.YHigh);
    }

    // The camera queued a column: its edge list holds its collected cells' replacement tiles.
    internal void EmitCollectibleEdgeList()
    {
        if (ChangesTiles)
        {
            builder.CallSubroutine(CollectEdgeListLabel);
        }
    }

    internal void EmitRelease()
    {
        if (PatchesPackedColumns)
        {
            builder.CallSubroutine(CollectEdgeReleaseLabel);
        }
    }

    internal bool EmitFlush()
    {
        if (!ChangesTiles) return false;
        builder.CallSubroutine(CollectDrainLabel);
        return true;
    }

    /// <summary>
    /// A camera application's drain of the queue, at a frame boundary or where a program that never waits applies its
    /// camera; the caller restores the scroll after it. The plain camera drains on a
    /// frame whose camera commits no edge, and a packed camera without a static band on a frame with no edge pending. A
    /// static band's packed camera drains when its stage found no column ready or the queue has waited
    /// NesPackedCameraRuntime.DrainWaitFrames frame waits, before the one column the frame plan lets share the window
    /// (ADR 0015, migration step 5).
    /// </summary>
    internal void EmitCollectibleDrain()
    {
        if (!ChangesTiles)
        {
            return;
        }

        if (setup.UsePacked)
        {
            builder.CallSubroutine(CollectDrainLabel);
            return;
        }

        var skip = builder.CreateLabel("nes_collect_drain_skip");
        builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
        builder.BranchRelative(0xD0, skip); // BNE: the camera commits an edge this frame
        builder.CallSubroutine(CollectDrainLabel);
        builder.Label(skip);
    }

    // Whether the packed camera streams the columns of a world whose tiles change: their edge lists then go into
    // the columns it prepares, on the main thread, instead of beside its commit (WorldCollectiblePlan).
    internal bool PatchesPackedColumns => CollectPlan.PatchesQueuedColumnsFor(ChangesTiles);

    // Whether a write joins an edge list: a collected cell's. A column the camera prepares reads its changed cells from
    // the change list instead (nes_settile_patch), so the lists of a program that only sets tiles hold no write.
    private bool JoinsEdgeLists => CollectsTiles;

    // Whether the packed camera's lead prepares the columns whose edge lists the routines keep in pairs (#1589).
    private bool PreparesColumnPairsForTileChanges => PatchesPackedColumns && camera.PreparesColumnPairs();

    private void EmitAndAbsolute(ushort address) => builder.Emit(0x2D, (byte)(address & 0xFF), (byte)(address >> 8));

    /// <summary>
    /// A frame boundary without a camera: the queue's drain, then the scroll the program started rendering
    /// with, the world from its origin, which the drain's name-table addresses overwrote.
    /// </summary>
    internal void EmitCollectibleStaticDrain()
    {
        if (!ChangesTiles)
        {
            return;
        }

        var skip = builder.CreateLabel("nes_collect_static_drain_skip");
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.BranchRelative(0xF0, skip); // BEQ
        builder.CallSubroutine(CollectDrainLabel);
        builder.LoadAAbsolute(0x2002);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2005);
        builder.StoreAAbsolute(0x2005);
        builder.LoadAImmediate(setup.PpuControlBase);
        builder.StoreAAbsolute(0x2000);
        builder.Label(skip);
    }

    /// <summary>The collectible runtime's routines and tables, fixed-resident.</summary>
    internal void EmitCollectibleRoutines()
    {
        if (!ChangesTiles)
        {
            return;
        }

        builder.MeasureResidentRoutines(
            CollectsTiles ? "Scene.Collect routines" : $"{WorldTileChanges.Call} routines",
            () =>
            {
                if (CollectsTiles)
                {
                    EmitCollectibleOwnRoutines();
                }

                EmitCollectEnqueueRoutine();
                EmitCollectVramRoutine();
                EmitCollectFindListRoutine();
                if (JoinsEdgeLists)
                {
                    EmitCollectListAddRoutine();
                }

                EmitCollectEdgeListRoutine();
                if (PatchesPackedColumns)
                {
                    EmitCollectPatchSlotsRoutine();
                    EmitCollectEdgeReleaseRoutine();
                }

                if (camera.StagesPendingColumn)
                {
                    camera.EmitCameraStageColumnRoutine();
                }

                EmitCollectDrainRoutine();
                if (WritesCellPalettes)
                {
                    EmitCellAttributeRoutine();
                }

                if (StagesCellPalettes)
                {
                    EmitCellPaletteStageRoutine();
                    EmitCellPaletteStagingRows();
                }

                if (CollectKeepsColumnLead)
                {
                    camera.CollectibleQueueFilterLabel = Portable2DNesCamera.CollectWindowFilterLabel;
                    camera.EmitCollectWindowFilterRoutine();
                }
            });

        builder.MeasureResidentRoutines($"{WorldTileChanges.Call} routines", EmitSetTileRoutines);
    }

    // Scene.Collect's own tables and routines (#1444), which a program that only sets tiles goes without.
    private void EmitCollectibleOwnRoutines()
    {
        builder.Label(CollectMasksLabel);
        builder.Emit(0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80);
        foreach (var world in CollectWorlds)
        {
            builder.Label($"{world.Prefix}_columns");
            builder.Emit(world.Collectibles.ColumnStarts.ToArray());
            builder.Label($"{world.Prefix}_rows");
            builder.Emit(world.Collectibles.Rows.Count == 0 ? [0] : world.Collectibles.Rows.ToArray());
            if (world.Collectibles.Kinds.Count > 1)
            {
                builder.Label($"{world.Prefix}_kinds");
                builder.Emit(world.Collectibles.KindIndexes.ToArray());
            }

            builder.Label($"{world.Prefix}_tiles");
            builder.Emit(world.Tiles);
        }

        EmitCollectReadRoutine();
        EmitCollectProbeRoutine();
        EmitCollectKindAtRoutine();
        EmitCollectDispatch(CollectCellLabel, world => $"{world.Prefix}_cell", carryWhenNone: false, whilePending: false);
        EmitCollectDispatch(CollectLookupLabel, world => $"{world.Prefix}_lookup", carryWhenNone: true);
        EmitCollectDispatch(CollectFillLabel, world => $"{world.Prefix}_fill", carryWhenNone: false);
        if (CollectsCellPalettes && StagesCellPalettes)
        {
            EmitCollectDispatch(CollectStagedLabel, world => world.Palettes is null ? null : $"{world.Prefix}_staged", carryWhenNone: false);
        }

        foreach (var world in CollectWorlds)
        {
            EmitCollectLookupRoutine(world);
            EmitCollectCellRoutine(world);
            EmitCollectFillRoutine(world);
            if (world.Palettes is not null && StagesCellPalettes)
            {
                EmitCollectStagedRoutine(world);
            }
        }

        EmitCollectBitRoutine();
    }

    // X, Y = offsets from the box's corner: stores the cell's column and row, A = its flags, 0 outside.
    internal void EmitCollectReadRoutine()
    {
        var outside = builder.CreateLabel("nes_collect_read_outside");
        builder.Label(CollectReadLabel);
        builder.StoreYAbsolute(Col.Scratch);
        builder.TransferXToA();
        EmitCollectColumn(outside);
        builder.LoadAAbsolute(Col.Scratch);
        EmitCollectCoordinate(Col.YLow, Col.YHigh, Col.Row, outside);
        var world = ChangedWorld("Scene.Collect", WorldRedrawTarget.CollectCall(operations.TileChangeProgram.EachOnce()));
        EmitJumpUnlessColumnInWorld(world.Width, outside);
        builder.LoadAAbsolute(Col.Row);
        if (WorldCollectiblePlan.CellRows.EndsBeforeLimit(world.Height))
        {
            builder.CompareImmediate(world.Height);
            builder.JumpIf(0xB0, outside); // BCS
        }

        EmitCollectFlagsAtColumnAndRow(world.Width);
        builder.Return();
        builder.Label(outside);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    // A = offset: the word at XLow/XHigh plus it, as a column of 8x8 cells into Column and ColumnHigh, which
    // reach past 255 for a wide world (#1504); a pixel below 0 jumps to outside.
    private void EmitCollectColumn(string outside)
    {
        builder.ClearCarry();
        builder.AddAbsolute(Col.XLow);
        builder.StoreAAbsolute(Col.Column);
        builder.LoadAAbsolute(Col.XHigh);
        builder.AddImmediate(0);
        builder.CompareImmediate(0x80);
        builder.JumpIf(0xB0, outside); // BCS: a negative pixel, left of the world
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftRightA();
            builder.RotateRightAbsolute(Col.Column);
        }

        builder.StoreAAbsolute(Col.ColumnHigh);
    }

    // Column and ColumnHigh = a column of 8x8 cells: jumps to outside past the world's width.
    internal void EmitJumpUnlessColumnInWorld(int width, string outside)
    {
        builder.LoadAAbsolute(Col.Column);
        builder.CompareImmediate(width & 0xFF);
        builder.LoadAAbsolute(Col.ColumnHigh);
        builder.SubtractImmediate(width >> 8);
        builder.JumpIf(0xB0, outside); // BCS: the column is the width or past it
    }

    // Column, ColumnHigh and Row = a cell inside the world: A = its flags byte as the world holds it. The column
    // is a word when collision is packed or width > 256: its high byte goes on the stack for EmitFlagCellAtScratch.
    internal void EmitCollectFlagsAtColumnAndRow(int width)
    {
        builder.LoadAAbsolute(Col.Column);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAAbsolute(Col.Row);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferHigh);
        var wideColumn = Collision.UsePackedCollision || width > 256;
        if (wideColumn)
        {
            builder.LoadAAbsolute(Col.ColumnHigh);
            builder.PushA();
        }

        Collision.EmitMapFlagsAtScratchColumnAndRow(Context, wideColumn);
    }

    // A = the authored column of the 8x8 column in low/high, shifted right by `shift`; the authored column is
    // below 256 (WorldCollectibles, WorldTileChanges). Uses Temp.
    private void EmitAuthoredColumnToA(ushort low, ushort high, int shift)
    {
        if (shift == 0)
        {
            builder.LoadAAbsolute(low);
            return;
        }

        builder.LoadAAbsolute(high);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(low);
        for (var step = 0; step < shift; step++)
        {
            builder.ShiftRightAbsolute(Col.Temp);
            builder.RotateRightA();
        }
    }

    // A = an authored column: its 8x8 column shifted left by `shift`, plus `x`, into low and high.
    private void EmitCellColumnFromAuthored(int shift, int x, ushort low, ushort high)
    {
        if (shift == 0)
        {
            builder.StoreAAbsolute(low);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(high);
            return;
        }

        // The high byte holds the authored column's top `shift` bits; the shifted low bits are clear, so the
        // cell's column within its tile carries nothing.
        builder.PushA();
        for (var step = 0; step < 8 - shift; step++)
        {
            builder.ShiftRightA();
        }

        builder.StoreAAbsolute(high);
        builder.PullA();
        for (var step = 0; step < shift; step++)
        {
            builder.ShiftLeftA();
        }

        if (x != 0)
        {
            builder.OrImmediate(x);
        }

        builder.StoreAAbsolute(low);
    }

    // Scene.Collect and SetTile find a cell's row under a world pixel as the box queries find a tile
    // (SdkAabbWorldTiles), as a byte: under WorldCollectiblePlan.CellRows' limit of 256 rows.
    // A = offset: the word at low/high plus it, as the row of 8x8 cells under it into target, or a jump to outside
    // when the pixel has none under WorldCollectiblePlan.CellRows: at or past its limit, whose 256 rows start at
    // pixel high byte 8, a pixel below 0 among them. The high byte has none of the mask's bits, 0x100 less that
    // byte, exactly when it is below it. The caller compares the row with a world that ends before the limit.
    private void EmitCollectCoordinate(ushort low, ushort high, ushort target, string outside)
    {
        builder.ClearCarry();
        builder.AddAbsolute(low);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(high);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Col.Temp2);
        builder.AndImmediate(0x100 - (WorldCollectiblePlan.CellRows.LimitPixel!.Value >> 8));
        builder.JumpIf(0xD0, outside); // BNE
        builder.LoadAAbsolute(Col.Temp);
        for (var shift = 0; shift < SdkAabbWorldTiles.Shift; shift++)
        {
            builder.ShiftRightA();
        }

        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(Col.Temp2);
        for (var shift = SdkAabbWorldTiles.Shift; shift < 8; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.OrAbsolute(Col.Temp);
        builder.StoreAAbsolute(target);
    }

    // X, Y = offsets: A = 1 when the probe took a collectible of the call's kind, else 0.
    private void EmitCollectProbeRoutine()
    {
        var cell = builder.CreateLabel("nes_collect_probe_cell");
        var zero = builder.CreateLabel("nes_collect_probe_zero");
        builder.Label(CollectProbeLabel);
        if (SetsTiles && ChangeWorlds.Count != 0 && ChangePlan.CollectsChanges)
        {
            // A changed cell reads as its tile (#1502), a collectible when that tile is of the call's kind (#3710): the
            // change routine takes it by changing the cell to the tile a collected cell of it shows, rewriting the change
            // in place, and answers A = 1, or 0 when the queue has no room for its redraw this frame.
            var world = builder.CreateLabel("nes_collect_probe_world");
            builder.CallSubroutine(SetTileCellLabel);
            builder.JumpIf(0xB0, zero); // BCS: outside the world
            builder.CallSubroutine(SetTileLookupLabel);
            builder.JumpIf(0xB0, world); // BCS: unchanged
            EmitSetTileChangeFlags(); // X = its tile
            builder.AndImmediate(WorldTileKinds.Mask);
            builder.CompareAbsolute(Col.KindBits);
            builder.JumpIf(0xD0, zero); // BNE: another kind
            // The tile it shows once collected, in the active world's table, which holds a change of it.
            builder.CallSubroutine(SetTileWorldLabel); // keeps X
            builder.ClearCarry();
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.AddImmediate(ChangePlan.CollectedOffset & 0xFF);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.AddImmediate(ChangePlan.CollectedOffset >> 8);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.TransferXToA();
            builder.TransferAToY();
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsolute(Tc.Tile);
            builder.JumpAbsolute(SetTileFoundCellLabel);
            builder.Label(world);
            builder.CallSubroutine(SetTileReadWorldLabel);
        }
        else
        {
            // A changed cell reads as its tile, which is no collectible (#1502).
            builder.CallSubroutine(SetsTiles && ChangeWorlds.Count != 0 ? SetTileReadLabel : CollectReadLabel);
        }

        builder.AndImmediate(WorldTileKinds.Mask);
        builder.CompareAbsolute(Col.KindBits);
        builder.BranchRelative(0xF0, cell); // BEQ
        builder.Label(zero);
        builder.LoadAImmediate(0);
        builder.Return();
        builder.Label(cell);
        builder.JumpAbsolute(CollectCellLabel);
    }

    // Scene.TileKindAt: the kind bits of the cell under the corner, the replacement's for a collected cell. Its second
    // entry, nes_collect_kind_of, takes Column, ColumnHigh and Row = a cell inside the world and A = its kind bits as the
    // world holds them; it uses Index, End, Temp and Mask.
    private void EmitCollectKindAtRoutine()
    {
        builder.Label(CollectKindAtLabel);
        builder.CallSubroutine(CollectReadLabel);
        builder.AndImmediate(WorldTileKinds.Mask);
        builder.Label(CollectKindOfLabel);
        var replacements = CollectWorlds.SelectMany(world => world.Collectibles.Kinds)
            .GroupBy(kind => kind.Code)
            .Select(group => (Code: group.Key, Replacement: group.First().ReplacementCode))
            .ToArray();
        foreach (var (code, replacement) in replacements)
        {
            var other = builder.CreateLabel("nes_collect_kind_at_other");
            var kept = builder.CreateLabel("nes_collect_kind_at_kept");
            builder.CompareImmediate(code << WorldTileKinds.Shift);
            builder.JumpIf(0xD0, other); // BNE
            builder.CallSubroutine(CollectLookupLabel);
            builder.JumpIf(0xB0, kept); // BCS: no collectible here
            builder.LoadAAbsoluteX(Collected.Bits);
            EmitAndAbsolute(Col.Mask);
            builder.JumpIf(0xF0, kept); // BEQ: still there
            builder.LoadAImmediate(replacement << WorldTileKinds.Shift);
            builder.Return();
            builder.Label(kept);
            builder.LoadAImmediate(code << WorldTileKinds.Shift);
            builder.Return();
            builder.Label(other);
        }

        builder.Return();
    }

    // The routine of the active world; with none active, A = 0 and, for a lookup, carry set. A collect's cell
    // routine (`whilePending` false) takes nothing while a world activation is pending, as the plan refuses (#1694):
    // here the activation cleared the bits when it began, and the old world stays active until its commit, so a bit
    // set in between would mark a collectible of the new world (#1515).
    // A world whose `routine` is null takes the none answer.
    private void EmitCollectDispatch(string label, Func<NesCollectWorld, string?> routine, bool carryWhenNone, bool whilePending = true)
    {
        builder.Label(label);
        if (CollectWorlds.Count == 1 && CollectWorlds[0].Index < 0 && routine(CollectWorlds[0]) is { } only)
        {
            builder.JumpAbsolute(only);
            return;
        }

        var none = builder.CreateLabel("nes_collect_dispatch_none");
        if (!whilePending && CollectPlan.RefusedWhileActivating)
        {
            builder.LoadAAbsolute(camera.Activation.NextNameTableChunk);
            builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
            builder.JumpIf(0xD0, none); // BNE: an activation is pending
        }

        if (CollectWorlds.Count != 0)
        {
            builder.LoadAAbsolute(camera.Activation.ActiveWorld);
            foreach (var world in CollectWorlds)
            {
                if (routine(world) is not { } target)
                {
                    continue;
                }

                var next = builder.CreateLabel("nes_collect_dispatch_next");
                builder.CompareImmediate(world.Index);
                builder.BranchRelative(0xD0, next); // BNE
                builder.JumpAbsolute(target);
                builder.Label(next);
            }
        }

        builder.Label(none);
        builder.LoadAImmediate(0);
        if (carryWhenNone)
        {
            builder.SetCarry();
        }

        builder.Return();
    }

    // Column, Row = a local cell: carry set when no collectible covers it; else its index in Index, X = its
    // bit's byte and Mask = its bit.
    private void EmitCollectLookupRoutine(NesCollectWorld world)
    {
        var loop = builder.CreateLabel($"{world.Prefix}_lookup_loop");
        var none = builder.CreateLabel($"{world.Prefix}_lookup_none");
        var found = builder.CreateLabel($"{world.Prefix}_lookup_found");
        builder.Label($"{world.Prefix}_lookup");
        EmitAuthoredColumnToA(Col.Column, Col.ColumnHigh, world.Collectibles.ShiftX);
        builder.TransferAToX();
        builder.LdaAbsoluteX($"{world.Prefix}_columns");
        builder.StoreAAbsolute(Col.Index);
        builder.LdaAbsoluteX($"{world.Prefix}_columns", 1);
        builder.StoreAAbsolute(Col.End);
        builder.LoadAAbsolute(Col.Row);
        for (var shift = 0; shift < world.Collectibles.ShiftY; shift++)
        {
            builder.ShiftRightA();
        }

        builder.StoreAAbsolute(Col.Temp);
        builder.LoadXAbsolute(Col.Index);
        builder.Label(loop);
        builder.Emit(0xEC, (byte)(Col.End & 0xFF), (byte)(Col.End >> 8)); // CPX End
        builder.BranchRelative(0xF0, none); // BEQ
        builder.LdaAbsoluteX($"{world.Prefix}_rows");
        builder.CompareAbsolute(Col.Temp);
        builder.BranchRelative(0xF0, found); // BEQ
        builder.IncrementX();
        builder.JumpAbsolute(loop);
        builder.Label(none);
        builder.SetCarry();
        builder.Return();
        builder.Label(found);
        builder.StoreXAbsolute(Col.Index);
        builder.CallSubroutine(CollectBitLabel);
        builder.ClearCarry();
        builder.Return();
    }

    // Index = a collectible: X = its bit's byte, Mask = its bit.
    private void EmitCollectBitRoutine()
    {
        builder.Label(CollectBitLabel);
        builder.LoadAAbsolute(Col.Index);
        builder.AndImmediate(7);
        builder.TransferAToX();
        builder.LdaAbsoluteX(CollectMasksLabel);
        builder.StoreAAbsolute(Col.Mask);
        builder.LoadAAbsolute(Col.Index);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.TransferAToX();
        builder.Return();
    }

    // Column, Row = a cell of a collectible of the world, still there: A = 1 after setting its bit and
    // redrawing its cells, or 0, leaving it, when the queue cannot hold its redraw this frame.
    private void EmitCollectCellRoutine(NesCollectWorld world)
    {
        var zero = builder.CreateLabel($"{world.Prefix}_cell_zero");
        var done = builder.CreateLabel($"{world.Prefix}_cell_done");
        var collectibles = world.Collectibles;
        builder.Label($"{world.Prefix}_cell");
        builder.CallSubroutine($"{world.Prefix}_lookup");
        builder.JumpIf(0xB0, zero); // BCS
        builder.LoadAAbsoluteX(Collected.Bits);
        EmitAndAbsolute(Col.Mask);
        builder.JumpIf(0xD0, zero); // BNE: already collected
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.QueueTiles - world.Cells + 1);
        builder.JumpIf(0xB0, zero); // BCS: no room for its redraw this frame
        builder.LoadAAbsoluteX(Collected.Bits);
        builder.OrAbsolute(Col.Mask);
        builder.StoreAAbsoluteX(Collected.Bits);

        // The collectible's cells share its column's high byte: a tile is aligned to its width.
        builder.LoadAAbsolute(Col.ColumnHigh);
        builder.StoreAAbsolute(Col.EnqueueColumnHigh);
        var kindBlocks = Enumerable.Range(0, collectibles.Kinds.Count).Select(_ => builder.CreateLabel($"{world.Prefix}_cell_kind")).ToArray();
        if (collectibles.Kinds.Count > 1)
        {
            builder.LoadXAbsolute(Col.Index);
            builder.LdaAbsoluteX($"{world.Prefix}_kinds");
            for (var kind = 0; kind < kindBlocks.Length - 1; kind++)
            {
                var next = builder.CreateLabel($"{world.Prefix}_cell_kind_next");
                builder.CompareImmediate(kind);
                builder.BranchRelative(0xD0, next); // BNE
                builder.JumpAbsolute(kindBlocks[kind]);
                builder.Label(next);
            }
        }

        for (var kind = 0; kind < kindBlocks.Length; kind++)
        {
            builder.Label(kindBlocks[kind]);
            for (var y = 0; y < collectibles.CellHeight; y++)
            {
                for (var x = 0; x < collectibles.CellWidth; x++)
                {
                    builder.LoadAAbsolute(Col.Row);
                    builder.AndImmediate(0xFF ^ (collectibles.CellHeight - 1));
                    builder.ClearCarry();
                    builder.AddImmediate(y);
                    builder.StoreAAbsolute(Col.EnqueueRow);
                    builder.LoadAAbsolute(Col.Column);
                    builder.AndImmediate(0xFF ^ (collectibles.CellWidth - 1));
                    builder.ClearCarry();
                    builder.AddImmediate(x);
                    builder.StoreAAbsolute(Col.EnqueueColumn);
                    builder.LoadAImmediate(world.Tiles[(kind * collectibles.CellHeight + y) * collectibles.CellWidth + x]);
                    builder.StoreAAbsolute(Col.Tile);
                    var last = world.Palettes is not null && y == collectibles.CellHeight - 1 && x == collectibles.CellWidth - 1;
                    if (last)
                    {
                        builder.LoadAAbsolute(Redraws.QueueCount);
                        builder.PushA();
                    }

                    builder.CallSubroutine(CollectEnqueueLabel);
                    if (last)
                    {
                        // The cell's attribute follows its last tile into the queue; a cell whose tiles a column's commit
                        // writes takes its palette there (EmitCellPaletteStaging).
                        builder.PullA();
                        builder.CompareAbsolute(Redraws.QueueCount);
                        builder.JumpIf(0xF0, done); // BEQ: its last tile did not join the queue
                        builder.LoadAImmediate(world.Palettes![kind]);
                        builder.StoreAAbsolute(Col.Tile);
                        builder.CallSubroutine(CellAttributeLabel);
                    }
                }
            }

            builder.JumpAbsolute(done);
        }

        builder.Label(done);
        builder.LoadAImmediate(1);
        builder.Return();
        builder.Label(zero);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    // Col.SubColumn = a staged column's attribute block, its ring/world column over 4, and Scratch = the slot's staged
    // bytes from camera.SingleSceneSlotStart: each collected cell of the block's two 16x16 cells sets its quadrant of the
    // slot's staged attribute byte to its kind's replacement palette (#4002, #3996).
    private void EmitCollectStagedRoutine(NesCollectWorld world)
    {
        var collectibles = world.Collectibles;
        var staged = camera.SingleSceneSlotStart;
        var column = builder.CreateLabel($"{world.Prefix}_staged_column");
        var loop = builder.CreateLabel($"{world.Prefix}_staged_loop");
        var skip = builder.CreateLabel($"{world.Prefix}_staged_skip");
        var next = builder.CreateLabel($"{world.Prefix}_staged_next");
        var done = builder.CreateLabel($"{world.Prefix}_staged_done");
        builder.Label($"{world.Prefix}_staged");
        if (SplitsStagedCellPalettes)
        {
            builder.LoadAAbsolute(Col.SubColumn);
            builder.StoreAAbsolute(Col.Column);
        }
        else
        {
            builder.LoadAAbsolute(Col.SubColumn);
            builder.ShiftLeftA();
            builder.StoreAAbsolute(Col.Column);
        }

        builder.Label(column);
        if (camera.BackgroundReader == NesBackgroundReaderKind.Image && camera.ImageStartsLeft)
        {
            EmitImageHalfShiftToA();
            builder.StoreAAbsolute(Col.Temp2);
            builder.LoadAAbsolute(Col.Column);
            builder.SetCarry();
            builder.SubtractAbsolute(Col.Temp2);
            builder.JumpIf(0x90, next); // BCC: left of the world's first cell
        }
        else
        {
            builder.LoadAAbsolute(Col.Column);
        }

        builder.CompareImmediate(collectibles.Columns);
        builder.JumpIf(0xB0, done); // BCS: past the world
        builder.TransferAToX();
        builder.LdaAbsoluteX($"{world.Prefix}_columns");
        builder.StoreAAbsolute(Col.Index);
        builder.LdaAbsoluteX($"{world.Prefix}_columns", 1);
        builder.StoreAAbsolute(Col.End);
        builder.Label(loop);
        builder.LoadAAbsolute(Col.Index);
        builder.CompareAbsolute(Col.End);
        builder.JumpIf(0xF0, next); // BEQ: the column's last
        builder.CallSubroutine(CollectBitLabel);
        builder.LoadAAbsoluteX(Collected.Bits);
        EmitAndAbsolute(Col.Mask);
        builder.JumpIf(0xF0, skip); // BEQ: still there

        // Its replacement's palette into the staged byte of its rows.
        builder.LoadXAbsolute(Col.Index);
        builder.LdyAbsoluteX($"{world.Prefix}_rows");
        EmitMergeCellPalette(staged, SplitsStagedCellPalettes ? camera.TrimSideAddress : Col.Column, skip, () =>
        {
            if (collectibles.Kinds.Count > 1)
            {
                builder.StoreAAbsolute(Col.Temp2);
                builder.LdyAbsoluteX($"{world.Prefix}_kinds");
                builder.LdaAbsoluteY($"{world.Prefix}_palettes");
                builder.OrAbsolute(Col.Temp2);
            }
            else if (world.Palettes![0] != 0)
            {
                builder.OrImmediate(world.Palettes[0]);
            }
        });
        builder.Label(skip);
        builder.IncrementAbsolute(Col.Index);
        builder.JumpAbsolute(loop);

        // The block's second authored column, odd, after its first (not used when each half is staged separately).
        builder.Label(next);
        if (!SplitsStagedCellPalettes)
        {
            builder.IncrementAbsolute(Col.Column);
            builder.LoadAAbsolute(Col.Column);
            builder.ShiftRightA();
            builder.JumpIf(0xB0, column); // BCS
        }

        builder.Label(done);
        builder.Return();
        if (collectibles.Kinds.Count > 1)
        {
            builder.Label($"{world.Prefix}_palettes");
            builder.Emit(world.Palettes!);
        }
    }

    // EnqueueColumn and EnqueueColumnHigh, EnqueueRow = a local cell, Tile = its tile: the write joins the edge
    // list of its column when the camera has queued it and not committed it, else the queue when the name tables
    // hold the cell; a cell they do not hold is drawn when its column streams in. SetTile's entry
    // (nes_settile_enqueue) joins no list: the queued column's next patch reads the change itself (nes_settile_patch).
    private void EmitCollectEnqueueRoutine()
    {
        var done = builder.CreateLabel("nes_collect_enqueue_done");
        var resident = builder.CreateLabel("nes_collect_enqueue_resident");
        var queue = builder.CreateLabel("nes_collect_enqueue_queue");
        // When a repeating scene can alias within the 64-column window (W < 33 + 64, or mixed activation), a pending
        // column's edge-list hit may still have committed aliases on the opposite lead or on screen (#4035).
        var handlePendingAliases = CollectStreamsColumns && camera.KeepsColumnLead() && camera.RingColumnDiffersFromTileColumn
            && (camera.WrapsAtActiveWidth || camera.ConfiguredCamera().MapWidth < Portable2DNesCamera.LeadScreenColumns + NesHardwareGeometry.RingColumns);
        var pendingAliases = handlePendingAliases ? builder.CreateLabel("nes_collect_enqueue_pending_aliases") : null;

        // An entry: the cell's name-table row and its column as an edge list names it, then, for a column the camera
        // has queued, the list's write, or none; the last entry goes on into the rest, which the others jump to.
        void EmitEntry(string label, bool joinsList)
        {
            builder.Label(label);
            builder.LoadAAbsolute(Col.EnqueueRow);
            builder.CompareImmediate(CollectRows);
            builder.JumpIf(0xB0, done); // BCS: a row the name tables do not hold
            builder.ClearCarry();
            builder.AddImmediate(CollectStreamY);
            builder.StoreAAbsolute(Col.NameRow);
            builder.LoadAAbsolute(Col.EnqueueColumn);
            builder.StoreAAbsolute(Col.SourceLow);
            builder.LoadAAbsolute(Col.EnqueueColumnHigh);
            builder.StoreAAbsolute(Col.SourceHigh);
            if (!CollectStreamsColumns)
            {
                return;
            }

            builder.CallSubroutine(CollectFindListLabel);
            builder.JumpIf(0xB0, resident); // BCS: its column is not waiting to be committed
            if (!joinsList)
            {
                if (pendingAliases is not null)
                {
                    builder.JumpAbsolute(pendingAliases);
                }
                else
                {
                    builder.Return();
                }

                return;
            }

            builder.StoreXAbsolute(Col.ListOffset);
            builder.LoadAAbsoluteX((ushort)(Redraws.EdgeList0 + 2));
            builder.StoreAAbsolute(Col.TargetColumn);
            builder.CallSubroutine(CollectVramLabel);
            builder.LoadXAbsolute(Col.ListOffset);
            if (pendingAliases is not null)
            {
                builder.CallSubroutine(CollectListAddLabel);
                builder.JumpAbsolute(pendingAliases);
            }
            else
            {
                builder.JumpAbsolute(CollectListAddLabel);
            }
        }

        if (SetsTiles)
        {
            EmitEntry(SetTileEnqueueLabel, joinsList: false);
        }

        if (JoinsEdgeLists)
        {
            EmitEntry(CollectEnqueueLabel, joinsList: true);
        }

        if (CollectStreamsColumns)
        {
            builder.Label(resident);
        }

        if (CollectStreamsColumns)
        {
            // The name tables hold the columns from the camera's tile column to its leading one; for the packed
            // camera, which streams no columns without a lead, those of its committed window.
            if (camera.KeepsColumnLead())
            {
                EmitEnqueueBesideColumnLead(done, pendingAliases);
                builder.JumpAbsolute(queue);
            }

            builder.LoadAAbsolute(Col.EnqueueColumn);
            builder.SetCarry();
            builder.SubtractZeroPage(CameraRam.TileColumn);
            builder.StoreAAbsolute(Col.Temp);
            builder.LoadAAbsolute(Col.EnqueueColumnHigh);
            if (camera.CameraConfig?.Plan.WideColumnCursor == true)
            {
                builder.SubtractAbsolute(CameraRam.TileColumnHigh);
            }
            else
            {
                builder.SubtractImmediate(0);
            }

            if (CollectsOnRawRepeatingStream)
            {
                // On a horizontally repeating raw scene, a visible cell past the wrap seam has EnqueueColumn < TileColumn,
                // so adding MapWidth brings its screen offset into [0, MapWidth).
                var mapWidth = camera.ConfiguredCamera().MapWidth;
                var noWrap = builder.CreateLabel("nes_collect_enqueue_no_wrap");
                builder.BranchRelative(0xB0, noWrap); // BCS: EnqueueColumn >= TileColumn
                builder.StoreAAbsolute(Col.Temp2);
                builder.LoadAAbsolute(Col.Temp);
                builder.ClearCarry();
                builder.AddImmediate(mapWidth & 0xFF);
                builder.StoreAAbsolute(Col.Temp);
                builder.LoadAAbsolute(Col.Temp2);
                builder.AddImmediate((mapWidth >> 8) & 0xFF);
                builder.Label(noWrap);
            }

            if (setup.UsePacked)
            {
                // From the column before the camera's: one more.
                builder.StoreAAbsolute(Col.Temp2);
                builder.LoadAAbsolute(Col.Temp);
                builder.ClearCarry();
                builder.AddImmediate(1);
                builder.StoreAAbsolute(Col.Temp);
                builder.LoadAAbsolute(Col.Temp2);
                builder.AddImmediate(0);
            }

            builder.JumpIf(0xD0, done); // BNE
            builder.LoadAAbsolute(Col.Temp);
            builder.CompareImmediate(CollectResidentSpan);
            builder.JumpIf(0xB0, done); // BCS
            if (setup.UsePacked && camera.StreamsColumns)
            {
                // The packed camera commits a column some frames after the camera reaches it: only a column of
                // the committed window is in the name tables, which the window's fold brings up to date. A camera
                // the program never moves stays on column 0, whose window, as its start and each activation set
                // it, is the whole ring.
                builder.CallSubroutine(Portable2DNesCamera.PackedColumnWindowFoldSubroutineLabel);
                camera.EmitLoadNegatedWindowLow(Packed.ColumnWindowLow);
                builder.AddAbsolute(Col.EnqueueColumn);
                builder.CompareAbsolute(Packed.ColumnWindowWidth);
                builder.JumpIf(0xB0, done); // BCS: not committed yet
            }

            if (CollectsOnRawRepeatingStream)
            {
                camera.EmitCameraRingColumnToA();
                builder.ClearCarry();
                builder.AddAbsolute(Col.Temp);
                builder.AndImmediate(RingColumnMask);
            }
            else
            {
                builder.LoadAAbsolute(Col.EnqueueColumn);
                builder.AndImmediate(RingColumnMask);
            }
        }
        else
        {
            // The world as boot drew it into the two name tables, from its start column where the image holds it (#3611).
            builder.LoadAAbsolute(Col.EnqueueColumnHigh);
            builder.JumpIf(0xD0, done); // BNE
            builder.LoadAAbsolute(Col.EnqueueColumn);
            builder.CompareImmediate(RingPlan.Columns.RingCells);
            builder.JumpIf(0xB0, done); // BCS
            camera.EmitWorldColumnToImageColumn();
        }

        // The queue's next entry, stamped with the camera's tile column, or, beside a lead, with the low byte of the
        // write's column, which the stage checks against the committed window (ADR 0015, migration step 6).
        builder.Label(queue);
        builder.StoreAAbsolute(Col.TargetColumn);
        // The redraw takes the cell, and a print of the scene's there is under it.
        camera.ScenePage.EmitForgetCellPrint(() => builder.LoadXAbsolute(Col.NameRow));
        builder.CallSubroutine(CollectVramLabel);
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.TransferAToX();
        var entries = Redraws.Queue;
        builder.LoadAAbsolute(Col.VramHigh);
        builder.StoreAAbsoluteX(entries);
        builder.LoadAAbsolute(Col.VramLow);
        builder.StoreAAbsoluteX((ushort)(entries + 1));
        builder.LoadAAbsolute(Col.Tile);
        builder.StoreAAbsoluteX((ushort)(entries + 2));
        if (CollectKeepsColumnLead)
        {
            builder.LoadAAbsolute(camera.RingColumnDiffersFromTileColumn ? Col.Temp : Col.EnqueueColumn);
        }
        else if (CollectsOnRawRepeatingStream)
        {
            camera.EmitCameraRingColumnToA();
        }
        else
        {
            camera.EmitCameraTileColumnToA();
        }

        builder.StoreAAbsoluteX((ushort)(entries + 3));
        builder.IncrementAbsolute(Redraws.QueueCount);
        builder.Label(done);
        builder.Return();
    }

    // Beside a camera that keeps a lead: a write to a column on screen joins the queue when the committed window holds
    // the column, with A = its ring column and Col.Temp = its linear column low byte; one to a column off screen within
    // reach of the lead trims the window there (ADR 0015, migration step 6), and the column's next prepare writes it
    // from its edge list. On a horizontally repeating scene (#4035), both the nearest behind-camera copy (left trim),
    // the nearest off-screen-right copy (right trim), and any on-screen copy (queue) are updated in linear column space.
    private void EmitEnqueueBesideColumnLead(string done, string? pendingAliases)
    {
        if (!camera.RingColumnDiffersFromTileColumn)
        {
            EmitEnqueueBesideShownOnceColumnLead(done);
            return;
        }

        var config = camera.ConfiguredCamera();
        var shownOnce = camera.Repetition() == NesRepetitionMode.ActiveEntry
            ? builder.CreateLabel("nes_collect_enqueue_lead_shown_once")
            : null;
        var queueReady = builder.CreateLabel("nes_collect_enqueue_lead_queue_ready");
        if (shownOnce is not null)
        {
            camera.EmitJumpIfActiveSceneShowsOnce(shownOnce);
        }

        // Col.ListOffset holds the alias skip mask when pendingAliases is emitted:
        //   0x00 = normal (trim left, trim right, queue on screen)
        //   0x80 = pending on left (skip left trim so the just-patched pending column is not released)
        //   0x40 = pending on right (skip right trim)
        //   0x20 = pending is a SceneRows on-screen slot (skip on-screen queue, still trim both leads)
        var handleAliases = builder.CreateLabel("nes_collect_enqueue_handle_aliases");
        if (pendingAliases is not null)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Col.ListOffset);
            builder.JumpAbsolute(handleAliases);

            builder.Label(pendingAliases);
            if (camera.Repetition() == NesRepetitionMode.ActiveEntry)
            {
                camera.EmitJumpIfActiveSceneShowsOnce(done);
            }

            camera.EmitCameraLinearColumnLowToA();
            var hasPending = builder.CreateLabel("nes_collect_enqueue_has_pending");
            var skipMaskReady = builder.CreateLabel("nes_collect_enqueue_skip_mask_ready");
            var skipRight = builder.CreateLabel("nes_collect_enqueue_skip_right");
            builder.LoadAAbsolute(Packed.PendingAxes);
            builder.AndImmediate(camera.StagedSlotLayout.ColumnAxis);
            builder.BranchRelative(0xD0, hasPending); // BNE: lead column pending
            builder.LoadAImmediate(0x20); // no lead column pending: SceneRows on-screen slot matched
            builder.BranchRelative(0xD0, skipMaskReady); // BNE (always taken)
            builder.Label(hasPending);
            builder.LoadAAbsolute(camera.PendingWindowColumn);
            builder.SetCarry();
            builder.SubtractAbsolute(Packed.LinearColumnScratch);
            builder.BranchRelative(0x10, skipRight); // BPL: pending is ahead (right lead)
            builder.LoadAImmediate(0x80); // pending is behind (left lead)
            builder.BranchRelative(0x30, skipMaskReady); // BMI (always taken)
            builder.Label(skipRight);
            builder.LoadAImmediate(0x40);
            builder.Label(skipMaskReady);
            builder.StoreAAbsolute(Col.ListOffset);
        }

        builder.Label(handleAliases);
        camera.EmitCameraLinearColumnLowToA();
        var forwardReady = builder.CreateLabel("nes_collect_enqueue_fwd_ready");
        builder.LoadAAbsolute(Col.EnqueueColumn);
        builder.SetCarry();
        builder.SubtractZeroPage(CameraRam.TileColumn);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(Col.EnqueueColumnHigh);
        if (camera.KeepsColumnWord())
        {
            builder.SubtractAbsolute(CameraRam.TileColumnHigh);
        }
        else
        {
            builder.SubtractImmediate(0);
        }

        builder.StoreAAbsolute(Col.Temp2);
        builder.BranchRelative(0xB0, forwardReady); // BCS: EnqueueColumn >= TileColumn
        builder.LoadAAbsolute(Col.Temp);
        builder.ClearCarry();
        camera.EmitWidthOperand(config.MapWidth, high: false, builder.AddImmediate, builder.AddAbsolute);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(Col.Temp2);
        camera.EmitWidthOperand(config.MapWidth, high: true, builder.AddImmediate, builder.AddAbsolute);
        builder.StoreAAbsolute(Col.Temp2);
        builder.Label(forwardReady);

        // Behind-camera copy: d_back = d_fwd - W; trim left if in [-64, -1] (unless skipped because left is pending).
        var noLeftTrim = builder.CreateLabel("nes_collect_enqueue_no_left_trim");
        if (pendingAliases is not null)
        {
            builder.BitAbsolute(Col.ListOffset);
            builder.JumpIf(0x30, noLeftTrim); // BMI: bit 7 set -> pending is on the left
        }

        builder.LoadAAbsolute(Col.Temp);
        builder.SetCarry();
        camera.EmitWidthOperand(config.MapWidth, high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.TransferAToX();
        builder.LoadAAbsolute(Col.Temp2);
        camera.EmitWidthOperand(config.MapWidth, high: true, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.CompareImmediate(0xFF);
        builder.JumpIf(0xD0, noLeftTrim); // BNE: more than 256 columns behind
        builder.TransferXToA();
        builder.CompareImmediate(0x100 - NesHardwareGeometry.RingColumns);
        builder.JumpIf(0x90, noLeftTrim); // BCC: farther than the ring reaches
        builder.ClearCarry();
        builder.AddAbsolute(Packed.LinearColumnScratch);
        builder.ClearCarry(); // to the camera's left
        builder.CallSubroutine(Portable2DNesCamera.ColumnLeadTrimLabel);
        builder.Label(noLeftTrim);

        // Off-screen right vs. on-screen copy.
        var offScreenRight = builder.CreateLabel("nes_collect_enqueue_off_right");
        builder.LoadAAbsolute(Col.Temp2);
        builder.JumpIf(0xD0, done); // BNE: >= 256 columns ahead, outside ring
        builder.LoadAAbsolute(Col.Temp);
        builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns);
        builder.JumpIf(0xB0, offScreenRight); // BCS: off-screen right

        // On screen: if a second copy lies within reach to the right (d_fwd + W < 33 + 64), trim right there too.
        if (camera.WrapsAtActiveWidth || config.MapWidth < Portable2DNesCamera.LeadScreenColumns + NesHardwareGeometry.RingColumns)
        {
            var noSecondRightTrim = builder.CreateLabel("nes_collect_enqueue_no_second_right_trim");
            if (pendingAliases is not null)
            {
                builder.LoadAAbsolute(Col.ListOffset);
                builder.AndImmediate(0x40);
                builder.JumpIf(0xD0, noSecondRightTrim); // BNE: bit 6 set -> pending is on the right
            }

            builder.LoadAAbsolute(Col.Temp);
            builder.ClearCarry();
            camera.EmitWidthOperand(config.MapWidth, high: false, builder.AddImmediate, builder.AddAbsolute);
            builder.TransferAToX();
            builder.LoadAImmediate(0);
            camera.EmitWidthOperand(config.MapWidth, high: true, builder.AddImmediate, builder.AddAbsolute);
            builder.JumpIf(0xD0, noSecondRightTrim); // BNE: >= 256 ahead
            builder.TransferXToA();
            builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns + NesHardwareGeometry.RingColumns);
            builder.JumpIf(0xB0, noSecondRightTrim); // BCS: outside ring
            builder.ClearCarry();
            builder.AddAbsolute(Packed.LinearColumnScratch);
            builder.SetCarry(); // to the camera's right
            builder.CallSubroutine(Portable2DNesCamera.ColumnLeadTrimLabel);
            builder.Label(noSecondRightTrim);
        }

        if (pendingAliases is not null)
        {
            builder.LoadAAbsolute(Col.ListOffset);
            builder.AndImmediate(0x20);
            builder.JumpIf(0xD0, done); // BNE: on-screen SceneRows slot already patched
        }

        builder.LoadAAbsolute(Col.Temp);
        builder.ClearCarry();
        builder.AddAbsolute(Packed.LinearColumnScratch);
        builder.StoreAAbsolute(Col.Temp); // linear column u_on for queue stamp
        builder.CallSubroutine(Portable2DNesCamera.PackedColumnWindowFoldSubroutineLabel);
        camera.EmitLoadNegatedWindowLow(Packed.ColumnWindowLow);
        builder.AddAbsolute(Col.Temp);
        builder.CompareAbsolute(Packed.ColumnWindowWidth);
        builder.JumpIf(0xB0, done); // BCS: not committed yet
        builder.LoadAAbsolute(Col.Temp);
        builder.AndImmediate(NesHardwareGeometry.RingColumns - 1);
        builder.JumpAbsolute(queueReady);

        builder.Label(offScreenRight);
        if (pendingAliases is not null)
        {
            builder.LoadAAbsolute(Col.ListOffset);
            builder.AndImmediate(0x40);
            builder.JumpIf(0xD0, done); // BNE: bit 6 set -> pending is on the right
            builder.LoadAAbsolute(Col.Temp);
        }

        builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns + NesHardwareGeometry.RingColumns);
        builder.JumpIf(0xB0, done); // BCS: farther than the ring reaches
        builder.ClearCarry();
        builder.AddAbsolute(Packed.LinearColumnScratch);
        builder.SetCarry(); // to the camera's right
        builder.CallSubroutine(Portable2DNesCamera.ColumnLeadTrimLabel);
        builder.JumpAbsolute(done);

        if (shownOnce is not null)
        {
            builder.Label(shownOnce);
            EmitEnqueueBesideShownOnceColumnLead(done);
        }

        builder.Label(queueReady);
    }

    private void EmitEnqueueBesideShownOnceColumnLead(string done)
    {
        var behind = builder.CreateLabel("nes_collect_enqueue_behind");
        var onScreen = builder.CreateLabel("nes_collect_enqueue_on_screen");
        builder.LoadAAbsolute(Col.EnqueueColumn);
        builder.SetCarry();
        builder.SubtractZeroPage(CameraRam.TileColumn);
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAAbsolute(Col.EnqueueColumnHigh);
        if (camera.KeepsColumnWord())
        {
            builder.SubtractAbsolute(CameraRam.TileColumnHigh);
        }
        else
        {
            builder.SubtractImmediate(0);
        }

        builder.BranchRelative(0xD0, behind); // BNE: before the camera's column, or 256 columns or more after it
        builder.LoadAAbsolute(Col.Temp);
        builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns);
        builder.BranchRelative(0x90, onScreen); // BCC
        builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns + NesHardwareGeometry.RingColumns);
        builder.JumpIf(0xB0, done); // BCS: farther than the ring reaches
        builder.LoadAAbsolute(Col.EnqueueColumn);
        builder.SetCarry(); // to the camera's right
        builder.CallSubroutine(Portable2DNesCamera.ColumnLeadTrimLabel);
        builder.JumpAbsolute(done);

        builder.Label(behind);
        builder.CompareImmediate(0xFF);
        builder.JumpIf(0xD0, done); // BNE: farther than the ring reaches
        builder.LoadAAbsolute(Col.Temp);
        builder.CompareImmediate(0x100 - NesHardwareGeometry.RingColumns);
        builder.JumpIf(0x90, done); // BCC: farther than the ring reaches
        builder.LoadAAbsolute(Col.EnqueueColumn);
        builder.ClearCarry(); // to the camera's left
        builder.CallSubroutine(Portable2DNesCamera.ColumnLeadTrimLabel);
        builder.JumpAbsolute(done);

        builder.Label(onScreen);
        builder.CallSubroutine(Portable2DNesCamera.PackedColumnWindowFoldSubroutineLabel);
        camera.EmitLoadNegatedWindowLow(Packed.ColumnWindowLow);
        builder.AddAbsolute(Col.EnqueueColumn);
        builder.CompareAbsolute(Packed.ColumnWindowWidth);
        builder.JumpIf(0xB0, done); // BCS: not committed yet
        builder.LoadAAbsolute(Col.EnqueueColumn);
        if (camera.RingColumnDiffersFromTileColumn)
        {
            builder.StoreAAbsolute(Col.Temp);
        }

        builder.AndImmediate(NesHardwareGeometry.RingColumns - 1);
    }

    // Whether a band row lands in the lower four-screen name tables, from background row 30 (#1615).
    private bool CollectReachesLowerNameTables =>
        setup.UseFourScreenNametables && CollectStreamY + CollectRows > NesHardwareGeometry.NameTableRows;

    // NameRow = name-table row, TargetColumn = ring column (0..63): VramHigh/Low = its address. Keeps X. A row from
    // background row 30 is in the lower four-screen name tables, $2800 on: row + 34 is its row there plus 64, whose
    // eight-row groups set bit 3 of the high byte.
    private void EmitCollectVramRoutine()
    {
        var left = builder.CreateLabel("nes_collect_vram_left");
        builder.Label(CollectVramLabel);
        builder.LoadAAbsolute(Col.NameRow);
        if (CollectReachesLowerNameTables)
        {
            var upper = builder.CreateLabel("nes_collect_vram_upper");
            builder.CompareImmediate(NesHardwareGeometry.NameTableRows);
            builder.BranchRelative(0x90, upper); // BCC
            builder.AddImmediate(64 - NesHardwareGeometry.NameTableRows - 1); // the carry is set
            builder.Label(upper);
            builder.PushA();
        }

        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.OrImmediate(0x20);
        builder.StoreAAbsolute(Col.VramHigh);
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.AndImmediate(0x20);
        builder.BranchRelative(0xF0, left); // BEQ
        builder.LoadAAbsolute(Col.VramHigh);
        builder.OrImmediate(0x04);
        builder.StoreAAbsolute(Col.VramHigh);
        builder.Label(left);
        if (CollectReachesLowerNameTables)
        {
            builder.PullA();
        }
        else
        {
            builder.LoadAAbsolute(Col.NameRow);
        }

        builder.AndImmediate(0x07);
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAAbsolute(Col.VramLow);
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.AndImmediate(0x1F);
        builder.OrAbsolute(Col.VramLow);
        builder.StoreAAbsolute(Col.VramLow);
        builder.Return();
    }

    // SourceLow/High = a source column: X = the offset from EdgeList0 of the edge list of it, carry set when
    // none holds it.
    private void EmitCollectFindListRoutine()
    {
        var match = builder.CreateLabel("nes_collect_find_list_match");
        var none = builder.CreateLabel("nes_collect_find_list_none");
        var done = builder.CreateLabel("nes_collect_find_list_done");
        builder.Label(CollectFindListLabel);
        builder.LoadXImmediate(0);
        builder.CallSubroutine(match);
        builder.BranchRelative(0x90, done); // BCC
        builder.LoadXImmediate(Portable2DNesRam.RedrawQueueBlock.EdgeListBytes);
        builder.Label(match);
        builder.LoadAAbsoluteX((ushort)(Redraws.EdgeList0 + 3));
        builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
        builder.BranchRelative(0xF0, none); // BEQ
        builder.LoadAAbsoluteX(Redraws.EdgeList0);
        builder.CompareAbsolute(Col.SourceLow);
        builder.BranchRelative(0xD0, none); // BNE
        builder.LoadAAbsoluteX((ushort)(Redraws.EdgeList0 + 1));
        builder.CompareAbsolute(Col.SourceHigh);
        builder.BranchRelative(0xD0, none); // BNE
        builder.ClearCarry();
        builder.Return();
        builder.Label(none);
        builder.SetCarry();
        builder.Label(done);
        builder.Return();
    }

    // X = an edge list's offset from EdgeList0, VramHigh/Low and Tile = a write: the write joins the list,
    // which holds at most EdgeListEntries.
    private void EmitCollectListAddRoutine()
    {
        var full = builder.CreateLabel("nes_collect_list_add_full");
        builder.Label(CollectListAddLabel);
        builder.LoadAAbsoluteX((ushort)(Redraws.EdgeList0 + 3));
        builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.EdgeListEntries);
        builder.BranchRelative(0xB0, full); // BCS
        builder.StoreAAbsolute(Col.Temp);
        builder.Emit(0xFE, (byte)(((ushort)(Redraws.EdgeList0 + 3)) & 0xFF), (byte)(((ushort)(Redraws.EdgeList0 + 3)) >> 8)); // INC abs,X
        builder.ShiftLeftA();
        builder.ClearCarry();
        builder.AddAbsolute(Col.Temp);
        builder.StoreXAbsolute(Col.Temp2);
        builder.ClearCarry();
        builder.AddAbsolute(Col.Temp2);
        builder.TransferAToY();
        builder.LoadAAbsolute(Col.VramHigh);
        builder.StoreAAbsoluteY((ushort)(Redraws.EdgeList0 + 4));
        builder.LoadAAbsolute(Col.VramLow);
        builder.StoreAAbsoluteY((ushort)(Redraws.EdgeList0 + 5));
        builder.LoadAAbsolute(Col.Tile);
        builder.StoreAAbsoluteY((ushort)(Redraws.EdgeList0 + 6));
        builder.Label(full);
        builder.Return();
    }

    // The camera just queued Camera.PendingColumnSource for ring column PendingColumnTarget, or the packed camera
    // prepared PackedCamera.CommitWorldEdgeLow/High for ring column CommitTarget: frees an edge list whose column
    // is no longer queued, takes a list for this one and fills it with its collected cells' tiles (EdgeFillLabel).
    internal void EmitCollectEdgeListRoutine()
    {
        var take = builder.CreateLabel("nes_collect_edge_list_take");
        builder.Label(CollectEdgeListLabel);
        if (setup.UsePacked)
        {
            builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
            builder.StoreAAbsolute(Col.SourceLow);
            builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.StoreAAbsolute(Col.SourceHigh);
            builder.LoadAAbsolute(Packed.CommitTarget);
            builder.StoreAAbsolute(Col.TargetColumn);
        }
        else if (ram.Camera is not null)
        {
            builder.LoadAAbsolute(CameraRam.PendingColumnSource);
            builder.StoreAAbsolute(Col.SourceLow);
            if (camera.CameraConfig?.Plan.WideColumnCursor == true)
            {
                builder.LoadAAbsolute(CameraRam.PendingColumnSourceHigh);
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            builder.StoreAAbsolute(Col.SourceHigh);
            builder.LoadAAbsolute(CameraRam.PendingColumnTarget);
            builder.StoreAAbsolute(Col.TargetColumn);
        }

        // Without a camera no column is queued, and callers enter here with the column set.
        builder.Label(CollectEdgeListSourceLabel);

        // The camera queues one column at a time: a list for another column is stale. A lead that prepares its columns
        // in pairs queues the second beside the pending one, whose list stays (#1589).
        var pairs = PreparesColumnPairsForTileChanges;
        for (var list = 0; list < 2; list++)
        {
            var kept = builder.CreateLabel("nes_collect_list_kept");
            var stale = builder.CreateLabel("nes_collect_list_stale");
            var other = pairs ? builder.CreateLabel("nes_collect_list_other") : stale;
            var offset = (ushort)(list * Portable2DNesRam.RedrawQueueBlock.EdgeListBytes);
            builder.LoadAAbsolute((ushort)(Redraws.EdgeList0 + offset));
            builder.CompareAbsolute(Col.SourceLow);
            builder.BranchRelative(0xD0, other); // BNE
            builder.LoadAAbsolute((ushort)(Redraws.EdgeList0 + offset + 1));
            builder.CompareAbsolute(Col.SourceHigh);
            builder.BranchRelative(0xF0, kept); // BEQ
            if (pairs)
            {
                var slotLayout = camera.StagedSlotLayout;
                var pendingEdge = (ushort)(Packed.PendingColumn + slotLayout.WorldEdgeLowOffset);
                builder.Label(other);
                builder.LoadAAbsolute(Packed.PendingAxes);
                builder.AndImmediate(slotLayout.ColumnAxis);
                builder.BranchRelative(0xF0, stale); // BEQ: no column pending
                builder.LoadAAbsolute((ushort)(Redraws.EdgeList0 + offset));
                builder.CompareAbsolute(pendingEdge);
                builder.BranchRelative(0xD0, stale); // BNE
                builder.LoadAAbsolute((ushort)(Redraws.EdgeList0 + offset + 1));
                builder.CompareAbsolute((ushort)(pendingEdge + 1));
                builder.BranchRelative(0xF0, kept); // BEQ: the pending column's list
            }

            builder.Label(stale);
            builder.LoadAImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
            builder.StoreAAbsolute((ushort)(Redraws.EdgeList0 + offset + 3));
            builder.Label(kept);
        }

        builder.CallSubroutine(CollectFindListLabel);
        builder.BranchRelative(0x90, take); // BCC: reuse its list
        builder.LoadXImmediate(0);
        builder.LoadAAbsolute((ushort)(Redraws.EdgeList0 + 3));
        builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
        builder.BranchRelative(0xF0, take); // BEQ
        builder.LoadXImmediate(Portable2DNesRam.RedrawQueueBlock.EdgeListBytes);
        builder.Label(take);
        builder.StoreXAbsolute(Col.ListOffset);
        builder.LoadAAbsolute(Col.SourceLow);
        builder.StoreAAbsoluteX(Redraws.EdgeList0);
        builder.LoadAAbsolute(Col.SourceHigh);
        builder.StoreAAbsoluteX((ushort)(Redraws.EdgeList0 + 1));
        builder.LoadAAbsolute(Col.TargetColumn);
        builder.StoreAAbsoluteX((ushort)(Redraws.EdgeList0 + 2));
        builder.LoadAImmediate(0);
        builder.StoreAAbsoluteX((ushort)(Redraws.EdgeList0 + 3));
        builder.LoadAAbsolute(Col.SourceLow);
        builder.StoreAAbsolute(Col.Column);
        builder.LoadAAbsolute(Col.SourceHigh);
        builder.StoreAAbsolute(Col.ColumnHigh);
        if (EdgeFillLabel is { } fill)
        {
            builder.JumpAbsolute(fill);
        }
        else
        {
            builder.Return();
        }
    }

    // Column = a local column of the world: the edge list at ListOffset gets the replacement tile of each of
    // its collected cells the band holds, in ring column TargetColumn.
    private void EmitCollectFillRoutine(NesCollectWorld world)
    {
        var collectibles = world.Collectibles;
        var loop = builder.CreateLabel($"{world.Prefix}_fill_loop");
        var next = builder.CreateLabel($"{world.Prefix}_fill_next");
        var done = builder.CreateLabel($"{world.Prefix}_fill_done");
        builder.Label($"{world.Prefix}_fill");
        EmitJumpUnlessColumnInWorld(world.Width, done); // past the world
        builder.LoadAAbsolute(Col.Column);
        builder.AndImmediate(collectibles.CellWidth - 1);
        builder.StoreAAbsolute(Col.Scratch);
        EmitAuthoredColumnToA(Col.Column, Col.ColumnHigh, collectibles.ShiftX);
        builder.TransferAToX();
        builder.LdaAbsoluteX($"{world.Prefix}_columns");
        builder.StoreAAbsolute(Col.Index);
        builder.LdaAbsoluteX($"{world.Prefix}_columns", 1);
        builder.StoreAAbsolute(Col.End);
        builder.CompareAbsolute(Col.Index);
        builder.JumpIf(0xF0, done); // BEQ: no collectible in the column

        builder.Label(loop);
        builder.CallSubroutine(CollectBitLabel);
        builder.LoadAAbsoluteX(Collected.Bits);
        EmitAndAbsolute(Col.Mask);
        builder.JumpIf(0xF0, next); // BEQ: still there
        builder.LoadXAbsolute(Col.Index);
        builder.LdaAbsoluteX($"{world.Prefix}_rows");
        for (var shift = 0; shift < collectibles.ShiftY; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAAbsolute(Col.Row);
        if (collectibles.Kinds.Count > 1)
        {
            builder.LdaAbsoluteX($"{world.Prefix}_kinds");
            for (var shift = 0; shift < collectibles.ShiftX + collectibles.ShiftY; shift++)
            {
                builder.ShiftLeftA();
            }
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.ClearCarry();
        builder.AddAbsolute(Col.Scratch);
        builder.StoreAAbsolute(Col.TileIndex);
        for (var y = 0; y < collectibles.CellHeight; y++)
        {
            var skip = builder.CreateLabel($"{world.Prefix}_fill_skip");
            builder.LoadAAbsolute(Col.Row);
            builder.ClearCarry();
            builder.AddImmediate(y);
            builder.CompareImmediate(CollectRows);
            builder.JumpIf(0xB0, skip); // BCS: a row the band does not hold
            builder.ClearCarry();
            builder.AddImmediate(CollectStreamY);
            builder.StoreAAbsolute(Col.NameRow);
            builder.CallSubroutine(CollectVramLabel);
            builder.LoadXAbsolute(Col.TileIndex);
            builder.LdaAbsoluteX($"{world.Prefix}_tiles", y * collectibles.CellWidth);
            builder.StoreAAbsolute(Col.Tile);
            builder.LoadXAbsolute(Col.ListOffset);
            builder.CallSubroutine(CollectListAddLabel);
            builder.Label(skip);
        }

        builder.Label(next);
        builder.IncrementAbsolute(Col.Index);
        builder.LoadAAbsolute(Col.Index);
        builder.CompareAbsolute(Col.End);
        builder.JumpIf(0xD0, loop); // BNE
        builder.Label(done);
        builder.Return();
    }

    // On the main thread, before the packed camera's frame boundary waits for the vertical blank: each edge list's
    // writes, its column's collected cells, go into the payload of the resident column slot of its source column, byte
    // i the band's row i, and after them the column's changed cells, from the change list (nes_settile_patch), so the
    // commit's copy carries them. A column is patched again before each commit, so a write that joined its list since
    // and a cell that changed since count too; the patch costs the vertical blank nothing.
    private void EmitCollectPatchSlotsRoutine()
    {
        var slots = ram.WorldPack.EdgeSlotStarts
                    ?? throw new InternalCompilerError("The packed camera's column slots were not laid out before the collectible routines.");
        builder.Label(CollectPatchSlotsLabel);
        for (var list = 0; list < 2; list++)
        {
            var listBase = (ushort)(Redraws.EdgeList0 + list * Portable2DNesRam.RedrawQueueBlock.EdgeListBytes);
            var nextList = builder.CreateLabel("nes_collect_patch_next_list");
            builder.LoadAAbsolute((ushort)(listBase + 3));
            builder.CompareImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
            builder.JumpIf(0xF0, nextList); // BEQ: free
            var slotLayout = camera.StagedSlotLayout;
            for (var slot = 0; slot < slotLayout.SlotCount; slot++)
            {
                var metadata = slotLayout.SlotMetadata(slot);
                var nextSlot = builder.CreateLabel("nes_collect_patch_next_slot");
                builder.LoadAAbsolute((ushort)(metadata + slotLayout.StateOffset));
                builder.CompareImmediate(slotLayout.ResidentState);
                builder.JumpIf(0xD0, nextSlot); // BNE
                builder.LoadAAbsolute((ushort)(metadata + slotLayout.AxisOffset));
                builder.CompareImmediate(slotLayout.ColumnAxis);
                builder.JumpIf(0xD0, nextSlot); // BNE
                builder.LoadAAbsolute((ushort)(metadata + slotLayout.WorldEdgeLowOffset));
                builder.CompareAbsolute(listBase);
                builder.JumpIf(0xD0, nextSlot); // BNE
                builder.LoadAAbsolute((ushort)(metadata + slotLayout.WorldEdgeHighOffset));
                builder.CompareAbsolute((ushort)(listBase + 1));
                builder.JumpIf(0xD0, nextSlot); // BNE
                if (CollectsTiles)
                {
                    var loop = builder.CreateLabel(CollectPatchLoopLabelPrefix);
                    var skip = builder.CreateLabel("nes_collect_patch_skip");
                    var written = builder.CreateLabel("nes_collect_patch_written");
                    builder.LoadAAbsolute((ushort)(listBase + 3));
                    builder.JumpIf(0xF0, written); // BEQ: no writes
                    builder.StoreAAbsolute(Col.Temp);
                    builder.LoadXImmediate(0);
                    builder.Label(loop);

                    // The write's name-table row, from its address; its payload byte is that row less the band's first.
                    EmitDecodeEdgeListNameRow((ushort)(listBase + 4));
                    if (CollectStreamY != 0)
                    {
                        builder.SetCarry();
                        builder.SubtractImmediate(CollectStreamY);
                        builder.JumpIf(0x90, skip); // BCC: above the band
                    }

                    builder.CompareAbsolute((ushort)(metadata + slotLayout.PayloadLengthOffset));
                    builder.JumpIf(0xB0, skip); // BCS: past the column's payload
                    builder.TransferAToY();
                    builder.LoadAAbsoluteX((ushort)(listBase + 6));
                    builder.StoreAAbsoluteY(slots[slot]);
                    builder.Label(skip);
                    builder.IncrementX();
                    builder.IncrementX();
                    builder.IncrementX();
                    builder.DecrementAbsolute(Col.Temp);
                    builder.JumpIf(0xD0, loop); // BNE
                    builder.Label(written);
                }

                if (PatchesChangedColumns)
                {
                    builder.LoadAAbsolute(listBase);
                    builder.StoreAAbsolute(Col.Column);
                    builder.LoadAAbsolute((ushort)(listBase + 1));
                    builder.StoreAAbsolute(Col.ColumnHigh);
                    builder.LoadAImmediate(checked((byte)(slots[slot] - camera.SingleSceneSlotStart)));
                    builder.StoreAAbsolute(Col.PatchBase);
                    builder.LoadAAbsolute((ushort)(metadata + slotLayout.PayloadLengthOffset));
                    builder.StoreAAbsolute(Col.PatchRows);
                    builder.CallSubroutine(SetTilePatchLabel);
                }

                builder.Label(nextSlot);
            }

            builder.Label(nextList);
        }

        EmitCellPaletteStaging(slots);
        builder.Return();
    }

    // Decodes the name-table row (0..59) of edge-list entry X at `entryBase` (high, low VRAM address) into A.
    internal void EmitDecodeEdgeListNameRow(ushort entryBase)
    {
        var reachesLower = CollectReachesLowerNameTables;
        builder.LoadAAbsoluteX(entryBase);
        builder.AndImmediate(reachesLower ? 0x0B : 0x03);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Col.Temp2);
        builder.LoadAAbsoluteX((ushort)(entryBase + 1));
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftRightA();
        }

        builder.OrAbsolute(Col.Temp2);
        if (reachesLower)
        {
            var upper = builder.CreateLabel("nes_collect_patch_upper");
            builder.CompareImmediate(0x40);
            builder.BranchRelative(0x90, upper); // BCC
            builder.SubtractImmediate(0x40 - NesHardwareGeometry.NameTableRows); // the carry is set
            builder.Label(upper);
        }
    }

    // On the main thread, after the packed camera's frame boundary: an edge list whose column is no longer the
    // pending one went into the name tables with its commit, and goes free. A lead's pair keeps the list of its second
    // column too while slot 1 holds it (#1589), and a band of the scene's rows the list of its staged column (#3983).
    private void EmitCollectEdgeReleaseRoutine()
    {
        var slotLayout = camera.StagedSlotLayout;
        var pendingEdge = (ushort)(Packed.PendingColumn + slotLayout.WorldEdgeLowOffset);
        var slot1 = slotLayout.SlotMetadata(1);
        var pairs = PreparesColumnPairsForTileChanges;
        builder.Label(CollectEdgeReleaseLabel);
        for (var list = 0; list < 2; list++)
        {
            var listBase = (ushort)(Redraws.EdgeList0 + list * Portable2DNesRam.RedrawQueueBlock.EdgeListBytes);
            var free = builder.CreateLabel("nes_collect_release_free");
            var kept = builder.CreateLabel("nes_collect_release_kept");
            var second = pairs ? builder.CreateLabel("nes_collect_release_second") : free;
            builder.LoadAAbsolute(Packed.PendingAxes);
            builder.AndImmediate(slotLayout.ColumnAxis);
            builder.JumpIf(0xF0, free); // BEQ: no column pending
            builder.LoadAAbsolute(listBase);
            builder.CompareAbsolute(pendingEdge);
            builder.JumpIf(0xD0, second); // BNE
            builder.LoadAAbsolute((ushort)(listBase + 1));
            builder.CompareAbsolute((ushort)(pendingEdge + 1));
            builder.JumpIf(0xF0, kept); // BEQ: the pending column's list
            if (pairs)
            {
                builder.Label(second);
                builder.LoadAAbsolute((ushort)(slot1 + slotLayout.StateOffset));
                builder.CompareImmediate(slotLayout.ResidentState);
                builder.JumpIf(0xD0, free); // BNE
                builder.LoadAAbsolute(listBase);
                builder.CompareAbsolute((ushort)(slot1 + slotLayout.WorldEdgeLowOffset));
                builder.JumpIf(0xD0, free); // BNE
                builder.LoadAAbsolute((ushort)(listBase + 1));
                builder.CompareAbsolute((ushort)(slot1 + slotLayout.WorldEdgeHighOffset));
                builder.JumpIf(0xF0, kept); // BEQ: the second column's list
            }

            builder.Label(free);
            camera.EmitKeepSceneRowsList(listBase, kept);
            builder.LoadAImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
            builder.StoreAAbsolute((ushort)(listBase + 3));
            builder.Label(kept);
        }

        builder.Return();
    }

    // In the video-safe window, on a frame whose camera commits no edge: each queued write, unless the camera has since
    // scrolled its column out of the name-table ring, by the plan's rule (WorldCollectiblePlan.ColumnStaleness), or,
    // beside a lead, unless the stage flagged it. A write it drops is drawn again when its column streams back in.
    private void EmitCollectDrainRoutine()
    {
        var loop = builder.CreateLabel("nes_collect_drain_loop");
        var stale = builder.CreateLabel("nes_collect_drain_stale");
        var done = builder.CreateLabel("nes_collect_drain_done");
        var entries = Redraws.Queue;
        builder.Label(CollectDrainLabel);
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.LoadAAbsolute(0x2002); // reset the PPU address latch
        var stampsRingColumn = CollectsOnRawRepeatingStream && CollectPlan.ColumnStaleness is not null;
        if (stampsRingColumn)
        {
            camera.EmitCameraRingColumnToA();
            builder.StoreAAbsolute(Col.Temp);
        }

        builder.LoadXImmediate(0);

        builder.Label(loop);
        if (CollectKeepsColumnLead)
        {
            // The stage dropped the writes the committed window no longer holds, and those the column committed beside
            // this drain repaints (ADR 0015, migration step 6).
            builder.LoadAAbsoluteX(entries);
            builder.AndImmediate(Portable2DNesCamera.QueueWriteDroppedForGood | Portable2DNesCamera.QueueWriteDroppedThisBlank);
            builder.BranchRelative(0xD0, stale); // BNE
            builder.LoadAAbsoluteX(entries);
        }
        else
        {
            if (CollectPlan.ColumnStaleness is { } rule)
            {
                // The camera's column less the write's stamp, plus the columns the stamp may lie after it, below
                // the rule's span. Repeating raw scenes stamp the 64-column ring column so crossing MapWidth never
                // looks like a jump (#2297).
                if (stampsRingColumn)
                {
                    builder.LoadAAbsolute(Col.Temp);
                }
                else
                {
                    camera.EmitCameraTileColumnToA();
                }

                builder.SetCarry();
                builder.SubtractAbsoluteX((ushort)(entries + 3));
                builder.ClearCarry();
                builder.AddImmediate(rule.After);
                if (stampsRingColumn)
                {
                    builder.AndImmediate(RingColumnMask);
                }

                builder.CompareImmediate(rule.Span);
                builder.BranchRelative(0xB0, stale); // BCS
            }

            builder.LoadAAbsoluteX(entries);
        }

        // A write to a name table's attribute bytes, the last 64 of its $400, is a changed cell's attribute, which only a
        // program whose changes write their cells' palettes queues.
        var attribute = builder.CreateLabel("nes_collect_drain_attribute");
        builder.StoreAAbsolute(0x2006);
        if (WritesCellPalettes)
        {
            var tile = builder.CreateLabel("nes_collect_drain_tile");
            builder.AndImmediate(0x03);
            builder.CompareImmediate(0x03);
            builder.BranchRelative(0xD0, tile); // BNE: before the name table's last quarter
            builder.LoadAAbsoluteX((ushort)(entries + 1));
            builder.CompareImmediate(0xC0);
            builder.JumpIf(0xB0, attribute); // BCS: its attribute bytes
            builder.Label(tile);
        }

        builder.LoadAAbsoluteX((ushort)(entries + 1));
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsoluteX((ushort)(entries + 2));
        builder.StoreAAbsolute(0x2007);
        builder.Label(stale);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.DecrementAbsolute(Redraws.QueueCount);
        builder.BranchRelative(0xD0, loop); // BNE

        builder.Label(done);
        builder.Return();
        if (!WritesCellPalettes)
        {
            return;
        }

        // A = the address's low byte, its high byte written: the byte is read back, a first read filling the PPU's read
        // buffer, and written again with the write's quadrant set to its palette, the other three kept. The write's byte
        // is the quadrant times 4 plus the palette, which indexes the tables.
        builder.Label(attribute);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsolute(0x2007);
        builder.LoadAAbsolute(0x2007);
        builder.LoadYAbsoluteX((ushort)(entries + 2));
        builder.AndAbsoluteY(CellAttributeMasksLabel);
        builder.OrAbsoluteY(CellAttributeValuesLabel);
        builder.TransferAToY();
        builder.LoadAAbsoluteX(entries);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsoluteX((ushort)(entries + 1));
        builder.StoreAAbsolute(0x2006);
        builder.StoreYAbsolute(0x2007);
        builder.JumpAbsolute(stale);
        EmitCellAttributeMergeTables();
    }
}
