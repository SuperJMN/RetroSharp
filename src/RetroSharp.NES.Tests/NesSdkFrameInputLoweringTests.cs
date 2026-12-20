namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

public sealed class NesSdkFrameInputLoweringTests
{
    [Fact]
    public void Compiles_vblank_wait_library_helper_over_nes_intrinsic_like_sdk_operation()
    {
        const string sdkSource = "void Main() { Video.WaitVBlank(); }";
        const string intrinsicSource = """
                                       [target("nes")]
                                       [intrinsic("vblank_wait")]
                                       extern void nes_vblank_wait();
                                       inline void vblank_wait() { nes_vblank_wait(); }
                                       void Main() { vblank_wait(); }
                                       """;

        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(sdkSource), ExplicitPortable2DTestHost.Nes.CompileSource(intrinsicSource));
    }

    [Fact]
    public void Nes_video_wait_vblank_advances_without_resetting()
    {
        const string source = """
                       void Main() {
                           Video.Init();
                           while (true) {
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(30);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.VBlankWaitCompletions + cpu.NmiCount >= 20,
            $"frame waits did not advance: polling={cpu.VBlankWaitCompletions}, nmi={cpu.NmiCount}");
    }
    [Fact]
    public void Nes_video_wait_vblank_applies_pending_camera_scroll_before_sprite_dma()
    {
        const string source = """
                       SpriteAsset Marker = Sprite.Asset("samples/cross-target-camera/assets/sprites/marker.png");
                       void Main() {
                           Video.Init();
                           Palette.Sprite(0, 0, 1, 2, 3);
                           Scene.Column(0, 1);
                           Scene.Map(1, 0, 1);
                           Camera.Init(1, 0, 1);
                           Camera.SetPosition(0, 0);
                           while (true) {
                               Video.WaitVBlank();
                               Sprite.Draw(Marker, 72, 72, 0, false, 0);
                               Camera.Apply();
                           }
                       }
                       """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, Path.GetDirectoryName(TestRepository.File("RetroSharp.sln")));
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();
        var waitIndex = IndexOfSequence(prg, NesPhysicalFrameSchedulerTests.FreshSignalWait);
        Assert.True(waitIndex >= 0, "The runtime VBlank wait should await a fresh NMI signal.");

        var afterWait = prg.Skip(waitIndex).ToArray();
        var scrollIndex = IndexOfSequence(afterWait, [0x8D, 0x05, 0x20]);
        var dmaIndex = IndexOfSequence(afterWait, [0x8D, 0x14, 0x40]);

        Assert.True(scrollIndex >= 0, "The camera scroll restore should write PPUSCROLL.");
        Assert.True(dmaIndex >= 0, "sprite_draw should DMA the OAM shadow page.");
        Assert.True(scrollIndex < dmaIndex, "Pending camera scroll should be restored at the start of VBlank before sprite DMA consumes the window.");
    }

    // The frame boundary counts each step last, after the sprite DMA, in a program that polls no input (#1803).
    [Fact]
    public void A_program_streaming_its_world_counts_each_step_last_in_its_frame_boundary()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            StepCounterScenario.Source,
            TestRepository.Path(StepCounterScenario.BaseDirectory));
        Assert.True(
            build.Report.CodeSymbols.Keys.Any(label => label.StartsWith("nes_packed_", StringComparison.Ordinal)),
            "The program no longer streams its scene through the packed camera, so the test no longer covers a program that counts its steps.");
        var steps = build.Report.UserVariables.Single(variable => variable.Name == "steps").Address;
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.UnionWith([NesRuntimeMemoryLayout.Runtime.GameplayTickCount, steps]);
        cpu.RunFrames(StepCounterScenario.Frames);

        StepCounterScenario.AssertCountsEachStepLastInItsBoundary(
            "NES",
            cpu.OamDmaTransfers.Select(transfer => transfer.Cycle),
            Writes(cpu, NesRuntimeMemoryLayout.Runtime.GameplayTickCount),
            Writes(cpu, steps));
    }

    private static IEnumerable<(long Cycle, byte Value)> Writes(NesTestCpu cpu, ushort address) =>
        cpu.RamByteWrites.Where(write => write.Address == address).Select(write => (write.Cycle, write.Value));
}
