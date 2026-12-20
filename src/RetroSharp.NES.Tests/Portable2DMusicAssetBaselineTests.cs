namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using System.Text.Json;
using Xunit;

public sealed class Portable2DMusicAssetBaselineTests
{
    [Fact]
    public void One_declared_music_asset_plays_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-music-asset-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new NesTestCpu(build.Rom);

        for (var attempts = 0; cpu.Ram(frameCount) < 3 && attempts < 10; attempts++) cpu.RunFrames(cpu.PhysicalFrames + 1);

        Assert.Equal("nes-mapper-0-current", build.Report.SelectedProfile);
        Assert.Null(build.Report.R7Banks);
        Assert.True(cpu.Ram(frameCount) >= 3);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4017 && write.Value == 0xFF);
        Assert.Empty(cpu.R7BankWrites);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }

    [Fact]
    public void Music_play_replacement_then_stop_is_safe_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-music-operation-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new NesTestCpu(build.Rom);

        for (var attempts = 0; cpu.Ram(frameCount) < 9 && attempts < 14; attempts++) cpu.RunFrames(cpu.PhysicalFrames + 1);

        Assert.True(cpu.Ram(frameCount) >= 9);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4017 && write.Value == 0xFF);
        var writes = cpu.ApuWrites.ToList();
        var firstThemeWrite = writes.FindIndex(write => write.Register == 0x4017 && write.Value == 0xFF);
        // The replacement theme writes $4017 = $00, which the APU receives with the frame IRQ inhibited (#3240).
        var replacementWrite = writes.FindIndex(firstThemeWrite + 1, write => write.Register == 0x4017 && write.Value == 0x40);
        Assert.True(replacementWrite > firstThemeWrite, "Replacement theme did not produce its target-specific APU write after the first theme.");
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.NotEmpty(cpu.R7BankWrites);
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
    public void Music_file_diagnostics_follow_host_binding_diagnostics()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-music-qualification-").FullName;
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{");
        var hostFailure = DiagnosticAssert.ThrowsCode(() => Compile("import RetroSharp.Portable2D; MusicAsset theme = Music.Asset(\"broken.json\"); void Main() { }", directory), DiagnosticCodes.ResourceDeclaration);
        Assert.Contains("Resource symbol 'theme'", hostFailure.Message, StringComparison.Ordinal);
        DiagnosticAssert.ThrowsInDocument(() => Compile("import RetroSharp.Portable2D; MusicAsset Theme = Music.Asset(\"broken.json\"); void Main() { }", directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "broken.json"));
    }

    private static object Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]),
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
}
