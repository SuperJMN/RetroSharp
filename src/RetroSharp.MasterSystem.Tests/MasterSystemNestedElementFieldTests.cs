namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// An array element that holds another aggregate works on the Master System with the layout and cost of the
/// same fields written into the element (<see cref="NestedElementCases"/>).
/// </summary>
public sealed class MasterSystemNestedElementFieldTests
{
    public static TheoryData<string, string> Programs => NestedElementCases.Programs;

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_nested_field_of_an_element_works_on_the_element_its_index_selects(string source, string expected) =>
        MasterSystemCodegenRun.Run(source).AssertValues(expected);

    public static TheoryData<string, string> Rejected => NestedElementCases.Rejected;

    [Theory]
    [MemberData(nameof(Rejected))]
    public void An_element_layout_that_cannot_be_flattened_is_refused_naming_its_field(string source, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() => MasterSystemRomCompiler.CompileSource(source));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nested_fields_cost_what_the_same_fields_written_into_the_element_cost()
    {
        var (nested, flat) = NestedElementCases.CostPrograms;
        NestedElementCases.AssertNestedFieldsCostNothing(MasterSystemCodegenRun.Run(nested), MasterSystemCodegenRun.Run(flat));
    }
}
