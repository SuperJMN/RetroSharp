namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// <c>Input.IsDown</c> on the NES: the cases every target shares (<see cref="InputIsDownCases"/>), then
/// what a query costs here and the hardware it leaves alone.
/// </summary>
public sealed class Portable2DInputIsDownBaselineTests(ITestOutputHelper output)
{
    private const long MaximumQueryWithStoreCpuCycles = 28;
    private const long MaximumQueryWithWordStoreCpuCycles = 22;

    public static TheoryData<string, string, string?> ArgumentDiagnostics => InputIsDownCases.ArgumentDiagnostics;

    public static TheoryData<string> FoldedConstantForms => InputIsDownCases.FoldedConstantForms;

    [Fact]
    public void Explicit_portable2d_input_isdown_matches_baseline_behavior_across_causal_states() =>
        _ = InputIsDownCases.IsDownMatchesBaselineAcrossCausalStates(NesUnderTest.Instance);

    [Fact]
    public void Input_isdown_supports_branch_stored_and_returned_expression_contexts() =>
        InputIsDownCases.IsDownWorksInBranchStoredAndReturnedContexts(NesUnderTest.Instance);

    [Theory]
    [MemberData(nameof(ArgumentDiagnostics))]
    public void Input_isdown_preserves_argument_diagnostics(string query, string diagnostic, string? code) =>
        InputIsDownCases.AssertArgumentDiagnostic(NesUnderTest.Instance, query, diagnostic, code, output.WriteLine);

    [Theory]
    [MemberData(nameof(FoldedConstantForms))]
    public void Input_isdown_accepts_existing_folded_constant_forms(string query) =>
        InputIsDownCases.FoldedConstantFormReadsA(NesUnderTest.Instance, query);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Querying_input_isdown_preserves_input_and_hardware_with_bounded_cost(bool pressed)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(InputIsDownCases.QueryCostProgram);
        var variables = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        var inputState = Enumerable.Range(0, 8).Select(button => (int)variables[InputState.Hold(button)].Address)
            .Append((int)variables[InputState.Held].Address)
            .Append((int)variables[InputState.Previous].Address)
            .ToHashSet();
        var cpu = new NesTestCpu(build.Rom)
        {
            TraceIoReads = true,
        };
        cpu.TracedRamBytes.Add(variables[InputState.Held].Address);
        cpu.TracedRamBytes.Add(variables[InputState.Previous].Address);
        for (var offset = 0; offset < 8; offset++)
        {
            cpu.TracedRamBytes.Add(variables[InputState.Hold(offset)].Address);
        }

        foreach (var name in new[] { "queryStart", "q1", "q2", "q3", "word", "completed" })
        {
            cpu.TracedRamBytes.Add(variables[name].Address);
        }

        var highAddress = (ushort)(variables["word"].Address + 1);
        cpu.TracedRamBytes.Add(highAddress);
        if (pressed)
        {
            cpu.Held.UnionWith(ButtonStateScenario.Buttons);
        }

        for (var attempts = 0; cpu.Ram(variables["completed"].Address) != 1 && attempts < 4; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.Equal(1, cpu.Ram(variables["completed"].Address));

        foreach (var name in new[] { "q1", "q2", "q3", "word" })
        {
            Assert.Equal(pressed ? 1 : 0, cpu.Ram(variables[name].Address));
        }

        Assert.Equal(0, cpu.Ram(highAddress));
        Assert.Equal(pressed ? 0xFF : 0, cpu.Ram(variables[InputState.Held].Address));
        Assert.Equal(0, cpu.Ram(variables[InputState.Previous].Address));
        for (var offset = 0; offset < 8; offset++)
        {
            Assert.Equal(pressed ? 1 : 0, cpu.Ram(variables[InputState.Hold(offset)].Address));
        }

        var marker = Assert.Single(cpu.RamByteWrites.Where(w => w.Address == variables["queryStart"].Address && w.Value == 1));
        var stores = new[] { "q1", "q2", "q3" }
            .Select(name => cpu.RamByteWrites.Last(w => w.Address == variables[name].Address))
            .ToArray();
        var wordStore = cpu.RamByteWrites.Last(w => w.Address == highAddress);
        var completed = Assert.Single(cpu.RamByteWrites.Where(w => w.Address == variables["completed"].Address && w.Value == 1));
        // The high byte really was nonzero before the query; clearing it is observable.
        Assert.Contains(cpu.RamByteWrites, w => w.Address == highAddress && w.Value == 1 && w.Cycle < marker.Cycle);

        // NES stores are timestamped at the final bus cycle; the next instruction starts one cycle later.
        var queryStart = marker.Cycle + 1;
        var queryEnd = completed.Cycle;
        Assert.DoesNotContain(cpu.RamByteWrites, w =>
            w.Cycle >= queryStart && w.Cycle < queryEnd &&
            inputState.Contains(w.Address));
        Assert.DoesNotContain(cpu.IoReads, read => read.Cycle >= queryStart && read.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.ApuWrites, w => w.Cycle >= queryStart && w.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.PpuWrites, w => w.Cycle >= queryStart && w.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.OamWrites, w => w.Cycle >= queryStart && w.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.Cycle < queryEnd && transfer.Cycle + 514 > queryStart);
        Assert.DoesNotContain(cpu.NmiObservations, nmi => nmi.StartCycle < queryEnd && nmi.Cycle > queryStart);
        Assert.Equal(1, cpu.ResetCount);

        var previousStoreCycle = marker.Cycle;
        foreach (var store in stores)
        {
            var elapsed = store.Cycle - previousStoreCycle;
            Assert.InRange(elapsed, 1, MaximumQueryWithStoreCpuCycles);
            output.WriteLine($"pressed={pressed}, byte query+store: {elapsed} CPU cycles");
            previousStoreCycle = store.Cycle;
        }

        var wordElapsed = wordStore.Cycle - previousStoreCycle;
        Assert.InRange(wordElapsed, 1, MaximumQueryWithWordStoreCpuCycles);
        output.WriteLine($"pressed={pressed}, word query+store: {wordElapsed} CPU cycles");

        // Positive control: the same observer sees the real Poll before the query interval.
        Assert.Equal(8, cpu.IoReads.Count(read => read.Register == 0x4016 && read.Cycle < queryStart));
        Assert.Equal([0x01, 0x00], cpu.ApuWrites.Where(w => w.Register == 0x4016).Select(w => w.Value));
    }

    [Fact]
    public void Input_isdown_does_not_close_frame_budgets_or_add_scheduling_effects()
    {
        var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            InputIsDownCases.FrameBudgetProgram,
            InputIsDownCases.FrameBudgetAssetDirectory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));

        var operations = ExplicitPortable2DTestHost.Nes.OperationsOf(prepared.VideoProgram).EachOnce();

        // Input.IsDown contributes no operation. The wait ends a region, leaving only the two draws.
        Assert.Equal(2, operations.Count);

        var budgets = Portable2DAnalysis.CollectFrameBudgets(
            InputIsDownCases.FrameBudgetOfDraw,
            new Sdk2DCollectionOptions(prepared.VideoProgram.TargetIntrinsics, prepared.VideoProgram.ResourceDeclarations),
            prepared.FrontendProgram.FrameRegions);

        // Exactly 1 frame budget; Input.IsDown does not close frame budget regions prematurely
        var budget = Assert.Single(budgets);
        Assert.Equal(2, budget.HardwareSprites);
    }
}
