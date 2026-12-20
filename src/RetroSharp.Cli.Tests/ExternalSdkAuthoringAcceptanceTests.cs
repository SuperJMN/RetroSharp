namespace RetroSharp.Cli.Tests;

using System.Diagnostics;
using Xunit;

public sealed class ExternalSdkAuthoringAcceptanceTests
{
    [Fact]
    public void External_sdk_effect_advances_on_both_targets_through_vblank_without_unsafe_writes()
    {
        var root = Path.Combine(Path.GetTempPath(), "retrosharp-sdk-authoring-runtime", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var template = Path.Combine(TestRepository.Root(), "templates", "RetroSharp.Templates", "content", "retrosharp-sdk-plugin");
            var author = Path.Combine(root, "author");
            Directory.CreateDirectory(author);
            foreach (var item in new[] { "AcmeSdk.csproj", "Entry.cs", "retrosharp-package.json", "retrosharp/retrosharp-library.json", "retrosharp/src/api.rcs" })
            {
                var target = Path.Combine(author, item);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(template, item), target);
            }
            var contract = typeof(RetroSharp.Sdk.Plugin.ISdkPluginEntryPoint).Assembly.Location;
            var feed = Path.Combine(root, "feed");
            var pack = RunProcess(author, "dotnet", "pack", "AcmeSdk.csproj", "-c", "Release",
                "-p:RetroSharpContractPath=" + contract, "-o", feed);
            Assert.True(pack.ExitCode == 0, pack.Output);
            var project = Path.Combine(root, "retrosharp.json");
            File.Copy(Path.Combine(TestRepository.Root(), "validation", "fixtures", "sdk-authoring", "main.rcs"),
                Path.Combine(root, "main.rcs"));
            File.WriteAllText(project, """
                { "targets": ["gb", "nes"], "sources": ["main.rcs"],
                  "packageSources": ["feed"], "sdkDependencies": { "AcmeSdk": "1.0.0" },
                  "outputs": { "gb": "game.gb", "nes": "game.nes" } }
                """);
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.True(RetroSharp.Cli.CliRunner.Run([project], output, error) == 0, error.ToString());

            var gb = new GameBoyTestCpu(File.ReadAllBytes(Path.Combine(root, "game.gb"))) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            gb.RunFrames(8);
            Assert.True(gb.Wram(0xCFFE) >= 3, $"GB SDK effect did not advance: {gb.Wram(0xCFFE)}");
            Assert.Equal(0, gb.ResetCount);
            Assert.DoesNotContain(gb.VramWrites, write => write.Unsafe);
            Assert.DoesNotContain(gb.OamWrites, write => write.Unsafe);

            var nes = new NesTestCpu(File.ReadAllBytes(Path.Combine(root, "game.nes")));
            nes.RunFrames(8);
            Assert.True(nes.Ram(0x07FE) >= 3, $"NES SDK effect did not advance: {nes.Ram(0x07FE)}");
            Assert.True(nes.NmiCount >= 3);
            Assert.Equal(1, nes.ResetCount);
            Assert.DoesNotContain(nes.PpuWrites, write => nes.IsUnsafe(write) && write.VramAddress is not null);
            Assert.DoesNotContain(nes.OamWrites, nes.IsUnsafe);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static (int ExitCode, string Output) RunProcess(string directory, string program, params string[] args)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        } };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
