namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

internal sealed record NesPhysicalFrameWindow(string Id, long Capacity);

/// <summary>The hardware queues selected by reachable work and the physical bounds of one NTSC frame.</summary>
internal sealed record NesFramePlan(
    string CartridgeProfile,
    bool UseFourScreenNametables,
    bool WaitsForFrames,
    int RetainedOamByteCount,
    bool UsesPackedColumns,
    bool UseSequentialOamPublication,
    NesVBlankWork Work,
    IReadOnlyList<NesPhysicalFrameWindow> Windows)
{
    internal bool PublishesOam => WaitsForFrames && RetainedOamByteCount > 0;
    internal bool PublishesVBlankScroll { get; init; }
    internal bool DrainsCells { get; init; }
    internal bool UploadsPalette { get; init; }
    private long UploadCycles => Work.UploadCycles;

    internal const long NtscCpuCyclesPerFrame = 29_780;
    internal const long NtscCpuCyclesPerVideoSafeWindow = 2_273;
    private const int MaximumSequentialOamBytes = 152;

    /// <summary>
    /// CPU cycles that elapse between the start of hardware VBlank and the first video-safe store
    /// a frame is able to perform: NMI dispatch, the frame-pending handshake, the
    /// <c>$2002</c> recheck and the publication-state store.
    /// </summary>
    /// <remarks>
    /// Measured with <c>NesTestCpu</c> on every shipping NES sample that drives a packed camera:
    /// entry latency on non-committing frames lands between 184 and 186 cycles. 192 is the
    /// documented upper bound. It is reserved, never spent, so a program that exactly meets the
    /// remaining budget still starts writing inside VBlank.
    /// </remarks>
    internal const long NmiEntryReserveCycles = 192;

    // Frame-boundary bookkeeping performed inside the video-safe window on every frame:
    // frame counter, pending-flag clears and the tail that re-arms the handshake.
    private const long FrameBoundaryOverheadCycles = 64;

    // The unrolled commit of a static column band (ADR 0015, migration step 5), one coefficient per
    // emitted shape of NesPackedCameraRuntimeEmitter.EmitCommitStaticColumns. The main thread selects
    // and validates the slots before the frame wait, so the vertical blank pays, once, the call, the
    // ready test, the latch reset and the pending-axis clear, and per column its slot registers and
    // call, the address decode from the slot's target, two PPUCTRL writes and the Released store.
    private const long StaticColumnsBlankCycles = 48;
    private const long StaticColumnOverheadCycles = 76;
    private const long StaticColumnPpuAddressPairCycles = 16;
    private const long StaticColumnTileWriteCycles = 8;
    private const long StaticColumnAttributeSelectCycles = 7;
    private const long StaticColumnAttributeWriteCycles = 21;

    // The columns a static band's vertical blank commits at most, when they fit the window beside
    // its other work.
    internal const int MaximumStaticColumnsPerVerticalBlank = 2;

    // $4014 sprite DMA: 513 cycles plus the store that starts it, rounded up for the odd-cycle
    // alignment penalty.
    internal const long OamDmaCycles = 514;

    private const string VideoSafeBudgetCalibration = "NesFramePlan.VideoSafeBudget/v2";

    internal long VideoSafeCycleLimit =>
        Windows.Single(window => window.Id == SdkCpuWorkWindowIds.VideoSafe).Capacity;

    /// <summary>
    /// Upper bound on the CPU cycles this frame spends inside the hardware VBlank window: the NMI
    /// entry reserve, frame-boundary bookkeeping and the retained-OAM publication every frame
    /// pays, and the costliest work the frame can give the rest of the window
    /// (<see cref="VideoSafeAlternatives"/>): the packed background columns, the tile upload
    /// commit or the name-table queue's drain.
    /// </summary>
    internal long VideoSafeCycleCost(NesPackedColumnCommit? columnCommit, long? uploadColumnCycles = null) =>
        FixedVideoSafeCycles + VideoSafeAlternatives(columnCommit, uploadColumnCycles).Select(work => work.Cycles).DefaultIfEmpty(0).Max();

    /// <summary>What the changes of scroll down the picture add to every vertical blank (<see cref="NesScrollSchedule.VideoSafeCycles"/>, #1226); 0 without one.</summary>
    internal long ScrollSplitCycles { get; init; }

    // What every frame pays inside the window, whatever else it does: with run-time tilemap_set, the drain of its
    // full queue (#1806); with vblank_palette_write, the upload of the palette (#4825); with a split, its arming (#1226);
    // with the background's page, the hold that turns rendering on again (#3747).
    // Shown-scroll write when vblank_scroll_set publishes without a camera: LDA $2002 (4) + 3*(LDA abs 4 + STA abs 4),
    // plus LDA zp (3) + BEQ (3) + JMP (3) = 9 cycles when a spare background page can override it.
    private const long VBlankScrollPublicationCycles = 28;
    private const long VBlankScrollPageCheckCycles = 9;

    private long FixedVideoSafeCycles =>
        NmiEntryReserveCycles + FrameBoundaryOverheadCycles + RetainedOamPublicationCycles + ScrollSplitCycles
        + (PublishesVBlankScroll && !Work.WritesScroll
            ? VBlankScrollPublicationCycles + (Work.ReleasesRendering ? VBlankScrollPageCheckCycles : 0)
            : 0)
        + (Work.ReleasesRendering ? NesSdkOperationLowerer.RenderingHoldReleaseCycles : 0)
        + (DrainsCells ? NesSdkOperationLowerer.TilemapDrainCycles : 0)
        + (UploadsPalette ? NesSdkOperationLowerer.PaletteUploadJobCycles : 0);

    /// <summary>
    /// What a frame can do with the window beside its fixed work. A static band's frame
    /// (ADR 0015, migration step 5) commits the animation, the drain, or up to
    /// <see cref="MaximumStaticColumnsPerVerticalBlank"/> columns, and one column beside the
    /// animation or the drain; each pair and the second column only where
    /// <see cref="VideoSafeSharing"/> proves it fits, which the frame boundary's emitter follows.
    /// </summary>
    internal IReadOnlyList<(string Work, long Cycles)> VideoSafeAlternatives(NesPackedColumnCommit? columnCommit, long? uploadColumnCycles = null)
    {
        var alternatives = new List<(string Work, long Cycles)>();
        if (UploadCycles > 0)
        {
            alternatives.Add(("one pattern or nametable upload", UploadCycles));
        }

        if (Work.DrainCycles > 0)
        {
            alternatives.Add(("the name-table queue's drain", Work.DrainCycles));
        }

        if (Work.Column is { } band)
        {
            var cycles = uploadColumnCycles
                         ?? throw new InternalCompilerError("The band's column cycle cost was not configured before querying video-safe alternatives.");
            alternatives.Add((band.Work, cycles));
        }

        if (columnCommit is not { } commit)
        {
            return alternatives;
        }

        var one = PackedColumnsCommitCycles(commit, 1);
        alternatives.Add(("one packed background column commit", one));

        var sharing = VideoSafeSharing(commit);
        if (sharing.ColumnBesideUpload)
        {
            alternatives.Add(("one pattern or nametable upload and one packed background column commit", UploadCycles + one));
        }

        if (sharing.ColumnBesideDrain)
        {
            alternatives.Add(("the name-table queue's drain and one packed background column commit", Work.DrainCycles + one));
        }

        if (sharing.TwoColumns)
        {
            alternatives.Add(("two packed background column commits", PackedColumnsCommitCycles(commit, MaximumStaticColumnsPerVerticalBlank)));
        }

        return alternatives;
    }

    /// <summary>
    /// Which optional work a static band's frame adds beside its main work (ADR 0015, migration
    /// step 5): a column beside the pattern or nametable upload, a column beside the collectible queue's
    /// drain, a second column. Each only when it fits the window
    /// with the frame's fixed work.
    /// </summary>
    internal NesVideoSafeSharing VideoSafeSharing(NesPackedColumnCommit columnCommit)
    {
        var one = PackedColumnsCommitCycles(columnCommit, 1);
        bool Fits(long work) => FixedVideoSafeCycles + work <= VideoSafeCycleLimit;
        return new NesVideoSafeSharing(
            UploadCycles > 0 && Fits(UploadCycles + one),
            Work.DrainCycles > 0 && Fits(Work.DrainCycles + one),
            Fits(PackedColumnsCommitCycles(columnCommit, MaximumStaticColumnsPerVerticalBlank)));
    }

    internal long RetainedOamPublicationCycles => PublishesOam
        ? UseSequentialOamPublication
            ? SequentialOamPublicationCycles
            : OamDmaCycles
        : 0;

    // Mirrors NesOamPublicationSchedule's straight-line shape: one reset pair plus two stores per
    // retained byte. The schedule itself is scheduler-owned, so the coefficient is restated here
    // and pinned by NesFramePlanTests.
    private long SequentialOamPublicationCycles => checked(RetainedOamByteCount * 8L + 6L);

    /// <summary>
    /// Rejects a configuration whose per-frame video-safe work cannot complete inside VBlank.
    /// Without this the compiler emits the overrun silently and the tail of the commit lands on
    /// rendered scanlines as visible corruption.
    /// </summary>
    internal void RequireVideoSafeBudget(NesPackedColumnCommit? columnCommit, string configurationDescription)
    {
        // A frame must fit a column, an upload and a drain each on its own; the pairs and the second column
        // are added only where they fit (VideoSafeSharing), so they never reject a program.
        RequireVideoSafeBudget(
            columnCommit is { } column ? PackedColumnsCommitCycles(column, 1) : 0,
            columnCommit is { } commit
                ? $"{commit.Length} column tiles plus {commit.AttributeCount} attribute bytes"
                : "no background column commit",
            configurationDescription);
    }

    /// <summary>
    /// Rejects a band whose column, costing <paramref name="cycles"/>, does not fit the window beside the frame's
    /// fixed work, naming the column, the retained sprites' publication, and what makes each cheaper (#4047).
    /// </summary>
    internal void RequireColumnUploadBudget(long cycles)
    {
        if (Work.Column is not { } band) return;
        var cost = FixedVideoSafeCycles + cycles;
        if (cost <= VideoSafeCycleLimit) return;

        var parts = new List<string> { $"On the NES {band.Work} takes up to {cycles}" };
        var remedies = new List<string> { band.Remedy };
        if (PublishesOam)
        {
            parts.Add($"publishing {RetainedOamByteCount / 4} retained hardware sprites {RetainedOamPublicationCycles}");
            remedies.Add("retain fewer sprites");
        }

        throw Diagnostics.Error(
            band.At,
            DiagnosticCodes.TargetConstructUnsupported,
            $"{string.Join(", ", parts)} CPU cycles of the NTSC video-safe window per frame; with the frame boundary that is up to {cost}, but only {VideoSafeCycleLimit} are available. "
            + $"To fit, {string.Join(" or ", remedies)}.");
    }

    /// <summary>
    /// Rejects a camera over a world kept whole in ROM whose column commit, with the frame's fixed work,
    /// cannot complete inside VBlank (#1579). Its frame commits the column or the tile upload, not both.
    /// </summary>
    internal void RequireVideoSafeBudget(long columnCycles, int rows, int attributeRows, string configurationDescription) =>
        RequireVideoSafeBudget(
            columnCycles,
            attributeRows > 0
                ? $"{rows} column tiles plus {attributeRows} attribute bytes"
                : $"{rows} column tiles",
            configurationDescription);

    /// <summary>
    /// Upper bound on the CPU cycles a frame of a camera over a world kept whole in ROM spends inside the
    /// hardware VBlank window: the frame's fixed work and its most expensive column commit, upload or drain.
    /// </summary>
    internal long VideoSafeCycleCost(long rawColumnCommitCycles) =>
        FixedVideoSafeCycles + Math.Max(rawColumnCommitCycles, Math.Max(UploadCycles, Work.DrainCycles));

    private void RequireVideoSafeBudget(long columnCycles, string columnShape, string configurationDescription)
    {
        var cost = VideoSafeCycleCost(columnCycles);
        var limit = VideoSafeCycleLimit;
        if (cost <= limit)
        {
            return;
        }

        var shape = columnShape;
        if (UploadCycles > 0)
        {
            shape += $" or a pattern or nametable upload costing up to {UploadCycles} cycles";
        }
        if (Work.DrainCycles > 0)
        {
            if (Work.DrainCycles > Math.Max(columnCycles, UploadCycles) && Work.DrainOverrun is { } overrun)
            {
                throw overrun(new NesWindowCost(cost, limit, RetainedOamByteCount, RetainedOamPublicationCycles));
            }

            shape += $" or a queue drain costing up to {Work.DrainCycles} cycles";
        }

        var sprites = PublishesOam
            ? $"{RetainedOamByteCount} retained OAM bytes ({RetainedOamByteCount / 4} hardware sprites)"
            : "no retained sprites";
        var colors = UploadsPalette
            ? $" and the vblank_palette_write upload costing up to {NesSdkOperationLowerer.PaletteUploadJobCycles} cycles"
            : "";
        throw Diagnostics.Error(
            SourceSpan.Program,
            DiagnosticCodes.TargetCapacityExceeded,
            $"{configurationDescription} does not fit the NTSC video-safe window: publishing {shape} " +
            $"together with {sprites}{colors} costs up to {cost} CPU cycles per frame, but only {limit} are " +
            $"available (of which {NmiEntryReserveCycles} are reserved for NMI entry). Reduce the streamed band height, upload size, or the number of retained sprites.");
    }

    /// <summary>
    /// What one vertical blank spends committing <paramref name="columns"/> packed background
    /// columns: the static band's unrolled commit pays its share of the blank once and each column's
    /// writes.
    /// </summary>
    internal static long PackedColumnsCommitCycles(NesPackedColumnCommit commit, int columns)
    {
        if (columns is < 1 or > MaximumStaticColumnsPerVerticalBlank)
        {
            throw new InternalCompilerError($"A static band commits one or two columns a vertical blank, not {columns}.");
        }

        return StaticColumnsBlankCycles + columns * StaticColumnCommitCycles(commit);
    }

    /// <summary>One static-band column's own share of an unrolled commit: its slot, its address decode and its writes.</summary>
    internal static long StaticColumnCommitCycles(NesPackedColumnCommit commit) =>
        StaticColumnOverheadCycles
        + commit.TileRuns.Count() * StaticColumnPpuAddressPairCycles
        + commit.Length * StaticColumnTileWriteCycles
        + StaticColumnAttributeCycles(commit);

    /// <summary>
    /// A static-band column's attribute bytes, as its commit writes them.
    /// </summary>
    internal static long StaticColumnAttributeCycles(NesPackedColumnCommit commit)
    {
        var groups = commit.AttributeGroups.ToArray();
        var nameTableSelects = groups
            .Select(group => group.Row / NesHardwareGeometry.NameTableRows)
            .Aggregate((Count: 0, Previous: -1), (state, half) =>
                half == state.Previous ? state : (state.Count + 1, half))
            .Count;
        return nameTableSelects * StaticColumnAttributeSelectCycles + groups.Length * StaticColumnAttributeWriteCycles;
    }

    internal static NesFramePlan Create(
        NesVideoProgram program,
        NesCartridgeLayout layout,
        bool usesPackedColumns,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(layout);

        return Create(
            program,
            layout.EmitMmc3Foundation ? "nes-mmc3-tvrom-v1" : "nes-mapper-0-current",
            layout.UseFourScreenNametables,
            usesPackedColumns,
            useSequentialOamPublication: false,
            machineExtensions);
    }

    internal static NesFramePlan Create(
        NesVideoProgram program,
        string cartridgeProfile,
        bool useFourScreenNametables,
        bool usesPackedColumns,
        bool useSequentialOamPublication,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        var extensions = machineExtensions ?? program.MachineExtensions;
        var setup = new NesVBlankSetup(program.WaitsForFrames, usesPackedColumns, program.WritesCellPalettes,
            program.WritesSpriteEntries, program.SetsVBlankScroll, program.WritesPalette);
        var work = extensions.SelectSingleOrDefault(extension => extension.PlanVBlank(setup), "NES VBlank transfers") ?? new();
        return Create(
            cartridgeProfile,
            program.WaitsForFrames,
            program.WritesSpriteEntries ? 256 : work.OamBytes,
            usesPackedColumns,
            useSequentialOamPublication,
            useFourScreenNametables,
            work,
            program.ScrollSchedule?.VideoSafeCycles ?? 0,
            program.SetsVBlankScroll,
            program.CellWrites.IsUsed,
            program.WritesPalette);
    }

    internal static NesFramePlan Create(
        string cartridgeProfile,
        bool hasFrameBoundary,
        int retainedOamByteCount,
        bool usesPackedColumns,
        bool useSequentialOamPublication,
        bool useFourScreenNametables,
        NesVBlankWork? work = null,
        long scrollSplitCycles = 0,
        bool setsScroll = false,
        bool writesCells = false,
        bool writesPalette = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartridgeProfile);
        if (retainedOamByteCount is < 0 or > 256)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retainedOamByteCount),
                retainedOamByteCount,
                "Retained OAM byte count must be between 0 and 256.");
        }

        work ??= new();
        ArgumentOutOfRangeException.ThrowIfNegative(work.UploadCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(work.DrainCycles);

        if (useSequentialOamPublication && retainedOamByteCount > MaximumSequentialOamBytes)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                "Legacy sequential NES retained OAM publication supports at most 38 hardware sprites within the current VBlank budget.");
        }

        var frame = new NesFramePlan(
            cartridgeProfile,
            useFourScreenNametables,
            hasFrameBoundary,
            retainedOamByteCount,
            usesPackedColumns,
            useSequentialOamPublication,
            work,
            [
                new NesPhysicalFrameWindow(SdkCpuWorkWindowIds.Frame, NtscCpuCyclesPerFrame),
                new NesPhysicalFrameWindow(SdkCpuWorkWindowIds.VideoSafe, NtscCpuCyclesPerVideoSafeWindow),
            ])
        {
            ScrollSplitCycles = scrollSplitCycles,
            PublishesVBlankScroll = hasFrameBoundary && setsScroll,
            DrainsCells = hasFrameBoundary && writesCells,
            UploadsPalette = hasFrameBoundary && writesPalette,
        };
        // A program with no packed camera still shares VBlank between the frame boundary and the
        // retained-OAM publication, so the floor of the joint budget is checked here.
        frame.RequireVideoSafeBudget(null, $"NES {cartridgeProfile} frame plan");
        return frame;
    }

    internal SdkCpuWorkReport ProjectCpuWork(SdkCpuWorkReport wholeFrame, NesPackedColumnCommit? videoSafeColumnCommit = null, long? uploadColumnCycles = null)
    {
        ArgumentNullException.ThrowIfNull(wholeFrame);
        if (wholeFrame.Target != "nes" || wholeFrame.Profile != CartridgeProfile)
        {
            throw new InternalCompilerError($"NES frame plan '{CartridgeProfile}' cannot project {wholeFrame.Target}/{wholeFrame.Profile} CPU work.");
        }

        var safe = Windows.Single(window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        return wholeFrame with
        {
            Windows =
            [
                SdkCpuWorkWindowReport.Create(SdkCpuWorkWindowIds.Frame, NtscCpuCyclesPerFrame, wholeFrame.Contributors, wholeFrame.Unknowns),
                ProjectVideoSafeWindow(safe, videoSafeColumnCommit, uploadColumnCycles),
            ],
        };
    }

    private SdkCpuWorkWindowReport ProjectVideoSafeWindow(NesPhysicalFrameWindow window, NesPackedColumnCommit? columnCommit, long? uploadColumnCycles)
    {
        var boundaryCycles = FixedVideoSafeCycles - RetainedOamPublicationCycles;
        var contributors = new List<SdkCpuWorkContributor>
        {
            SdkCpuWorkContributor.Create(
                SdkCpuWorkContributorIds.FrameBoundaryActive,
                SdkCpuWorkContributorCategories.TargetRuntime,
                DrainsCells
                    ? "NMI entry reserve, frame-boundary bookkeeping and the run-time cell queue's drain"
                    : "NMI entry reserve and frame-boundary bookkeeping",
                count: 1,
                unitLower: boundaryCycles,
                unitUpper: boundaryCycles,
                calibration: VideoSafeBudgetCalibration),
        };

        var unknowns = new List<SdkCpuWorkUnknown>();
        var alternatives = VideoSafeAlternatives(columnCommit, uploadColumnCycles);
        if (alternatives.Count > 0)
        {
            // The costliest work a frame gives the window beside its fixed work.
            var costliest = alternatives.MaxBy(work => work.Cycles);
            contributors.Add(SdkCpuWorkContributor.Create(
                Work.ContributorId,
                SdkCpuWorkContributorCategories.TargetRuntime,
                costliest.Work,
                count: 1,
                unitLower: costliest.Cycles,
                unitUpper: costliest.Cycles,
                calibration: VideoSafeBudgetCalibration));
        }
        else if (UsesPackedColumns)
        {
            unknowns.Add(new SdkCpuWorkUnknown(
                Work.ContributorId,
                "Packed column commit shape was not configured when this projection was made."));
        }

        var retainedOamCycles = RetainedOamPublicationCycles;
        if (retainedOamCycles > 0)
        {
            contributors.Add(SdkCpuWorkContributor.Create(
                SdkCpuWorkContributorIds.SpritePublish,
                SdkCpuWorkContributorCategories.TargetRuntime,
                "one retained OAM publication boundary",
                count: 1,
                unitLower: retainedOamCycles,
                unitUpper: retainedOamCycles,
                calibration: VideoSafeBudgetCalibration));
        }

        return SdkCpuWorkWindowReport.Create(window.Id, window.Capacity, contributors, unknowns);
    }
}
