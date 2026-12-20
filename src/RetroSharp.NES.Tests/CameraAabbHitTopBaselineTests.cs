namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class CameraAabbHitTopBaselineTests
{
    private const long MaximumAabbHitTopWithMarkersCpuCycles = 400;

    [Fact]
    public void Camera_aabb_hit_top_observes_startup_world_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-aabb-hit-top-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        foreach (var name in new[] { "topHitStarted", "topHitDone", "noHitStarted", "noHitDone" })
        {
            cpu.TracedRamBytes.Add(variables[name].Address);
        }
        cpu.TracedRamBytes.Add((ushort)(variables["topHit"].Address + 1));
        cpu.TracedRamBytes.Add((ushort)(variables["noHit"].Address + 1));

        for (var attempts = 0; cpu.Ram(variables["done"].Address) != 1 && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.Equal(1, cpu.Ram(variables["done"].Address));
        Assert.Equal(0, cpu.Ram(variables["topHit"].Address));
        Assert.Equal(1, cpu.Ram((ushort)(variables["topHit"].Address + 1)));
        Assert.Equal(0xFF, cpu.Ram(variables["noHit"].Address));
        Assert.Equal(0xFF, cpu.Ram((ushort)(variables["noHit"].Address + 1)));
        Assert.Contains(cpu.RamByteWrites, write =>
            write.Address == (ushort)(variables["topHit"].Address + 1) && write.Value == 1 &&
            write.Cycle > MarkerCycle("topHitStarted") && write.Cycle < MarkerCycle("topHitDone"));
        Assert.Contains(cpu.RamByteWrites, write =>
            write.Address == (ushort)(variables["noHit"].Address + 1) && write.Value == 1 && write.Cycle < MarkerCycle("noHitStarted"));
        Assert.Equal(0, cpu.Ram((ushort)(variables["done"].Address + 1)));
        Assert.InRange(Interval("topHitStarted", "topHitDone"), 1, MaximumAabbHitTopWithMarkersCpuCycles);
        Assert.InRange(Interval("noHitStarted", "noHitDone"), 1, MaximumAabbHitTopWithMarkersCpuCycles);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        long Interval(string start, string end) => MarkerCycle(end) - MarkerCycle(start);
        long MarkerCycle(string name) => cpu.RamByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycle;
    }
}
