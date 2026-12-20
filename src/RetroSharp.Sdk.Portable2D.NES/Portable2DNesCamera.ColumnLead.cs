namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The lead a static band's packed camera fills in the nametable ring (ADR 0015, migration step 6). Each frame
/// wait, while no column is pending, the main thread prepares the next column past the committed window in the
/// direction of the camera's last tile crossing, or of the last step the window stopped, up to
/// <see cref="LeadColumns"/> columns past the screen, so the camera usually moves into columns the ring already
/// holds. The window's attribute-block eviction keeps it at most 61 to 64 columns wide, so the columns behind the
/// camera make way for the lead, and a turn starts with them.
/// </summary>
/// <remarks>
/// <para>
/// Where the frame plan proves two columns fit a vertical blank, the fill prepares the column after that one too, a
/// pair (#1589): the pending column in slot 0 and the next in slot 1, so a lead short of two columns or more refills
/// two a frame. The stage readies both, slot 0 first, and the settling hands the pending descriptor to the second
/// column once the first is in the nametables, folding the first into the window; a vertical blank with room for one
/// column commits the first, and the second stays pending. A trim releases both slots.
/// </para>
/// <para>
/// A tile change or a Scene.Collect on a cell of an off-screen column the window holds trims the window at that
/// column, so the fill writes it again with its edge list (#1504); a write to a column on screen joins the queue.
/// A trim releases a pending column beyond it, which would otherwise commit apart from the window, and leaves the last
/// pending column's descriptor out of the window's fold.
/// </para>
/// <para>
/// A Tiled animation that rewrites tiles commits only the runs the screen shows, so the lead's animated cells keep
/// the frame they were prepared with. The window keeps them all the same (#1588): when the main thread publishes a
/// camera that brings a column holding an animated cell onto the screen, it asks the animation commit to
/// write the runs the screen shows, which the vertical blank does before the picture shows the camera.
/// </para>
/// <para>
/// The queue's drop rule follows the window: before the frame wait the stage flags each queued write whose column
/// the window no longer holds, or whose attribute block the column committed beside the drain repaints, and the
/// drain skips flagged writes. The next prepare of such a column writes the cell from its edge list.
/// </para>
/// <para>
/// The camera moves only inside the committed window (migration step 7): its walk stops where the next pixel would
/// show a column, a partly visible one included, that the window does not hold, and turns the fill to that side, so
/// the camera waits for the fill instead of requesting the column itself. Such a camera keeps no prefetch, no request
/// of its own and no rollback of a crossing. Every packed camera that streams columns keeps a lead, its columns
/// prepared in one call each.
/// </para>
/// <para>
/// Such a camera walks up to two columns, 16 pixels, a frame (migration step 8), which the pairs refill in one vertical
/// blank. A pending column the camera walked away from past the lead, through vertical blanks with no room for it, goes
/// before the next frame wait, so a vertical blank commits only columns within the lead.
/// </para>
/// </remarks>
internal sealed partial class Portable2DNesCamera
{
    /// <summary>The columns the fill writes past the screen in the direction of travel.</summary>
    internal const int LeadColumns = 16;

    // The columns from the camera's tile column to the last one the screen can show, partly visible included.
    internal const int LeadScreenColumns = 33;

    internal const string ColumnLeadFillLabel = "nes_packed_lead_fill";
    internal const string ColumnLeadTrimLabel = "nes_packed_lead_trim";
    private const string CameraLinearColumnLabel = "nes_camera_linear_column";
    private const string CameraLinearColumnFromALabel = "nes_camera_linear_column_from_a";
    internal const string PublishVisibleCameraXRefreshingLabel = "nes_packed_lead_animation_refresh";
    internal const string CollectWindowFilterLabel = "nes_collect_window_filter";

    /// <summary>
    /// The flags of a queued write, in its address's high byte, which a name-table address ($20-$2F) leaves clear: the
    /// write's column left the committed window, so the column's next prepare draws the cell and the write never goes;
    /// and the column the coming vertical blank commits beside the drain repaints the write's attribute block, which
    /// each stage works out again.
    /// </summary>
    internal const byte QueueWriteDroppedForGood = 0x40;
    internal const byte QueueWriteDroppedThisBlank = 0x80;

    private bool columnLeadFillReferenced;
    private bool cameraLinearColumnReferenced;
    private bool publishVisibleCameraXRefreshingReferenced;

    // The trim's column and side, in two packed camera bytes no commit uses, since a static band's commit is
    // unrolled; the queue's filter and the animation refresh's publication work in them too.
    internal ushort TrimColumn => Packed.PhaseRemaining;
    private ushort TrimSide => Packed.TargetCursor;
    private ushort ScanSteps => TrimSide;

    /// <summary>
    /// Whether this camera keeps a lead: a static band of a packed camera that streams columns (ADR 0015, migration
    /// steps 4 and 6; #3655). Every packed camera that streams columns is one, and its columns prepare in one call.
    /// </summary>
    internal bool KeepsColumnLead(NesCameraConfig config) =>
        usePackedColumns
        && UsesStaticColumnCommit(config)
        && Streaming.StreamsColumns;

    internal bool KeepsColumnLead() => cameraConfig is { } config && KeepsColumnLead(config);

    // A Tiled animation that rewrites tiles in the nametables, whose runs entering the screen from the lead the
    // animation commit refreshes; one that switches CHR pages leaves the lead's tiles alone.
    internal bool RewritesAnimatedTiles => Background.Image.Runtime.Animations.Any(plan => plan.RewritesTiles);

    /// <summary>
    /// Whether this camera's lead holds animated runs that the Tiled animation commit refreshes as they enter the
    /// screen (ADR 0015, migration step 6, #1588): the commit then also runs on a refresh request
    /// (<c>RefreshRequest</c>), even while the animation is off.
    /// </summary>
    private bool RefreshesEnteringAnimatedRuns(NesCameraConfig config) => KeepsColumnLead(config) && setup.EmitsColumnAnimationTables;

    /// <inheritdoc cref="RefreshesEnteringAnimatedRuns(NesCameraConfig)"/>
    internal bool RefreshesEnteringAnimatedRuns() => cameraConfig is { } config && RefreshesEnteringAnimatedRuns(config);

    /// <summary>
    /// Whether the Tiled animation commit takes refresh requests: a lead's, or those of a program that covers a scene
    /// whose animation rewrites tiles, whose uncover writes the cells again at the frame their source holds (#3974).
    /// </summary>
    internal bool RefreshesAnimatedRuns() => RefreshesEnteringAnimatedRuns() || (ShowsPage && RewritesAnimatedTiles);

    /// <summary>
    /// Before a frame wait: one column of the lead when none is pending.
    /// </summary>
    private void EmitColumnLeadFill()
    {
        if (!KeepsColumnLead())
        {
            return;
        }

        columnLeadFillReferenced = true;
        packedColumnRequestSubroutineReferenced = true;
        builder.CallSubroutine(ColumnLeadFillLabel);
    }

    // At a tile crossing: the lead follows the camera.
    private void EmitRecordFillDirection(NesCameraConfig config, byte direction)
    {
        if (KeepsColumnLead(config))
        {
            builder.LoadAImmediate(direction);
            builder.StoreAAbsolute(Packed.FillDirection);
        }
    }

    // The lead's routines, before the column request's, whose window fold they call.
    private void EmitColumnLeadSubroutines()
    {
        var trims = ChangesTiles && CollectStreamsColumns && KeepsColumnLead();
        if (columnLeadFillReferenced || trims)
        {
            packedColumnRequestSubroutineReferenced = true;
        }

        if (columnLeadFillReferenced)
        {
            EmitColumnLeadFillSubroutine();
            if (PreparesColumnPairs(cameraConfig!.Value))
            {
                ColumnPairFoldLabel = PackedColumnWindowFoldSubroutineLabel;
            }
        }

        if (trims)
        {
            EmitColumnLeadTrimSubroutine();
        }

        if (publishVisibleCameraXRefreshingReferenced)
        {
            EmitPublishVisibleCameraXRefreshingSubroutine();
        }

        if (cameraLinearColumnReferenced)
        {
            EmitCameraLinearColumnSubroutine();
        }
    }

    // Steps a 16-bit column word in (low, high) by +1 (positive) or -1 (!positive), wrapping modulo the active
    // scene's width when repeating (skipping wrap on ActiveShowsOnce).
    private void EmitStepWrappedColumnWord(ushort low, ushort high, int width, bool positive, string labelPrefix)
    {
        var done = builder.CreateLabel($"{labelPrefix}_done");
        if (positive)
        {
            var incDone = builder.CreateLabel($"{labelPrefix}_inc_done");
            builder.IncrementAbsolute(low);
            builder.BranchRelative(0xD0, incDone); // BNE
            builder.IncrementAbsolute(high);
            builder.Label(incDone);
            if (Repetition() == NesRepetitionMode.ShowOnce)
            {
                return;
            }

            if (Repetition() == NesRepetitionMode.ActiveEntry)
            {
                EmitJumpIfActiveSceneShowsOnce(done);
            }

            builder.LoadAAbsolute(high);
            EmitWidthOperand(width, high: true, builder.CompareImmediate, builder.CompareAbsolute);
            builder.BranchRelative(0xD0, done); // BNE
            builder.LoadAAbsolute(low);
            EmitWidthOperand(width, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.BranchRelative(0xD0, done); // BNE
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(low);
            builder.StoreAAbsolute(high);
            builder.Label(done);
            return;
        }

        var decLow = builder.CreateLabel($"{labelPrefix}_dec_low");
        builder.LoadAAbsolute(low);
        builder.BranchRelative(0xD0, decLow); // BNE
        builder.DecrementAbsolute(high);
        builder.Label(decLow);
        builder.DecrementAbsolute(low);
        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            return;
        }

        if (Repetition() == NesRepetitionMode.ActiveEntry)
        {
            EmitJumpIfActiveSceneShowsOnce(done);
        }

        builder.LoadAAbsolute(high);
        builder.BranchRelative(0x10, done); // BPL: >= 0
        EmitLoadWidthMinusOne(width, high: false);
        builder.StoreAAbsolute(low);
        EmitLoadWidthMinusOne(width, high: true);
        builder.StoreAAbsolute(high);
        builder.Label(done);
    }

    // Main-thread helper for repeating packed column-lead scenes (#4035): leaves the low byte of floor(Camera.X / 8)
    // in A and PackedCamera.LinearColumnScratch, preserving X and Y. Entry nes_camera_linear_column_from_a takes the
    // pixel low byte in A (used by EmitCameraXStepInsideTheWindow with Camera.NewX after the walk's XHigh borrow).
    private void EmitCameraLinearColumnSubroutine()
    {
        builder.Label(CameraLinearColumnLabel);
        builder.LoadAZeroPage(CameraRam.X);
        builder.Label(CameraLinearColumnFromALabel);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAAbsolute(Packed.LinearColumnScratch);
        builder.LoadAAbsolute(CameraRam.XHigh);
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftLeftA();
        }

        builder.OrAbsolute(Packed.LinearColumnScratch);
        builder.StoreAAbsolute(Packed.LinearColumnScratch);
        builder.Return();
    }

    // A = the low byte of the camera's linear column floor(Camera.X / 8), preserving X and Y.
    internal void EmitCameraLinearColumnLowToA()
    {
        if (!RingColumnDiffersFromTileColumn)
        {
            builder.LoadAZeroPage(CameraRam.TileColumn);
            return;
        }

        cameraLinearColumnReferenced = true;
        builder.CallSubroutine(CameraLinearColumnLabel);
    }

    // A = minuend - floor(Camera.X / 8) low byte, preserving X and Y.
    private void EmitSubtractCameraLinearColumnFrom(Action loadMinuend)
    {
        if (!RingColumnDiffersFromTileColumn)
        {
            loadMinuend();
            builder.SetCarry();
            builder.SubtractZeroPage(CameraRam.TileColumn);
            return;
        }

        cameraLinearColumnReferenced = true;
        builder.CallSubroutine(CameraLinearColumnLabel);
        loadMinuend();
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.LinearColumnScratch);
    }

    // Wraps the signed 16-bit word at (high, low) modulo width (constant or ActiveWidth) into [0, width).
    // Uses A; preserves X and Y.
    private void EmitWrapSignedWordModuloWidth(
        ushort low,
        ushort high,
        int width,
        bool lowIsZeroPage,
        string labelPrefix,
        bool highIsZeroPage = false)
    {
        var up = builder.CreateLabel($"{labelPrefix}_up");
        var compare = builder.CreateLabel($"{labelPrefix}_cmp");
        var subtract = builder.CreateLabel($"{labelPrefix}_sub");
        var done = builder.CreateLabel($"{labelPrefix}_done");
        void LoadLow() { if (lowIsZeroPage) builder.LoadAZeroPage((byte)low); else builder.LoadAAbsolute(low); }
        void StoreLow() { if (lowIsZeroPage) builder.StoreAZeroPage((byte)low); else builder.StoreAAbsolute(low); }
        void LoadHigh() { if (highIsZeroPage) builder.LoadAZeroPage((byte)high); else builder.LoadAAbsolute(high); }
        void StoreHigh() { if (highIsZeroPage) builder.StoreAZeroPage((byte)high); else builder.StoreAAbsolute(high); }

        builder.Label(up);
        LoadHigh();
        builder.BranchRelative(0x10, compare); // BPL: >= 0
        LoadLow();
        builder.ClearCarry();
        EmitWidthOperand(width, high: false, builder.AddImmediate, builder.AddAbsolute);
        StoreLow();
        LoadHigh();
        EmitWidthOperand(width, high: true, builder.AddImmediate, builder.AddAbsolute);
        StoreHigh();
        builder.JumpAbsolute(up);

        builder.Label(compare);
        LoadHigh();
        EmitWidthOperand(width, high: true, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, done); // BCC: high < width high
        builder.BranchRelative(0xD0, subtract); // BNE: high > width high
        LoadLow();
        EmitWidthOperand(width, high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, done); // BCC: low < width low

        builder.Label(subtract);
        LoadLow();
        builder.SetCarry();
        EmitWidthOperand(width, high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
        StoreLow();
        LoadHigh();
        EmitWidthOperand(width, high: true, builder.SubtractImmediate, builder.SubtractAbsolute);
        StoreHigh();
        builder.JumpAbsolute(compare);

        builder.Label(done);
    }

    // One column past the committed window in the fill direction, when no column is pending and it lies within the
    // lead and the world, or anywhere while a narrow active scene shows once (#3540): f = the window's end on that
    // side, its offset d from the camera's tile column at most LeadColumns past the screen, and not behind the camera's
    // far edge. A pending column that no longer lies within the
    // lead goes first.
    private void EmitColumnLeadFillSubroutine()
    {
        var config = ConfiguredCamera();
        var left = builder.CreateLabel("nes_packed_lead_fill_left");
        var offset = builder.CreateLabel("nes_packed_lead_fill_offset");
        var positive = builder.CreateLabel("nes_packed_lead_fill_offset_positive");
        var inside = builder.CreateLabel("nes_packed_lead_fill_inside");
        var done = builder.CreateLabel("nes_packed_lead_fill_done");
        var windowLow = Packed.ColumnWindowLow;
        var windowWidth = Packed.ColumnWindowWidth;

        builder.Label(ColumnLeadFillLabel);
        if (heldPlaceReferenced)
        {
            EmitJumpWhileActivating(done);
        }

        var free = builder.CreateLabel("nes_packed_lead_fill_free");
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xF0, free); // BEQ: no column pending

        // One column at a time, while the pending one still lies within the lead, its offset from the camera's linear
        // column from LeadColumns before it to LeadColumns past the screen, as the fill took it: the vertical blank that
        // commits it then repaints only columns at least 12 behind the screen. A pending column the camera walked away
        // from, through vertical blanks that had no room for a column, would repaint columns the screen shows, so it goes,
        // with the rest of its pair, and the fill starts again from the window.
        EmitSubtractCameraLinearColumnFrom(() => builder.LoadAAbsolute(PendingWindowColumn));
        builder.ClearCarry();
        builder.AddImmediate(LeadColumns);
        builder.CompareImmediate(LeadScreenColumns + (2 * LeadColumns));
        builder.JumpIf(0x90, done); // BCC: within the lead
        EmitReleasePendingColumns();
        // Never committed, so the window's fold leaves its descriptor alone until the next request.
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.AxisOffset)));

        builder.Label(free);
        // The last commit folds only into a window that grows on the side it fills, so a lead full before the fold stays
        // full after it.
        EmitJumpIfTheLeadIsFull(done);
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
        builder.LoadAAbsolute(Packed.FillDirection);
        builder.CompareImmediate(NesPackedCameraRuntime.Negative);
        builder.JumpIf(0xF0, left);

        // Right: the column after the window, from the camera's own linear column to LeadColumns past the screen.
        EmitSubtractCameraLinearColumnFrom(() =>
        {
            builder.LoadAAbsolute(windowLow);
            builder.ClearCarry();
            builder.AddAbsolute(windowWidth);
            if (RingColumnDiffersFromTileColumn)
            {
                builder.StoreAAbsolute(Packed.CommitWindowColumn);
            }
            else
            {
                builder.StoreAZeroPage(CameraRam.SourceColumn);
            }
        });
        builder.CompareImmediate(LeadScreenColumns + LeadColumns);
        builder.JumpIf(0xB0, done); // BCS: the lead is full, or the window ends behind the camera
        builder.LoadXImmediate(NesPackedCameraRuntime.Positive);
        builder.JumpAbsolute(offset);

        // Left: the column before the window, from LeadColumns before the camera to the screen's far edge.
        builder.Label(left);
        EmitSubtractCameraLinearColumnFrom(() =>
        {
            builder.LoadAAbsolute(windowLow);
            builder.SetCarry();
            builder.SubtractImmediate(1);
            if (RingColumnDiffersFromTileColumn)
            {
                builder.StoreAAbsolute(Packed.CommitWindowColumn);
            }
            else
            {
                builder.StoreAZeroPage(CameraRam.SourceColumn);
            }
        });
        builder.ClearCarry();
        builder.AddImmediate(LeadColumns);
        builder.CompareImmediate(LeadScreenColumns + LeadColumns);
        builder.JumpIf(0xB0, done); // BCS: the lead is full, or the window ends past the screen
        builder.SetCarry();
        builder.SubtractImmediate(LeadColumns);
        builder.LoadXImmediate(NesPackedCameraRuntime.Negative);

        // A = d, X = the direction: the world column is the camera's plus d, wrapped modulo width on a repeating scene
        // (#4035) or bounded to [0, width) on a shown-once scene (unless blank columns stream past its edges).
        builder.Label(offset);
        builder.StoreXAbsolute(Packed.CommitDirection);
        builder.LoadYImmediate(0);
        builder.CompareImmediate(0x80);
        builder.BranchRelative(0x90, positive); // BCC: d is not negative
        builder.LoadYImmediate(0xFF);
        builder.Label(positive);
        builder.ClearCarry();
        builder.AddZeroPage(CameraRam.TileColumn);
        if (RingColumnDiffersFromTileColumn)
        {
            builder.StoreAZeroPage(CameraRam.SourceColumn);
        }

        builder.TransferYToA();
        if (RingColumnDiffersFromTileColumn)
        {
            var sourceHigh = KeepsColumnWord(config)
                ? CameraRam.SourceColumnHigh
                : Packed.CommitWorldEdgeHigh;
            if (KeepsColumnWord(config))
            {
                builder.AddAbsolute(CameraRam.TileColumnHigh);
            }
            else
            {
                builder.AddImmediate(0);
            }

            builder.StoreAAbsolute(sourceHigh);
            if (Repetition() == NesRepetitionMode.ActiveEntry)
            {
                var shownOnce = builder.CreateLabel("nes_packed_lead_fill_shown_once");
                EmitJumpIfActiveSceneShowsOnce(shownOnce);
                EmitWrapSignedWordModuloWidth(CameraRam.SourceColumn, sourceHigh, config.MapWidth, lowIsZeroPage: true, "nes_packed_lead_fill_wrap");
                builder.JumpAbsolute(inside);
                builder.Label(shownOnce);
                if (!WalksPastShownOnceScenes(config))
                {
                    builder.LoadAAbsolute(sourceHigh);
                    builder.JumpIf(0x30, done); // BMI: before the world's first column
                    EmitWidthOperand(config.MapWidth, high: true, builder.CompareImmediate, builder.CompareAbsolute);
                    builder.BranchRelative(0x90, inside); // BCC
                    builder.JumpIf(0xD0, done); // BNE: past the world's last column
                    builder.LoadAZeroPage(CameraRam.SourceColumn);
                    EmitWidthOperand(config.MapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
                    builder.JumpIf(0xB0, done); // BCS: past the world's last column
                }
            }
            else
            {
                EmitWrapSignedWordModuloWidth(CameraRam.SourceColumn, sourceHigh, config.MapWidth, lowIsZeroPage: true, "nes_packed_lead_fill_wrap");
            }
        }
        else if (KeepsColumnWord(config))
        {
            builder.AddAbsolute(CameraRam.TileColumnHigh);
            builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
            if (!WalksPastShownOnceScenes(config))
            {
                builder.JumpIf(0x30, done); // BMI: before the world's first column
                EmitWidthOperand(config.MapWidth, high: true, builder.CompareImmediate, builder.CompareAbsolute);
                builder.BranchRelative(0x90, inside); // BCC
                builder.JumpIf(0xD0, done); // BNE: past the world's last column
                builder.LoadAZeroPage(CameraRam.SourceColumn);
                EmitWidthOperand(config.MapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
                builder.JumpIf(0xB0, done); // BCS: past the world's last column
            }
        }
        else
        {
            builder.AddImmediate(0);
            builder.JumpIf(0xD0, done); // BNE: outside the world
            builder.LoadAZeroPage(CameraRam.SourceColumn);
            EmitWidthOperand(config.MapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.JumpIf(0xB0, done); // BCS: past the world's last column
        }

        builder.Label(inside);
        // The ring holds linear column u at ring column u mod 64 (#1563, #4035).
        if (RingColumnDiffersFromTileColumn)
        {
            builder.LoadAAbsolute(Packed.CommitWindowColumn);
        }
        else
        {
            builder.LoadAZeroPage(CameraRam.SourceColumn);
        }

        builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
        builder.StoreAZeroPage(CameraRam.TargetColumn);

        builder.CallSubroutine(PackedColumnRequestSubroutineLabel);
        if (PreparesColumnPairs(config))
        {
            // No column was pending, so the request was not blocked and both slots were free: the column is pending in
            // slot 0. Only a malformed pack fails its prepare, and that fails the second column's prepare the same way.
            EmitColumnLeadSecondColumn(config, done);
        }

        builder.Label(done);
        builder.Return();
    }

    /// <summary>
    /// Whether this camera's lead prepares its columns in pairs (#1589): it keeps a lead, and its vertical blank commits two
    /// columns where it commits columns alone, which the frame plan proves fits.
    /// </summary>
    private bool PreparesColumnPairs(NesCameraConfig config) => KeepsColumnLead(config) && CommitsTwoColumns(config);

    // Right after the fill's request of the pending column c, which the request put in slot 0 since no column was pending
    // and so both slots were free: the column after it in the fill direction, c + 1 or c - 1, into slot 1, while it too
    // lies within the lead, so a vertical blank with room for two columns commits both (#1589). The prepare refuses a
    // column past either end of the world, as it refuses any, and releases its slot; the fill's own checks keep c
    // inside, so that happens once at each end. The pending descriptor keeps c; the stage readies both slots, and the
    // settling hands the descriptor to the second column once the first is committed. The staged request keeps c's
    // fields but its column and ring target.
    private void EmitColumnLeadSecondColumn(NesCameraConfig config, string done)
    {
        var left = builder.CreateLabel("nes_packed_lead_pair_left");
        var prepare = builder.CreateLabel("nes_packed_lead_pair_prepare");
        var pendingEdge = checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.WorldEdgeLowOffset));
        var pendingEdgeHigh = checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.WorldEdgeHighOffset));
        var source = CameraRam.SourceColumn;

        builder.Label(ColumnLeadPairLabel);
        if (!RingColumnDiffersFromTileColumn)
        {
            builder.LoadAAbsolute(Packed.CommitDirection);
            builder.CompareImmediate(NesPackedCameraRuntime.Negative);
            builder.BranchRelative(0xF0, left); // BEQ

            // Right: c + 1, at most LeadColumns past the screen, its offset from the camera's column less than 49.
            builder.LoadAAbsolute(pendingEdge);
            builder.ClearCarry();
            builder.AddImmediate(1);
            builder.StoreAZeroPage(source);
            builder.LoadAAbsolute(pendingEdgeHigh);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.LoadAZeroPage(source);
            builder.SetCarry();
            builder.SubtractZeroPage(CameraRam.TileColumn);
            builder.JumpAbsolute(prepare);

            // Left: c - 1, at most LeadColumns before the camera's column.
            builder.Label(left);
            builder.LoadAAbsolute(pendingEdge);
            builder.SetCarry();
            builder.SubtractImmediate(1);
            builder.StoreAZeroPage(source);
            builder.LoadAAbsolute(pendingEdgeHigh);
            builder.SubtractImmediate(0);
            builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.LoadAZeroPage(source);
            builder.SetCarry();
            builder.SubtractZeroPage(CameraRam.TileColumn);
            builder.ClearCarry();
            builder.AddImmediate(LeadColumns);

            // A = the offset the lead's limits bound, as the fill's are.
            builder.Label(prepare);
            builder.CompareImmediate(LeadScreenColumns + LeadColumns);
            builder.JumpIf(0xB0, done); // BCS: past the lead
            builder.LoadAZeroPage(source);
            builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
            builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
            builder.StoreAAbsolute(Packed.CommitTarget);
            builder.CallSubroutine(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel);
            builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
            builder.JumpIf(0xD0, done); // BNE: past an end of the world
            // Its collected and changed cells, which the frame boundary writes into it (#1504), beside the pending column's.
            EmitCollectibleEdgeList();
            EmitForgetColumnPrints(() => builder.LoadAAbsolute(Packed.CommitTarget));
            return;
        }

        // Repeating / mixed lead (#4035): step the linear window column u2 = PendingWindowColumn ± 1 for lead bounds
        // and ring target, and step the world edge s2 = pendingEdge ± 1 wrapping modulo width when repeating.
        EmitCameraLinearColumnLowToA();
        builder.LoadAAbsolute(Packed.CommitDirection);
        builder.CompareImmediate(NesPackedCameraRuntime.Negative);
        builder.JumpIf(0xF0, left); // BEQ

        // Right: u2 = PendingWindowColumn + 1, s2 = (pendingEdge + 1) mod W.
        builder.LoadAAbsolute(PendingWindowColumn);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsolute(Packed.CommitWindowColumn);
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.LinearColumnScratch);
        builder.CompareImmediate(LeadScreenColumns + LeadColumns);
        builder.JumpIf(0xB0, done); // BCS: past the lead
        builder.LoadAAbsolute(pendingEdge);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
        builder.LoadAAbsolute(pendingEdgeHigh);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
        EmitStepWrappedColumnWord(
            Packed.CommitWorldEdgeLow,
            Packed.CommitWorldEdgeHigh,
            config.MapWidth,
            positive: true,
            "nes_packed_lead_pair_right");
        builder.JumpAbsolute(prepare);

        // Left: u2 = PendingWindowColumn - 1, s2 = (pendingEdge - 1) mod W.
        builder.Label(left);
        builder.LoadAAbsolute(PendingWindowColumn);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(Packed.CommitWindowColumn);
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.LinearColumnScratch);
        builder.ClearCarry();
        builder.AddImmediate(LeadColumns);
        builder.CompareImmediate(LeadScreenColumns + LeadColumns);
        builder.JumpIf(0xB0, done); // BCS: past the lead
        builder.LoadAAbsolute(pendingEdge);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeLow);
        builder.LoadAAbsolute(pendingEdgeHigh);
        builder.StoreAAbsolute(Packed.CommitWorldEdgeHigh);
        EmitStepWrappedColumnWord(
            Packed.CommitWorldEdgeLow,
            Packed.CommitWorldEdgeHigh,
            config.MapWidth,
            positive: false,
            "nes_packed_lead_pair_left");

        builder.Label(prepare);
        builder.LoadAAbsolute(Packed.CommitWindowColumn);
        builder.AndImmediate(NesPackedCameraRuntime.RingColumns - 1);
        builder.StoreAAbsolute(Packed.CommitTarget);
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xD0, done); // BNE: past an end of the world
        EmitCollectibleEdgeList();
        EmitForgetColumnPrints(() => builder.LoadAAbsolute(Packed.CommitTarget));
    }

    /// <summary>Where the fill goes on to the second column of a pair (#1589).</summary>
    internal const string ColumnLeadPairLabel = "nes_packed_lead_fill_pair";

    // One pixel of the walk of a camera that keeps a lead, from Camera.X to Camera.NewX (ADR 0015, migration step 7):
    // the step goes ahead only while every column it shows, a partly visible one included, lies in the committed
    // window, so no column reaches the screen before its tiles and attributes are in the nametables. The scroll a
    // vertical blank restores comes from a camera this walk moved, and a commit only adds columns to the window or
    // evicts columns at least 12 behind the screen. A step the window stops ends the walk for the frame and turns the
    // fill to its side, so the fill prepares the column the camera waits for; the camera then trails its target and
    // catches up as the fill commits columns.
    //
    // The walk (EmitWalkByteCameraAxisToTarget, EmitWalkCameraAxisToTarget) calls it once per pixel with NewX one pixel
    // to the right or the left of X, so a step that is not to the right is to the left. Only two steps show a column
    // the screen did not show: to the right from a camera x that is a multiple of 8, which brings in the column 32
    // past the camera's, and to the left from one, which brings in the column before it. The window keeps the low
    // byte of each world column and lies around the camera, so the low byte of the camera's tile column plus 32, or
    // less 1, names that column in the window's terms, and one past either end of the world, which the fill never
    // prepares, is never in it: the camera stops at the world's ends, except past a narrow active scene that shows
    // once, where the fill prepares the blank columns outside every scene (#3540).
    private void EmitCameraXStepInsideTheWindow(NesCameraConfig config)
    {
        var left = builder.CreateLabel("nes_camera_window_step_left");
        var revealsRight = builder.CreateLabel("nes_camera_window_step_reveals_right");
        var store = builder.CreateLabel("nes_camera_window_step_store");
        var stoppedRight = builder.CreateLabel("nes_camera_window_stopped_right");
        var stopped = builder.CreateLabel("nes_camera_window_stopped");
        var end = builder.CreateLabel("nes_camera_window_step_end");

        builder.LoadAZeroPage(CameraRam.X);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.CompareZeroPage(CameraRam.NewX);
        builder.JumpIf(0xD0, left); // BNE: the step is to the left

        // To the right: from a multiple of 8 the step brings in the column 32 past the camera's; from 7 past one it
        // crosses into the next tile column, which brings in no column.
        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        builder.BranchRelative(0xF0, revealsRight); // BEQ
        builder.CompareImmediate(0x07);
        builder.JumpIf(0xD0, store); // BNE: inside the tile column
        EmitIncrementCameraTile();
        EmitRecordFillDirection(config, NesPackedCameraRuntime.Positive);
        builder.JumpAbsolute(store);
        builder.Label(revealsRight);
        if (RingColumnDiffersFromTileColumn)
        {
            cameraLinearColumnReferenced = true;
            builder.LoadAZeroPage(CameraRam.NewX);
            builder.CallSubroutine(CameraLinearColumnFromALabel);
        }
        else
        {
            builder.LoadAZeroPage(CameraRam.TileColumn);
        }

        builder.ClearCarry();
        builder.AddImmediate(RevealedRightColumn);
        EmitJumpUnlessTheWindowHolds(stoppedRight);
        builder.JumpAbsolute(store);

        // To the left: from a multiple of 8 the step crosses into the tile column before the camera's and brings it
        // in; otherwise it stays in the camera's tile column.
        builder.Label(left);
        builder.LoadAZeroPage(CameraRam.X);
        builder.AndImmediate(0x07);
        builder.JumpIf(0xD0, store); // BNE: inside the tile column
        if (RingColumnDiffersFromTileColumn)
        {
            // The 16-bit walk has already borrowed from Camera.XHigh when Camera.X was 0, so (XHigh, NewX) >> 3 is u - 1.
            cameraLinearColumnReferenced = true;
            builder.LoadAZeroPage(CameraRam.NewX);
            builder.CallSubroutine(CameraLinearColumnFromALabel);
        }
        else
        {
            builder.LoadAZeroPage(CameraRam.TileColumn);
            builder.SetCarry();
            builder.SubtractImmediate(1);
        }
        var stoppedLeft = builder.CreateLabel("nes_camera_window_stopped_left");
        EmitJumpUnlessTheWindowHolds(stoppedLeft);
        EmitDecrementCameraTile();
        EmitRecordFillDirection(config, NesPackedCameraRuntime.Negative);

        builder.Label(store);
        builder.LoadAZeroPage(CameraRam.NewX);
        builder.StoreAZeroPage(CameraRam.X);
        EmitPublishVisibleCameraX();
        builder.JumpAbsolute(end);

        // Stopped to the left from a multiple of 8: a word walk has already borrowed from the high byte when the low
        // byte was 0, which the camera keeps.
        builder.Label(stoppedLeft);
        if (!KeepsXInAByte(config))
        {
            var kept = builder.CreateLabel("nes_camera_window_stopped_left_high_kept");
            builder.LoadAZeroPage(CameraRam.X);
            builder.BranchRelative(0xD0, kept); // BNE: no borrow
            builder.IncrementAbsolute(CameraRam.XHigh);
            builder.Label(kept);
        }

        builder.LoadAImmediate(NesPackedCameraRuntime.Negative);
        builder.JumpAbsolute(stopped);
        // Stopped to the right from a multiple of 8, whose low byte carries into no high byte.
        builder.Label(stoppedRight);
        builder.LoadAImmediate(NesPackedCameraRuntime.Positive);
        builder.Label(stopped);
        builder.StoreAAbsolute(Packed.FillDirection);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(CameraRam.WalkSteps);
        builder.Label(end);
    }

    // How far past the camera's tile column lies the column a step to the right from a multiple of 8 brings in.
    private const int RevealedRightColumn = LeadScreenColumns - 1;

    // A = the low byte of a world column: jumps to `outside` unless the committed window, folded first, holds it.
    private void EmitJumpUnlessTheWindowHolds(string outside)
    {
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        EmitCallPackedColumnCommitted();
        builder.JumpIf(0xB0, outside); // BCS
    }

    // Jumps to `full` when the window, as it stands, holds LeadColumns past the screen in the fill direction.
    private void EmitJumpIfTheLeadIsFull(string full)
    {
        var left = builder.CreateLabel("nes_packed_lead_full_left");
        var notFull = builder.CreateLabel("nes_packed_lead_not_full");
        builder.LoadAAbsolute(Packed.FillDirection);
        builder.CompareImmediate(NesPackedCameraRuntime.Negative);
        builder.BranchRelative(0xF0, left); // BEQ
        EmitSubtractCameraLinearColumnFrom(() =>
        {
            builder.LoadAAbsolute(Packed.ColumnWindowLow);
            builder.ClearCarry();
            builder.AddAbsolute(Packed.ColumnWindowWidth);
        });
        builder.CompareImmediate(LeadScreenColumns + LeadColumns);
        builder.BranchRelative(0x90, notFull); // BCC
        builder.CompareImmediate(LeadScreenColumns + LeadColumns + NesPackedCameraRuntime.RingColumns);
        builder.JumpIf(0x90, full); // BCC: not far from the camera
        builder.JumpAbsolute(notFull);
        builder.Label(left);
        EmitCameraLinearColumnLowToA();
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.ColumnWindowLow);
        builder.CompareImmediate(LeadColumns);
        builder.BranchRelative(0x90, notFull); // BCC
        builder.CompareImmediate(LeadColumns + NesPackedCameraRuntime.RingColumns);
        builder.JumpIf(0x90, full); // BCC: not far from the camera
        builder.Label(notFull);
    }

    // A = the low byte of a column t the camera does not show, as the window keeps it; carry set when it lies to
    // the camera's right, clear when to its left. A pending column at t or beyond is released, since its commit would
    // land apart from the trimmed window; then the window ends before t on that side, and the last pending column,
    // now committed or released, no longer folds into it. Keeps nothing.
    private void EmitColumnLeadTrimSubroutine()
    {
        var leftSide = builder.CreateLabel("nes_packed_lead_trim_left_side");
        var sideReady = builder.CreateLabel("nes_packed_lead_trim_side_ready");
        var release = builder.CreateLabel("nes_packed_lead_trim_release");
        var window = builder.CreateLabel("nes_packed_lead_trim_window");
        var cutLeft = builder.CreateLabel("nes_packed_lead_trim_cut_left");
        var forget = builder.CreateLabel("nes_packed_lead_trim_forget");
        var pendingEdge = PendingWindowColumn;
        var windowLow = Packed.ColumnWindowLow;
        var windowWidth = Packed.ColumnWindowWidth;

        builder.Label(ColumnLeadTrimLabel);
        builder.StoreAAbsolute(TrimColumn);
        // The side, as 0 for the right and 0xFF for the left, which the comparisons below test with BIT.
        builder.LoadAImmediate(0);
        builder.BranchRelative(0xB0, sideReady); // BCS: the right
        builder.LoadAImmediate(0xFF);
        builder.Label(sideReady);
        builder.StoreAAbsolute(ScanSteps);
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);

        // A pending column at t or beyond it on that side: c - t not negative on the right, not positive on the left.
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xF0, window); // BEQ: no column pending
        builder.LoadAAbsolute(ScanSteps);
        builder.BranchRelative(0x30, leftSide); // BMI: the left
        builder.LoadAAbsolute(pendingEdge);
        builder.SetCarry();
        builder.SubtractAbsolute(TrimColumn);
        builder.JumpIf(0x30, window); // BMI: c lies before t, in what stays
        builder.JumpAbsolute(release);
        builder.Label(leftSide);
        builder.LoadAAbsolute(pendingEdge);
        builder.SetCarry();
        builder.SubtractAbsolute(TrimColumn);
        builder.BranchRelative(0xF0, release); // BEQ: c is t
        builder.JumpIf(0x10, window); // BPL: c lies after t, in what stays

        builder.Label(release);
        EmitReleasePendingColumns();

        // The window ends before t on that side, when it holds t.
        builder.Label(window);
        builder.LoadAAbsolute(TrimColumn);
        builder.SetCarry();
        builder.SubtractAbsolute(windowLow);
        builder.CompareAbsolute(windowWidth);
        builder.JumpIf(0xB0, forget); // BCS: the window does not hold t
        builder.Emit(0x2C, (byte)(ScanSteps & 0xFF), (byte)(ScanSteps >> 8)); // BIT side
        builder.BranchRelative(0x30, cutLeft); // BMI
        builder.StoreAAbsolute(windowWidth); // the right: the window keeps its columns before t
        builder.JumpAbsolute(forget);
        builder.Label(cutLeft);
        // The left: the window starts after t and keeps the columns from there to its end.
        builder.StoreAAbsolute(ScanSteps);
        builder.LoadAAbsolute(windowWidth);
        builder.SetCarry();
        builder.SubtractAbsolute(ScanSteps);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(windowWidth);
        builder.LoadAAbsolute(TrimColumn);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsolute(windowLow);

        // The last pending column, unless still pending, was folded above: folding it again could bring back a column
        // the trim took away, so the fold leaves it alone until the next request.
        builder.Label(forget);
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        var done = builder.CreateLabel("nes_packed_lead_trim_done");
        builder.BranchRelative(0xD0, done); // BNE: still pending
        builder.StoreAAbsolute(checked((ushort)(Packed.PendingColumn + NesPackedCameraRuntime.AxisOffset)));
        builder.Label(done);
        builder.Return();
    }

    // Released: no vertical blank commits the pending column or the rest of its pair, and their edge lists go free after
    // the frame boundary.
    private void EmitReleasePendingColumns()
    {
        for (var slot = 0; slot < NesPackedCameraRuntime.SlotCount; slot++)
        {
            var state = checked((ushort)(Packed.SlotMetadata(slot) + NesPackedCameraRuntime.StateOffset));
            var kept = builder.CreateLabel("nes_packed_lead_release_slot_kept");
            builder.LoadAAbsolute(state);
            builder.CompareImmediate(NesPackedCameraRuntime.Resident);
            builder.BranchRelative(0xD0, kept); // BNE
            builder.LoadAImmediate(NesPackedCameraRuntime.Released);
            builder.StoreAAbsolute(state);
            builder.Label(kept);
        }

        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(0xFF ^ NesPackedCameraRuntime.Column);
        builder.StoreAAbsolute(Packed.PendingAxes);
    }

    // How far the visible camera moves between two publications for the refresh to look only at the columns entering
    // on its side: a move of at most two columns' width, the lead camera's walk cap, brings in at most two.
    private const int RefreshStepPixels = 16;

    // The main thread's publication of the visible camera, for a camera whose lead holds animated runs: when the move
    // brings a column that holds an animated cell onto the screen, or the camera moves farther than RefreshStepPixels,
    // the animation commit is asked to write the runs the screen shows (RefreshRequest), so the entering runs show the
    // current frame however long ago the lead wrote their column. The columns' animated cells are those their prepare
    // reads: the active world's column animation tables (in the pinned R7 bank for a single scene, or in the active
    // scene's R6 tables bank with its header copied into RAM for multi-scene packed builds, Portable2DNesFrames.ColumnsTable).
    // Then the publication. Keeps X.
    private void EmitPublishVisibleCameraXRefreshingSubroutine()
    {
        var left = builder.CreateLabel("nes_packed_lead_refresh_left");
        var crossing = builder.CreateLabel("nes_packed_lead_refresh_crossing");
        var check = builder.CreateLabel("nes_packed_lead_refresh_check");
        var notHere = builder.CreateLabel("nes_packed_lead_refresh_not_here");
        var before = builder.CreateLabel("nes_packed_lead_refresh_before");
        var lowOnly = builder.CreateLabel("nes_packed_lead_refresh_low_only");
        var rightOne = builder.CreateLabel("nes_packed_lead_refresh_right_one");
        var leftOne = builder.CreateLabel("nes_packed_lead_refresh_left_one");
        var still = builder.CreateLabel("nes_packed_lead_refresh_still");
        var refresh = builder.CreateLabel("nes_packed_lead_refresh_request");
        var publish = builder.CreateLabel("nes_packed_lead_refresh_publish");
        var high = ScanSteps;
        var low = TrimColumn;

        builder.Label(PublishVisibleCameraXRefreshingLabel);
        EmitLoadCameraXHigh();
        builder.StoreAAbsolute(high);

        // The move, the new camera x less the visible one: a word whose high byte is 0 or 0xFF for a step.
        builder.LoadAZeroPage(CameraRam.X);
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.VisibleCameraXLow);
        builder.StoreAAbsolute(low);
        builder.LoadAAbsolute(high);
        builder.SubtractAbsolute(Packed.VisibleCameraXHigh);
        builder.JumpIf(0x30, left); // BMI: to the left
        builder.JumpIf(0xD0, refresh); // BNE: 256 pixels or more to the right
        builder.LoadAAbsolute(low);
        builder.JumpIf(0xF0, publish); // BEQ: no move
        builder.CompareImmediate(RefreshStepPixels + 1);
        builder.JumpIf(0xB0, refresh); // BCS: farther than two columns
        // The right edge's last pixel, at x + 255, enters a column for each 8 its place in its column, (x + 7) mod 8,
        // and the move reach.
        builder.LoadAAbsolute(Packed.VisibleCameraXLow);
        builder.ClearCarry();
        builder.AddImmediate(7);
        builder.AndImmediate(7);
        builder.ClearCarry();
        builder.AddAbsolute(low);
        builder.CompareImmediate(8);
        builder.JumpIf(0x90, publish); // BCC: the same column
        // Two columns enter when the sum reaches 16: the one before the edge's is the second to look at (-1).
        builder.TransferAToY();
        builder.TransferXToA();
        builder.PushA();
        builder.TransferYToA();
        builder.CompareImmediate(16);
        builder.LoadAImmediate(0);
        builder.BranchRelative(0x90, rightOne); // BCC: one column
        builder.LoadAImmediate(0xFF);
        builder.Label(rightOne);
        builder.PushA();
        // The entering column's pixel, x + 255 (non-repeating), or the wrapped camera column + 31/32 in O(1) (#4035).
        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            builder.LoadAZeroPage(CameraRam.X);
            builder.ClearCarry();
            builder.AddImmediate(0xFF);
            builder.StoreAAbsolute(low);
            builder.LoadAAbsolute(high);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(high);
            builder.JumpAbsolute(crossing);
        }
        else
        {
            // floor((x + 255) / 8) = floor(x / 8) + ((x & 7) == 0 ? 31 : 32); single wrap since TileColumn < W and offset <= W.
            var rightOffsetReady = builder.CreateLabel("nes_packed_lead_refresh_r_off");
            var rightAdd = builder.CreateLabel("nes_packed_lead_refresh_r_add");
            builder.LoadAZeroPage(CameraRam.X);
            builder.AndImmediate(7);
            builder.BranchRelative(0xF0, rightOffsetReady); // BEQ: offset = 31
            builder.LoadAImmediate(setup.ScreenTileWidth);
            builder.BranchRelative(0xD0, rightAdd); // BNE (always taken)
            builder.Label(rightOffsetReady);
            builder.LoadAImmediate(setup.ScreenTileWidth - 1);
            builder.Label(rightAdd);
            builder.ClearCarry();
            builder.AddZeroPage(CameraRam.TileColumn);
            builder.StoreAAbsolute(low);
            if (KeepsColumnWord(ConfiguredCamera()))
            {
                builder.LoadAAbsolute(CameraRam.TileColumnHigh);
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            builder.AddImmediate(0);
            builder.StoreAAbsolute(high);
            if (Repetition() == NesRepetitionMode.ActiveEntry)
            {
                EmitJumpIfActiveSceneShowsOnce(check);
            }

            var subtractWidth = builder.CreateLabel("nes_packed_lead_refresh_r_sub");
            var mapWidth = ConfiguredCamera().MapWidth;
            builder.LoadAAbsolute(high);
            EmitWidthOperand(mapWidth, high: true, builder.CompareImmediate, builder.CompareAbsolute);
            builder.JumpIf(0x90, check); // BCC: < W
            builder.BranchRelative(0xD0, subtractWidth); // BNE: > W
            builder.LoadAAbsolute(low);
            EmitWidthOperand(mapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);
            builder.JumpIf(0x90, check); // BCC: < W
            builder.Label(subtractWidth);
            builder.LoadAAbsolute(low);
            builder.SetCarry();
            EmitWidthOperand(mapWidth, high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
            builder.StoreAAbsolute(low);
            builder.LoadAAbsolute(high);
            EmitWidthOperand(mapWidth, high: true, builder.SubtractImmediate, builder.SubtractAbsolute);
            builder.StoreAAbsolute(high);
            builder.JumpAbsolute(check);
        }

        // To the left, at most RefreshStepPixels: the left edge, at x, enters a column for each 8 the move reaches
        // past its place in its column, x mod 8.
        builder.Label(left);
        builder.CompareImmediate(0xFF);
        builder.JumpIf(0xD0, refresh); // BNE: 256 pixels or more to the left
        builder.LoadAAbsolute(low);
        builder.CompareImmediate(0x100 - RefreshStepPixels);
        builder.JumpIf(0x90, refresh); // BCC: farther than two columns
        builder.LoadAAbsolute(Packed.VisibleCameraXLow);
        builder.AndImmediate(7);
        builder.ClearCarry();
        builder.AddAbsolute(low);
        builder.JumpIf(0xB0, publish); // BCS: the same column
        // Two columns enter when the move reaches 8 past the edge's place, the sum below 0x100 - 8: the one after the
        // edge's is the second to look at (+1).
        builder.TransferAToY();
        builder.TransferXToA();
        builder.PushA();
        builder.TransferYToA();
        builder.CompareImmediate(0x100 - 8);
        builder.LoadAImmediate(0);
        builder.BranchRelative(0xB0, leftOne); // BCS: one column
        builder.LoadAImmediate(1);
        builder.Label(leftOne);
        builder.PushA();
        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            // The entering column's pixel, x.
            builder.LoadAZeroPage(CameraRam.X);
            builder.StoreAAbsolute(low);

            // The entering column, floor(pixel / 8) signed; it holds an animated cell when the tables list its cells.
            // The stack holds the caller's X and the step to the second column to look at, 0 for none.
            builder.Label(crossing);
            for (var shift = 0; shift < 3; shift++)
            {
                builder.LoadAAbsolute(high);
                builder.CompareImmediate(0x80); // carry = sign
                builder.RotateRightA();
                builder.StoreAAbsolute(high);
                builder.RotateRightAbsolute(low);
            }
        }
        else
        {
            // Left entering column is already Camera.TileColumn / TileColumnHigh (wrapped modulo W when repeating).
            builder.LoadAZeroPage(CameraRam.TileColumn);
            builder.StoreAAbsolute(low);
            if (KeepsColumnWord(ConfiguredCamera()))
            {
                builder.LoadAAbsolute(CameraRam.TileColumnHigh);
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            builder.StoreAAbsolute(high);
        }

        builder.Label(check);
        if (setup.UsesSeparateTables)
        {
            var notHereRestore = builder.CreateLabel("nes_packed_lead_refresh_not_here_restore");
            builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
            builder.PushA();
            builder.LoadAAbsolute(ram.WorldPack.Tables.Required().ActiveTablesBank);
            hardware.EmitMmc3SelectR6FromA();
            Portable2DNesFrames.ColumnsTable.EmitFindColumnList(builder, low, high, NesLoweringMemory.Runtime.IndexScratch, notHereRestore);
            builder.PullA();
            hardware.EmitMmc3SelectR6FromA();
            builder.PullA();
            builder.PullA();
            builder.TransferAToX();
            builder.JumpAbsolute(refresh);
            builder.Label(notHereRestore);
            builder.PullA();
            hardware.EmitMmc3SelectR6FromA();
            builder.JumpAbsolute(notHere);
        }
        else
        {
            Portable2DNesFrames.ColumnsTable.EmitFindColumnList(builder, low, high, NesLoweringMemory.Runtime.IndexScratch, notHere);
            builder.PullA();
            builder.PullA();
            builder.TransferAToX();
        }

        builder.Label(refresh);
        builder.LoadAAbsolute(NesLoweringMemory.TransferScratch.PendingCommit);
        builder.OrImmediate(Portable2DNesFrames.RefreshRequest);
        builder.StoreAAbsolute(NesLoweringMemory.TransferScratch.PendingCommit);
        builder.JumpAbsolute(publish);

        // No animated cell there: the second column, if one entered, is looked at with no other after it.
        builder.Label(notHere);
        builder.PullA();
        builder.JumpIf(0xF0, still); // BEQ: no second column
        builder.TransferAToY();
        builder.LoadAImmediate(0);
        builder.PushA();
        builder.TransferYToA();
        builder.BranchRelative(0x30, before); // BMI: the column before
        if (Repetition() == NesRepetitionMode.ShowOnce)
        {
            builder.IncrementAbsolute(low);
            builder.JumpIf(0xD0, check); // BNE
            builder.IncrementAbsolute(high);
            builder.JumpAbsolute(check);
            builder.Label(before);
            builder.LoadAAbsolute(low);
            builder.BranchRelative(0xD0, lowOnly); // BNE
            builder.DecrementAbsolute(high);
            builder.Label(lowOnly);
            builder.DecrementAbsolute(low);
            builder.JumpAbsolute(check);
        }
        else
        {
            EmitStepWrappedColumnWord(low, high, ConfiguredCamera().MapWidth, positive: true, "nes_packed_lead_refresh_step_r");
            builder.JumpAbsolute(check);
            builder.Label(before);
            EmitStepWrappedColumnWord(low, high, ConfiguredCamera().MapWidth, positive: false, "nes_packed_lead_refresh_step_l");
            builder.JumpAbsolute(check);
        }

        builder.Label(still);
        builder.PullA();
        builder.TransferAToX();
        builder.Label(publish);
        publishVisibleCameraXSubroutineReferenced = true;
        builder.JumpAbsolute(PublishVisibleCameraXSubroutineLabel);
    }

    /// <summary>
    /// Before the frame wait, in the stage of a static band that keeps a lead: a queued write whose column the window
    /// no longer holds is dropped for good (<see cref="QueueWriteDroppedForGood"/>), since the column's next prepare
    /// draws the cell from the world as it then stands; one whose attribute block the column the vertical blank commits
    /// beside the drain repaints from another world block is dropped for that vertical blank
    /// (<see cref="QueueWriteDroppedThisBlank"/>), which each stage works out again. The drain skips both.
    /// </summary>
    internal void EmitCollectWindowFilterRoutine()
    {
        var loop = builder.CreateLabel("nes_collect_window_filter_loop");
        var keep = builder.CreateLabel("nes_collect_window_filter_keep");
        var dropForGood = builder.CreateLabel("nes_collect_window_filter_drop_for_good");
        var noColumn = builder.CreateLabel("nes_collect_window_filter_no_column");
        var done = builder.CreateLabel("nes_collect_window_filter_done");
        var besideDrain = CommitsColumnBesideDrain(cameraConfig!.Value);
        var pendingEdge = PendingWindowColumn;

        // Whether a column commits beside the drain (0) or not (0xFF), and the low byte of that column, in the trim's
        // scratch, which no trim uses during the stage. The column beside the drain is the pending one: a vertical blank
        // commits one column there, and a pair's first, in slot 0, commits first (#1589).
        var beside = TrimColumn;
        var besideColumn = ScanSteps;
        var entries = Redraws.Queue;

        builder.Label(CollectWindowFilterLabel);
        builder.LoadAAbsolute(Redraws.QueueCount);
        builder.JumpIf(0xF0, done); // BEQ: nothing queued
        builder.StoreAAbsolute(Col.Temp);
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
        builder.LoadAImmediate(0xFF);
        builder.StoreAAbsolute(beside);
        if (besideDrain)
        {
            builder.LoadAAbsolute(Packed.ReadyColumns);
            builder.JumpIf(0xF0, noColumn); // BEQ
            builder.LoadAAbsolute(pendingEdge);
            builder.StoreAAbsolute(besideColumn);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(beside);
        }

        builder.Label(noColumn);
        builder.LoadXImmediate(0);

        builder.Label(loop);
        builder.LoadAAbsoluteX(entries);
        builder.AndImmediate(0xFF ^ QueueWriteDroppedThisBlank);
        builder.StoreAAbsoluteX(entries);
        builder.LoadAAbsoluteX((ushort)(entries + 3));
        builder.SetCarry();
        builder.SubtractAbsolute(Packed.ColumnWindowLow);
        builder.CompareAbsolute(Packed.ColumnWindowWidth);
        builder.BranchRelative(0xB0, dropForGood); // BCS: the window no longer holds its column
        builder.LoadAAbsolute(beside);
        builder.BranchRelative(0xD0, keep); // BNE: no column beside the drain
        builder.LoadAAbsoluteX((ushort)(entries + 3));
        builder.XorAbsolute(besideColumn);
        builder.AndImmediate((NesPackedCameraRuntime.RingColumns - 1) & ~(NesPackedCameraRuntime.AttributeBlockColumns - 1));
        builder.BranchRelative(0xD0, keep); // BNE: another ring block
        builder.LoadAAbsoluteX((ushort)(entries + 3));
        builder.XorAbsolute(besideColumn);
        builder.AndImmediate(0xFF & ~(NesPackedCameraRuntime.AttributeBlockColumns - 1));
        builder.BranchRelative(0xF0, keep); // BEQ: the same world block
        builder.LoadAAbsoluteX(entries);
        builder.OrImmediate(QueueWriteDroppedThisBlank);
        builder.StoreAAbsoluteX(entries);
        builder.JumpAbsolute(keep);

        builder.Label(dropForGood);
        builder.LoadAAbsoluteX(entries);
        builder.OrImmediate(QueueWriteDroppedForGood);
        builder.StoreAAbsoluteX(entries);
        builder.Label(keep);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.DecrementAbsolute(Col.Temp);
        builder.BranchRelative(0xD0, loop); // BNE
        builder.Label(done);
        builder.Return();
    }
}
