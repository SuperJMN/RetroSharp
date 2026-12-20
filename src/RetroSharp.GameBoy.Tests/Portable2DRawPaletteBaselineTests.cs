namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DRawPaletteBaselineTests
{
    [Fact]
    public void Explicit_portable2d_raw_palette_set_materializes_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-raw-palette-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/gb.rcs"));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            fixture,
            SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]),
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilWramEquals(frameCount, 3);

        Assert.Equal(0x1B, cpu.IoRegister(0xFF47));
        Assert.Contains(cpu.IoWrites, write => write.Register == 0xFF47 && write.Value == 0x1B);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }
}
