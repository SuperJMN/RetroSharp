namespace RetroSharp.GameBoy.Tests;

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
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(EnemyMotionProgram.Source(), sdkLibraryRegistry: EnemyMotionProgram.Registry());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.True(
            cpu.Wram(variables["failures"]) == 0,
            $"{cpu.Wram(variables["failures"])} checks failed; the last was check {cpu.Wram(variables["lastFailure"])}.");
    }

    [Fact]
    public void Enemy_pieces_inside_union_cases_step_and_cost_only_their_fields()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(EnemyMotionProgram.UnionSource(), sdkLibraryRegistry: EnemyMotionProgram.Registry());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.True(
            cpu.Wram(variables["failures"]) == 0,
            $"{cpu.Wram(variables["failures"])} checks failed; the last was check {cpu.Wram(variables["lastFailure"])}.");
        var report = GameBoyCapacityReportProjection.Create(build);
        EnemyMotionProgram.AssertUnionPool((report.UserStorage ?? report.Locals).Breakdown);
    }
}
