namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class WorldAssetDeclarationBaselineTests
{
    [Fact]
    public void One_declared_world_without_activation_starts_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/worldasset-declaration-baseline-v1");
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

        cpu.RunUntilWramEquals(variables["frameCount"].Address, 3);

        GameBoyTileVramAssert.AssertStage1IsTheOnlyTileData(cpu);
        Assert.NotEmpty(cpu.VramWrites);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }
}
