namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk;
using Xunit;

public sealed class ProjectImmutableDataExecutionTests
{
    [Fact]
    public void Neutral_project_data_executes_every_bounded_lookup_deterministically()
    {
        var root = Path.GetDirectoryName(TestRepository.File("validation/fixtures/immutable-data-neutral/main.rcs"))!;
        var source = File.ReadAllText(Path.Combine(root, "main.rcs"));
        var tables = ProjectImmutableDataReader.Read("signals", "data.json", File.ReadAllText(Path.Combine(root, "data.json")));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, projectImmutableData: tables);
        Assert.Equal(build.Rom, ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, projectImmutableData: tables).Rom);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(30, maxInstructionsPerFrame: 100_000);
        var done = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done");
        var failed = Assert.Single(build.Report.UserVariables, variable => variable.Name == "failed");
        Assert.Equal(1, cpu.Ram(done.Address));
        Assert.Equal(0, cpu.Ram(failed.Address));
        Assert.InRange(cpu.Cycles, 1, 1_000_000);
    }
}
