namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.NES.Lowering.NesLoweringMemory.TransferScratch;

/// <summary>One scene's source frames, shared by camera preparation and the next video-safe transfer.</summary>
internal sealed partial class Portable2DNesFrames(NesLoweringContext context)
{
    private readonly INesCodeBuilder builder = context.Builder;

    // A scene may be loaded without ever stepping its timers. Only a reachable Tick keeps the
    // duration counters among Main's statics, regardless of other hardware waits in the program.
    internal static bool HasTimers(SdkProgramIndex program) =>
        Field(program.Declarations, "remaining") is { } counters &&
        program.Main!.Block.Statements.OfType<DeclarationSyntax>().Any(local => local.Name == counters);

    private static string? Field(IReadOnlyList<DeclarationSymbol> declarations, string name)
    {
        var owner = declarations.SingleOrDefault(symbol =>
            symbol is { Kind: DeclarationKind.Type, Namespace: "RetroSharp.Portable2D", Name: "__rs_animation" });
        return owner is null ? null : declarations.Single(symbol =>
            symbol.Kind == DeclarationKind.StaticField && symbol.Owner == owner.Lowered && symbol.Name == name).Lowered;
    }

    private string Field(string name) => Field(context.Declarations, name)!;

    private ushort Scalar(string name) => context.Expressions.VariableAddress(new SdkStorageLocation.Local(Field(name)));

    internal ushort FrameBase => context.Expressions.VariableAddress(new SdkStorageLocation.IndexedElement(Field("frame"), 0));

    private ushort FrameIndexAddress(int slot) => checked((ushort)(FrameBase + slot));

    internal const string PrepareFrameLabel = "nes_tiled_animation_prepare_frame";
    internal const string CommitLabel = "nes_tiled_animation_commit";
    private const string VisibleYLabel = "nes_tiled_animation_visible_y";
    private const ushort PpuAddress = 0x2006;
    private const ushort PpuData = 0x2007;
    private const ushort PpuStatus = 0x2002;
    private const ushort PpuScroll = 0x2005;

    // The selected tiles double as the frame's scratch, whose last byte keeps X while an override is expanded.
    private const int FrameScratchOfX = 3;
    private const int FrameScratchBytes = FrameScratchOfX + 1;

    /// <summary>
    /// The bit of the pending commit byte that asks the commit to write the runs the camera shows without an
    /// advance: a camera whose lead holds animated runs sets it when the camera brings one onto the screen (#1588).
    /// The commit then runs even while the animation is off, as long as no advance is pending, and writes the frame
    /// the screen shows; an advance does not wait for it.
    /// </summary>
    internal const byte RefreshRequest = 0x80;

    // A packed camera can test run visibility before VBlank. The commit then pays one flag
    // check per authored run and PPU work only for runs intersecting the displayed viewport.
    // Other shapes retain the conservative all-run bound. `collectibles` are a single world's
    // animated collectibles (#1504); activated worlds carry their own.
    internal static long MaximumCommitCycles(
        NesTiledAnimationPlan? plan,
        bool usePackedColumns,
        NesActivatedMaps? activation = null,
        NesAnimatedCollectibles? collectibles = null,
        int selectedTilesCapacity = SelectedTilesCapacity) =>
        activation is null
            ? MaximumCommitCyclesForPlan(plan, usePackedColumns, collectibles, selectedTilesCapacity)
            : activation.Animations.Max(world => MaximumCommitCyclesForPlan(world.Plan, usePackedColumns, world.Collectibles, selectedTilesCapacity));

    /// <summary>
    /// The selected tiles a program keeps from the libraries' blocks: its animation's whole share where it has only a
    /// share, or else the bytes its largest animation writes, since no block asked the animation to give up the rest.
    /// </summary>
    internal static int SelectedTilesTaken(IEnumerable<NesTiledAnimationPlan> plans, bool usePackedColumns, int capacity)
    {
        if (capacity < SelectedTilesCapacity)
        {
            return capacity;
        }

        var written = plans
            .Where(plan => plan.RewritesTiles)
            .Select(plan => Math.Max(FrameScratchBytes, LargestTile(plan) + (UsesPreparedVisibility(plan, usePackedColumns, capacity) ? plan.Runs.Count : 0)));
        return Math.Min(capacity, written.DefaultIfEmpty(0).Max());
    }

    // Without a packed camera the commit emits only the runs the first screen shows (EmitRun), so only they
    // are charged, each collectible cell among them with its bit check (#1444).
    private static long MaximumCommitCyclesForPlan(
        NesTiledAnimationPlan? plan,
        bool usePackedColumns,
        NesAnimatedCollectibles? collectibles,
        int selectedTilesCapacity)
    {
        if (plan is null || plan.IsEmpty)
        {
            return 0;
        }

        if (plan.UsesChrBanks)
        {
            return 128L + plan.Definitions.Count * 100L;
        }

        RequirePreparedVisibilityBesideTileChanges(plan, usePackedColumns, selectedTilesCapacity);
        if (UsesPreparedVisibility(plan, usePackedColumns, selectedTilesCapacity))
        {
            // Every collectible cell may be visible, each with its bit check.
            return 128L + plan.Definitions.Count * 80L + plan.Runs.Count * 9L + MaximumVisibleRunCycles(plan)
                   + (collectibles?.Cells ?? 0) * (long)NesAnimatedCollectibles.CellCycles;
        }

        var emitted = Enumerable.Range(0, plan.Runs.Count).Where(index => usePackedColumns || IsEmittedWithoutCamera(plan, plan.Runs[index])).ToArray();
        return 128L
               + plan.Definitions.Count * 80L
               // A shown run's visibility check and PPU address setup.
               + emitted.Length * 116L
               + emitted.Sum(index => plan.Runs[index].SubcellIndices.Count) * 8L
               + emitted.Sum(index => collectibles?.Run(index).Count(cell => cell is not null) ?? 0) * (long)NesAnimatedCollectibles.CellCycles;
    }

    private static bool IsEmittedWithoutCamera(NesTiledAnimationPlan plan, NesTiledAnimationRun run)
    {
        var destinationHardwareY = plan.StreamY + run.HardwareY;
        return destinationHardwareY >= 0 && IntersectsInitialViewport(plan.NameTableColumn(run), destinationHardwareY, run.SubcellIndices.Count, 1);
    }

    // A packed camera's animation that would prepare its visibility in all the selected tiles, and does not fit
    // beside Scene.Collect's, SetTile's and tilemap_set's state, would check each of its many runs against the camera in the
    // vertical blank, far past its window: refused with what to change instead (#1504).
    private static void RequirePreparedVisibilityBesideTileChanges(NesTiledAnimationPlan plan, bool usePackedColumns, int selectedTilesCapacity)
    {
        if (selectedTilesCapacity < SelectedTilesCapacity
            && UsesPreparedVisibility(plan, usePackedColumns, SelectedTilesCapacity)
            && !UsesPreparedVisibility(plan, usePackedColumns, selectedTilesCapacity))
        {
            var cells = LargestTile(plan);
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"The NES animates the scene's background tiles by rewriting {plan.Runs.Count} runs of name-table cells, and prepares, before the vertical blank, which of them the camera shows: {plan.Runs.Count} flags and {cells} current tiles in the {SelectedTilesCapacity} bytes it selects them in. A program that calls {WorldTileChanges.RuntimeWrites} at run time keeps their state in the last {SelectedTilesCapacity - selectedTilesCapacity} of them, which leaves {selectedTilesCapacity}; animate fewer placements, at most {selectedTilesCapacity - cells} runs of 8x8 cells.");
        }
    }

    // The visibility flags follow the current tiles in the selected tiles; when they do not fit beside them, the
    // commit checks each run against the camera instead.
    private static bool UsesPreparedVisibility(NesTiledAnimationPlan plan, bool usePackedColumns, int selectedTilesCapacity) =>
        plan.RewritesTiles && usePackedColumns && plan.Runs.Count + LargestTile(plan) <= selectedTilesCapacity;

    // The 8x8 cells of the plan's largest animated tile, whose current tiles the commit selects.
    private static int LargestTile(NesTiledAnimationPlan plan) =>
        plan.Definitions.Max(definition => definition.Frames[0].TileIds.Length);

    // The runtime writes complete runs even when just one edge cell intersects the viewport.
    // Charge each such run's address pair and every emitted tile, not merely visible cells.
    private static long MaximumVisibleRunCycles(NesTiledAnimationPlan plan)
    {
        var width = Math.Max(Math.Max(plan.MapWidth, plan.PresentedWidth), NesTarget.Capabilities.ScreenTiles.Width);
        var height = plan.MapHeight;
        var viewportWidth = Math.Min(width, NesTarget.Capabilities.ScreenTiles.Width + (width > NesTarget.Capabilities.ScreenTiles.Width ? 1 : 0));
        var viewportHeight = Math.Min(height, NesTarget.Capabilities.ScreenTiles.Height + (height > NesTarget.Capabilities.ScreenTiles.Height ? 1 : 0));
        var maxLeft = plan.RepeatsInRing
            ? NesHardwareGeometry.RingColumns - 1
            : plan.WrapsAcrossStream
                ? plan.MapWidth - 1
                : width - viewportWidth;
        long maximum = 0;
        for (var top = 0; top <= height - viewportHeight; top++)
        {
            for (var left = 0; left <= maxLeft; left++)
            {
                long cost = 0;
                foreach (var run in plan.Runs)
                {
                    var y = plan.StreamY + run.HardwareY;
                    var x = plan.NameTableColumn(run);
                    var count = run.SubcellIndices.Count;
                    var visibleX = plan.RepeatsInRing
                        ? ((left - (x - viewportWidth + 1)) & (NesHardwareGeometry.RingColumns - 1))
                          < viewportWidth - 1 + count
                        : plan.WrapsAcrossStream
                            ? ((x + count - 1 - left + plan.MapWidth) % plan.MapWidth) < viewportWidth - 1 + count
                            : x < left + viewportWidth && x + count > left;
                    if (y >= 0 && run.HardwareY >= top && run.HardwareY < top + viewportHeight && visibleX)
                    {
                        cost += plan.WrapsAcrossStream
                            ? (count == 1 ? 22L + 8L : 24L + count * 8L + (count - 1) * 7L + 16L)
                            : 12L + count * 8L;
                    }
                }

                maximum = Math.Max(maximum, cost);
            }
        }

        return maximum;
    }

    internal void EmitReset(NesTiledAnimationPlan plan)
    {
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(PendingCommit);
        builder.StoreAAbsolute(Scalar("due"));
        builder.StoreAAbsolute(Scalar("started"));
        for (var slot = 0; slot < plan.Definitions.Count; slot++)
        {
            builder.StoreAAbsolute(FrameIndexAddress(slot));
        }

        // Camera.Init has switched rendering off. Restore the initial patterns even if the timers are paused.
        if (plan.UsesChrBanks)
        {
            builder.LoadXImmediate(0);
            context.Hardware.EmitMmc3SelectBackgroundChrPageFromTable(BankedPagesLabel(0));
        }
    }

    internal void EmitRoutines(NesRuntimeBackground background, Portable2DNesRam ram, int capacity, bool refreshes)
    {
        var activation = background.ActivatedMaps;
        var active = ram.WorldActivation;
        var scroll = ram.PackedCamera;
        IReadOnlyList<NesActivatedMapAnimation> worlds = activation?.Animations ??
            [new(0, background.PackedMap!.Animations, background.PackedMap.AnimatedCollectibles)];

        // Prepare the visibility of the runs the camera will show outside the blank. An edge that owns
        // this blank leaves an advance due until a later wait. A refresh alone works even during pause.
        var done = builder.CreateLabel("nes_animation_prepared");
        builder.Label(PrepareFrameLabel);
        if (active is { } changing)
        {
            builder.LoadAAbsolute(changing.Activating);
            builder.JumpIf(0xD0, done);
        }

        EmitCommitWhenDue(scroll is null ? null : ram.CameraControl!.PendingStreamFlags);
        var visible = worlds.Where(world => UsesPreparedVisibility(world.Plan, scroll is not null, capacity)).ToArray();
        if (visible.Length != 0)
        {
            builder.LoadAAbsolute(PendingCommit);
            builder.JumpIf(0xF0, done);
            ForActive(visible, done, world => EmitPrepareVisibility(builder, world.Plan, scroll!));
        }

        builder.Label(done);
        builder.Return();
        if (visible.Length != 0) EmitVisibleYRoutine(builder, scroll!);

        done = builder.CreateLabel("nes_animation_committed");
        var published = builder.CreateLabel("nes_animation_published");
        builder.Label(CommitLabel);
        if (active is { } scene)
        {
            builder.LoadAAbsolute(scene.Activating);
            builder.JumpIf(0xD0, done);
        }

        EmitJumpUnlessCommitOwnsTheBlank(refreshes, done);
        ForActive(worlds.Where(world => !world.Plan.IsEmpty), published, world =>
        {
            var plan = world.Plan;
            if (plan.UsesChrBanks)
            {
                EmitSelectBankedChrPage(builder, plan, world.WorldIndex);
                return;
            }

            var prepared = UsesPreparedVisibility(plan, scroll is not null, capacity);
            foreach (var definition in plan.Definitions)
            {
                EmitSelectCurrentTiles(builder, definition, capacity, world.WorldIndex);
                foreach (var (index, run) in plan.Runs.Index())
                {
                    if (run.AnimationId == definition.Id)
                    {
                        EmitRun(builder, plan, run, scroll, prepared ? index : null, world.Collectibles?.Run(index), ram.Collectibles?.Bits);
                    }
                }
            }
        });

        builder.Label(published);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(PendingCommit);
        if (scroll is null)
        {
            // Static worlds restore neutral scroll after PPUADDR writes. A camera restores its own.
            builder.LoadAAbsolute(PpuStatus);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(PpuScroll);
            builder.StoreAAbsolute(PpuScroll);
        }

        builder.Label(done);
        builder.Return();

        foreach (var world in worlds)
        {
            if (world.Plan.BankedPagesByCombination is { } pages)
            {
                builder.Label(BankedPagesLabel(world.WorldIndex));
                builder.Emit([.. pages.Select(page => checked((byte)(world.Plan.BankedChrPageBase + page)))]);
                continue;
            }

            foreach (var definition in world.Plan.Definitions)
            {
                builder.Label(FrameTableLabel(world.WorldIndex, definition.Id));
                foreach (var frame in definition.Frames) builder.Emit(frame.TileIds);
            }
        }

        void ForActive(IEnumerable<NesActivatedMapAnimation> scenes, string end, Action<NesActivatedMapAnimation> emit)
        {
            foreach (var world in scenes)
            {
                if (active is not { } current)
                {
                    emit(world);
                    continue;
                }

                var next = builder.CreateLabel("nes_animation_next_scene");
                builder.LoadAAbsolute(current.ActiveWorld);
                builder.CompareImmediate(world.WorldIndex);
                builder.JumpIf(0xD0, next);
                emit(world);
                builder.JumpAbsolute(end);
                builder.Label(next);
            }
        }
    }

    internal void EmitOverrideTargetExpansion(NesTiledAnimationPlan? plan, Portable2DNesRam.WorldPackBlock lookup)
    {
        if (plan is not { RewritesTiles: true })
        {
            return;
        }

        var done = builder.CreateLabel("nes_tiled_animation_expansion_done");
        builder.StoreXAbsolute(checked((ushort)(SelectedTilesBase + FrameScratchOfX)));
        foreach (var definition in plan.Definitions)
        {
            foreach (var visualId in definition.VisualIds)
            {
                var next = builder.CreateLabel("nes_tiled_animation_expansion_next");
                builder.LoadAAbsolute(lookup.IdHigh);
                builder.CompareImmediate((visualId >> 8) & 0xFF);
                builder.JumpIf(0xD0, next); // BNE
                builder.LoadAAbsolute(lookup.IdLow);
                builder.CompareImmediate(visualId & 0xFF);
                builder.JumpIf(0xD0, next); // BNE
                EmitFrameTableIndexToX(builder, definition, lookup.SubcellIndexLow);
                builder.LdaAbsoluteX(FrameTableLabel(0, definition.Id));
                builder.StoreAAbsolute(lookup.ResultTile);
                builder.JumpAbsolute(done);
                builder.Label(next);
            }
        }

        builder.Label(done);
        builder.LoadXAbsolute(checked((ushort)(SelectedTilesBase + FrameScratchOfX)));
    }

    private void EmitCommitWhenDue(ushort? pendingEdge)
    {
        var done = builder.CreateLabel("nes_tiled_animation_due_done");
        builder.LoadAAbsolute(Scalar("paused"));
        builder.JumpIf(0xD0, done); // BNE: the animations are off
        builder.LoadAAbsolute(Scalar("due"));
        builder.JumpIf(0xF0, done); // BEQ
        if (pendingEdge is { } edge)
        {
            builder.LoadAAbsolute(edge);
            builder.JumpIf(0xD0, done); // BNE: the edge's writes own this vertical blank
        }

        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(PendingCommit);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Scalar("due"));
        builder.Label(done);
    }

    private static void EmitPrepareVisibility(INesCodeBuilder builder, NesTiledAnimationPlan plan, Portable2DNesRam.PackedCameraBlock scroll)
    {
        var flagBase = PreparedVisibilityBase(plan);
        if (plan.WrapsAcrossStream)
        {
            EmitLoadVisibleCameraRingColumnToScratch(builder, scroll);
        }

        for (var index = 0; index < plan.Runs.Count; index++)
        {
            var run = plan.Runs[index];
            var skip = builder.CreateLabel("nes_tiled_animation_visibility_skip");
            var next = builder.CreateLabel("nes_tiled_animation_visibility_next");
            var destinationY = checked(plan.StreamY + run.HardwareY);
            if (destinationY >= 0)
            {
                if (plan.WrapsAcrossStream)
                {
                    EmitComputeWrappedRunRingColumn(builder, plan, run, scroll, skip);
                    builder.TransferAToX();
                }
                else
                {
                    EmitJumpIfCameraOutsideX(builder, plan, run, scroll, skip);
                }

                if (destinationY < NesTarget.Capabilities.ScreenTiles.Height)
                {
                    // For a row inside the first screen, the lower camera bound is
                    // zero. A shared check keeps the true Y test without repeating
                    // its 16-bit comparison at every authored placement.
                    builder.LoadAImmediate((destinationY + 1) * 8);
                    builder.StoreAAbsolute(SelectedTilesBase);
                    builder.CallSubroutine(VisibleYLabel);
                    builder.JumpIf(0xF0, skip); // BEQ
                }
                else
                {
                    EmitJumpIfCameraOutside(
                        builder,
                        scroll.VisibleCameraYLow,
                        scroll.VisibleCameraYHigh,
                        destinationY * 8,
                        8,
                        NesTarget.Capabilities.ScreenPixels.Height,
                        skip);
                }

                if (plan.WrapsAcrossStream)
                {
                    builder.StoreXAbsolute(checked((ushort)(flagBase + index)));
                }
                else
                {
                    builder.LoadAImmediate(1);
                    builder.StoreAAbsolute(checked((ushort)(flagBase + index)));
                }

                builder.JumpAbsolute(next);
            }

            builder.Label(skip);
            builder.LoadAImmediate(plan.WrapsAcrossStream ? 0xFF : 0);
            builder.StoreAAbsolute(checked((ushort)(flagBase + index)));
            builder.Label(next);
        }
    }

    // Stores the visible camera's 64-column nametable ring column ((VisibleCameraX / 8) mod 64) in Runtime.IndexScratch.
    private static void EmitLoadVisibleCameraRingColumnToScratch(INesCodeBuilder builder, Portable2DNesRam.PackedCameraBlock scroll)
    {
        builder.LoadAAbsolute(scroll.VisibleCameraXHigh);
        builder.ShiftRightA();
        builder.LoadAAbsolute(scroll.VisibleCameraXLow);
        builder.RotateRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
    }

    // For a repeating scene whose width does not divide 64 (#4035): jumps to `outside` unless `run` intersects the
    // visible screen, else leaves A = its starting ring column (0..63). Expects Runtime.IndexScratch = visible camera
    // ring column. Clobbers A, X and Y.
    private static void EmitComputeWrappedRunRingColumn(
        INesCodeBuilder builder,
        NesTiledAnimationPlan plan,
        NesTiledAnimationRun run,
        Portable2DNesRam.PackedCameraBlock scroll,
        string outside)
    {
        var width = plan.MapWidth;
        var length = run.SubcellIndices.Count;
        var xEnd = plan.NameTableColumn(run) + length - 1;
        var dReady = builder.CreateLabel("nes_tiled_animation_wrapped_d_ready");
        var visible = builder.CreateLabel("nes_tiled_animation_wrapped_visible");

        if (width <= byte.MaxValue)
        {
            builder.LoadAImmediate(xEnd & 0xFF);
            builder.SetCarry();
            builder.SubtractAbsolute(scroll.VisibleCameraTileColumn);
            builder.BranchRelative(0xB0, dReady); // BCS: xEnd >= VisibleCameraTileColumn
            builder.ClearCarry();
            builder.AddImmediate(width);
            builder.Label(dReady);
        }
        else
        {
            builder.LoadAImmediate(xEnd & 0xFF);
            builder.SetCarry();
            builder.SubtractAbsolute(scroll.VisibleCameraTileColumn);
            builder.TransferAToX();
            builder.LoadAImmediate((xEnd >> 8) & 0xFF);
            builder.SubtractAbsolute(scroll.VisibleCameraTileColumnHigh);
            builder.BranchRelative(0xB0, dReady); // BCS: xEnd >= VisibleCameraTileColumn
            builder.TransferAToY();
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddImmediate(width & 0xFF);
            builder.TransferAToX();
            builder.TransferYToA();
            builder.AddImmediate((width >> 8) & 0xFF);
            builder.Label(dReady);
            builder.CompareImmediate(0);
            builder.JumpIf(0xD0, outside); // BNE: >= 256 columns past camera
            builder.TransferXToA();
        }

        // Visible iff d_end < 31 + length, or d_end == 31 + length with non-zero fine scroll.
        builder.CompareImmediate(checked((byte)(NesTarget.Capabilities.ScreenTiles.Width - 1 + length)));
        builder.BranchRelative(0x90, visible); // BCC: strictly inside 32-column screen
        builder.JumpIf(0xD0, outside);         // BNE: past partial column
        builder.TransferAToX();
        builder.LoadAAbsolute(scroll.VisibleCameraXLow);
        builder.AndImmediate(0x07);
        builder.JumpIf(0xF0, outside);         // BEQ: exact tile alignment, 33rd column not shown
        builder.TransferXToA();

        builder.Label(visible);
        if (length > 1)
        {
            builder.SetCarry();
            builder.SubtractImmediate(length - 1);
        }

        builder.ClearCarry();
        builder.AddZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.AndImmediate(NesHardwareGeometry.RingColumns - 1);
    }

    // Whether the camera's Y, a signed word, shows a row of the first screen, whose bottom in pixels the caller put in the
    // first selected tile: a camera at 0 or more while it stands above that bottom, and one above the scene (#3601) while
    // it stands below the row's top less the screen's height. A negative Y's low byte stands 256 past it, so its lower
    // bound's is the bottom plus 256 + 1 - 8 - the screen's height, which the routine subtracts from the low byte.
    private static void EmitVisibleYRoutine(INesCodeBuilder builder, Portable2DNesRam.PackedCameraBlock scroll)
    {
        var negativeLowerBound = 256 + 1 - 8 - NesTarget.Capabilities.ScreenPixels.Height;
        var outside = builder.CreateLabel("nes_tiled_animation_visible_y_outside");
        var visible = builder.CreateLabel("nes_tiled_animation_visible_y_visible");
        var negative = builder.CreateLabel("nes_tiled_animation_visible_y_negative");
        builder.Label(VisibleYLabel);
        builder.LoadAAbsolute(scroll.VisibleCameraYHigh);
        builder.BranchRelative(0xD0, negative); // BNE
        builder.LoadAAbsolute(scroll.VisibleCameraYLow);
        builder.CompareAbsolute(SelectedTilesBase);
        builder.BranchRelative(0xB0, outside); // BCS
        builder.Label(visible);
        builder.LoadAImmediate(1);
        builder.Return();
        builder.Label(negative);
        builder.CompareImmediate(0xFF);
        builder.BranchRelative(0xD0, outside); // BNE: at 256 or past, or more than 256 above
        builder.LoadAAbsolute(scroll.VisibleCameraYLow);
        builder.SetCarry();
        builder.SubtractImmediate(negativeLowerBound);
        builder.BranchRelative(0x90, outside); // BCC
        builder.CompareAbsolute(SelectedTilesBase);
        builder.BranchRelative(0xB0, visible); // BCS
        builder.Label(outside);
        builder.LoadAImmediate(0);
        builder.Return();
    }

    private static ushort PreparedVisibilityBase(NesTiledAnimationPlan plan) =>
        checked((ushort)(SelectedTilesBase
                          + LargestTile(plan)));

    /// <summary>
    /// Jumps to <paramref name="skip"/> unless the Tiled animation commits in this vertical blank: it is on and has a
    /// commit pending, or, for an animation that refreshes entering runs, a refresh alone is pending, whatever it is.
    /// </summary>
    internal void EmitJumpUnlessCommitOwnsTheBlank(bool refreshes, string skip)
    {
        if (refreshes)
        {
            var commit = builder.CreateLabel("nes_tiled_animation_commit_owns_blank");
            builder.LoadAAbsolute(PendingCommit);
            builder.JumpIf(0xF0, skip); // BEQ
            builder.CompareImmediate(RefreshRequest);
            builder.BranchRelative(0xF0, commit); // BEQ: a refresh alone commits the frame shown
            builder.LoadAAbsolute(Scalar("paused"));
            builder.JumpIf(0xD0, skip); // BNE
            builder.Label(commit);
            return;
        }

        builder.LoadAAbsolute(Scalar("paused"));
        builder.JumpIf(0xD0, skip); // BNE
        builder.LoadAAbsolute(PendingCommit);
        builder.JumpIf(0xF0, skip); // BEQ
    }

    private void EmitSelectBankedChrPage(INesCodeBuilder builder, NesTiledAnimationPlan plan, int world)
    {
        builder.LoadAImmediate(0);
        foreach (var definition in plan.Definitions)
        {
            var shifts = int.Log2(definition.Frames.Count);
            for (var shift = 0; shift < shifts; shift++)
            {
                builder.ShiftLeftA();
            }
            builder.ClearCarry();
            builder.AddAbsolute(FrameIndexAddress(definition.Id));
        }
        builder.TransferAToX();
        context.Hardware.EmitMmc3SelectBackgroundChrPageFromTable(BankedPagesLabel(world));
    }

    private static string BankedPagesLabel(int world) => $"nes_tiled_animation_{world}_banked_pages";

    private void EmitSelectCurrentTiles(INesCodeBuilder builder, NesTiledAnimationDefinition definition, int selectedTilesCapacity, int world)
    {
        var cellCount = definition.Frames[0].TileIds.Length;
        if (cellCount > selectedTilesCapacity)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                selectedTilesCapacity < SelectedTilesCapacity
                    ? $"NES Tiled animation {definition.Id} requires {cellCount} selected-tile bytes; a program that calls {WorldTileChanges.RuntimeWrites} at run time keeps their state in the last {SelectedTilesCapacity - selectedTilesCapacity} of the {SelectedTilesCapacity}, which leaves {selectedTilesCapacity}; animate a smaller tile."
                    : $"NES Tiled animation {definition.Id} requires {cellCount} selected-tile bytes, exceeding the runtime capacity of {SelectedTilesCapacity}.");
        }

        EmitFrameBaseIndexToX(builder, definition.Id, cellCount);
        for (var subcell = 0; subcell < cellCount; subcell++)
        {
            builder.LdaAbsoluteX(FrameTableLabel(world, definition.Id));
            builder.StoreAAbsolute(checked((ushort)(SelectedTilesBase + subcell)));
            if (subcell + 1 < cellCount)
            {
                builder.IncrementX();
            }
        }
    }

    private static void EmitRun(
        INesCodeBuilder builder,
        NesTiledAnimationPlan plan,
        NesTiledAnimationRun run,
        Portable2DNesRam.PackedCameraBlock? scroll,
        int? preparedRunIndex,
        IReadOnlyList<NesAnimatedCollectibleCell?>? collectibles,
        ushort? replacedCellBits)
    {
        var destinationHardwareY = checked(plan.StreamY + run.HardwareY);
        if (destinationHardwareY < 0)
        {
            return;
        }

        var skip = builder.CreateLabel("nes_tiled_animation_run_skip");
        var dynamicRing = scroll is not null && plan.WrapsAcrossStream;
        if (preparedRunIndex is { } index)
        {
            builder.LoadAAbsolute(checked((ushort)(PreparedVisibilityBase(plan) + index)));
            builder.JumpIf((byte)(dynamicRing ? 0x30 : 0xF0), skip); // BMI ($FF) for dynamic ring column, BEQ (0) otherwise
        }
        else if (dynamicRing)
        {
            throw new InternalCompilerError("Wrapped packed Tiled animations require prepared visibility.");
        }
        else if (scroll is { } shown)
        {
            EmitJumpIfCameraOutsideX(builder, plan, run, shown, skip);
            EmitJumpIfCameraOutside(
                builder,
                shown.VisibleCameraYLow,
                shown.VisibleCameraYHigh,
                destinationHardwareY * 8,
                8,
                NesTarget.Capabilities.ScreenPixels.Height,
                skip);
        }
        else if (!IntersectsInitialViewport(
                     plan.NameTableColumn(run),
                     destinationHardwareY,
                     run.SubcellIndices.Count,
                     1))
        {
            return;
        }

        var targetY = ((destinationHardwareY % 60) + 60) % 60;
        var baseAddress = PpuNameTableAddress(0, targetY);
        var baseHigh = baseAddress >> 8;
        var baseLow = baseAddress & 0xFF;
        if (dynamicRing)
        {
            // A = starting ring column (0..63); Y = base high byte (with bit 2 set for right nametable),
            // X = column within the nametable (0..31) when the run spans more than one cell.
            var leftNameTable = builder.CreateLabel("nes_tiled_animation_run_left_nt");
            builder.LoadYImmediate(baseHigh);
            builder.CompareImmediate(32);
            builder.BranchRelative(0x90, leftNameTable); // BCC
            builder.LoadYImmediate(baseHigh | 0x04);
            builder.Label(leftNameTable);
            builder.AndImmediate(0x1F);
            if (run.SubcellIndices.Count > 1)
            {
                builder.TransferAToX();
            }

            if (baseLow != 0)
            {
                builder.OrImmediate(baseLow);
            }

            builder.StoreYAbsolute(PpuAddress);
            builder.StoreAAbsolute(PpuAddress);
        }
        else
        {
            var targetX = plan.NameTableColumn(run) % 64;
            var address = PpuNameTableAddress(targetX, targetY);
            builder.LoadAImmediate(address >> 8);
            builder.StoreAAbsolute(PpuAddress);
            builder.LoadAImmediate(address & 0xFF);
            builder.StoreAAbsolute(PpuAddress);
        }

        for (var offset = 0; offset < run.SubcellIndices.Count; offset++)
        {
            if (dynamicRing && offset > 0)
            {
                // Cross from column 31 into column 0 of the opposite horizontal nametable (left <-> right).
                var sameNameTable = builder.CreateLabel("nes_tiled_animation_run_same_nt");
                builder.IncrementX();
                builder.CompareXImmediate(32);
                builder.BranchRelative(0xD0, sameNameTable); // BNE
                builder.TransferYToA();
                builder.XorImmediate(0x04);
                builder.StoreAAbsolute(PpuAddress);
                builder.LoadAImmediate(baseLow);
                builder.StoreAAbsolute(PpuAddress);
                builder.Label(sameNameTable);
            }

            var selected = checked((ushort)(SelectedTilesBase + run.SubcellIndices[offset]));
            if (collectibles?[offset] is { } collectible)
            {
                // A collected cell keeps its replacement (#1444).
                var live = builder.CreateLabel("nes_tiled_animation_collectible_live");
                var store = builder.CreateLabel("nes_tiled_animation_collectible_store");
                var bits = replacedCellBits ?? throw new InternalCompilerError("A Tiled animation draws a cell that can be replaced, and no extension keeps its bit.");
                builder.LoadAAbsolute(checked((ushort)(bits + collectible.StateByte)));
                builder.AndImmediate(collectible.Mask);
                builder.JumpIf(0xF0, live); // BEQ
                builder.LoadAImmediate(collectible.ReplacementTile);
                builder.JumpAbsolute(store);
                builder.Label(live);
                builder.LoadAAbsolute(selected);
                builder.Label(store);
            }
            else
            {
                builder.LoadAAbsolute(selected);
            }

            builder.StoreAAbsolute(PpuData);
        }

        if (scroll is not null)
        {
            builder.Label(skip);
        }
    }

    private static void EmitJumpIfCameraOutsideX(
        INesCodeBuilder builder,
        NesTiledAnimationPlan plan,
        NesTiledAnimationRun run,
        Portable2DNesRam.PackedCameraBlock scroll,
        string outside)
    {
        var placementStart = plan.NameTableColumn(run) * 8;
        var placementSize = run.SubcellIndices.Count * 8;
        if (plan.RepeatsInRing)
        {
            EmitJumpIfCameraOutsideRing(builder, placementStart, placementSize, scroll, outside);
            return;
        }

        EmitJumpIfCameraOutside(
            builder,
            scroll.VisibleCameraXLow,
            scroll.VisibleCameraXHigh,
            placementStart,
            placementSize,
            NesTarget.Capabilities.ScreenPixels.Width,
            outside);
    }

    // Jumps to `outside` unless VisibleCameraX (mod 512, the 64-column ring in pixels) shows a run at [placementStart,
    // placementStart + placementSize): ((VisibleCameraX - min) & 511) < 255 + placementSize, where 8 <= placementSize
    // <= 256 so the bound is always in 263..511 (high bit 1). Clobbers A and X.
    private static void EmitJumpIfCameraOutsideRing(
        INesCodeBuilder builder,
        int placementStart,
        int placementSize,
        Portable2DNesRam.PackedCameraBlock scroll,
        string outside)
    {
        var ringPixels = NesHardwareGeometry.RingColumns * 8;
        var min = (placementStart - (NesTarget.Capabilities.ScreenPixels.Width - 1)) & (ringPixels - 1);
        var span = NesTarget.Capabilities.ScreenPixels.Width - 1 + placementSize;
        var visible = builder.CreateLabel("nes_tiled_animation_ring_visible");
        builder.SetCarry();
        builder.LoadAAbsolute(scroll.VisibleCameraXLow);
        builder.SubtractImmediate(min & 0xFF);
        builder.TransferAToX();
        builder.LoadAAbsolute(scroll.VisibleCameraXHigh);
        builder.SubtractImmediate(min >> 8);
        builder.AndImmediate(0x01);
        builder.BranchRelative(0xF0, visible); // BEQ: offset < 256 < span
        builder.CompareXImmediate(span & 0xFF);
        builder.JumpIf(0xB0, outside); // BCS: offset >= span
        builder.Label(visible);
    }

    // Jumps to `outside` unless the camera, a signed word, stands where the viewport shows the placement: past its start
    // less the viewport, and before its end. A camera left of or above a scene smaller than the screen (#3612, #3601) is
    // negative, so the high bytes compare signed, their sign bits flipped.
    private static void EmitJumpIfCameraOutside(
        INesCodeBuilder builder,
        ushort cameraLow,
        ushort cameraHigh,
        int placementStart,
        int placementSize,
        int viewportSize,
        string outside)
    {
        var lowerPassed = builder.CreateLabel("nes_tiled_animation_lower_passed");
        var upperPassed = builder.CreateLabel("nes_tiled_animation_upper_passed");
        var minimum = placementStart - viewportSize + 1;
        var maximumExclusive = placementStart + placementSize;

        builder.LoadAAbsolute(cameraHigh);
        builder.XorImmediate(0x80);
        builder.CompareImmediate(((minimum >> 8) & 0xFF) ^ 0x80);
        builder.JumpIf(0x90, outside); // BCC
        builder.JumpIf(0xD0, lowerPassed); // BNE
        builder.LoadAAbsolute(cameraLow);
        builder.CompareImmediate(minimum & 0xFF);
        builder.JumpIf(0x90, outside); // BCC
        builder.Label(lowerPassed);

        builder.LoadAAbsolute(cameraHigh);
        builder.XorImmediate(0x80);
        builder.CompareImmediate(((maximumExclusive >> 8) & 0xFF) ^ 0x80);
        builder.JumpIf(0x90, upperPassed); // BCC
        builder.JumpIf(0xD0, outside); // BNE
        builder.LoadAAbsolute(cameraLow);
        builder.CompareImmediate(maximumExclusive & 0xFF);
        builder.JumpIf(0xB0, outside); // BCS
        builder.Label(upperPassed);
    }

    private static bool IntersectsInitialViewport(int x, int y, int width, int height) =>
        x < NesTarget.Capabilities.ScreenTiles.Width
        && y < NesTarget.Capabilities.ScreenTiles.Height
        && x + width > 0
        && y + height > 0;

    private static ushort PpuNameTableAddress(int x, int y)
    {
        var nameTable = (x / 32) + (y / 30) * 2;
        return checked((ushort)(0x2000 + nameTable * 0x400 + (y % 30) * 32 + x % 32));
    }

    private void EmitFrameTableIndexToX(INesCodeBuilder builder, NesTiledAnimationDefinition definition, ushort cellIndex)
    {
        var cellCount = definition.Frames[0].TileIds.Length;
        builder.LoadAAbsolute(cellIndex);
        builder.StoreAAbsolute(SelectedTilesBase);
        builder.LoadAAbsolute(FrameIndexAddress(definition.Id));
        for (var factor = 1; factor < cellCount; factor++)
        {
            builder.ClearCarry();
            builder.AddAbsolute(FrameIndexAddress(definition.Id));
        }
        builder.ClearCarry();
        builder.AddAbsolute(SelectedTilesBase);
        builder.TransferAToX();
    }

    private void EmitFrameBaseIndexToX(INesCodeBuilder builder, int definitionId, int cellCount)
    {
        builder.LoadAAbsolute(FrameIndexAddress(definitionId));
        for (var factor = 1; factor < cellCount; factor++)
        {
            builder.ClearCarry();
            builder.AddAbsolute(FrameIndexAddress(definitionId));
        }

        builder.TransferAToX();
    }

    private static string FrameTableLabel(int world, int slot) => $"nes_tiled_animation_{world}_{slot}_frames";
}
