namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using Xunit;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Neutral_project_data_executes_every_bounded_lookup_deterministically()
    {
        var root = Path.GetDirectoryName(TestRepository.File("validation/fixtures/immutable-data-neutral/main.rcs"))!;
        var source = File.ReadAllText(Path.Combine(root, "main.rcs"));
        var tables = ProjectImmutableDataReader.Read("signals", "data.json", File.ReadAllText(Path.Combine(root, "data.json")));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, projectImmutableData: tables);
        Assert.Equal(build.Rom, ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, projectImmutableData: tables).Rom);
        var cpu = new GameBoyTestCpu(build.Rom);
        var done = Assert.Single(build.Report.UserVariables, variable => variable.Name == "done");
        var failed = Assert.Single(build.Report.UserVariables, variable => variable.Name == "failed");
        cpu.RunUntilWramEquals(done.Address, 1, maxInstructions: 250_000);
        Assert.Equal(0, cpu.Wram(failed.Address));
        Assert.InRange(cpu.Cycles, 1, 3_000_000);
    }
}
