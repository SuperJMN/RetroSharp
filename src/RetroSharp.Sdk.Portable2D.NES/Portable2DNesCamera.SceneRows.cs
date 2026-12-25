namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// One scene-writing entry on the NES (#3983, #3996): every scene kind (<see cref="NesBackgroundReaderKind.Lead"/>,
/// <see cref="NesBackgroundReaderKind.PlainColumns"/>, <see cref="NesBackgroundReaderKind.Image"/>) stages one column into a 76-byte buffer
/// (up to 60 tiles and 16 attribute bytes) with its collected and changed cells, their palettes, and the scene's prints
/// overlaid, and commits the requested rows and attribute bytes to the PPU. Dialogue boxes (<c>Scene.Cover(rows)</c>)
/// step one column per vertical blank with rendering on; uncovering a page
/// and restarting a camera loop the same stage and commit in <see cref="SceneWriteLabel"/> with rendering off.
/// </summary>
internal sealed partial class Portable2DNesCamera
{
    internal const string SceneWriteLabel = "nes_scene_write";
    private const string SceneRowsStageLabel = "nes_scene_rows_stage";
    private const string SceneRowsCommitLabel = "nes_scene_rows_commit";
    private const string SceneRowsCommitQuietLabel = "nes_scene_rows_commit_quiet";
    private const string SceneRowsCopyLabel = "nes_scene_rows_copy";
    private const string SceneRowsPairsLabel = "nes_scene_rows_pairs";
    private const string SceneRowsAttrHighLabel = "nes_scene_rows_attr_high";
    private const string SceneRowsAttrLowLabel = "nes_scene_rows_attr_low";
    private const string SceneRowsGroupOfOffsetLabel = "nes_scene_rows_group_of_offset";
    internal const string RingAddressLabel = "nes_ring_address";
    private const byte PairOutside = 0x80;
    private const byte PairLower = 0x40;

    // Worst-case VBlank CPU cycles for EmitSceneRowsCommitCall + EmitSceneRowsCommit:
    // - Base + 2-run tile setup + attribute range setup + epilogue: 574 (601 when payload/groups wrap at non-zero StreamY)
    // - Tile copy loop: 17 cycles/row (22 when ScenePayloadStreamY != 0)
    // - Band-only attribute loop: 46 cycles per touched attribute group (#4531)
    internal static long SceneRowsColumnCycles(int rows, int attributeGroups, bool wrapsPayload) =>
        (wrapsPayload ? 601L + (22L * rows) : 574L + (17L * rows)) + (46L * attributeGroups);

    internal static int MaxBandAttributeGroups(int bandRows, IReadOnlyList<NesPackedColumnRun> attributeGroups, int ringRows)
    {
        var rowGroup = Enumerable.Repeat(-1, ringRows).ToArray();
        for (var index = 0; index < attributeGroups.Count; index++)
        {
            var group = attributeGroups[index];
            for (var offset = 0; offset < group.Rows; offset++)
            {
                rowGroup[(group.Row + offset) % ringRows] = index;
            }
        }

        var span = Math.Min(bandRows, ringRows);
        var max = 0;
        for (var start = 0; start < ringRows; start++)
        {
            var touched = new HashSet<int>();
            for (var offset = 0; offset < span; offset++)
            {
                var group = rowGroup[(start + offset) % ringRows];
                if (group >= 0)
                {
                    touched.Add(group);
                }
            }

            if (touched.Count > max)
            {
                max = touched.Count;
            }
        }

        return max;
    }

    private bool NeedsSceneWrite => ShowsPage || RestartsCamera;
    private bool PlacesHeldLead => heldPlaceReferenced && Reader == NesBackgroundReaderKind.Lead;
    internal bool NeedsSceneRowsEngine => NeedsSceneWrite || PlacesHeldLead;
    private bool UsesQuietCommit => NeedsSceneWrite;
    internal ushort SingleSceneSlotStart => ram.WorldPack.FirstEdgeSlot;
    // A packed camera commits the staged column from its slot 0, whose metadata holds its target; without one the scene
    // rows engine keeps the target itself.
    private ushort SingleSceneTargetAddress => usePackedColumns ? checked((ushort)(Packed.Slot0 + NesPackedCameraRuntime.TargetOffset)) : Rows.Target;

    // The name-table column of the staged column whose scene prints the stage patches: the packed camera's commit
    // request, or without one the target the scene rows engine keeps.
    private ushort ScenePrintsTarget => usePackedColumns ? Packed.CommitTarget : Rows.Target;
    private int SceneRingRows => cameraConfig?.CameraRowCount ?? (useFourScreenNametables ? NesPackedCameraRuntime.FourScreenRows : NesPackedCameraRuntime.NameTableRows);
    private bool SceneHasHorizontalCamera => cameraConfig is not null && Streaming.StreamsColumns;
    private int SceneBandColumns => Reader != NesBackgroundReaderKind.Image || SceneHasHorizontalCamera ? LeadScreenColumns : 32;
    private int ScenePayloadStreamY => Reader == NesBackgroundReaderKind.Lead ? cameraConfig!.Value.StreamY : 0;
    private bool SceneWriteUpperLeftOnly => Reader == NesBackgroundReaderKind.Image && !RestartsCamera;
    private int SceneWriteWholeRows =>
        SceneWriteUpperLeftOnly ? SceneRowsAboveSplit
        : setup.ScrollSplitNameTableColumn == 0 ? setup.ScrollSplitNameTableRow!.Value
        : useFourScreenNametables ? NesPackedCameraRuntime.FourScreenRows : SceneRowsAboveSplit;

    // The first name table's rows a scene write gives back: the playfield's, and where the page may cover the HUD's rows
    // too (#4283), those, whose staged cells are the HUD's (EmitPatchHudCells).
    private int SceneRowsAboveSplit => PagesHud ? Background.KeptCells.Screen.Height : Background.KeptCells.HudTop;

    private int SceneWriteColumns =>
        Reader == NesBackgroundReaderKind.Lead ? LeadScreenColumns
        : Reader == NesBackgroundReaderKind.PlainColumns ? ConfiguredCamera().Plan.Columns.LeadingEdge - ConfiguredCamera().Plan.Columns.TrailingEdge + 1
        : SceneWriteUpperLeftOnly || !SceneHasHorizontalCamera ? 32 : NesPackedCameraRuntime.RingColumns;

    internal IReadOnlyList<NesPackedColumnRun> SceneAttributeGroups() => Reader switch
    {
        NesBackgroundReaderKind.Lead => cameraConfig!.Value.ColumnCommit!.Value.AttributeGroups.ToArray(),
        NesBackgroundReaderKind.PlainColumns when setup.ColumnAttributeRowOffsets is { } attrs => attrs.Select((row, index) =>
        {
            var top = (row.HighOffset / 8) * NesPackedCameraRuntime.NameTableRows + (row.LowOffset / 8) * 4;
            return new NesPackedColumnRun(top, index, Math.Min(4, (top / NesPackedCameraRuntime.NameTableRows + 1) * NesPackedCameraRuntime.NameTableRows - top));
        }).ToArray(),
        _ => new NesPackedColumnCommit(0, useFourScreenNametables ? NesPackedCameraRuntime.FourScreenRows : NesPackedCameraRuntime.NameTableRows).AttributeGroups.ToArray(),
    };

    internal void ConfigureSceneRowsBudget()
    {
        if (HasSceneRows && Frame.BandRows is { } bandRows)
        {
            var groups = SceneAttributeGroups();
            var cycles = SceneRowsColumnCycles(
                bandRows,
                MaxBandAttributeGroups(bandRows, groups, SceneRingRows),
                ScenePayloadStreamY != 0 || groups[0].Row != 0);
            hardware.ConfigureColumnUploadBudget(cycles);
        }
    }

    private void EmitRingRowOfScreenRow(NesCameraConfig config, ushort screenRow)
    {
        var inRing = builder.CreateLabel("nes_ring_row_in_ring");
        EmitStartRingRowToA(config);
        builder.ClearCarry();
        builder.AddAbsolute(screenRow);
        builder.CompareImmediate(config.CameraRowCount);
        builder.BranchRelative(0x90, inRing);
        builder.SubtractImmediate(config.CameraRowCount);
        builder.Label(inRing);
    }

    private void EmitJumpWhileSceneRowsLeft(string held)
    {
        if (!ShowsBand) return;
        builder.LoadAAbsolute(Rows.Count);
        builder.JumpIf(0xD0, held);
    }

    internal void EmitColumnLeadFillOrSceneRows(string? sceneRows = null)
    {
        var filled = builder.CreateLabel("nes_frame_wait_filled");
        if (sceneRows is not null) builder.Label(sceneRows);
        if (ShowsBand)
        {
            var fill = builder.CreateLabel("nes_frame_wait_fill");
            builder.LoadAAbsolute(Rows.Count);
            builder.BranchRelative(0xF0, fill);
            builder.CallSubroutine(SceneRowsStageLabel);
            if (Reader == NesBackgroundReaderKind.Lead)
            {
                builder.LoadAAbsolute(Rows.Staged);
                builder.BranchRelative(0xD0, filled);
                EmitEndBandIfDone(filled);
            }

            builder.JumpAbsolute(filled);
            builder.Label(fill);
        }

        EmitColumnLeadFill();
        if (PatchesPackedColumns) builder.CallSubroutine(CollectPatchSlotsLabel);
        builder.Label(filled);
    }

    internal void EmitDropSceneRows()
    {
        if (!ShowsBand) return;
        var none = builder.CreateLabel("nes_scene_rows_release_none");
        if (Reader == NesBackgroundReaderKind.Lead)
        {
            builder.LoadAAbsolute(Rows.Staged);
            builder.BranchRelative(0xF0, none);
        }

        EmitReleaseStagedSlot();
        builder.Label(none);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Count);
    }

    private void EmitForStagedLeadSlot(Action<int> emitSlot, string prefix)
    {
        var second = builder.CreateLabel($"{prefix}_second");
        var done = builder.CreateLabel($"{prefix}_done");
        builder.LoadXAbsolute(Rows.Staged);
        builder.DecrementX();
        builder.BranchRelative(0xD0, second);
        emitSlot(0);
        builder.JumpAbsolute(done);
        builder.Label(second);
        emitSlot(1);
        builder.Label(done);
    }

    internal void EmitDropPendingSceneWrites()
    {
        if (Reader == NesBackgroundReaderKind.Lead)
        {
            EmitReleasePendingColumns();
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.AxisOffset)));
        }
        else if (Reader == NesBackgroundReaderKind.PlainColumns)
        {
            EmitClearPendingCameraColumn();
        }

        if (ChangesTiles)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Redraws.QueueCount);
        }
    }

    internal void EmitKeepSceneRowsList(ushort listBase, string kept)
    {
        if (!ShowsBand || Reader != NesBackgroundReaderKind.Lead) return;
        var free = builder.CreateLabel("nes_scene_rows_list_free");
        builder.LoadAAbsolute(Rows.Staged);
        builder.JumpIf(0xF0, free);
        EmitForStagedLeadSlot(slot =>
        {
            var metadata = Packed.SlotMetadata(slot);
            builder.LoadAAbsolute(listBase);
            builder.CompareAbsolute((ushort)(metadata + NesPackedCameraRuntime.WorldEdgeLowOffset));
            builder.JumpIf(0xD0, free);
            builder.LoadAAbsolute((ushort)(listBase + 1));
            builder.CompareAbsolute((ushort)(metadata + NesPackedCameraRuntime.WorldEdgeHighOffset));
            builder.JumpIf(0xF0, kept);
        }, "nes_scene_rows_list");
        builder.Label(free);
    }

    private void EmitEndBandIfDone(string notDone)
    {
        builder.LoadAAbsolute(Rows.Column);
        builder.CompareImmediate(SceneBandColumns);
        builder.BranchRelative(0x90, notDone);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Count);
    }

    private void EmitSceneRowsCommitCall()
    {
        var none = builder.CreateLabel("nes_scene_rows_commit_none");
        var left = builder.CreateLabel("nes_scene_rows_commit_left");
        builder.LoadAAbsolute(Rows.Staged);
        builder.BranchRelative(0xF0, none);
        builder.CallSubroutine(SceneRowsCommitLabel);
        EmitEndBandIfDone(left);
        builder.Label(left);
        if (cameraConfig is null) EmitRestScroll();
        builder.Label(none);
    }

    private void EmitReleaseStagedSlot()
    {
        if (Reader == NesBackgroundReaderKind.Lead)
        {
            EmitForStagedLeadSlot(slot =>
            {
                builder.LoadAImmediate(NesPackedCameraRuntime.Released);
                builder.StoreAAbsolute(checked((ushort)(Packed.SlotMetadata(slot) + NesPackedCameraRuntime.StateOffset)));
            }, "nes_scene_rows_release");
        }

        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Staged);
    }

    private void EmitStagedTargetToX()
    {
        if (Reader != NesBackgroundReaderKind.Lead) { builder.LoadXAbsolute(SingleSceneTargetAddress); return; }
        EmitForStagedLeadSlot(slot => builder.LoadXAbsolute(checked((ushort)(Packed.SlotMetadata(slot) + NesPackedCameraRuntime.TargetOffset))), "nes_scene_rows_target");
    }

    public void EmitNameTableRows(bool isMmc3)
    {
        if (!NeedsSceneRowsEngine) return;
        EmitSceneRowsStage(isMmc3);
        EmitSceneRowsCommit();
        EmitSceneRowsAttrTables();
        EmitRingAddress();
        if (ShowsBand) EmitScenePairs();
        if (NeedsSceneWrite) EmitSceneWrite();
        if (PagesHud && NeedsSceneWrite) EmitWriteHudRowsSubroutine();
    }

    internal void EmitWindowColumnsFromCameraToA() =>
        EmitSubtractCameraLinearColumnFrom(() =>
        {
            builder.LoadAAbsolute(Packed.ColumnWindowLow);
            builder.ClearCarry();
            builder.AddAbsolute(Packed.ColumnWindowWidth);
        });

    private void EmitBeginWholeColumn(bool zeroColumn)
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Row);
        if (zeroColumn) builder.StoreAAbsolute(Rows.Column);
        builder.StoreAAbsolute(Rows.Staged);
        builder.LoadAImmediate(SceneWriteWholeRows);
        builder.StoreAAbsolute(Rows.Count);
    }

    // Stages and commits one column of the held camera's screen past the committed window through the shared scene-row
    // stager and committer (with rendering off and NMI on), advancing ColumnWindowWidth (#3996).
    internal void EmitPlaceColumnStepSubroutine(string placeColumnStepLabel, byte columnCost)
    {
        var none = builder.CreateLabel("nes_camera_place_step_none");
        var fits = builder.CreateLabel("nes_camera_place_step_fits");
        packedColumnRequestSubroutineReferenced = true;
        builder.Label(placeColumnStepLabel);
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
        EmitWindowColumnsFromCameraToA();
        builder.CompareImmediate(LeadScreenColumns);
        builder.BranchRelative(0xB0, none); // BCS: window already holds the screen
        builder.StoreAAbsolute(Rows.Column);
        EmitBeginWholeColumn(zeroColumn: false);
        builder.CallSubroutine(SceneRowsStageLabel);
        builder.LoadAAbsolute(Rows.Staged);
        builder.BranchRelative(0xF0, none); // BEQ: past world end
        builder.CallSubroutine(SceneRowsCommitLabel);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Count);
        if (PatchesPackedColumns) builder.CallSubroutine(CollectEdgeReleaseLabel);
        builder.IncrementAbsolute(Packed.ColumnWindowWidth);
        builder.LoadAAbsolute(Packed.ColumnWindowWidth);
        builder.CompareImmediate(NesPackedCameraRuntime.RingColumns - NesPackedCameraRuntime.AttributeBlockColumns + 1);
        builder.BranchRelative(0x90, fits);
        builder.IncrementAbsolute(Packed.ColumnWindowLow);
        builder.DecrementAbsolute(Packed.ColumnWindowWidth);
        builder.Label(fits);
        builder.LoadAImmediate(columnCost);
        builder.Return();
        builder.Label(none);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Count);
        builder.Return();
    }

    private void EmitSceneWrite()
    {
        var loop = builder.CreateLabel("nes_scene_write_loop");
        var skip = builder.CreateLabel("nes_scene_write_skip");
        var savesCameraRing = SceneWriteUpperLeftOnly && SceneHasHorizontalCamera;
        builder.Label(SceneWriteLabel);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2000);
        if (SceneWriteUpperLeftOnly && ChangesTiles)
        {
            // Drain any queued redraws into skipped lower/right nametables before rewriting the upper-left nametable.
            builder.CallSubroutine(CollectDrainLabel);
        }

        EmitDropPendingSceneWrites();
        if (Reader == NesBackgroundReaderKind.Lead)
        {
            EmitCameraLinearColumnLowToA();
            builder.StoreAAbsolute(Packed.ColumnWindowLow);
            builder.LoadAImmediate(LeadScreenColumns);
            builder.StoreAAbsolute(Packed.ColumnWindowWidth);
            builder.LoadAImmediate(NesPackedCameraRuntime.Positive);
            builder.StoreAAbsolute(Packed.FillDirection);
        }
        else if (savesCameraRing)
        {
            if (RingColumnDiffersFromTileColumn)
            {
                builder.LoadAZeroPage(CameraRam.X);
                builder.PushA();
                builder.LoadAAbsolute(CameraRam.XHigh);
                builder.PushA();
                builder.LoadAImmediate(0);
                builder.StoreAZeroPage(CameraRam.X);
                builder.StoreAAbsolute(CameraRam.XHigh);
            }
            else
            {
                builder.LoadAZeroPage(CameraRam.TileColumn);
                builder.PushA();
                builder.LoadAImmediate(0);
                builder.StoreAZeroPage(CameraRam.TileColumn);
            }
        }

        EmitBeginWholeColumn(zeroColumn: true);
        builder.Label(loop);
        builder.CallSubroutine(SceneRowsStageLabel);
        builder.LoadAAbsolute(Rows.Staged);
        builder.BranchRelative(0xF0, skip);
        builder.CallSubroutine(SceneRowsCommitQuietLabel);
        builder.Label(skip);
        builder.LoadAAbsolute(Rows.Column);
        builder.CompareImmediate(SceneWriteColumns);
        builder.BranchRelative(0x90, loop);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Rows.Count);
        if (PagesHud)
        {
            if (setup.HasScrollSplit)
            {
                var hudClean = builder.CreateLabel("nes_scene_write_hud_clean");
                builder.LoadAAbsolute(Cells.HudPage);
                builder.BranchRelative(0xF0, hudClean); // BEQ: the split's rows were not covered
                builder.CallSubroutine(PageWriteHudLabel);
                builder.Label(hudClean);
                builder.LoadAImmediate(0);
            }

            builder.StoreAAbsolute(Cells.HudPage); // the HUD's rows hold the HUD's cells again
        }

        if (savesCameraRing)
        {
            if (RingColumnDiffersFromTileColumn)
            {
                builder.PullA();
                builder.StoreAAbsolute(CameraRam.XHigh);
                builder.PullA();
                builder.StoreAZeroPage(CameraRam.X);
            }
            else
            {
                builder.PullA();
                builder.StoreAZeroPage(CameraRam.TileColumn);
            }
        }
        if (PatchesPackedColumns) builder.CallSubroutine(CollectEdgeReleaseLabel);
        builder.Return();
    }

    private void EmitSceneRowsStage(bool isMmc3)
    {
        var ringRows = SceneRingRows;
        var pointer = NesLoweringMemory.Runtime.IndexScratch;
        var scratch = NesLoweringMemory.Runtime.ByteScratch;
        var done = builder.CreateLabel("nes_scene_rows_stage_done");
        var tail = builder.CreateLabel("nes_scene_rows_stage_tail");
        builder.Label(SceneRowsStageLabel);
        if (Reader == NesBackgroundReaderKind.Lead) EmitStageLeadColumn(ConfiguredCamera(), ringRows, pointer, isMmc3, tail);
        else EmitStageSingleColumn(ringRows, isMmc3, done, tail);
        builder.Label(tail);
        if (ShowsBand || SavesScenePrints || PagesHud)
        {
            builder.LoadAAbsolute(Rows.Staged);
            builder.JumpIf(0xF0, done);
            EmitStagedSlotPointer(pointer);
        }

        if (ShowsBand)
        {
            var scene = builder.CreateLabel("nes_scene_rows_stage_scene");
            builder.LoadAZeroPage(ScenePage.Shown);
            builder.CompareImmediate(PageOpening);
            builder.JumpIf(0xD0, scene);
            EmitBlankStagedColumn(ringRows, pointer, scratch);
            if (setup.ScrollSplitNameTableColumn == 0)
            {
                // A hud: false box's band may reach the split's rows at the map's bottom or under HidesTop: keep the
                // HUD's cells there so the split's rows never take the box's blank (#4293).
                if (PagesHud)
                {
                    builder.LoadAAbsolute(Cells.HudPage);
                    builder.JumpIf(0xD0, done); // BNE: hud: true blanks down to the screen's last row
                }

                EmitPatchHudCells(pointer);
            }

            builder.JumpAbsolute(done);
            builder.Label(scene);
        }

        if (SavesScenePrints)
        {
            if (usePackedColumns)
            {
                EmitStagedTargetToX();
                builder.StoreXAbsolute(Packed.CommitTarget);
            }

            EmitPatchScenePrints(pointer, scratch);
        }

        if ((PagesHud && (!setup.HasScrollSplit || setup.ScrollSplitNameTableColumn == 0))
            || (ShowsBand && setup.ScrollSplitNameTableColumn == 0))
        {
            EmitPatchHudCells(pointer);
        }

        builder.Label(done);
        builder.Return();
    }

    // In a program whose page may cover the HUD's rows (#4283, #4293), the staged column's HUD rows take the HUD's kept
    // cells: without a split, the first name table's last rows; under a split sharing the scenes' columns
    // (NameTableColumn 0), the split's rows in columns 0..31 only. A write that gives those rows back (or a hud: false
    // box's opening band that reaches them) leaves the HUD as Hud.Print last wrote it.
    private void EmitPatchHudCells(byte pointer)
    {
        var skip = setup.HasScrollSplit ? builder.CreateLabel("nes_scene_rows_patch_hud_skip") : null;
        EmitStagedTargetToX();
        builder.TransferXToA();
        if (setup.HasScrollSplit)
        {
            builder.AndImmediate(0x20);
            builder.BranchRelative(0xD0, skip!); // BNE: right name tables (columns 32..63)
            builder.TransferXToA();
        }

        builder.AndImmediate(31);
        builder.TransferAToX();
        var firstRingRow = setup.ScrollSplitNameTableRow ?? Background.KeptCells.HudTop;
        var rowCount = Background.KeptCells.Screen.Height - Background.KeptCells.HudTop;
        for (var row = 0; row < rowCount; row++)
        {
            builder.LoadAAbsoluteX((ushort)(Cells.Tiles + Background.KeptCells.HudFirst + (row * 32)));
            builder.LoadYImmediate((firstRingRow + row - ScenePayloadStreamY + SceneRingRows) % SceneRingRows);
            builder.StoreAIndirectY(pointer);
        }

        if (skip is not null)
        {
            builder.Label(skip);
        }
    }

    private void EmitClearSingleSlot(int start, int end)
    {
        var loop = builder.CreateLabel("nes_single_clear");
        builder.LoadXImmediate(start);
        builder.LoadAImmediate(0);
        builder.Label(loop);
        builder.StoreAAbsoluteX(SingleSceneSlotStart);
        builder.IncrementX();
        builder.CompareXImmediate(end);
        builder.BranchRelative(0xD0, loop);
    }

    private void EmitStageLeadColumn(NesCameraConfig config, int ringRows, byte pointer, bool isMmc3, string tail)
    {
        var payloadLength = config.ColumnPayloadLength;
        var columnHigh = builder.CreateLabel("nes_scene_rows_stage_column_high");
        var patch = builder.CreateLabel("nes_scene_rows_stage_patch");
        builder.LoadAAbsolute(Rows.Staged);
        builder.JumpIf(0xD0, patch);
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xD0, patch);

        builder.LoadAZeroPage(CameraRam.TileColumn);
        builder.ClearCarry();
        builder.AddAbsolute(Rows.Column);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
        if (!RingColumnDiffersFromTileColumn)
        {
            builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
            builder.StoreAAbsolute(Packed.CommitTarget);
        }

        if (KeepsColumnWord(config))
        {
            builder.LoadAAbsolute(CameraRam.TileColumnHigh);
            builder.AddImmediate(0);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.BranchRelative(0x90, columnHigh);
            builder.LoadAImmediate(1);
        }

        builder.Label(columnHigh);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
        if (RingColumnDiffersFromTileColumn)
        {
            var edgeReady = builder.CreateLabel("nes_scene_rows_stage_edge_ready");
            if (Repetition() == NesRepetitionMode.ActiveEntry)
            {
                EmitJumpIfActiveSceneShowsOnce(edgeReady);
            }

            EmitWrapSignedWordModuloWidth(
                Packed.CommitWorldEdgeLow,
                Packed.CommitWorldEdgeHigh,
                config.MapWidth,
                lowIsZeroPage: false,
                "nes_scene_rows_stage_wrap");
            builder.Label(edgeReady);
            EmitCameraLinearColumnLowToA();
            builder.ClearCarry();
            builder.AddAbsolute(Rows.Column);
            builder.StoreAAbsolute(Packed.CommitWindowColumn);
            builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
            builder.StoreAAbsolute(Packed.CommitTarget);
        }

        builder.IncrementAbsolute(Rows.Column);
        builder.LoadAImmediate(NesPackedCameraRuntime.Column);
        builder.StoreAAbsolute(Packed.CommitAxis);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Packed.CommitTargetStart);
        builder.StoreAAbsolute(Packed.CommitOrthogonalLow);
        builder.StoreAAbsolute(Packed.CommitOrthogonalHigh);
        builder.LoadAImmediate(payloadLength);
        builder.StoreAAbsolute(Packed.CommitPayloadLength);
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xD0, patch);
        EmitCollectibleEdgeList();
        if (payloadLength < ringRows)
        {
            if (HasDrawnTilesOutsideBand(config.StreamY, payloadLength, ringRows))
            {
                EmitReadImageColumn(ringRows, isMmc3, leadOutside: config);
            }
            else
            {
                var blank = builder.CreateLabel("nes_scene_rows_stage_blank");
                builder.LoadAAbsolute(Packed.DestinationLow);
                builder.StoreAZeroPage(pointer);
                builder.LoadAAbsolute(Packed.DestinationHigh);
                builder.StoreAZeroPage((byte)(pointer + 1));
                builder.LoadYImmediate(payloadLength);
                builder.LoadAImmediate(0);
                builder.Label(blank);
                builder.StoreAIndirectY(pointer);
                builder.IncrementY();
                builder.CompareYImmediate(ringRows);
                builder.BranchRelative(0xD0, blank);
            }
        }

        builder.LoadAAbsolute(Packed.SelectedSlot);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsolute(Rows.Staged);
        builder.Label(patch);
        if (PatchesPackedColumns) builder.CallSubroutine(CollectPatchSlotsLabel);
        builder.JumpAbsolute(tail);
    }

    private void EmitStageSingleColumn(int ringRows, bool isMmc3, string done, string tail)
    {
        var plain = Reader == NesBackgroundReaderKind.PlainColumns;
        builder.LoadAAbsolute(Rows.Staged);
        builder.JumpIf(0xD0, done);
        if (plain)
        {
            builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
            builder.AndImmediate(PendingCameraStreamColumn);
            builder.JumpIf(0xD0, done);
        }

        if (ChangesTiles)
        {
            builder.LoadAAbsolute(Redraws.QueueCount);
            builder.JumpIf(0xD0, done);
        }

        if (plain || SceneHasHorizontalCamera)
        {
            if (RingColumnDiffersFromTileColumn)
            {
                EmitCameraRingColumnToA();
            }
            else
            {
                builder.LoadAZeroPage(CameraRam.TileColumn);
            }

            builder.ClearCarry();
            builder.AddAbsolute(Rows.Column);
            builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
            if (plain) builder.StoreAZeroPage(CameraRam.TargetColumn);
        }
        else
        {
            builder.LoadAAbsolute(Rows.Column);
        }

        builder.StoreAAbsolute(SingleSceneTargetAddress);
        string? outside = null;
        if (plain)
        {
            var config = ConfiguredCamera();
            var readsImage = setup.ColumnAttributeRowOffsets is null
                || (config.RawColumnRows < ringRows && HasDrawnTilesOutsideBand(config.StreamY, config.RawColumnRows, ringRows));
            EmitComputePlainSourceColumn(config);
            builder.IncrementAbsolute(Rows.Column);
            if (readsImage) EmitReadImageColumn(ringRows, isMmc3);
            else if (config.RawColumnRows < ringRows) EmitClearSingleSlot(0, ringRows);
            if (RawStreamsPastShownOnceScene(config))
            {
                outside = builder.CreateLabel("nes_plain_stage_outside");
                EmitJumpIfRawSourceColumnOutsideScene(config.MapWidth, outside);
            }

            EmitForEachRawTile(config, beforeRead: null, afterRead: row => builder.StoreAAbsolute(checked((ushort)(SingleSceneSlotStart + ((config.StreamY + row) % ringRows)))));
            builder.LoadAImmediate(1);
            builder.StoreAAbsolute(Rows.Staged);
            var skipAttrs = builder.CreateLabel("nes_plain_stage_skip_attrs");
            if (ChecksWrappedColumnAttributes(config))
            {
                var attrsOk = builder.CreateLabel("nes_plain_stage_attrs_ok");
                builder.LoadAZeroPage(CameraRam.TargetColumn);
                builder.XorZeroPage(CameraRam.SourceColumn);
                builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
                builder.BranchRelative(0xF0, attrsOk);
                builder.LoadAImmediate(2);
                builder.StoreAAbsolute(Rows.Staged);
                builder.JumpAbsolute(skipAttrs);
                builder.Label(attrsOk);
            }

            if (setup.ColumnAttributeRowOffsets is { } attrs) EmitStageRawColumnAttributeRows(config, attrs.Count);
            builder.Label(skipAttrs);
        }
        else
        {
            builder.IncrementAbsolute(Rows.Column);
            EmitReadImageColumn(ringRows, isMmc3);
            builder.LoadAImmediate(1);
            builder.StoreAAbsolute(Rows.Staged);
        }

        if (ChangesTiles)
        {
            var afterTiles = builder.CreateLabel("nes_single_after_tiles");
            if (plain)
            {
                var config = ConfiguredCamera();
                builder.LoadAZeroPage(CameraRam.SourceColumn);
                builder.StoreAAbsolute(Col.SourceLow);
                if (KeepsColumnWord(config)) builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
                else builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Col.SourceHigh);
            }
            else
            {
                builder.LoadAAbsolute(SingleSceneTargetAddress);
                if (ImageStartsLeft)
                {
                    builder.ClearCarry();
                    EmitStartColumnOperand(builder.AddImmediate, builder.AddAbsolute);
                    builder.JumpIf(0x90, afterTiles);
                }

                if (WidestScene() < NesPackedCameraRuntime.RingColumns)
                {
                    builder.CompareImmediate(WidestScene());
                    builder.JumpIf(0xB0, afterTiles);
                }

                builder.StoreAAbsolute(Col.SourceLow);
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Col.SourceHigh);
            }

            builder.LoadAAbsolute(SingleSceneTargetAddress);
            builder.StoreAAbsolute(Col.TargetColumn);
            builder.CallSubroutine(CollectEdgeListSourceLabel);
            EmitPatchEdgeListToSingleSlot();
            if (SetsTiles)
            {
                // The column's changed cells, from the change list.
                builder.LoadXAbsolute(Col.ListOffset);
                builder.LoadAAbsoluteX(Redraws.EdgeList0);
                builder.StoreAAbsolute(Col.Column);
                builder.LoadAAbsoluteX(checked((ushort)(Redraws.EdgeList0 + 1)));
                builder.StoreAAbsolute(Col.ColumnHigh);
                EmitPatchSingleSlotChanges();
            }
            builder.Label(afterTiles);
            if (WritesCellPalettes)
            {
                if (plain)
                {
                    builder.LoadAAbsolute(Rows.Staged);
                    builder.CompareImmediate(2);
                    builder.JumpIf(0xF0, tail);
                    var config = ConfiguredCamera();
                    EmitStageCellPalettes(CameraRam.SourceColumn, KeepsColumnWord(config) ? CameraRam.SourceColumnHigh : null, zeroPageLow: true);
                }
                else
                {
                    EmitStageCellPalettes(SingleSceneTargetAddress, high: null, zeroPageLow: false);
                }
            }
        }

        builder.JumpAbsolute(tail);
        if (outside is not null)
        {
            builder.Label(outside);
            EmitClearPlainSlotBand(ConfiguredCamera());
            builder.LoadAImmediate(2);
            builder.StoreAAbsolute(Rows.Staged);
            builder.JumpAbsolute(tail);
        }
    }

    // The rows a plain camera's column holds, blank in the scene column slot: a column outside a scene shown once.
    private void EmitClearPlainSlotBand(NesCameraConfig config)
    {
        var ringRows = SceneRingRows;
        EmitClearSingleSlot(config.StreamY, Math.Min(ringRows, config.StreamY + config.RawColumnRows));
        if (config.StreamY + config.RawColumnRows > ringRows)
        {
            EmitClearSingleSlot(0, config.StreamY + config.RawColumnRows - ringRows);
        }
    }

    // Column and ColumnHigh = a world column staged in the scene column slot, whose bytes are the name tables' rows:
    // its changed cells go into it, from the change list.
    private void EmitPatchSingleSlotChanges()
    {
        builder.LoadAImmediate(CollectStreamY);
        builder.StoreAAbsolute(Col.PatchBase);
        builder.LoadAImmediate(Math.Min(CollectRows, SceneRingRows - CollectStreamY));
        builder.StoreAAbsolute(Col.PatchRows);
        builder.CallSubroutine(SetTilePatchLabel);
    }

    private void EmitComputePlainSourceColumn(NesCameraConfig config)
    {
        builder.LoadAZeroPage(CameraRam.TileColumn);
        builder.ClearCarry();
        builder.AddAbsolute(Rows.Column);
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        if (KeepsColumnWord(config))
        {
            builder.LoadAAbsolute(CameraRam.TileColumnHigh);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
            if (Repetition() == NesRepetitionMode.ShowOnce) return;
            var inBounds = builder.CreateLabel("nes_plain_stage_in_bounds");
            builder.LoadAZeroPage(CameraRam.SourceColumn);
            builder.SetCarry();
            builder.SubtractImmediate(config.MapWidth & 0xFF);
            builder.TransferAToX();
            builder.LoadAAbsolute(CameraRam.SourceColumnHigh);
            builder.SubtractImmediate((config.MapWidth >> 8) & 0xFF);
            builder.BranchRelative(0x90, inBounds);
            builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
            builder.StoreXZeroPage(CameraRam.SourceColumn);
            builder.Label(inBounds);
            return;
        }

        if (Repetition() == NesRepetitionMode.ShowOnce) return;
        var wrap = builder.CreateLabel("nes_plain_stage_wrap");
        var noWrap = builder.CreateLabel("nes_plain_stage_no_wrap");
        builder.BranchRelative(0xB0, wrap);
        builder.CompareImmediate(config.MapWidth);
        builder.BranchRelative(0x90, noWrap);
        builder.Label(wrap);
        builder.SetCarry();
        builder.SubtractImmediate(config.MapWidth);
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        builder.Label(noWrap);
    }

    private void EmitStageRawColumnAttributeRows(NesCameraConfig config, int rowCount)
    {
        var attrBase = checked((ushort)(SingleSceneSlotStart + NesPackedCameraRuntime.AttributeStagingOffset));
        EmitSetupRawAttributeBlock(config);
        for (var row = 0; row < rowCount; row++)
        {
            EmitLoadRawAttributeRowToA(config, row);
            builder.StoreAAbsolute(checked((ushort)(attrBase + row)));
        }
    }

    private void EmitStageCellPalettes(ushort low, ushort? high, bool zeroPageLow)
    {
        EmitShiftRightTwoToSubColumn(low, high, zeroPageLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Col.Scratch);
        builder.CallSubroutine(CellPaletteStageLabel);
    }

    private void EmitReadImageColumn(int ringRows, bool isMmc3, NesCameraConfig? leadOutside = null)
    {
        var ptr = NesLoweringMemory.Runtime.IndexScratch;
        void SetPtr(string label)
        {
            builder.LoadAImmediateLabelLowByte(label);
            builder.StoreAZeroPage(ptr);
            builder.LoadAImmediateLabelHighByte(label);
            builder.StoreAZeroPage((byte)(ptr + 1));
        }

        var copyDone = builder.CreateLabel("nes_image_read_done");
        var read = builder.CreateLabel("nes_image_read_copy");
        var restoreR6 = false;
        if (WorldActivation.TryEmitSelectActiveSceneNameTable(
                ptr,
                read,
                copyDone,
                clearWhenInactive: leadOutside is null,
                emitClearSlot: () => EmitClearSingleSlot(0, NesPackedCameraRuntime.ColumnSlotBytes),
                out var pushedR6,
                Context))
        {
            restoreR6 = pushedR6;
        }
        else if (isMmc3)
        {
            builder.MapsR7Away();
            builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R7Shadow);
            builder.PushA();
            builder.LoadAImmediate(hardware.BootR7Bank);
            hardware.EmitMmc3SelectR7FromA();
            builder.LoadAImmediate(hardware.Mmc3BootNameTableAddress & 0xFF);
            builder.StoreAZeroPage(ptr);
            builder.LoadAImmediate(hardware.Mmc3BootNameTableAddress >> 8);
            builder.StoreAZeroPage((byte)(ptr + 1));
        }
        else
        {
            SetPtr(hardware.BootNameTableLabel);
        }

        builder.Label(read);
        EmitCopyImageColumnFromPointer(ptr, ringRows, leadOutside);
        if (restoreR6 || (!setup.HasCompiledWorlds && isMmc3))
        {
            builder.PullA();
            if (restoreR6)
            {
                hardware.EmitMmc3SelectR6FromA();
            }
            else
            {
                hardware.EmitMmc3SelectR7FromA();
            }
        }

        builder.Label(copyDone);
    }

    private bool HasDrawnTilesOutsideBand(int streamY, int bandRows, int ringRows) =>
        setup.HasDrawnTilesOutsideBand(streamY, bandRows, ringRows);

    private void EmitCopyImageColumnFromPointer(byte ptr, int ringRows, NesCameraConfig? leadOutside = null)
    {
        var ptrHi = (byte)(ptr + 1);
        var slotStart = SingleSceneSlotStart;
        var attrBase = checked((ushort)(slotStart + NesPackedCameraRuntime.AttributeStagingOffset));
        var targetAddr = leadOutside is not null ? Packed.CommitTarget : SingleSceneTargetAddress;
        void AddPtrHi(byte n) { builder.LoadAZeroPage(ptrHi); builder.ClearCarry(); builder.AddImmediate(n); builder.StoreAZeroPage(ptrHi); }
        void PushPtr() { builder.LoadAZeroPage(ptr); builder.PushA(); builder.LoadAZeroPage(ptrHi); builder.PushA(); }
        void PopPtr() { builder.PullA(); builder.StoreAZeroPage(ptrHi); builder.PullA(); builder.StoreAZeroPage(ptr); }
        void AddAToPtr()
        {
            var nc = builder.CreateLabel("nes_image_col_nc");
            builder.ClearCarry();
            builder.AddZeroPage(ptr);
            builder.StoreAZeroPage(ptr);
            builder.BranchRelative(0x90, nc);
            builder.IncrementZeroPage(ptrHi);
            builder.Label(nc);
        }

        void CopyIndirect(int count, int yBase, int yStep, ushort dest, bool indexedByX)
        {
            for (var i = 0; i < count; i++)
            {
                builder.LoadYImmediate(yBase + (i * yStep));
                builder.LoadAIndirectY(ptr);
                if (indexedByX) builder.StoreAAbsoluteX(checked((ushort)(dest + i)));
                else builder.StoreAAbsolute(checked((ushort)(dest + i)));
            }
        }

        if (leadOutside is not null)
        {
            var slots = ram.WorldPack.EdgeSlotStarts
                        ?? throw new InternalCompilerError("The packed camera's column slots were not laid out before the band's routines.");
            var slotReady = builder.CreateLabel("nes_lead_outside_slot");
            builder.LoadXImmediate(0);
            builder.LoadAAbsolute(Packed.SelectedSlot);
            builder.BranchRelative(0xF0, slotReady);
            builder.LoadXImmediate(checked((byte)(slots[1] - slots[0])));
            builder.Label(slotReady);
        }

        if (leadOutside is not null || SceneHasHorizontalCamera || Reader == NesBackgroundReaderKind.PlainColumns)
        {
            var left = builder.CreateLabel("nes_image_col_left");
            builder.LoadAAbsolute(targetAddr);
            builder.AndImmediate(0x20);
            builder.BranchRelative(0xF0, left);
            AddPtrHi(0x04);
            builder.Label(left);
        }

        var outside = leadOutside is { } lead
            ? Enumerable.Range(lead.ColumnPayloadLength, ringRows - lead.ColumnPayloadLength)
                .Select(payload => (Payload: payload, NameRow: (lead.StreamY + payload) % ringRows))
                .ToArray()
            : null;
        var skipLower = outside is null && ringRows > NesPackedCameraRuntime.NameTableRows ? builder.CreateLabel("nes_image_col_upper_only") : null;
        var hasLower = outside?.Any(row => row.NameRow >= NesPackedCameraRuntime.NameTableRows) ?? skipLower is not null;
        for (var half = 0; half < (hasLower ? 2 : 1); half++)
        {
            var outsideHalf = outside?.Where(row => row.NameRow / NesPackedCameraRuntime.NameTableRows == half).OrderBy(row => row.NameRow).ToArray();
            if (outsideHalf is { Length: 0 }) continue;
            if (half == 1)
            {
                if (skipLower is not null && Reader == NesBackgroundReaderKind.Image) EmitJumpIfBandInUpperNameTable(skipLower);
                AddPtrHi(0x08);
            }

            var keepNtBase = half == 0 && hasLower;
            if (outsideHalf is null || keepNtBase) PushPtr();
            builder.LoadAAbsolute(targetAddr);
            builder.AndImmediate(0x1F);
            AddAToPtr();
            if (outsideHalf is not null)
            {
                var page = 0;
                foreach (var row in outsideHalf)
                {
                    var rowInNt = row.NameRow % NesPackedCameraRuntime.NameTableRows;
                    while (page < rowInNt / 8) { builder.IncrementZeroPage(ptrHi); page++; }
                    builder.LoadYImmediate((rowInNt % 8) * 32);
                    builder.LoadAIndirectY(ptr);
                    builder.StoreAAbsoluteX(checked((ushort)(slotStart + row.Payload)));
                }

                if (keepNtBase) PopPtr();
                continue;
            }

            var pageLoop = builder.CreateLabel("nes_image_col_page");
            var rowBase = half * NesPackedCameraRuntime.NameTableRows;
            builder.LoadXImmediate(rowBase);
            builder.Label(pageLoop);
            CopyIndirect(8, 0, 32, slotStart, indexedByX: true);
            builder.IncrementZeroPage(ptrHi);
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddImmediate(8);
            builder.TransferAToX();
            builder.CompareXImmediate(rowBase + 24);
            builder.BranchRelative(0xD0, pageLoop);
            CopyIndirect(6, 0, 32, checked((ushort)(slotStart + rowBase + 24)), indexedByX: false);
            PopPtr();
            if (keepNtBase) PushPtr();
            AddPtrHi(0x03);
            builder.LoadAAbsolute(targetAddr);
            builder.AndImmediate(0x1F);
            builder.ShiftRightA();
            builder.ShiftRightA();
            AddAToPtr();
            CopyIndirect(8, 0xC0, 8, checked((ushort)(attrBase + (half * 8))), indexedByX: false);
            if (keepNtBase) PopPtr();
        }

        if (skipLower is not null) builder.Label(skipLower);
    }

    // The writes of the edge list at ListOffset into the scene column slot, each at its name-table row; the list goes
    // free, its column committed by the vertical blank that follows.
    private void EmitPatchEdgeListToSingleSlot()
    {
        var loop = builder.CreateLabel("nes_single_patch_loop");
        var skip = builder.CreateLabel("nes_single_patch_skip");
        var done = builder.CreateLabel("nes_single_patch_done");
        builder.LoadXAbsolute(Col.ListOffset);
        builder.LoadAAbsoluteX(checked((ushort)(Redraws.EdgeList0 + 3)));
        builder.StoreAAbsolute(Col.Temp);
        builder.LoadAImmediate(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList);
        builder.StoreAAbsoluteX(checked((ushort)(Redraws.EdgeList0 + 3)));
        builder.LoadAAbsolute(Col.Temp);
        builder.JumpIf(0xF0, done);
        builder.Label(loop);
        EmitDecodeEdgeListNameRow(checked((ushort)(Redraws.EdgeList0 + 4)));
        builder.CompareImmediate(SceneRingRows);
        builder.JumpIf(0xB0, skip);
        builder.TransferAToY();
        builder.LoadAAbsoluteX(checked((ushort)(Redraws.EdgeList0 + 6)));
        builder.StoreAAbsoluteY(SingleSceneSlotStart);
        builder.Label(skip);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.DecrementAbsolute(Col.Temp);
        builder.JumpIf(0xD0, loop);
        builder.Label(done);
    }

    private void EmitBlankStagedColumn(int ringRows, byte pointer, byte scratch)
    {
        var tiles = builder.CreateLabel("nes_scene_rows_blank_tiles");
        var pair = builder.CreateLabel("nes_scene_rows_blank_pair");
        var upper = builder.CreateLabel("nes_scene_rows_blank_upper");
        var mask = builder.CreateLabel("nes_scene_rows_blank_mask");
        var next = builder.CreateLabel("nes_scene_rows_blank_next");
        var inRing = builder.CreateLabel("nes_scene_rows_blank_in_ring");
        builder.LoadYImmediate(ringRows);
        builder.LoadAImmediate(0);
        builder.Label(tiles);
        builder.DecrementY();
        builder.StoreAIndirectY(pointer);
        builder.BranchRelative(0xD0, tiles);
        builder.LoadAAbsolute(Rows.Row);
        builder.ShiftRightA();
        builder.TransferAToX();
        builder.LoadAAbsolute(Rows.Count);
        builder.ShiftRightA();
        builder.StoreAZeroPage(scratch);
        builder.Label(pair);
        builder.LdyAbsoluteX(SceneRowsPairsLabel);
        builder.BranchRelative(0x30, next);
        builder.TransferYToA();
        builder.PushA();
        builder.AndImmediate(0x0F);
        builder.ClearCarry();
        builder.AddImmediate(NesPackedCameraRuntime.AttributeStagingOffset);
        builder.TransferAToY();
        builder.PullA();
        builder.AndImmediate(PairLower);
        builder.BranchRelative(0xF0, upper);
        builder.LoadAIndirectY(pointer);
        builder.AndImmediate(0x0F);
        builder.BranchRelative(0x10, mask);
        builder.Label(upper);
        builder.LoadAIndirectY(pointer);
        builder.AndImmediate(0xF0);
        builder.Label(mask);
        builder.StoreAIndirectY(pointer);
        builder.Label(next);
        builder.IncrementX();
        builder.TransferXToA();
        builder.ShiftLeftA();
        builder.CompareImmediate(ringRows);
        builder.BranchRelative(0x90, inRing);
        builder.LoadXImmediate(0);
        builder.Label(inRing);
        builder.DecrementZeroPage(scratch);
        builder.BranchRelative(0xD0, pair);
    }

    private void EmitScenePairs()
    {
        var pairs = Enumerable.Repeat(PairOutside, NesPackedCameraRuntime.FourScreenRows / 2).ToArray();
        foreach (var group in SceneAttributeGroups())
        {
            for (var row = group.Row; row < group.Row + group.Rows; row++)
            {
                pairs[row / 2] = (byte)(group.PayloadIndex | (row % NesPackedCameraRuntime.NameTableRows % 4 >= 2 ? PairLower : 0));
            }
        }

        builder.Label(SceneRowsPairsLabel);
        builder.Emit(pairs);
    }

    private void EmitRingAddress()
    {
        var scratch = NesLoweringMemory.Runtime.ByteScratch;
        var upper = builder.CreateLabel("nes_ring_address_upper");
        var left = builder.CreateLabel("nes_ring_address_left");
        builder.Label(RingAddressLabel);
        builder.LoadYImmediate(0x20);
        builder.CompareImmediate(NesPackedCameraRuntime.NameTableRows);
        builder.BranchRelative(0x90, upper);
        builder.SubtractImmediate(NesPackedCameraRuntime.NameTableRows);
        builder.LoadYImmediate(0x28);
        builder.Label(upper);
        builder.PushA();
        builder.CompareXImmediate(NesPackedCameraRuntime.RingColumns / 2);
        builder.BranchRelative(0x90, left);
        for (var i = 0; i < 4; i++) builder.IncrementY();
        builder.Label(left);
        for (var i = 0; i < 3; i++) builder.ShiftRightA();
        builder.StoreYZeroPage(scratch);
        builder.OrZeroPage(scratch);
        builder.TransferAToY();
        builder.PullA();
        builder.AndImmediate(0x07);
        for (var shift = 0; shift < 5; shift++) builder.ShiftLeftA();
        builder.StoreAZeroPage(scratch);
        builder.TransferXToA();
        builder.AndImmediate(31);
        builder.OrZeroPage(scratch);
        builder.TransferAToX();
        builder.Return();
    }

    private void EmitRingRowToPayloadIndex()
    {
        if (ScenePayloadStreamY == 0) return;
        var inside = builder.CreateLabel("nes_scene_rows_payload_inside");
        builder.SetCarry();
        builder.SubtractImmediate(ScenePayloadStreamY);
        builder.BranchRelative(0xB0, inside);
        builder.AddImmediate(SceneRingRows);
        builder.Label(inside);
    }

    private void EmitPatchScenePrints(byte pointer, byte scratch)
    {
        var done = builder.CreateLabel("nes_scene_rows_prints_done");
        builder.LoadAAbsolute(ScenePrintsTarget);
        builder.CompareImmediate(32);
        builder.JumpIf(0xB0, done); // BCS: right name table holds no scene prints

        void EmitLoadPageOrSavedSlot(ushort regular, ushort saved)
        {
            var fromSaved = builder.CreateLabel("nes_scene_rows_prints_saved");
            var loaded = builder.CreateLabel("nes_scene_rows_prints_loaded");
            builder.LoadAZeroPage(ScenePage.State);
            builder.ShiftRightA();
            builder.BranchRelative(0xB0, fromSaved);
            EmitLoadTextSlot(regular);
            builder.BranchRelative(0x90, loaded);
            builder.Label(fromSaved);
            EmitLoadTextSlot(saved);
            builder.Label(loaded);
        }

        if (Background.KeptCells.PageHudFirst > 0)
        {
            var loop = builder.CreateLabel("nes_scene_rows_prints");
            var next = builder.CreateLabel("nes_scene_rows_prints_next");
            var skip = builder.CreateLabel("nes_scene_rows_prints_skip");
            builder.LoadXImmediate(Background.KeptCells.HudTop - 1);
            builder.Label(loop);
            builder.LoadAAbsolute(ScenePrintsTarget);
            builder.SetCarry();
            builder.SubtractAbsoluteX(TextRowFirstLabel);
            builder.BranchRelative(0x90, next); // BCC: col < row.First
            builder.CompareAbsoluteX(TextRowCountLabel);
            builder.BranchRelative(0xB0, next); // BCS: col >= row.First + row.Count
            builder.StoreXZeroPage(scratch); // save screen row
            if (WideTextCells)
            {
                builder.ClearCarry();
                builder.AddAbsoluteX(TextRowSlotLowLabel);
                builder.TransferAToY();
                builder.LdaAbsoluteX(TextRowSlotHighLabel);
                builder.AddImmediate(0);
                builder.TransferAToX();
            }
            else
            {
                builder.ClearCarry();
                builder.AddAbsoluteX(TextRowSlotLabel);
                builder.TransferAToX();
            }

            EmitLoadPageOrSavedSlot(Cells.Flags, Cells.SavedFlags);
            builder.AndImmediate(CellPrinted);
            builder.BranchRelative(0xF0, skip);
            EmitLoadPageOrSavedSlot(Cells.Tiles, Cells.SavedTiles);
            builder.PushA();
            builder.LoadAZeroPage(scratch);
            EmitRingRowToPayloadIndex();
            builder.TransferAToY();
            builder.PullA();
            builder.StoreAIndirectY(pointer);
            builder.Label(skip);
            builder.LoadXZeroPage(scratch);
            builder.Label(next);
            builder.DecrementX();
            builder.BranchRelative(0x10, loop); // BPL
        }

        if (PagesHud)
        {
            for (var row = Background.KeptCells.HudTop; row < Background.KeptCells.Screen.Height; row++)
            {
                var rowSkip = builder.CreateLabel($"nes_scene_rows_prints_hud_{row}");
                var rowBase = Background.KeptCells.PageHudFirst + ((row - Background.KeptCells.HudTop) * 32);
                builder.LoadAAbsolute(ScenePrintsTarget);
                builder.ClearCarry();
                builder.AddImmediate(rowBase & 0xFF);
                if (WideTextCells)
                {
                    builder.TransferAToY();
                    builder.LoadAImmediate(rowBase >> 8);
                    builder.AddImmediate(0);
                    builder.TransferAToX();
                }
                else
                {
                    builder.TransferAToX();
                }

                EmitLoadPageOrSavedSlot(Cells.Flags, Cells.SavedFlags);
                builder.AndImmediate(CellPrinted);
                builder.BranchRelative(0xF0, rowSkip);
                EmitLoadPageOrSavedSlot(Cells.Tiles, Cells.SavedTiles);
                builder.PushA();
                builder.LoadAImmediate(row);
                EmitRingRowToPayloadIndex();
                builder.TransferAToY();
                builder.PullA();
                builder.StoreAIndirectY(pointer);
                builder.Label(rowSkip);
            }
        }

        builder.Label(done);
    }

    private void EmitSceneRowsCommit()
    {
        var pointer = NesLoweringMemory.Runtime.IndexScratch;
        var ringRows = SceneRingRows;
        var upper = builder.CreateLabel("nes_scene_rows_commit_upper");
        var end = builder.CreateLabel("nes_scene_rows_commit_end");
        var oneRun = builder.CreateLabel("nes_scene_rows_commit_one_run");
        var second = builder.CreateLabel("nes_scene_rows_commit_second");
        var body = builder.CreateLabel("nes_scene_rows_commit_body");
        builder.Label(SceneRowsCommitLabel);
        builder.LoadAImmediate(UsesQuietCommit ? PpuControlBase : (byte)(PpuControlBase | 0x04));
        if (UsesQuietCommit)
        {
            builder.JumpAbsolute(body);
            builder.Label(SceneRowsCommitQuietLabel);
            builder.LoadAImmediate((byte)(PpuControlBase & 0x7F));
            builder.Label(body);
            builder.PushA();
            builder.OrImmediate(0x04);
        }

        builder.BitAbsolute(0x2002);
        builder.StoreAAbsolute(0x2000);

        if (Reader == NesBackgroundReaderKind.Lead) EmitStagedSlotPointer(pointer);

        builder.LoadAAbsolute(Rows.Row);
        EmitSetStagedColumnAddress();
        // A whole column starts at row zero. Pair consecutive writes
        // when neither source nor destination crosses a boundary.
        var pairs = !ShowsBand && SceneWriteWholeRows > 0 && SceneWriteWholeRows <= Math.Min(NesPackedCameraRuntime.NameTableRows, ringRows)
            && ScenePayloadStreamY == 0 && SceneWriteWholeRows % 2 == 0;
        if (pairs)
        {
            builder.LoadXImmediate(SceneWriteWholeRows / 2);
            builder.LoadYImmediate(0);
            builder.CallSubroutine(SceneRowsCopyLabel);
        }
        else
        {
            builder.LoadAImmediate(Math.Min(NesPackedCameraRuntime.NameTableRows, ringRows));
            if (ringRows > NesPackedCameraRuntime.NameTableRows)
            {
                builder.LoadXAbsolute(Rows.Row);
                builder.CompareXImmediate(NesPackedCameraRuntime.NameTableRows);
                builder.BranchRelative(0x90, upper);
                builder.LoadAImmediate(ringRows);
                builder.Label(upper);
            }

            builder.SetCarry();
            builder.SubtractAbsolute(Rows.Row);
            builder.CompareAbsolute(Rows.Count);
            builder.BranchRelative(0x90, end);
            builder.LoadAAbsolute(Rows.Count);
            builder.Label(end);
            builder.PushA();
            builder.TransferAToX();
            builder.LoadAAbsolute(Rows.Row);
            EmitRingRowToPayloadIndex();
            builder.TransferAToY();
            builder.CallSubroutine(SceneRowsCopyLabel);

            builder.PullA();
            builder.TransferAToX();
            builder.XorImmediate(0xFF);
            builder.SetCarry();
            builder.AddAbsolute(Rows.Count);
            builder.BranchRelative(0xF0, oneRun);
            builder.PushA();
            if (ScenePayloadStreamY != 0) { builder.TransferYToA(); builder.PushA(); }
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddAbsolute(Rows.Row);
            builder.CompareImmediate(ringRows);
            builder.BranchRelative(0x90, second);
            builder.LoadAImmediate(0);
            builder.Label(second);
            if (ScenePayloadStreamY == 0) builder.PushA();
            EmitSetStagedColumnAddress();
            builder.PullA();
            builder.TransferAToY();
            builder.PullA();
            builder.TransferAToX();
            builder.CallSubroutine(SceneRowsCopyLabel);
            builder.Label(oneRun);
        }

        var select = NesLoweringMemory.Runtime.ByteScratch;
        // The collision scratch, which no query uses while the scene rows commit.
        var attributeColumn = NesLoweringMemory.Runtime.TransferLow;
        var attrScratch = NesLoweringMemory.Runtime.TransferHigh;
        var afterAttrs = builder.CreateLabel("nes_scene_rows_after_attrs");
        if (Reader == NesBackgroundReaderKind.PlainColumns)
        {
            builder.LoadAAbsolute(Rows.Staged);
            builder.CompareImmediate(2);
            builder.JumpIf(0xF0, afterAttrs);
        }

        var groups = SceneAttributeGroups();
        var streamY = groups[0].Row;
        var coveredLen = groups.Sum(group => group.Rows);
        var groupCount = groups.Count;
        var singleNameTableAttrs = groups.All(group => group.Row < NesPackedCameraRuntime.NameTableRows);
        var haveCount = builder.CreateLabel("nes_scene_rows_attr_have_count");

        // Compute the contiguous circular range (Y = firstGroup, X = count) of attribute groups overlapping
        // [Rows.Row, Rows.Row + Rows.Count) mod ringRows, skipping untouched groups to keep dialogue-box VBlank tight (#4531).
        builder.LoadXAbsolute(Rows.Count);
        var lenFits = builder.CreateLabel("nes_scene_rows_attr_len_fits");
        builder.CompareXImmediate(ringRows);
        builder.BranchRelative(0x90, lenFits); // BCC: len < ringRows
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(attrScratch); // firstGroup = 0
        builder.LoadAImmediate(groupCount); // whole ring touches every group
        builder.JumpAbsolute(haveCount);
        builder.Label(lenFits);

        builder.LoadAAbsolute(Rows.Row);
        if (streamY != 0)
        {
            var inRange = builder.CreateLabel("nes_scene_rows_attr_in_range");
            builder.SetCarry();
            builder.SubtractImmediate(streamY);
            builder.BranchRelative(0xB0, inRange);
            builder.ClearCarry();
            builder.AddImmediate(ringRows);
            builder.Label(inRange);
        }

        if (coveredLen < ringRows)
        {
            var inCovered = builder.CreateLabel("nes_scene_rows_attr_in_covered");
            builder.CompareImmediate(coveredLen);
            builder.BranchRelative(0x90, inCovered); // BCC: start < coveredLen
            builder.XorImmediate(0xFF);
            builder.SetCarry();
            builder.AddImmediate(ringRows); // skip = ringRows - start
            builder.StoreAZeroPage(attrScratch);
            builder.TransferXToA(); // len
            builder.SetCarry();
            builder.SubtractZeroPage(attrScratch); // len - skip
            builder.JumpIf(0xF0, afterAttrs); // BEQ: ends at gap end
            builder.JumpIf(0x90, afterAttrs); // BCC: completely inside gap
            builder.TransferAToX(); // remaining len after gap
            builder.LoadAImmediate(0); // start = 0
            builder.Label(inCovered);
        }

        var endPastCovered = builder.CreateLabel("nes_scene_rows_attr_past_covered");
        builder.TransferAToY(); // Y = start (0..coveredLen-1)
        builder.StoreXZeroPage(attrScratch); // len
        builder.ClearCarry();
        builder.AddZeroPage(attrScratch); // A = end = start + len (1..coveredLen + ringRows - 2)
        builder.TransferAToX(); // X = end
        builder.LdaAbsoluteY(SceneRowsGroupOfOffsetLabel); // firstGroup
        builder.StoreAZeroPage(attrScratch); // firstGroup
        builder.TransferXToA(); // A = end
        builder.CompareImmediate(coveredLen + 1);
        builder.BranchRelative(0xB0, endPastCovered); // BCS: end > coveredLen
        builder.TransferAToY();
        builder.DecrementY();
        builder.LdaAbsoluteY(SceneRowsGroupOfOffsetLabel); // lastGroup
        builder.SetCarry();
        builder.SubtractZeroPage(attrScratch); // last - first
        builder.ClearCarry();
        builder.AddImmediate(1); // count = last - first + 1
        builder.BranchRelative(0xD0, haveCount); // BNE: always >= 1

        builder.Label(endPastCovered);
        if (coveredLen < ringRows)
        {
            var endPastRing = builder.CreateLabel("nes_scene_rows_attr_past_ring");
            builder.CompareImmediate(ringRows + 1);
            builder.BranchRelative(0xB0, endPastRing); // BCS: end > ringRows
            builder.LoadAImmediate(groupCount);
            builder.SetCarry();
            builder.SubtractZeroPage(attrScratch); // count = G - first
            builder.BranchRelative(0xD0, haveCount); // BNE: always >= 1
            builder.Label(endPastRing);
        }

        builder.SetCarry();
        builder.SubtractImmediate(ringRows); // rem = end - ringRows (1..start)
        builder.TransferAToY();
        builder.DecrementY();
        builder.LdaAbsoluteY(SceneRowsGroupOfOffsetLabel); // lastGroup
        builder.ClearCarry();
        builder.AddImmediate(groupCount + 1); // G + last + 1
        builder.SetCarry();
        builder.SubtractZeroPage(attrScratch); // G - first + last + 1
        builder.CompareImmediate(groupCount);
        builder.BranchRelative(0x90, haveCount); // BCC: < G
        builder.LoadAImmediate(groupCount);

        builder.Label(haveCount);
        builder.TransferAToY(); // Y holds groupCount across EmitStagedTargetToX (which clobbers A/X only)

        EmitStagedTargetToX();
        builder.TransferXToA();
        builder.AndImmediate(0x20);
        for (var i = 0; i < 3; i++) builder.ShiftRightA();
        if (singleNameTableAttrs) builder.OrImmediate(0x23);
        builder.StoreAZeroPage(select);
        builder.TransferXToA();
        builder.AndImmediate(0x1F);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(attributeColumn);
        builder.TransferYToA();
        builder.TransferAToX();
        if (UsesQuietCommit) { builder.PullA(); builder.PushA(); }
        else builder.LoadAImmediate(PpuControlBase);
        builder.StoreAAbsolute(0x2000);
        if (Reader == NesBackgroundReaderKind.Lead)
        {
            var ptrOk = builder.CreateLabel("nes_scene_rows_attr_ptr_ok");
            builder.LoadAZeroPage(pointer);
            builder.ClearCarry();
            builder.AddImmediate(NesPackedCameraRuntime.AttributeStagingOffset);
            builder.StoreAZeroPage(pointer);
            builder.BranchRelative(0x90, ptrOk);
            builder.IncrementZeroPage((byte)(pointer + 1));
            builder.Label(ptrOk);
        }

        builder.LoadYZeroPage(attrScratch); // Y = firstGroup (0..G-1); X = groupCount (1..G)
        var attrLoop = builder.CreateLabel("nes_scene_rows_attr_loop");
        var attrNoWrap = builder.CreateLabel("nes_scene_rows_attr_no_wrap");
        var singleAttrBase = checked((ushort)(SingleSceneSlotStart + NesPackedCameraRuntime.AttributeStagingOffset));
        builder.Label(attrLoop);
        if (singleNameTableAttrs)
        {
            builder.LoadAZeroPage(select);
        }
        else
        {
            builder.LdaAbsoluteY(SceneRowsAttrHighLabel);
            builder.OrZeroPage(select);
        }

        builder.StoreAAbsolute(0x2006);
        builder.LdaAbsoluteY(SceneRowsAttrLowLabel);
        builder.OrZeroPage(attributeColumn);
        builder.StoreAAbsolute(0x2006);
        if (Reader == NesBackgroundReaderKind.Lead) builder.LoadAIndirectY(pointer);
        else builder.LoadAAbsoluteY(singleAttrBase);
        builder.StoreAAbsolute(0x2007);
        builder.IncrementY();
        builder.CompareYImmediate(groupCount);
        builder.BranchRelative(0xD0, attrNoWrap);
        builder.LoadYImmediate(0);
        builder.Label(attrNoWrap);
        builder.DecrementX();
        builder.BranchRelative(0xD0, attrLoop);

        builder.Label(afterAttrs);
        if (UsesQuietCommit) builder.PullA();
        else builder.LoadAImmediate(PpuControlBase);
        builder.StoreAAbsolute(0x2000);
        EmitReleaseStagedSlot();
        builder.Return();

        var copy = builder.CreateLabel("nes_scene_rows_copy_loop");
        builder.Label(SceneRowsCopyLabel);
        builder.Label(copy);
        for (var i = 0; i < (pairs ? 2 : 1); ++i)
        {
            if (Reader == NesBackgroundReaderKind.Lead) builder.LoadAIndirectY(pointer);
            else builder.LoadAAbsoluteY(SingleSceneSlotStart);
            builder.StoreAAbsolute(0x2007);
            builder.IncrementY();
        }
        if (ScenePayloadStreamY != 0)
        {
            var inRing = builder.CreateLabel("nes_scene_rows_copy_in_ring");
            builder.CompareYImmediate(ringRows);
            builder.BranchRelative(0xD0, inRing);
            builder.LoadYImmediate(0);
            builder.Label(inRing);
        }

        builder.DecrementX();
        builder.BranchRelative(0xD0, copy);
        builder.Return();
    }

    private void EmitSceneRowsAttrTables()
    {
        var groups = SceneAttributeGroups();
        if (groups.Any(group => group.Row >= NesPackedCameraRuntime.NameTableRows))
        {
            builder.Label(SceneRowsAttrHighLabel);
            builder.Emit([.. groups.Select(group => (byte)(group.Row < NesPackedCameraRuntime.NameTableRows ? 0x23 : 0x2B))]);
        }

        builder.Label(SceneRowsAttrLowLabel);
        builder.Emit([.. groups.Select(group => (byte)(0xC0 + ((group.Row % NesPackedCameraRuntime.NameTableRows) / 4 * 8)))]);
        builder.Label(SceneRowsGroupOfOffsetLabel);
        builder.Emit([.. groups.SelectMany((group, index) => Enumerable.Repeat((byte)index, group.Rows))]);
    }

    private void EmitJumpIfBandInUpperNameTable(string target)
    {
        builder.LoadAAbsolute(Rows.Row);
        builder.ClearCarry();
        builder.AddAbsolute(Rows.Count);
        builder.CompareImmediate(NesPackedCameraRuntime.NameTableRows + 1);
        builder.JumpIf(0x90, target);
    }

    private void EmitSetStagedColumnAddress()
    {
        EmitStagedTargetToX();
        builder.CallSubroutine(RingAddressLabel);
        builder.StoreYAbsolute(0x2006);
        builder.StoreXAbsolute(0x2006);
    }

    private void EmitStagedSlotPointer(byte pointer)
    {
        void StoreSlot(ushort address)
        {
            builder.LoadAImmediate(address & 0xFF);
            builder.LoadXImmediate(address >> 8);
            builder.StoreAZeroPage(pointer);
            builder.StoreXZeroPage((byte)(pointer + 1));
        }

        if (Reader != NesBackgroundReaderKind.Lead) { StoreSlot(SingleSceneSlotStart); return; }
        var slots = ram.WorldPack.EdgeSlotStarts
                    ?? throw new InternalCompilerError("The packed camera's column slots were not laid out before the band's routines.");
        EmitForStagedLeadSlot(slot => StoreSlot(slots[slot]), "nes_scene_rows_slot");
    }
}
