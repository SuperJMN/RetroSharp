namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Game Boy prices each runtime multiply, divide and shift loop at its worst case in the build
/// report. The price is measured here on <see cref="GameBoyTestCpu"/> and is the number the
/// language specification prints.
/// </summary>
public sealed class GameBoyRuntimeArithmeticCostTests
{
    public static TheoryData<RuntimeArithmeticOperation> Operations => RuntimeArithmeticCostCases.Operations;

    [Theory]
    [MemberData(nameof(Operations))]
    public void The_price_bounds_the_measured_worst_case(RuntimeArithmeticOperation operation)
    {
        var build = RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(Portable2DFrontend.Instance, RuntimeArithmeticCostCases.Source(operation));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        var mark = variables["mark"].Address;
        cpu.TracedWramBytes.Add(mark);
        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        var measured = RuntimeArithmeticCostCases.Measure(
            operation,
            cpu.WramByteWrites.Where(write => write.Address == mark).Select(write => ((int)write.Value, write.Cycles)).ToArray());
        RuntimeArithmeticCostCases.AssertPrices(operation, measured, GameBoyRuntimeArithmeticCosts.Table[operation]);
    }
}
