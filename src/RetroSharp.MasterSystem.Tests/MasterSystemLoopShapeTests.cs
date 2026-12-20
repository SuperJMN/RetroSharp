namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// For loops that test their condition after each pass, entered directly when it holds on entry,
/// leave the values their shapes describe on the Master System (#1277).
/// </summary>
public sealed class MasterSystemLoopShapeTests
{
    public static TheoryData<string, string> Programs => LoopShapeCases.Programs;

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_loop_leaves_the_values_its_shape_describes(string source, string expected)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(source);
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(12);

        Assert.Equal(1, machine.Peek(variables["done"].Address));
        foreach (var (name, value) in LoopShapeCases.Expectations(expected))
        {
            var address = variables[name].Address;
            Assert.Equal(value, machine.Peek(address) | (variables[name].Size == 2 ? machine.Peek((ushort)(address + 1)) << 8 : 0));
        }
    }
}
