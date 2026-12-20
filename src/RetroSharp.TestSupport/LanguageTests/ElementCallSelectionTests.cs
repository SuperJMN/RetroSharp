namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A method called on an array element selected at run time works on that element for the whole
/// call on every target, whether the target carries the element's address or offset between its
/// accesses (#1272). Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class ElementCallSelectionTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string, string> Cases => ElementCallSelectionCases.All;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_call_works_on_the_element_it_selected(string statements, string expected) =>
        AssertValues(ElementCallSelectionCases.Source(statements), expected);

    public static TheoryData<string, string> Programs => ElementCallSelectionCases.Programs;

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_body_that_can_name_the_index_keeps_the_element_it_selected(string source, string expected) =>
        AssertValues(source, expected);

    private void AssertValues(string source, string expected)
    {
        var run = Target.RunToDone(source);

        foreach (var (name, value) in ElementCallSelectionCases.Expectations(expected))
        {
            Assert.Equal(value, run.Unsigned(name));
        }
    }
}
