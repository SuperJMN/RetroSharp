namespace RetroSharp.Cli.Tests;

using System.Collections.Concurrent;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.NES.Tests;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The NES packed-camera profile performs two independent pieces of work inside one hardware
/// VBlank: the packed background column commit and the retained-OAM publication. Each used to
/// carry its own isolated cap and neither was checked against the other, so a program could be
/// emitted whose joint commit overran VBlank and wrote to <c>$2007</c>/OAM on rendered
/// scanlines. On hardware that is visible corruption.
/// <para>
/// These tests hold the terminal condition: every shipping NES sample completes its video-safe
/// work inside VBlank while the camera is actually streaming, and a configuration that cannot
/// is rejected at build time instead of emitted silently.
/// </para>
/// <para>
/// These cases build the sample projects through the CLI; the cases that compile a source
/// directly stay in the NES suite's <c>NesVideoSafeBudgetTests</c>.
/// </para>
/// </summary>
[LongRunning]
public sealed class NesSampleVideoSafeBudgetTests(ITestOutputHelper output)
{
    public static TheoryData<string> NesSamples()
    {
        var data = new TheoryData<string>();
        foreach (var sample in NesSampleCatalog.NesSamples())
        {
            data.Add(sample.RelativePath);
        }

        return data;
    }

    /// <summary>
    /// Editable samples must publish safely. The versioned fixtures below own the
    /// requirement to exercise background streaming and retained OAM together.
    /// </summary>
    [Theory]
    [MemberData(nameof(NesSamples))]
    public void Nes_samples_publish_only_inside_vblank(string projectRelativePath)
    {
        var rom = BuildNesRom(projectRelativePath);
        foreach (var held in NesVideoSafeObserver.HeldInputs)
        {
            var observation = NesVideoSafeObserver.Observe(rom, held);
            output.WriteLine($"{projectRelativePath} held=[{string.Join(",", held),-7}] {observation}");
            var scene = $"{projectRelativePath} holding [{string.Join(",", held)}]";
            Assert.True(
                observation.UnsafePpuWrites == 0,
                $"{scene} performed {observation.UnsafePpuWrites} PPU writes outside VBlank.");
            Assert.True(
                observation.UnsafeOamWrites == 0,
                $"{scene} performed {observation.UnsafeOamWrites} OAM writes outside VBlank.");
            Assert.True(
                observation.NewResets == 0,
                $"{scene} reset {observation.NewResets} times during steady state.");
        }
    }

    /// <summary>
    /// The modelled cost must be an upper bound on what the emitted code actually spends, or the
    /// build-time diagnostic would accept a program that still corrupts the display. The sixty
    /// sprites' camera, 2 pixels a frame from x 0, streams columns only past x 128, where its lead
    /// first reaches beyond the 64 columns the nametables hold from boot (ADR 0015), so it is
    /// observed from frame 100.
    /// </summary>
    [Theory]
    [InlineData("validation/fixtures/nes-oam-dma-v1/sixty-sprites.retrosharp.json", 20, 240, 100)]
    [InlineData("validation/fixtures/nes-banked-frame-load-v1/nes-banked-frame-load-v1.retrosharp.json", 4, 76, NesVideoSafeObserver.WarmupFrames)]
    public void Modelled_video_safe_cost_bounds_measured_consumption(
        string projectRelativePath,
        int streamHeight,
        int retainedOamBytes,
        int warmupFrames)
    {
        var plan = NesFramePlan.Create(
            NesPhysicalFrameScheduler.CodeBankedProfileName,
            hasFrameBoundary: true,
            retainedOamByteCount: retainedOamBytes,
            usesPackedColumns: true,
            useSequentialOamPublication: false,
            useFourScreenNametables: true);
        var modelled = plan.VideoSafeCycleCost(new NesPackedColumnCommit(0, streamHeight));

        var rom = BuildNesRom(projectRelativePath);
        var observation = NesVideoSafeObserver.Observe(rom, ["right", "b"], warmupFrames);
        var measured = plan.VideoSafeCycleLimit - observation.MinimumVBlankSlack;
        output.WriteLine($"{projectRelativePath} modelled={modelled} measured={measured}");

        Assert.True(
            observation.CombinedBursts > 0,
            $"{projectRelativePath} did not exercise a streamed background commit together with retained OAM publication.");
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.True(
            measured <= modelled,
            $"{projectRelativePath} spent {measured} video-safe cycles but the budget model allows only {modelled}.");
        Assert.True(
            modelled <= plan.VideoSafeCycleLimit,
            $"{projectRelativePath} is modelled at {modelled} cycles, above the {plan.VideoSafeCycleLimit}-cycle window.");
    }

    /// <summary>
    /// Links a sample project the same way the CLI does, so the measurement is taken from code
    /// this build produces rather than from a tracked artifact that may be stale.
    /// </summary>
    // A sample's cases run at once and share its build.
    private static readonly ConcurrentDictionary<string, Lazy<byte[]>> RomCache = new(StringComparer.Ordinal);

    private static byte[] BuildNesRom(string projectRelativePath) =>
        RomCache.GetOrAdd(projectRelativePath, path => new Lazy<byte[]>(() =>
        {
            var projectPath = TestRepository.File(path);
            var entry = ManifestBuilds.Samples()
                .Concat(ManifestBuilds.Benchmarks())
                .FirstOrDefault(candidate => string.Equals(candidate.Path, path, StringComparison.Ordinal));
            var workDir = Directory.CreateTempSubdirectory("retrosharp-nes-vblank-");
            var romPath = Path.Combine(workDir.FullName, "sample.nes");
            try
            {
                var arguments = new List<string> { "--target", "nes", "--out", romPath };
                if (entry is not null)
                {
                    var root = TestRepository.Root();
                    foreach (var libraryPath in entry.LibraryPaths)
                    {
                        arguments.AddRange(["--lib-path", Path.Combine(root, libraryPath)]);
                    }

                    foreach (var pluginPath in ManifestBuilds.StagePlugins(entry, Path.Combine(workDir.FullName, "plugins")))
                    {
                        arguments.AddRange(["--sdk-plugin-path", pluginPath]);
                    }
                }

                arguments.Add(projectPath);
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exitCode = RetroSharp.Cli.CliRunner.Run(arguments.ToArray(), stdout, stderr);
                if (exitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Building '{path}' for nes failed: {stdout}{stderr}");
                }

                return File.ReadAllBytes(romPath);
            }
            finally
            {
                workDir.Delete(recursive: true);
            }
        })).Value;
}
