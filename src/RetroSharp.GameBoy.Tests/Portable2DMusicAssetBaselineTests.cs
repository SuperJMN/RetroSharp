namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using System.Text.Json;
using Xunit;

public sealed class Portable2DMusicAssetBaselineTests
{
    [Fact]
    public void One_declared_music_asset_plays_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-music-asset-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true, EnforceVblankVramWrites = true };

        cpu.RunUntilWramEquals(frameCount, 3);

        Assert.Equal("gb-rom-only-current", build.Report.SelectedProfile);
        Assert.Equal(0x00, build.Rom[0x0147]);
        Assert.True(cpu.AudioUpdateCalls >= 3);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0x08);
        Assert.Empty(cpu.RomBankWrites); // This small V1 witness is ROM-only; bank restoration is inapplicable.
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }

    [Fact]
    public void Music_play_replacement_then_stop_is_safe_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-music-operation-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, fixture, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var frameCount = build.Report.UserVariables.Single(variable => variable.Name == "frameCount").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

        cpu.RunUntilWramEquals(frameCount, 9);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0x08);
        var writes = cpu.ApuWrites.ToList();
        var firstThemeWrite = writes.FindIndex(write => write.Register == 0xFF12 && write.Value == 0x08);
        var replacementWrite = writes.FindIndex(write => write.Register == 0xFF1C && write.Value == 0);
        Assert.True(replacementWrite > firstThemeWrite, "Replacement theme did not produce its target-specific APU write after the first theme.");
        Assert.Equal(0, cpu.Wram(build.RamAddress("audio.MusicActive")));
        Assert.Empty(cpu.RomBankWrites);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 800_000, $"Execution exceeded 800,000 cycles: {cpu.Cycles}.");
    }

    [Fact]
    public void Music_file_diagnostics_follow_host_binding_diagnostics()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-music-qualification-").FullName;
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{");
        var hostFailure = DiagnosticAssert.ThrowsCode(() => Compile("import RetroSharp.Portable2D; MusicAsset theme = Music.Asset(\"broken.json\"); void Main() { }", directory), DiagnosticCodes.ResourceDeclaration);
        Assert.Contains("Resource symbol 'theme'", hostFailure.Message, StringComparison.Ordinal);
        DiagnosticAssert.ThrowsInDocument(() => Compile("import RetroSharp.Portable2D; MusicAsset Theme = Music.Asset(\"broken.json\"); void Main() { }", directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "broken.json"));
        // A file of no music format RetroSharp reads fails the same way whatever its extension, the retired '.gbapu' included.
        byte[] unknown = [.. "GBAP"u8, 0x02];
        File.WriteAllBytes(Path.Combine(directory, "theme.trace"), unknown);
        File.WriteAllBytes(Path.Combine(directory, "theme.gbapu"), unknown);
        var unknownFailure = DiagnosticAssert.ThrowsInDocument(() => Compile("import RetroSharp.Portable2D; MusicAsset Theme = Music.Asset(\"theme.trace\"); void Main() { }", directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "theme.trace"));
        var retiredFailure = DiagnosticAssert.ThrowsInDocument(() => Compile("import RetroSharp.Portable2D; MusicAsset Theme = Music.Asset(\"theme.gbapu\"); void Main() { }", directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "theme.gbapu"));
        Assert.Equal(unknownFailure.Message.Replace("theme.trace", "theme.gbapu", StringComparison.Ordinal), retiredFailure.Message);
        File.WriteAllText(Path.Combine(directory, "bad.vgm"), "not a vgm log");
        File.WriteAllText(Path.Combine(directory, "named.music.json"), "{ \"format\": \"retrosharp.music.v1\", \"platforms\": { \"gb\": { \"format\": \"vgm\", \"path\": \"bad.vgm\" } } }");
        var traceFailure = DiagnosticAssert.ThrowsInDocument(() => Compile("import RetroSharp.Portable2D; MusicAsset Theme = Music.Asset(\"named.music.json\"); void Main() { }", directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "bad.vgm"));
        Assert.Contains(traceFailure.Diagnostics[0].Notes, note => note.Location.Document!.Path == Path.Combine(directory, "named.music.json"));
    }

    private static object Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]),
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
}
