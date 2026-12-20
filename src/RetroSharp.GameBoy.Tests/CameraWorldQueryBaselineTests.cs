namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class CameraWorldQueryBaselineTests
{
    private const long MaximumAabbTilesWithMarkersTCycles = 16_000;

    [Fact]
    public void Camera_world_queries_observe_startup_world_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-world-query-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        foreach (var name in new[] { "hitStarted", "hitDone", "missStarted", "missDone" })
        {
            cpu.TracedWramBytes.Add(variables[name].Address);
        }
        cpu.TracedWramBytes.Add((ushort)(variables["hit"].Address + 1));
        cpu.TracedWramBytes.Add((ushort)(variables["miss"].Address + 1));

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(1, cpu.Wram(variables["hit"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["hit"].Address + 1)));
        Assert.Equal(0, cpu.Wram(variables["miss"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["miss"].Address + 1)));
        Assert.Contains(cpu.WramByteWrites, write =>
            write.Address == (ushort)(variables["hit"].Address + 1) && write.Value == 1 && write.Cycles < MarkerCycle("hitStarted"));
        Assert.Contains(cpu.WramByteWrites, write =>
            write.Address == (ushort)(variables["miss"].Address + 1) && write.Value == 1 && write.Cycles < MarkerCycle("missStarted"));
        Assert.Equal(1, cpu.Wram(variables["done"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["done"].Address + 1)));
        Assert.InRange(Interval("hitStarted", "hitDone"), 1, MaximumAabbTilesWithMarkersTCycles);
        Assert.InRange(Interval("missStarted", "missDone"), 1, MaximumAabbTilesWithMarkersTCycles);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        long Interval(string start, string end) =>
            MarkerCycle(end) - MarkerCycle(start);

        long MarkerCycle(string name) =>
            cpu.WramByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycles;
    }
}
