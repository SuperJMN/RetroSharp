namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.NES.Testing;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The canonical cases of <c>validation/generated-code-performance</c>, built through the CLI for the NES, keep
/// the cadence budget of its baseline on <see cref="NesTestCpu"/>.
/// </summary>
public sealed class NesGeneratedCodePerformanceBaselineTests(ITestOutputHelper output)
{
    [Fact]
    public void Canonical_matrix_meets_the_nes_cadence_budget()
    {
        var result = GeneratedCodePerformanceMatrixRunner.RunAndVerifyCadenceBudget(
            new NesPerformanceTargetAdapter(
                TestRepository.Directory("validation/generated-code-performance")),
            TestRepository.File("validation/generated-code-performance/baseline.tsv"));

        output.WriteLine(result.Report);
        Assert.NotEmpty(result.Rows);
    }

    private sealed class NesPerformanceTargetAdapter(string fixtureRoot) : IGeneratedCodePerformanceTargetAdapter
    {
        public FunctionalTarget Target => FunctionalTarget.Nes;

        public GeneratedCodePerformancePreparedArtifact Build(GeneratedCodePerformanceCase fixture)
        {
            using var materialized = GeneratedCodePerformanceFixtureMaterializer.Materialize(fixtureRoot, fixture);
            var build = FrameBudgetBuilds.Written(fixture.Id, materialized.ProjectPath, "nes");
            using var report = JsonDocument.Parse(File.ReadAllText(build.BuildReport));

            return new GeneratedCodePerformancePreparedArtifact(
                new GeneratedCodePerformanceArtifact(
                    Target,
                    SelectedProfile: report.RootElement.GetProperty("profile").GetString()!,
                    Rom: build.Rom,
                    CpuModel: nameof(NesTestCpu),
                    Hardware: new GeneratedCodePerformanceHardwareDeclaration(
                        fixture.PoolCapacity,
                        HardwareSpriteLimit: 64,
                        fixture.PoolCapacity,
                        ScanlineSpriteLimit: 8)),
                new NesPerformanceMachine(build.Rom));
        }
    }

    private sealed class NesPerformanceMachine(byte[] rom) : IGeneratedCodePerformanceMachine
    {
        private readonly NesTestCpu cpu = new(rom);

        public int ExpectedBootResetCount => 1;

        public int PhysicalFrames => cpu.PhysicalFrames;

        public long LogicalWaitCompletions => cpu.VBlankWaitCompletions;

        public long Cycles => cpu.Cycles;

        public int ResetCount => cpu.ResetCount;

        public void AdvancePhysicalFrames(int frames) => cpu.RunFrames(cpu.PhysicalFrames + frames);
    }
}
