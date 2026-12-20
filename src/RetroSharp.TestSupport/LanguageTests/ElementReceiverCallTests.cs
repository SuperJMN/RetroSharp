namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A method called on an array element runs the element type's method on that element, on every
/// target. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class ElementReceiverCallTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string, string> Cases => ElementReceiverCallProgram.Cases;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_method_called_on_an_array_element_runs_the_element_types_method_on_that_element(string source, string prefix)
    {
        var run = Target.Run(source);

        run.RunFrames(12);

        var ticks = run.Byte(prefix + "ticks");
        Assert.NotEqual(0, ticks);
        Assert.Equal(ElementReceiverCallProgram.Position, run.Signed(prefix + "firstX"));
        Assert.Equal(ElementReceiverCallProgram.Position, run.Signed(prefix + "lastX"));
        Assert.Equal(ticks, run.Byte(prefix + "firstSteps"));
        Assert.Equal(ticks, run.Byte(prefix + "middleSteps"));
        Assert.Equal(ticks, run.Byte(prefix + "lastSteps"));
        Assert.Equal(ElementReceiverCallProgram.HeroValue, run.Byte(prefix + "seen"));
        Assert.Equal(0, run.Resets);
    }
}
