namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DAnimationClipBaselineTests
{
    private const long MaximumAnimationFrameTCycles = 1_396;

    [Fact]
    public void Explicit_portable2d_animation_clip_maps_typed_frames_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-animation-clip-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        foreach (var expectedFrame in new byte[] { 1, 1, 2, 2, 2, 3, 3, 3, 3, 1 })
        {
            cpu.RunUntilWramEquals(variables["step"].Address, (byte)(cpu.Wram(variables["step"].Address) + 1));
            Assert.Equal(expectedFrame, cpu.Wram(variables["sampledFrame"].Address));
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 800_000, $"Execution exceeded 800,000 cycles: {cpu.Cycles}.");
    }

    [Fact]
    public void Explicit_portable2d_animation_frame_has_bounded_dynamic_cost_and_no_hardware_side_effects_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-animation-frame-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.TracedWramBytes.Add(variables["started"].Address);
        cpu.TracedWramBytes.Add(variables["sampledFrame"].Address);
        cpu.TracedWramBytes.Add(variables["done"].Address);

        cpu.RunUntilWramEquals(variables["started"].Address, 1);
        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        var start = cpu.WramByteWrites.Single(write =>
            write.Address == variables["started"].Address && write.Value == 1).Cycles;
        var end = cpu.WramByteWrites.Single(write =>
            write.Address == variables["done"].Address && write.Value == 1).Cycles;

        Assert.Equal(2, cpu.Wram(variables["sampledFrame"].Address));
        Assert.InRange(end - start, 1, MaximumAnimationFrameTCycles);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Cycles >= start && write.Cycles <= end);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycles >= start && write.Cycles <= end);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.StartCycle <= end && transfer.EndCycle >= start);
        Assert.Empty(cpu.ApuWrites);
        Assert.Equal(0, cpu.ResetCount);
    }
}
