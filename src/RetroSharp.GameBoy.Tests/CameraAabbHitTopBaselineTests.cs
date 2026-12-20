namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class CameraAabbHitTopBaselineTests
{
    private const long MaximumAabbHitTopWithMarkersTCycles = 16_000;

    [Fact]
    public void Camera_aabb_hit_top_observes_startup_world_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-aabb-hit-top-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        foreach (var name in new[] { "topHitStarted", "topHitDone", "noHitStarted", "noHitDone" })
        {
            cpu.TracedWramBytes.Add(variables[name].Address);
        }
        cpu.TracedWramBytes.Add((ushort)(variables["topHit"].Address + 1));
        cpu.TracedWramBytes.Add((ushort)(variables["noHit"].Address + 1));

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(0, cpu.Wram(variables["topHit"].Address));
        Assert.Equal(1, cpu.Wram((ushort)(variables["topHit"].Address + 1)));
        Assert.Equal(0xFF, cpu.Wram(variables["noHit"].Address));
        Assert.Equal(0xFF, cpu.Wram((ushort)(variables["noHit"].Address + 1)));
        Assert.Contains(cpu.WramByteWrites, write =>
            write.Address == (ushort)(variables["topHit"].Address + 1) && write.Value == 1 &&
            write.Cycles > MarkerCycle("topHitStarted") && write.Cycles < MarkerCycle("topHitDone"));
        Assert.Contains(cpu.WramByteWrites, write =>
            write.Address == (ushort)(variables["noHit"].Address + 1) && write.Value == 1 && write.Cycles < MarkerCycle("noHitStarted"));
        Assert.Equal(1, cpu.Wram(variables["done"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["done"].Address + 1)));
        Assert.InRange(Interval("topHitStarted", "topHitDone"), 1, MaximumAabbHitTopWithMarkersTCycles);
        Assert.InRange(Interval("noHitStarted", "noHitDone"), 1, MaximumAabbHitTopWithMarkersTCycles);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        long Interval(string start, string end) => MarkerCycle(end) - MarkerCycle(start);
        long MarkerCycle(string name) => cpu.WramByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycles;
    }
}
