namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The RetroSharp.Kinematics enemy pieces, embedded in ActorSlots actors and stepped through a run-time
/// slot, behave as the V1 behaviors they replace: Walker and Flyer move by a signed speed, Patrol turns
/// on its turnSteps-th step, Shooter fires on every cooldown-th step only, and Chaser turns toward its
/// target (<see cref="EnemyMotionProgram"/>).
/// </summary>
public sealed class EnemyMotionTests
{
    [Fact]
    public void Enemy_pieces_step_as_the_v1_behaviors_they_replace()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(EnemyMotionProgram.Source(), sdkLibraryRegistry: EnemyMotionProgram.Registry());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(10);

        Assert.Equal(1, cpu.Ram(variables["done"]));
        Assert.True(
            cpu.Ram(variables["failures"]) == 0,
            $"{cpu.Ram(variables["failures"])} checks failed; the last was check {cpu.Ram(variables["lastFailure"])}.");
    }

    [Fact]
    public void Enemy_pieces_inside_union_cases_step_and_cost_only_their_fields()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(EnemyMotionProgram.UnionSource(), sdkLibraryRegistry: EnemyMotionProgram.Registry());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(10);

        Assert.Equal(1, cpu.Ram(variables["done"]));
        Assert.True(
            cpu.Ram(variables["failures"]) == 0,
            $"{cpu.Ram(variables["failures"])} checks failed; the last was check {cpu.Ram(variables["lastFailure"])}.");
        var report = NesCapacityReportProjection.Create(build);
        EnemyMotionProgram.AssertUnionPool((report.UserStorage ?? report.Locals).Breakdown);
    }
}
