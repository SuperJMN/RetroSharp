namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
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
/// the cadence budget of its baseline on <see cref="GameBoyTestCpu"/>.
/// </summary>
public sealed class GameBoyGeneratedCodePerformanceBaselineTests(ITestOutputHelper output)
{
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

    /// <summary>The target suites compile with the target's compiler, without the CLI: what they test is what the CLI builds.</summary>
    [Fact]
    public void The_cli_builds_the_target_compilers_bytes()
    {
        using var materialized = GeneratedCodePerformanceFixtureMaterializer.Materialize(
            TestRepository.Directory("validation/generated-code-performance"), GeneratedCodePerformanceFixtureCatalog.Cases[0]);

        var rom = GameBoyRomCompiler.CompileSource(
            RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyExtension.Frontend,
            materialized.Source,
            materialized.Directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]),
            sdkLibraryImports: ["RetroSharp.Portable2D"],
            sdkPluginRegistry: new([Portable2DPlugin.Create()]),
            machineExtensions: RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.CreateExtensions());

        Assert.Equal(rom, FrameBudgetBuilds.Project(materialized.ProjectPath, "gb").Rom);
    }

    private sealed class GameBoyPerformanceTargetAdapter(string fixtureRoot) : IGeneratedCodePerformanceTargetAdapter
    {
        public FunctionalTarget Target => FunctionalTarget.GameBoy;

        public GeneratedCodePerformancePreparedArtifact Build(GeneratedCodePerformanceCase fixture)
        {
            using var materialized = GeneratedCodePerformanceFixtureMaterializer.Materialize(fixtureRoot, fixture);
            var build = FrameBudgetBuilds.Project(materialized.ProjectPath, "gb");
            var reportJson = File.ReadAllText(build.BuildReport);
            using var report = JsonDocument.Parse(reportJson);

            return new GeneratedCodePerformancePreparedArtifact(
                new GeneratedCodePerformanceArtifact(
                    Target,
                    SelectedProfile: report.RootElement.GetProperty("profile").GetString()!,
                    Rom: build.Rom,
                    CpuModel: nameof(GameBoyTestCpu),
                    Hardware: new GeneratedCodePerformanceHardwareDeclaration(
                        fixture.PoolCapacity,
                        HardwareSpriteLimit: 40,
                        fixture.PoolCapacity,
                        ScanlineSpriteLimit: 10)),
                new GameBoyPerformanceMachine(build.Rom, BuildReportProjection.ReadMarks(reportJson)));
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
