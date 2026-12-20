namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// For loops that test their condition after each pass, entered directly when it holds on entry,
/// leave the values their shapes describe on the Game Boy (#1277).
/// </summary>
public sealed class LoopShapeTests
{
    public static TheoryData<string, string> Programs => LoopShapeCases.Programs;

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_loop_leaves_the_values_its_shape_describes(string source, string expected)
    {
        var build = RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(Portable2DFrontend.Instance, source);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        foreach (var (name, value) in LoopShapeCases.Expectations(expected))
        {
            var address = variables[name].Address;
            Assert.Equal(value, cpu.Wram(address) | (variables[name].Size == 2 ? cpu.Wram((ushort)(address + 1)) << 8 : 0));
        }
    }
}
