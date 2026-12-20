namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Each Portable2D <c>Random</c> call stays within the per-call cost the SDK reference documents
/// for the NES; <see cref="RandomTests"/> holds what every target draws.
/// </summary>
public sealed class NesRandomTests : RandomTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void Each_call_stays_within_its_documented_cost()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(RandomCases.CostSource);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunUntilRamEquals(phase, 1);
        var costs = new long[RandomCases.CostedOperations.Length];
        for (var i = 0; i < costs.Length; i++)
        {
            var start = cpu.Cycles;
            cpu.RunUntilRamEquals(phase, (byte)(i + 2));
            costs[i] = cpu.Cycles - start;
        }

        RandomCases.AssertWithinBudget(costs, RandomCases.NesBudget);
    }
}
