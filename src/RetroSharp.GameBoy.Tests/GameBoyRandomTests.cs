namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Each Portable2D <c>Random</c> call stays within the per-call cost the SDK reference documents
/// for the Game Boy; <see cref="RandomTests"/> holds what every target draws.
/// </summary>
public sealed class GameBoyRandomTests : RandomTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Each_call_stays_within_its_documented_cost()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(RandomCases.CostSource);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(phase, 1);
        var costs = new long[RandomCases.CostedOperations.Length];
        for (var i = 0; i < costs.Length; i++)
        {
            var start = cpu.Cycles;
            cpu.RunUntilWramEquals(phase, (byte)(i + 2));
            costs[i] = cpu.Cycles - start;
        }

        RandomCases.AssertWithinBudget(costs, RandomCases.GameBoyBudget);
    }
}
