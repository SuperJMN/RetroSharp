namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class NesPhysicalFrameSchedulerTests
{
    // Clears the NMI's frame flag, then polls it until the next NMI sets it.
    internal static byte[] FreshSignalWait { get; } =
    [
        0xA9, 0x00,
        0x8D, unchecked((byte)NesRuntimeMemoryLayout.Interrupts.FramePending), (byte)(NesRuntimeMemoryLayout.Interrupts.FramePending >> 8),
        0xAD, unchecked((byte)NesRuntimeMemoryLayout.Interrupts.FramePending), (byte)(NesRuntimeMemoryLayout.Interrupts.FramePending >> 8),
        0xF0, 0xFB,
    ];

    [Fact]
    public void Mapper_zero_gameplay_boundary_waits_for_a_fresh_nmi_without_reading_ppustatus()
    {
        var builder = new PrgBuilder();
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var scheduler = new NesPhysicalFrameScheduler(builder, plan);

        scheduler.EmitFrameBoundary();

        var bytes = builder.Build();
        Assert.True(ContainsSequence(bytes, FreshSignalWait));
        Assert.False(ContainsSequence(bytes, [0x2C, 0x02, 0x20]),
            "Reading PPUSTATUS at the VBlank edge can suppress the event being awaited.");
    }

    [Fact]
    public void Packed_gameplay_boundary_publishes_oam_after_a_fresh_nmi_without_polling_ppustatus()
    {
        var builder = new PrgBuilder();
        var plan = NesFramePlan.Create(
            "nes-mmc3-tvrom-v1",
            hasFrameBoundary: true,
            retainedOamByteCount: 4,
            work: new NesVBlankWork { HideAfterPublication = 1 },
            usesPackedColumns: true,
            useSequentialOamPublication: false,
            useFourScreenNametables: true);
        var scheduler = new NesPhysicalFrameScheduler(builder, plan);

        scheduler.EmitFrameBoundary();

        var bytes = builder.Build();
        var freshSignal = IndexOfSequence(bytes, FreshSignalWait);
        var oamDma = IndexOfSequence(bytes, [0xA9, 0x02, 0x8D, 0x14, 0x40]);
        var shadowReset = IndexOfSequence(bytes, [0xA9, 0xFF, 0xA2, 0x00, 0x9D, 0x00, 0x02]);

        Assert.True(freshSignal >= 0, "The boundary no longer discards a stale signal before it waits for a fresh one (#1655).");
        Assert.True(oamDma > freshSignal);
        Assert.False(ContainsSequence(bytes, [0x2C, 0x02, 0x20]),
            "A fresh NMI already establishes VBlank; polling PPUSTATUS can lose the event.");
        Assert.True(shadowReset > oamDma);
    }

    [Fact]
    public void Sequential_publication_bytes_and_cpu_projection_come_from_the_same_scheduler()
    {
        var builder = new PrgBuilder();
        var plan = NesFramePlan.Create(
            "nes-mmc3-tvrom-v1",
            hasFrameBoundary: true,
            retainedOamByteCount: 152,
            usesPackedColumns: true,
            useSequentialOamPublication: true,
            useFourScreenNametables: true);
        var scheduler = new NesPhysicalFrameScheduler(builder, plan);

        scheduler.EmitFrameBoundary();

        // Shape, not bytes: the publication resets $2003 once and then stores every retained byte
        // to $2004 straight-line, so its reported cost is the cost of what was emitted.
        var bytes = builder.Build();
        var reset = IndexOfSequence(bytes, [0xA9, 0x00, 0x8D, 0x03, 0x20]);
        Assert.True(reset >= 0, "Sequential publication must reset $2003 before streaming bytes.");
        Assert.Equal(152, CountSequence(bytes.AsSpan(reset).ToArray(), [0x8D, 0x04, 0x20]));

        var report = scheduler.CreateCpuWorkReport();
        var publication = Assert.Single(report.Contributors);
        Assert.Equal(SdkCpuWorkContributorIds.SpritePublish, publication.Id);
        Assert.True(publication.TotalLower > 0, "OAM publication should report a positive lower cost.");
        Assert.DoesNotContain(report.Contributors, contributor =>
            contributor.Id == SdkCpuWorkContributorIds.SpritePublishTransfer);
        Assert.DoesNotContain(report.Unknowns, unknown =>
            unknown.Id == SdkCpuWorkContributorIds.SpritePublish);
        var videoSafe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.True(
            videoSafe.KnownUpper <= plan.VideoSafeCycleLimit,
            $"Video-safe known upper cost {videoSafe.KnownUpper} exceeded the " +
            $"{plan.VideoSafeCycleLimit}-cycle window.");
        Assert.True(
            publication.TotalUpper <= videoSafe.KnownUpper,
            "The publication cannot cost more than the whole video-safe window it is projected into.");
    }

    [Fact]
    public void Dma_cpu_work_report_keeps_nes_calibration_in_the_physical_scheduler()
    {
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 4,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var scheduler = new NesPhysicalFrameScheduler(new PrgBuilder(), plan);

        var report = scheduler.CreateCpuWorkReport();

        Assert.Equal("nes", report.Target);
        Assert.Equal("cpu-cycles", report.Unit);
        Assert.Equal(29_780, report.FrameWindow);
        var transfer = Assert.Single(report.Contributors);
        Assert.Equal(SdkCpuWorkContributorIds.SpritePublishTransfer, transfer.Id);
        Assert.Equal(513, transfer.UnitLower);
        Assert.Equal(514, transfer.UnitUpper);
        Assert.Equal("NesTestCpu.SpriteDma/v1", transfer.Calibration);
    }

    [Fact]
    public void Sequential_profile_without_retained_oam_needs_no_publication_schedule()
    {
        var builder = new PrgBuilder();
        var plan = NesFramePlan.Create(
            "nes-mmc3-tvrom-v1",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: true,
            useSequentialOamPublication: true,
            useFourScreenNametables: true);

        var scheduler = new NesPhysicalFrameScheduler(builder, plan);
        scheduler.EmitFrameBoundary();

        Assert.DoesNotContain(
            scheduler.CreateCpuWorkReport().Contributors,
            contributor => contributor.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.True(IndexOfSequence(builder.Build(), [0x8D, 0x03, 0x20]) < 0);
    }
}
