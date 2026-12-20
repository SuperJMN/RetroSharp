namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class CameraWorldQueryBaselineTests
{
    private const long MaximumAabbTilesWithMarkersCpuCycles = 400;

    [Fact]
    public void Camera_world_queries_observe_startup_world_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-world-query-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        foreach (var name in new[] { "hitStarted", "hitDone", "missStarted", "missDone" })
        {
            cpu.TracedRamBytes.Add(variables[name].Address);
        }
        cpu.TracedRamBytes.Add((ushort)(variables["hit"].Address + 1));
        cpu.TracedRamBytes.Add((ushort)(variables["miss"].Address + 1));

        for (var attempts = 0; cpu.Ram(variables["done"].Address) != 1 && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.Equal(1, cpu.Ram(variables["done"].Address));

        Assert.Equal(1, cpu.Ram(variables["hit"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["hit"].Address + 1)));
        Assert.Equal(0, cpu.Ram(variables["miss"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["miss"].Address + 1)));
        Assert.Contains(cpu.RamByteWrites, write =>
            write.Address == (ushort)(variables["hit"].Address + 1) && write.Value == 1 && write.Cycle < MarkerCycle("hitStarted"));
        Assert.Contains(cpu.RamByteWrites, write =>
            write.Address == (ushort)(variables["miss"].Address + 1) && write.Value == 1 && write.Cycle < MarkerCycle("missStarted"));
        Assert.Equal(1, cpu.Ram(variables["done"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["done"].Address + 1)));
        Assert.InRange(Interval("hitStarted", "hitDone"), 1, MaximumAabbTilesWithMarkersCpuCycles);
        Assert.InRange(Interval("missStarted", "missDone"), 1, MaximumAabbTilesWithMarkersCpuCycles);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        long Interval(string start, string end) =>
            MarkerCycle(end) - MarkerCycle(start);

        long MarkerCycle(string name) =>
            cpu.RamByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycle;
    }
}
