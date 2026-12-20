namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkFrameBoundaryPlanTests
{
    [Fact]
    public void A_program_that_never_waits_publishes_no_scroll_and_charges_no_boundary_but_keeps_its_video_jobs()
    {
        var plan = Plan(waits: false, sprites: false, setsVBlankScroll: true, camera: true, tilemap: true, drain: true, animation: true, writesPalette: true);

        Assert.Equal(
            (false, false, false, false),
            (plan.WaitsForFrames, plan.PublishesVBlankScroll, plan.PublishesCameraScroll, plan.PublishesScroll));
        Assert.Empty(plan.VideoJobs);
        Assert.Empty(plan.MandatoryWork);
        // It does them where it asks for its video work, such as a camera application.
        Assert.Equal(
            Enum.GetValues<SdkFrameBoundaryJob>().ToHashSet(),
            plan.ProgramJobs.ToHashSet());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void A_waiting_program_publishes_one_scroll_that_vblank_scroll_set_and_the_camera_share(
        bool setsVBlankScroll, bool camera, bool publishesScroll)
    {
        var plan = Plan(waits: true, sprites: false, setsVBlankScroll: setsVBlankScroll, camera: camera);

        Assert.Equal(
            (true, setsVBlankScroll, camera, publishesScroll),
            (plan.WaitsForFrames, plan.PublishesVBlankScroll, plan.PublishesCameraScroll, plan.PublishesScroll));
    }

    [Theory]
    [InlineData(false, false, false, false, new SdkFrameBoundaryJob[0])]
    [InlineData(true, false, false, false, new[] { SdkFrameBoundaryJob.TilemapWrites })]
    [InlineData(false, true, false, false, new[] { SdkFrameBoundaryJob.TileChangeDrain })]
    [InlineData(false, false, true, false, new[] { SdkFrameBoundaryJob.TileAnimation })]
    [InlineData(false, false, false, true, new[] { SdkFrameBoundaryJob.CameraEdges })]
    [InlineData(
        true,
        true,
        true,
        true,
        new[] { SdkFrameBoundaryJob.TilemapWrites, SdkFrameBoundaryJob.TileChangeDrain, SdkFrameBoundaryJob.TileAnimation, SdkFrameBoundaryJob.CameraEdges })]
    public void A_waiting_program_does_the_video_jobs_it_has(
        bool tilemap, bool drain, bool animation, bool camera, SdkFrameBoundaryJob[] jobs)
    {
        var plan = Plan(waits: true, sprites: false, setsVBlankScroll: false, camera: camera, tilemap: tilemap, drain: drain, animation: animation);

        Assert.Equal(jobs.ToHashSet(), plan.VideoJobs.ToHashSet());
        Assert.Equal(jobs.ToHashSet(), plan.ProgramJobs.ToHashSet());
    }

    [Fact]
    public void Every_frame_charges_the_boundary_the_sprite_publication_and_the_packed_camera_commit()
    {
        var plan = Plan(waits: true, sprites: true, setsVBlankScroll: false, camera: true, packed: true);

        Assert.Equal(
            new[]
            {
                new SdkFrameWork(SdkCpuWorkContributorIds.FrameBoundaryActive, SdkCpuWorkWindowIds.VideoSafe),
                new SdkFrameWork(Portable2DCpuWork.SpriteDraw, SdkCpuWorkWindowIds.Frame),
                new SdkFrameWork(SdkCpuWorkContributorIds.SpritePublish, SdkCpuWorkWindowIds.VideoSafe),
                new SdkFrameWork(Portable2DCpuWork.CameraApply, SdkCpuWorkWindowIds.Frame),
                new SdkFrameWork(Portable2DCpuWork.WorldPrepare, SdkCpuWorkWindowIds.Frame),
                new SdkFrameWork(Portable2DCpuWork.WorldCommit, SdkCpuWorkWindowIds.VideoSafe),
            }.ToHashSet(),
            plan.MandatoryWork.ToHashSet());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Packed_scrolling_counts_completed_gameplay_steps(bool waits, bool packed, bool countsSteps)
    {
        var plan = Plan(waits: waits, sprites: false, setsVBlankScroll: false, camera: true, packed: packed);

        Assert.Equal(countsSteps, plan.CountsSteps);
    }

    private static SdkFrameBoundaryPlan Plan(
        bool waits,
        bool sprites,
        bool setsVBlankScroll,
        bool camera,
        bool packed = false,
        bool tilemap = false,
        bool drain = false,
        bool animation = false,
        bool writesPalette = false) =>
        SdkFrameBoundaryPlan.Create(
            new SdkFrameBoundaryProgram
            {
                WaitsForFrames = waits,
                DrawsSprites = sprites,
                SetsVBlankScroll = setsVBlankScroll,
                UsesCamera = camera,
                WritesTilemapAtRunTime = tilemap,
                DrainsTileChanges = drain,
                AnimatesTiles = animation,
                WritesPalette = writesPalette,
            },
            new SdkFrameBoundaryTarget { UsesPackedCameraRuntime = packed });
}
