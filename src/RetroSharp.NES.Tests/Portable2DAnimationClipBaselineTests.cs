namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DAnimationClipBaselineTests
{
    private const long MaximumAnimationFrameCpuCycles = 355;

    [Fact]
    public void Explicit_portable2d_animation_clip_maps_typed_frames_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-animation-clip-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);

        foreach (var expectedFrame in new byte[] { 1, 1, 2, 2, 2, 3, 3, 3, 3, 1 })
        {
            var expectedStep = (byte)(cpu.Ram(variables["step"].Address) + 1);
            for (var attempts = 0; cpu.Ram(variables["step"].Address) != expectedStep && attempts < 4; attempts++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.Equal(expectedStep, cpu.Ram(variables["step"].Address));
            Assert.Equal(expectedFrame, cpu.Ram(variables["sampledFrame"].Address));
        }

        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }

    [Fact]
    public void Explicit_portable2d_animation_frame_has_bounded_dynamic_cost_and_no_hardware_side_effects_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-animation-frame-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.Add(variables["started"].Address);
        cpu.TracedRamBytes.Add(variables["sampledFrame"].Address);
        cpu.TracedRamBytes.Add(variables["done"].Address);

        for (var attempts = 0; cpu.Ram(variables["done"].Address) != 1 && attempts < 4; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        var start = cpu.RamByteWrites.Single(write =>
            write.Address == variables["started"].Address && write.Value == 1).Cycle;
        var end = cpu.RamByteWrites.Single(write =>
            write.Address == variables["done"].Address && write.Value == 1).Cycle;

        Assert.Equal(1, cpu.Ram(variables["done"].Address));
        Assert.Equal(2, cpu.Ram(variables["sampledFrame"].Address));
        Assert.InRange(end - start, 1, MaximumAnimationFrameCpuCycles);
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Cycle >= start && write.Cycle <= end);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycle >= start && write.Cycle <= end);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.Cycle >= start && transfer.Cycle <= end);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Cycle >= start && write.Cycle <= end);
        Assert.Equal(1, cpu.ResetCount);
    }
}
