namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DPaletteDeclarationBaselineTests
{
    [Fact]
    public void Explicit_portable2d_palette_declarations_materialize_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-palette-declaration-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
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

        Assert.Equal(0x9C, cpu.IoRegister(0xFF47));
        Assert.NotEqual(0xE4, cpu.IoRegister(0xFF47)); // The authored vector must not pass through the DMG default encoding.
        Assert.Equal(0xD0, cpu.IoRegister(0xFF48));
        Assert.Equal(0x6C, cpu.IoRegister(0xFF49));
        Assert.Contains(cpu.IoWrites, write => write.Register == 0xFF47 && write.Value == 0x9C);
        Assert.Contains(cpu.IoWrites, write => write.Register == 0xFF48 && write.Value == 0xD0);
        Assert.Contains(cpu.IoWrites, write => write.Register == 0xFF49 && write.Value == 0x6C);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }
}
