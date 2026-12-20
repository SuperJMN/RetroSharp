namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using RetroSharp.Cli;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The canonical cases of <c>validation/generated-code-performance</c>, built through the CLI for the Game Boy, keep
/// the cadence budget of its baseline on <see cref="GameBoyTestCpu"/> and match the direct target compiler byte for byte.
/// </summary>
public sealed class GameBoyGeneratedCodePerformanceBaselineTests(ITestOutputHelper output)
{
    private static readonly SdkLibraryRegistry Portable2DLibrary =
        SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]);

    private static readonly SdkPluginRegistry Portable2DPlugins =
        new([Portable2DPlugin.Create()]);

    [Fact]
    public void Canonical_matrix_meets_the_game_boy_cadence_budget()
    {
        var result = GeneratedCodePerformanceMatrixRunner.RunAndVerifyCadenceBudget(
            new GameBoyPerformanceTargetAdapter(
                TestRepository.Directory("validation/generated-code-performance")),
            TestRepository.File("validation/generated-code-performance/baseline.tsv"));

        output.WriteLine(result.Report);
        Assert.NotEmpty(result.Rows);
    }

    private sealed class GameBoyPerformanceTargetAdapter(string fixtureRoot) : IGeneratedCodePerformanceTargetAdapter
    {
        public FunctionalTarget Target => FunctionalTarget.GameBoy;

        public GeneratedCodePerformancePreparedArtifact Build(GeneratedCodePerformanceCase fixture)
        {
            using var materialized = GeneratedCodePerformanceFixtureMaterializer.Materialize(fixtureRoot, fixture);
            var outputPath = Path.Combine(materialized.Directory, "out", $"{fixture.Id}.gb");
            var reportPath = outputPath + ".build-report.json";
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exitCode = CliRunner.Run(
                ["--target", "gb", "--out", outputPath, "--build-report-out", reportPath, materialized.ProjectPath],
                stdout,
                stderr);
            if (exitCode != 0 || stdout.ToString().Length != 0)
            {
                throw new InvalidOperationException(
                    $"Game Boy generated-code performance CLI build failed for '{fixture.Id}': {stderr}{stdout}");
            }

            var cliRom = File.ReadAllBytes(outputPath);
            var directRom = GameBoyRomCompiler.CompileSource(
                Portable2DFrontend.Instance,
                materialized.Source,
                materialized.Directory,
                sdkLibraryRegistry: Portable2DLibrary,
                sdkLibraryImports: ["RetroSharp.Portable2D"],
                sdkPluginRegistry: Portable2DPlugins,
                machineExtensions: RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.CreateExtensions());
            if (!directRom.SequenceEqual(cliRom))
            {
                throw new InvalidOperationException(
                    $"Game Boy generated-code performance CLI bytes differ from the target compiler bytes for '{fixture.Id}'.");
            }

            var reportJson = File.ReadAllText(reportPath);
            using var report = JsonDocument.Parse(reportJson);

            return new GeneratedCodePerformancePreparedArtifact(
                new GeneratedCodePerformanceArtifact(
                    Target,
                    SelectedProfile: report.RootElement.GetProperty("profile").GetString()!,
                    Rom: cliRom,
                    CpuModel: nameof(GameBoyTestCpu),
                    Hardware: new GeneratedCodePerformanceHardwareDeclaration(
                        fixture.PoolCapacity,
                        HardwareSpriteLimit: 40,
                        fixture.PoolCapacity,
                        ScanlineSpriteLimit: 10)),
                new GameBoyPerformanceMachine(cliRom, BuildReportProjection.ReadMarks(reportJson)));
        }
    }

    private sealed class GameBoyPerformanceMachine : IGeneratedCodePerformanceMachine
    {
        private readonly GameBoyTestCpu cpu;
        private int physicalFrames;

        public GameBoyPerformanceMachine(byte[] rom, IReadOnlyList<BuildReportMark> marks)
        {
            cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true, Marks = marks };
        }

        public int ExpectedBootResetCount => 0;

        public int PhysicalFrames => physicalFrames;

        public long LogicalWaitCompletions => cpu.VBlankWaitCompletions;

        public long Cycles => cpu.Cycles;

        public int ResetCount => cpu.ResetCount;

        public void AdvancePhysicalFrames(int frames)
        {
            var targetPhysicalFrame = checked(physicalFrames + frames);
            cpu.RunFrames(targetPhysicalFrame);
            physicalFrames = targetPhysicalFrame;
        }
    }
}
