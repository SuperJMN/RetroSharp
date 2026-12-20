namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;
using Portable2DCompiler = ExplicitPortable2DTestHost.GameBoy;
using static RetroSharp.GameBoy.Tests.GameBoySdkOperationBoundaryTests;

public sealed class GameBoySdkFrameInputLoweringTests
{
    [Fact]
    public void Video_wait_vblank_waits_for_the_next_vblank_edge()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Tilemap.SetScroll(1, 0);
                                  }
                              }
                              """;

        var rom = Portable2DCompiler.CompileSource(source);

        Assert.True(ContainsSequence(rom, [0xF0, 0x44, 0xFE, 0x90, 0x30]), "ROM should first wait until the previous VBlank has ended.");
        Assert.True(ContainsSequence(rom, [0xF0, 0x44, 0xFE, 0x90, 0x38]), "ROM should then wait until the next VBlank begins.");
    }

    // The frame boundary counts each step last, after the sprite DMA, in a program that polls no input (#1803).
    [Fact]
    public void A_program_streaming_its_world_counts_each_step_last_in_its_frame_boundary()
    {
        var build = Portable2DCompiler.CompileSourceWithReport(
            StepCounterScenario.Source,
            TestRepository.Path(StepCounterScenario.BaseDirectory));
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyPackedCameraRuntimeEmitter.WorldPackWaitOutsideVBlankLabel),
            "The program no longer streams its scene through the packed camera, so the test no longer covers a program that counts its steps.");
        var safe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Contains(safe.Unknowns, unknown => unknown.Id == Portable2DCpuWork.WorldCommit);
        Assert.DoesNotContain(safe.Unknowns, unknown => unknown.Id == Portable2DCpuWork.WorldPrepare);
        var steps = build.Report.UserVariables.Single(variable => variable.Name == "steps").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.TracedWramBytes.UnionWith([GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount, steps]);
        cpu.RunFrames(StepCounterScenario.Frames);

        StepCounterScenario.AssertCountsEachStepLastInItsBoundary(
            "Game Boy",
            cpu.OamDmaTransfers.Select(transfer => transfer.StartCycle),
            Writes(cpu, GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount),
            Writes(cpu, steps));
    }

    private static IEnumerable<(long Cycle, byte Value)> Writes(GameBoyTestCpu cpu, ushort address) =>
        cpu.WramByteWrites.Where(write => write.Address == address).Select(write => (write.Cycles, write.Value));
}
