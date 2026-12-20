namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The NES prices each runtime multiply, divide and shift loop at its worst case in the build
/// report. The price is measured here on <see cref="NesTestCpu"/> and is the number the language
/// specification prints.
/// </summary>
[LongRunning]
public sealed class NesRuntimeArithmeticCostTests
{
    public static TheoryData<RuntimeArithmeticOperation> Operations => RuntimeArithmeticCostCases.Operations;

    [Theory]
    [MemberData(nameof(Operations))]
    public void The_price_bounds_the_measured_worst_case(RuntimeArithmeticOperation operation)
    {
        RuntimeArithmeticCostCases.AssertPrices(
            operation,
            Measure(operation, padding: 0, slowestRound: false),
            NesRuntimeArithmeticCosts.Table[operation],
            NesRuntimeArithmeticCosts.TakenBranches[operation]);
    }

    private const int Paddings = 64;
    private const int BytesPerPadding = 4;

    /// <summary>
    /// A taken 6502 branch costs one more cycle when it crosses a page, so only the placements that
    /// put a branch of a loop across a page boundary can cost more than the price. The padding
    /// statements move every loop after them by the same number of bytes, so one trace of the loops
    /// at padding 0 says, for every padding, which taken branches cross. The test emulates only the
    /// paddings that make each probe cross the most, and the ones that make each taken branch cross
    /// at all, and checks in the trace of each that exactly the predicted branches crossed.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public void No_placement_costs_more_than_the_price(RuntimeArithmeticOperation operation)
    {
        var price = NesRuntimeArithmeticCosts.Table[operation];
        var baselineTrace = new List<(ushort ProgramCounter, byte Opcode, long Cycle)>();
        var baselineWindows = RuntimeArithmeticCostCases.ProbedWindows(operation, Run(operation, 0, baselineTrace));
        var probes = baselineWindows.Select(window => TakenBranches(baselineTrace, [window])
            .GroupBy(branch => branch)
            .ToDictionary(group => group.Key, group => group.Count())).ToArray();
        var branches = probes.SelectMany(probe => probe.Keys).Distinct().ToArray();
        Assert.NotEmpty(branches); // else the loops have no taken branch and the test checks nothing

        int Crossings(Dictionary<Branch, int> probe, int padding) =>
            probe.Where(entry => entry.Key.Crosses(padding)).Sum(entry => entry.Value);

        var chosen = probes
            .Select(probe => Enumerable.Range(0, Paddings).MaxBy(padding => Crossings(probe, padding)))
            .ToHashSet();
        // Each branch the chosen paddings leave uncrossed adds the first padding where it crosses, if
        // any does: steps of four bytes may never take a branch over a page boundary.
        foreach (var branch in branches.Where(branch => !chosen.Any(branch.Crosses)))
        {
            var padding = Enumerable.Range(0, Paddings).Cast<int?>().FirstOrDefault(padding => branch.Crosses(padding!.Value));
            if (padding is not null)
            {
                chosen.Add(padding.Value);
            }
        }

        foreach (var padding in chosen)
        {
            var trace = new List<(ushort ProgramCounter, byte Opcode, long Cycle)>();
            var markWrites = Run(operation, padding, trace);
            // Each `pad = n;` statement shifts the loops after it by 4 bytes, so the crossings seen here,
            // moved back to padding 0, are the ones predicted. A layout that moved anything else fails here.
            var crossed = TakenBranches(trace, RuntimeArithmeticCostCases.ProbedWindows(operation, markWrites))
                .Where(branch => branch.Crosses(0))
                .Select(branch => branch with { Base = branch.Base - padding * BytesPerPadding, Target = branch.Target - padding * BytesPerPadding })
                .ToHashSet();
            var predicted = branches.Where(branch => branch.Crosses(padding)).ToHashSet();
            Assert.True(
                crossed.SetEquals(predicted),
                $"{operation.Id()} at padding {padding}: the taken branches that crossed a page ({string.Join(", ", crossed)}) are not the {predicted.Count} the trace at padding 0 predicted, so the loops no longer shift by 4 bytes per `pad = n;` statement.");
            var slowest = RuntimeArithmeticCostCases.Measure(operation, markWrites, slowestRound: true).MaxBy(probe => probe.Cycles);
            Assert.True(
                slowest.Cycles <= price,
                $"{operation.Id()} costs {slowest.Cycles} at padding {padding} ({slowest.Probe}), above its price {price}.");
        }
    }

    // A taken branch: the address after its operand and its target, at the padding it was traced at.
    private readonly record struct Branch(int Base, int Target)
    {
        public bool Crosses(int padding) =>
            ((Base + padding * BytesPerPadding) >> 8) != ((Target + padding * BytesPerPadding) >> 8);
    }

    private static IEnumerable<Branch> TakenBranches(
        IReadOnlyList<(ushort ProgramCounter, byte Opcode, long Cycle)> trace,
        IReadOnlyList<(long From, long To)> windows) =>
        Enumerable.Range(0, trace.Count - 1)
            .Where(index => (trace[index].Opcode & 0x1F) == 0x10 && trace[index + 1].ProgramCounter != trace[index].ProgramCounter + 2)
            .Where(index => windows.Any(window => trace[index].Cycle >= window.From && trace[index].Cycle < window.To))
            .Select(index => new Branch(trace[index].ProgramCounter + 2, trace[index + 1].ProgramCounter));

    // Runs the probe program of an operation at a padding and returns the writes to its `mark`. With a
    // trace, also records each instruction executed: its address, opcode and the cycle it started at.
    private static IReadOnlyList<(int Value, long Cycle)> Run(
        RuntimeArithmeticOperation operation,
        int padding,
        List<(ushort ProgramCounter, byte Opcode, long Cycle)>? trace = null)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(RuntimeArithmeticCostCases.Source(operation, padding));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        var mark = variables["mark"].Address;
        cpu.TracedRamBytes.Add(mark);
        if (trace is not null)
        {
            const int HeaderSize = 16;
            const int PrgBankSize = 0x2000;
            var rom = build.Rom;
            cpu.OnStep = step => trace.Add((
                step.ProgramCounter,
                rom[HeaderSize + cpu.PrgBankAt(step.ProgramCounter)!.Value * PrgBankSize + (step.ProgramCounter & (PrgBankSize - 1))],
                step.Cycle));
        }

        cpu.RunUntilRamEquals(variables["done"].Address, 1);
        return cpu.RamByteWrites.Where(write => write.Address == mark).Select(write => ((int)write.Value, write.Cycle)).ToArray();
    }

    private static IReadOnlyList<(RuntimeArithmeticCostCases.Probe Probe, long Cycles)> Measure(
        RuntimeArithmeticOperation operation,
        int padding,
        bool slowestRound) =>
        RuntimeArithmeticCostCases.Measure(operation, Run(operation, padding), slowestRound);
}
