namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// <c>Input.IsDown</c> on the Game Boy: the cases every target shares (<see cref="InputIsDownCases"/>), then
/// what a query costs here and the hardware it leaves alone.
/// </summary>
public sealed class Portable2DInputIsDownBaselineTests(ITestOutputHelper output)
{
    private const long MaximumQueryWithStoreTCycles = 84;
    private const long MaximumQueryWithWordStoreTCycles = 108;

    public static TheoryData<string, string, string?> ArgumentDiagnostics => InputIsDownCases.ArgumentDiagnostics;

    public static TheoryData<string> FoldedConstantForms => InputIsDownCases.FoldedConstantForms;

    [Fact]
    public void Explicit_portable2d_input_isdown_matches_baseline_behavior_across_causal_states() =>
        InputIsDownCases.IsDownMatchesBaselineAcrossCausalStates(GameBoyUnderTest.Instance);

    [Fact]
    public void Input_isdown_supports_branch_stored_and_returned_expression_contexts() =>
        InputIsDownCases.IsDownWorksInBranchStoredAndReturnedContexts(GameBoyUnderTest.Instance);

    [Theory]
    [MemberData(nameof(ArgumentDiagnostics))]
    public void Input_isdown_preserves_argument_diagnostics(string query, string diagnostic, string? code) =>
        InputIsDownCases.AssertArgumentDiagnostic(GameBoyUnderTest.Instance, query, diagnostic, code, output.WriteLine);

    [Theory]
    [MemberData(nameof(FoldedConstantForms))]
    public void Input_isdown_accepts_existing_folded_constant_forms(string query) =>
        InputIsDownCases.FoldedConstantFormReadsA(GameBoyUnderTest.Instance, query);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Querying_input_isdown_preserves_input_and_hardware_with_bounded_cost(bool pressed)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(InputIsDownCases.QueryCostProgram);
        var variables = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        var inputState = Enumerable.Range(0, 8).Select(button => (int)variables[InputState.Hold(button)].Address)
            .Append((int)variables[InputState.Held].Address)
            .Append((int)variables[InputState.Previous].Address)
            .ToHashSet();
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            TraceIoReads = true,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.TracedWramBytes.Add(variables[InputState.Held].Address);
        cpu.TracedWramBytes.Add(variables[InputState.Previous].Address);
        for (var offset = 0; offset < 8; offset++)
        {
            cpu.TracedWramBytes.Add(variables[InputState.Hold(offset)].Address);
        }

        foreach (var name in new[] { "queryStart", "q1", "q2", "q3", "word", "completed" })
        {
            cpu.TracedWramBytes.Add(variables[name].Address);
        }

        var highAddress = (ushort)(variables["word"].Address + 1);
        cpu.TracedWramBytes.Add(highAddress);
        if (pressed)
        {
            cpu.Held.UnionWith(ButtonStateScenario.Buttons);
        }

        cpu.RunUntilWramEquals(variables["completed"].Address, 1);

        foreach (var name in new[] { "q1", "q2", "q3", "word" })
        {
            Assert.Equal(pressed ? 1 : 0, cpu.Wram(variables[name].Address));
        }

        Assert.Equal(0, cpu.Wram(highAddress));
        Assert.Equal(pressed ? 0xFF : 0, cpu.Wram(variables[InputState.Held].Address));
        Assert.Equal(0, cpu.Wram(variables[InputState.Previous].Address));
        for (var offset = 0; offset < 8; offset++)
        {
            Assert.Equal(pressed ? 1 : 0, cpu.Wram(variables[InputState.Hold(offset)].Address));
        }

        var marker = Assert.Single(cpu.WramByteWrites.Where(w => w.Address == variables["queryStart"].Address && w.Value == 1));
        var stores = new[] { "q1", "q2", "q3" }
            .Select(name => cpu.WramByteWrites.Last(w => w.Address == variables[name].Address))
            .ToArray();
        var wordStore = cpu.WramByteWrites.Last(w => w.Address == highAddress);
        var completed = Assert.Single(cpu.WramByteWrites.Where(w => w.Address == variables["completed"].Address && w.Value == 1));
        // The high byte really was nonzero before the query; clearing it is observable.
        Assert.Contains(cpu.WramByteWrites, w => w.Address == highAddress && w.Value == 1 && w.Cycles < marker.Cycles);

        // GB writes are timestamped at instruction entry; LD (nn),A costs 16 T-cycles.
        var queryStart = marker.Cycles + 16;
        var queryEnd = completed.Cycles;
        Assert.DoesNotContain(cpu.WramByteWrites, w =>
            w.Cycles >= queryStart && w.Cycles < queryEnd &&
            inputState.Contains(w.Address));
        Assert.DoesNotContain(cpu.IoReads, read => read.Cycle >= queryStart && read.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.IoWrites, w => w.Cycles >= queryStart && w.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.VramWrites, w => w.Cycles >= queryStart && w.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.OamWrites, w => w.Cycles >= queryStart && w.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.StartCycle < queryEnd && transfer.EndCycle > queryStart);
        Assert.Equal(0, cpu.ResetCount);

        var previousStoreCycle = marker.Cycles;
        foreach (var store in stores)
        {
            var elapsed = store.Cycles - previousStoreCycle;
            Assert.InRange(elapsed, 1, MaximumQueryWithStoreTCycles);
            output.WriteLine($"pressed={pressed}, byte query+store: {elapsed} T-cycles");
            previousStoreCycle = store.Cycles;
        }

        var wordElapsed = wordStore.Cycles - previousStoreCycle;
        Assert.InRange(wordElapsed, 1, MaximumQueryWithWordStoreTCycles);
        output.WriteLine($"pressed={pressed}, word query+store: {wordElapsed} T-cycles");

        // Positive control: the same observer sees the real Poll before the query interval.
        Assert.Equal(8, cpu.IoReads.Count(read => read.Register == 0xFF00 && read.Cycle < queryStart));
        Assert.Equal([0x10, 0x20, 0x30], cpu.IoWrites.Where(w => w.Register == 0xFF00).Select(w => w.Value));
    }

    [Fact]
    public void Input_isdown_does_not_close_frame_budgets_or_add_scheduling_effects()
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            InputIsDownCases.FrameBudgetProgram,
            InputIsDownCases.FrameBudgetAssetDirectory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));

        var operations = Portable2DAnalysis.Collect(
            program.MainBlock,
            program.Functions,
            GameBoyTarget.Capabilities,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations));

        // Input.IsDown contributes no operation. The wait ends a region, leaving only the two draws.
        Assert.Equal(2, operations.Count);

        var budgets = Portable2DAnalysis.CollectFrameBudgets(
            InputIsDownCases.FrameBudgetOfDraw,
            new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations),
            Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).FrameRegions);

        // Exactly 1 frame budget; Input.IsDown does not close frame budget regions prematurely
        var budget = Assert.Single(budgets);
        Assert.Equal(2, budget.HardwareSprites);
    }
}
