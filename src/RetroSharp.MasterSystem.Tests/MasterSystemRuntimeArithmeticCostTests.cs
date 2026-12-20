namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Master System prices each runtime multiply, divide and shift loop at its worst case in the
/// build report. The price is measured here on <see cref="MasterSystemTestMachine"/> and is the
/// number the language specification prints.
/// </summary>
public sealed class MasterSystemRuntimeArithmeticCostTests
{
    public static TheoryData<RuntimeArithmeticOperation> Operations => RuntimeArithmeticCostCases.Operations;

    [Theory]
    [MemberData(nameof(Operations))]
    public void The_price_bounds_the_measured_worst_case(RuntimeArithmeticOperation operation)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(RuntimeArithmeticCostCases.Source(operation));
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.TraceWritesTo(variables["mark"].Address);
        var writes = new List<(int Value, long Cycle)>();
        for (var frame = 0; frame < 12 && machine.Peek(variables["done"].Address) != 1; frame++)
        {
            machine.RunFrame();
            writes.AddRange(machine.LastFrameTracedWrites.Select(write => ((int)write.Value, (long)write.Cycle)));
        }

        Assert.Equal(1, machine.Peek(variables["done"].Address));
        var measured = RuntimeArithmeticCostCases.Measure(operation, writes);
        RuntimeArithmeticCostCases.AssertPrices(operation, measured, MasterSystemRuntimeArithmeticCosts.Table[operation]);
    }
}
