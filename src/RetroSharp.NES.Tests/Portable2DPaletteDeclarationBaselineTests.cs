namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DPaletteDeclarationBaselineTests
{
    [Fact]
    public void Explicit_portable2d_palette_declarations_materialize_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-palette-declaration-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            fixture,
            SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]),
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new NesTestCpu(build.Rom);

        for (var attempts = 0; cpu.Ram(frameCount) < 3 && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(frameCount) >= 3);
        Assert.Equal([0x30, 0x0F, 0x10, 0x00], Enumerable.Range(0, 4).Select(offset => (int)cpu.PpuVram((ushort)(0x3F00 + offset))));
        Assert.Equal([0x30, 0x30, 0x10, 0x0F], Enumerable.Range(0, 4).Select(offset => (int)cpu.PpuVram((ushort)(0x3F10 + offset))));
        Assert.Equal([0x30, 0x0F, 0x00, 0x10], Enumerable.Range(0, 4).Select(offset => (int)cpu.PpuVram((ushort)(0x3F14 + offset))));
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }
}
