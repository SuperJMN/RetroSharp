namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;
using Xunit.Abstractions;

public sealed class NesBankedFrameLoadCanaryTests(ITestOutputHelper output)
{
    [Fact]
    public void Representative_fixed_and_code_banked_loads_boot_update_and_remain_video_safe()
    {
        var source = File.ReadAllText(Path.Combine(FixtureDirectory, "src", "main.rcs"));
        var fixedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            source,
            FixtureDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var bankedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(
            source,
            FixtureDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.Equal("nes-mmc3-tvrom-v1", fixedBuild.Report.SelectedProfile);
        Assert.Equal(NesPhysicalFrameScheduler.CodeBankedProfileName, bankedBuild.Report.SelectedProfile);
        Assert.Single(
            bankedBuild.Report.Segments,
            segment => segment.Owner.StartsWith("program:r6:", StringComparison.Ordinal));

        var fixedObservation = Observe(fixedBuild);
        var bankedObservation = Observe(bankedBuild);
        output.WriteLine($"fixed: {fixedObservation}");
        output.WriteLine($"banked: {bankedObservation}");

        AssertSafe(fixedObservation, "fixed MMC3 control");
        AssertSafe(bankedObservation, "code-banked candidate");
    }

    private static FrameLoadObservation Observe(NesRomBuildResult build)
    {
        var cpu = new NesTestCpu(build.Rom);
        cpu.Held.UnionWith(["right", "b"]);
        var shownX = new List<int>();

        for (var frame = 0; frame < 240; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            shownX.Add(cpu.ScrollX + ((cpu.PpuControl & 0x01) != 0 ? 256 : 0));
        }

        // The steps the screen's scroll takes from each frame that shows X 96 to 222, after the last
        // frame that shows it below 96 (a boot frame can show any scroll). The game's own cameraX is
        // not sampled: where its write falls against the frame's start moves with the frame's cost,
        // not with what the screen shows.
        var played = shownX.Skip(shownX.FindLastIndex(x => x < 96)).ToArray();
        var transitions = played
            .Zip(played.Skip(1), (previous, current) => (previous, current))
            .Where(pair => pair.previous >= 96 && pair.previous < 224)
            .Select(pair => (pair.current - pair.previous + 512) % 512)
            .ToArray();
        var unsafePpuWrites = cpu.PpuWrites.Count(cpu.IsUnsafe);
        var unsafeOamWrites = cpu.OamWrites.Count(cpu.IsUnsafe);

        return new FrameLoadObservation(
            transitions.Length,
            transitions.Count(delta => delta == 0),
            transitions.Count(delta => delta > 2),
            cpu.ResetCount,
            unsafePpuWrites,
            unsafeOamWrites,
            cpu.ApuWrites.Count,
            string.Join(",", transitions));
    }

    private static void AssertSafe(FrameLoadObservation observation, string description)
    {
        Assert.InRange(observation.StableTransitions, 60, 65);
        Assert.True(observation.ApuWrites > 0, $"{description} did not update audio.");
        Assert.Equal(1, observation.ResetCount);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.UnsafeOamWrites);
    }

    private static string FixtureDirectory => TestRepository.Directory("validation/fixtures/nes-banked-frame-load-v1");

    private sealed record FrameLoadObservation(
        int StableTransitions,
        int Holds,
        int CatchUpJumps,
        int ResetCount,
        int UnsafePpuWrites,
        int UnsafeOamWrites,
        int ApuWrites,
        string HardwareTransitions)
    {
        public override string ToString() =>
            $"transitions={StableTransitions}, holds={Holds}, jumps={CatchUpJumps}, "
            + $"resets={ResetCount}, unsafePpu={UnsafePpuWrites}, unsafeOam={UnsafeOamWrites}, "
            + $"apu={ApuWrites}, hardware=[{HardwareTransitions}]";
    }
}
