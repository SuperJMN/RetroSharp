namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Compiler = RetroSharp.TestSupport.ExplicitPortable2DTestHost.GameBoy;

/// <summary>Constrained generics on the Game Boy, where a helper placed out of line is one of the program's subroutines.</summary>
public sealed class GameBoyConstrainedGenericTests : ConstrainedGenericTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    private protected override void AssertSamePlacement(string genericSource, string genericHelper, string handwrittenSource, string handwrittenHelper) =>
        Assert.Equal(IsSubroutine(handwrittenSource, handwrittenHelper), IsSubroutine(genericSource, genericHelper));

    private static bool IsSubroutine(string source, string function)
    {
        var program = Compiler.PrepareVideoProgram(source, null, null, null, null);
        GameBoyRomBuilder.BuildWithReport(program);
        return program.SharedBodyPlan.Bodies.Any(body => body.Function.Name == function);
    }
}
