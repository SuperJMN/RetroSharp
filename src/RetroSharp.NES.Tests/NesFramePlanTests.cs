namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class NesFramePlanTests
{
    [Fact]
    public void Packed_retained_profile_declares_dma_publication_and_video_safe_world_commit()
    {
        var plan = NesFramePlan.Create(
            "nes-mmc3-tvrom-v1",
            hasFrameBoundary: true,
            retainedOamByteCount: 240,
            usesPackedColumns: true,
            useSequentialOamPublication: false,
            useFourScreenNametables: true,
            work: new NesVBlankWork { ContributorId = Portable2DCpuWork.WorldCommit });

        Assert.Equal("nes-mmc3-tvrom-v1", plan.CartridgeProfile);
        Assert.True(plan.PublishesOam);
        Assert.Equal(240, plan.RetainedOamByteCount);
        Assert.False(plan.UseSequentialOamPublication);
        Assert.Equal(NesFramePlan.OamDmaCycles, plan.RetainedOamPublicationCycles);
        Assert.Equal(
            [
                (SdkCpuWorkWindowIds.Frame, 29_780L),
                (SdkCpuWorkWindowIds.VideoSafe, 2_273L),
            ],
            plan.Windows.Select(window => (window.Id, window.Capacity)));
        var report = new NesPhysicalFrameScheduler(new PrgBuilder(), plan).CreateCpuWorkReport();
        var safe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Contains(safe.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.Contains(safe.Unknowns, work => work.Id == Portable2DCpuWork.WorldCommit);
    }

    [Fact]
    public void Every_static_band_stages_its_column_attributes_within_an_edge_slot()
    {
        // A static band holds at most 60 rows from any stream row of the four nametables; its column's
        // attribute bytes follow the 60 tile bytes in the edge slot, so the slot must hold the most
        // attribute groups any such band touches. A 40-row band from row 3 touches twelve (#1615), a 60-row one sixteen (#2289).
        var bands =
            from start in Enumerable.Range(0, NesPackedCameraRuntime.FourScreenRows)
            from length in Enumerable.Range(1, NesPackedCameraRuntime.MaximumColumnPayloadLength)
            where start + length <= NesPackedCameraRuntime.FourScreenRows
            select new NesPackedColumnCommit(start, length);
        var most = bands.Max(band => band.AttributeCount);

        Assert.Equal(12, new NesPackedColumnCommit(3, 40).AttributeCount);
        Assert.Equal(16, new NesPackedColumnCommit(0, 60).AttributeCount);
        Assert.Equal(most, NesPackedCameraRuntime.MaximumAttributeBytes);
        Assert.Equal(
            NesPackedCameraRuntime.MaximumColumnPayloadLength + most,
            NesPackedCameraBudget.EdgeSlotBytes);
    }

    [Fact]
    public void Legacy_sequential_publication_rejects_an_oam_prefix_outside_the_accepted_window_profile()
    {
        var exception = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => NesFramePlan.Create(
                "nes-mmc3-tvrom-v1",
                hasFrameBoundary: true,
                retainedOamByteCount: 156,
                usesPackedColumns: true,
                useSequentialOamPublication: true,
                useFourScreenNametables: true),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);

        Assert.Contains("Legacy sequential NES retained OAM publication", exception.Message, StringComparison.Ordinal);
        Assert.Contains("at most 38 hardware sprites", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cpu_work_projection_uses_the_selected_plan_windows()
    {
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 4,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);

        var report = new NesPhysicalFrameScheduler(new PrgBuilder(), plan).CreateCpuWorkReport();

        Assert.Equal(
            plan.Windows.Select(window => window.Id),
            report.Windows.Select(window => window.Id));
        var videoSafe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Equal(2_273, videoSafe.Capacity);
        Assert.Equal(plan.VideoSafeCycleCost(null), videoSafe.KnownUpper);
        Assert.Equal(SdkCpuWorkStatuses.Fits, videoSafe.Status);
        Assert.DoesNotContain(videoSafe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.DoesNotContain(videoSafe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.UserDynamicLoop);
    }

    // A frame's fixed video-safe work under an OAM DMA: the NMI entry reserve, the frame boundary's
    // bookkeeping and the DMA.
    private const long FixedWithDma = NesFramePlan.NmiEntryReserveCycles + 64 + NesFramePlan.OamDmaCycles;

    private const long Drain = 320;

    private static readonly NesPackedColumnCommit StaticBand = new(0, 30);

    private static NesFramePlan StaticBandPlan(long animation, int retainedOamBytes = 240, bool sequentialOam = false, long drain = 0) =>
        NesFramePlan.Create(
            "nes-mmc3-tvrom-v1",
            hasFrameBoundary: true,
            retainedOamByteCount: retainedOamBytes,
            usesPackedColumns: true,
            useSequentialOamPublication: sequentialOam,
            useFourScreenNametables: false,
            work: new NesVBlankWork { UploadCycles = animation, DrainCycles = drain });

    /// <summary>
    /// A static band's frame (ADR 0015, migration step 5) gives the window beside its fixed work to
    /// the Tiled animation commit, the collectible queue's drain or up to two columns, and to one
    /// column beside the animation or the drain; the model holds the costliest of every combination
    /// the frame can take. Where all fit, all are allowed.
    /// </summary>
    [Fact]
    public void A_static_band_frame_is_modelled_by_its_costliest_combination()
    {
        var plan = StaticBandPlan(animation: 81, drain: Drain);
        var one = NesFramePlan.PackedColumnsCommitCycles(StaticBand, 1);
        var two = NesFramePlan.PackedColumnsCommitCycles(StaticBand, 2);

        Assert.Equal(new NesVideoSafeSharing(ColumnBesideUpload: true, ColumnBesideDrain: true, TwoColumns: true), plan.VideoSafeSharing(StaticBand));
        Assert.Equal(
            [81, Drain, one, 81 + one, Drain + one, two],
            plan.VideoSafeAlternatives(StaticBand).Select(work => work.Cycles));
        Assert.Equal(FixedWithDma + new[] { 81 + one, Drain + one, two }.Max(), plan.VideoSafeCycleCost(StaticBand));
        Assert.Equal(NesFramePlan.StaticColumnCommitCycles(StaticBand), two - one);

        // The second column and every pair fit beside 240 retained OAM bytes: the vertical blank with the most work
        // stays inside the window.
        Assert.True(plan.VideoSafeCycleCost(StaticBand) <= plan.VideoSafeCycleLimit);
        plan.RequireVideoSafeBudget(StaticBand, "a 30-row static band");
    }

    /// <summary>
    /// A pair or the second column that does not fit the window is never allowed, so the model leaves it out
    /// and the program still builds: an animation commit too large to share the window with a column, a drain
    /// too large to, and two columns beside a sequential OAM publication of 120 bytes.
    /// </summary>
    [Fact]
    public void A_static_band_frame_allows_no_pair_and_no_second_column_that_does_not_fit()
    {
        var one = NesFramePlan.PackedColumnsCommitCycles(StaticBand, 1);
        var two = NesFramePlan.PackedColumnsCommitCycles(StaticBand, 2);
        var room = NesFramePlan.NtscCpuCyclesPerVideoSafeWindow - FixedWithDma;

        var animation = room - one + 1;
        var animated = StaticBandPlan(animation, drain: Drain);
        Assert.Equal(new NesVideoSafeSharing(ColumnBesideUpload: false, ColumnBesideDrain: true, TwoColumns: true), animated.VideoSafeSharing(StaticBand));
        Assert.DoesNotContain(animated.VideoSafeAlternatives(StaticBand), work => work.Cycles == animation + one);
        Assert.Equal(FixedWithDma + new[] { animation, Drain + one, two }.Max(), animated.VideoSafeCycleCost(StaticBand));
        animated.RequireVideoSafeBudget(StaticBand, "a 30-row static band beside a large animation commit");

        var largeDrain = room - one + 1;
        var draining = StaticBandPlan(animation: 0, drain: largeDrain);
        Assert.Equal(new NesVideoSafeSharing(ColumnBesideUpload: false, ColumnBesideDrain: false, TwoColumns: true), draining.VideoSafeSharing(StaticBand));
        Assert.DoesNotContain(draining.VideoSafeAlternatives(StaticBand), work => work.Cycles == largeDrain + one);
        Assert.Equal(FixedWithDma + Math.Max(largeDrain, two), draining.VideoSafeCycleCost(StaticBand));

        var sequential = StaticBandPlan(animation: 0, retainedOamBytes: 120, sequentialOam: true);
        var fixedSequential = NesFramePlan.NmiEntryReserveCycles + 64 + sequential.RetainedOamPublicationCycles;
        Assert.True(
            fixedSequential + one <= sequential.VideoSafeCycleLimit
            && fixedSequential + NesFramePlan.PackedColumnsCommitCycles(StaticBand, 2) > sequential.VideoSafeCycleLimit,
            "The sequential publication no longer leaves room for one column and not two; the case does not exercise the second column's check.");
        Assert.False(sequential.VideoSafeSharing(StaticBand).TwoColumns);
        Assert.Equal(fixedSequential + one, sequential.VideoSafeCycleCost(StaticBand));
        sequential.RequireVideoSafeBudget(StaticBand, "a 30-row static band beside a sequential OAM publication");
    }

    /// <summary>
    /// What a frame must fit on its own, such as the animation commit, is still refused when it does not fit the
    /// window; the pairs never refuse a program. A static band's column always fits beside the fixed work.
    /// </summary>
    [Fact]
    public void A_frame_whose_animation_alone_overruns_the_window_is_refused()
    {
        var room = NesFramePlan.NtscCpuCyclesPerVideoSafeWindow - FixedWithDma;
        var error = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => StaticBandPlan(animation: room + 1),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Contains($"costs up to {FixedWithDma + room + 1} CPU cycles", error.Message, StringComparison.Ordinal);
    }
}
