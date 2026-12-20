namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A field of an array element selected at run time takes the right sides a field takes on every
/// target, even one that reads an element through the index register itself or calls the SDK, and
/// 16-bit fields take <c>+=</c>, <c>-=</c>, <c>&amp;=</c>, <c>|=</c> and <c>^=</c>, so a receiver
/// method can update <c>walkers[i]</c> from its own fields. Each target project derives a sealed
/// class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class RuntimeIndexedFieldTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string, string, int> Cases => RuntimeIndexedFieldCases.All;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_runtime_indexed_field_stores_the_computed_value(string destination, string statement, int expected)
    {
        var run = Target.RunToDone(RuntimeIndexedFieldCases.Source(statement));

        Assert.Equal(expected, run.Unsigned(destination));
    }

    public static TheoryData<string, string, bool, int> InputCalls => RuntimeIndexedFieldCases.InputCalls;

    [Theory]
    [MemberData(nameof(InputCalls))]
    public void A_runtime_indexed_field_stores_a_value_computed_with_an_sdk_call(string destination, string statement, bool aHeld, int expected)
    {
        var run = Target.Run(RuntimeIndexedFieldCases.InputSource(statement));
        if (aHeld)
        {
            run.Held.Add("a");
        }

        run.RunUntil("done", 1);

        Assert.Equal(expected, run.Unsigned(destination));
    }
}
