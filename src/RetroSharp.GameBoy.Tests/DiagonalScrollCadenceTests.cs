namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using Xunit;

public sealed class DiagonalScrollCadenceTests
{
    [Fact]
    public void Running_second_jump_advances_simulation_on_every_rendered_frame()
    {
        var result = DiagonalScrollCadenceFixture.CompileGameBoy();
        var cpu = new GameBoyTestCpu(result.Rom)
        {
            Marks = result.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        AdvancePhysicalFrames(104);
        cpu.Held.UnionWith(["right", "b"]);
        AdvancePhysicalFrames(94);
        cpu.Held.Add("a");
        AdvancePhysicalFrames(60);
        cpu.Held.Remove("a");
        AdvancePhysicalFrames(3);
        cpu.Held.Add("a");
        // Measured under Game.Run (Nov 2026), as in the fixture's former own loop: one source tick on each of the 60
        // frames while the camera moves from SCX 17, SCY 176 to SCX 137, SCY 146.
        var previousTick = cpu.VBlankWaitCompletions;
        var startScx = cpu.IoRegister(0xFF43);
        var startScy = cpu.IoRegister(0xFF42);
        for (var frame = 1; frame <= 60; frame++)
        {
            cpu.RunPhysicalFrame();
            Assert.True(
                cpu.VBlankWaitCompletions == previousTick + 1,
                $"Rendered frame {frame} repeated source tick {previousTick}.");
            previousTick = cpu.VBlankWaitCompletions;
        }

        Assert.NotEqual(startScx, cpu.IoRegister(0xFF43));
        Assert.NotEqual(startScy, cpu.IoRegister(0xFF42));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);

        void AdvancePhysicalFrames(int count)
        {
            for (var frame = 0; frame < count; frame++) cpu.RunPhysicalFrame();
        }
    }
}

internal static class DiagonalScrollCadenceFixture
{
    public static string Directory =>
        Path.GetFullPath(Path.Combine(FullStage1ValidationFixture.Directory, "../diagonal-scroll-v1"));

    public static GameBoyRomBuildResult CompileGameBoy()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory, "game.retrosharp.json")));
        var files = manifest.RootElement.GetProperty("sources").EnumerateArray().Select(item =>
        {
            var path = Path.Combine(Directory, item.GetString()!);
            return new PhysicalNamespaceSourceFile(path, File.ReadAllText(path));
        }).ToArray();
        var source = SdkProjectSources.InNamespaces(files, "Runner", Path.Combine(Directory, "src"));
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }
}
