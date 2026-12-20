namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Testing;
using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// Measures, on <see cref="NesTestCpu"/>, each call of the patch of collected and changed cells into
/// the NES packed camera's prepared columns. A call is bracketed from its entry label to the step whose
/// stack pointer is back above the return address its caller pushed, and the NMIs taken inside it are
/// subtracted, so a cost is the routine's own CPU cycles.
/// </summary>
internal sealed class NesPackedColumnCostProbe
{
    private readonly NesTestCpu cpu;
    private readonly ushort patch;
    private readonly HashSet<ushort> patchLoops;
    private readonly List<PatchCall> patches = [];
    private OpenCall? open;
    private int nmiObservationsCounted;
    private long nmiCycles;

    internal NesPackedColumnCostProbe(NesTestCpu cpu, NesRomBuildResult build)
    {
        this.cpu = cpu;
        var symbols = build.Report.CodeSymbols;
        patch = symbols.TryGetValue(Portable2DNesTileChanges.CollectPatchSlotsLabel, out var entry)
            ? Fixed(Portable2DNesTileChanges.CollectPatchSlotsLabel, entry)
            : throw new InvalidOperationException("The program has no patch of edge lists into prepared columns.");
        patchLoops = symbols
            .Where(symbol => symbol.Key == Portable2DNesTileChanges.CollectPatchLoopLabelPrefix
                             || symbol.Key.StartsWith(Portable2DNesTileChanges.CollectPatchLoopLabelPrefix + "_", StringComparison.Ordinal))
            .Select(symbol => Fixed(symbol.Key, symbol.Value))
            .ToHashSet();
        cpu.OnStep = Step;
    }

    /// <summary>Every call of the patch of edge lists into prepared columns.</summary>
    internal IReadOnlyList<PatchCall> Patches => patches;

    private void Step(NesCpuStep step)
    {
        // The NMI handler only signals the frame; the patch runs on the main thread.
        if (cpu.InNmi)
        {
            return;
        }

        for (; nmiObservationsCounted < cpu.NmiObservations.Count; nmiObservationsCounted++)
        {
            nmiCycles += cpu.NmiObservations[nmiObservationsCounted].DurationCycles;
        }

        if (open is { } call && step.StackPointer >= call.StackPointer + 2)
        {
            patches.Add(new PatchCall(step.Cycle - call.Start - (nmiCycles - call.NmiAtStart), call.Working));
            open = null;
        }

        if (open is not null && patchLoops.Contains(step.ProgramCounter))
        {
            open.Working = true;
        }
        else if (step.ProgramCounter == patch)
        {
            open = new OpenCall(step.StackPointer, step.Cycle, nmiCycles);
        }
    }

    // The routine is always mapped, in fixed PRG or the pinned R7 room, so an address names it whatever
    // the switchable banks hold, and the labels inside it are told apart from the banked code it calls.
    private static ushort Fixed(string label, NesPrgSymbol symbol) =>
        symbol.Location.PhysicalBank is null
            ? symbol.CpuAddress
            : throw new InvalidOperationException($"{label} no longer runs from always-mapped code, so its address alone no longer names it.");

    internal readonly record struct PatchCall(long Cycles, bool Patched);

    private sealed class OpenCall(byte stackPointer, long start, long nmiAtStart)
    {
        public byte StackPointer { get; } = stackPointer;

        public long Start { get; } = start;

        public long NmiAtStart { get; } = nmiAtStart;

        public bool Working { get; set; }
    }
}
