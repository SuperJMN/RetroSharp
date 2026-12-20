namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Portable2D contact queries on ActorSlots answer as the overlap rule does: boxes that overlap
/// by a pixel touch and boxes that meet at an edge do not, on both axes, at signed positions, through
/// constant and run-time slots, for a pool against a box, against another pool and within itself; an
/// inactive slot touches nothing, and the hit box counts, not the drawing origin.
/// </summary>
public sealed class ActorContactTests
{
    [Fact]
    public void Contact_queries_answer_as_the_overlap_rule()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(ActorContactProgram.Source());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(10);

        Assert.Equal(1, cpu.Ram(variables["done"]));
        Assert.True(
            cpu.Ram(variables["failures"]) == 0,
            $"{cpu.Ram(variables["failures"])} checks failed; the last was check {cpu.Ram(variables["lastFailure"])}.");
    }

    public static TheoryData<string, string> SizeComparisons => ActorContactProgram.SizeComparisons;

    // The query's bindings and its condition are one statement, so it may share between them what the statements
    // written by hand compute again, such as an element's address: it never costs more.
    [Theory]
    [MemberData(nameof(SizeComparisons))]
    public void A_contact_query_costs_no_more_than_its_written_statement(string query, string written)
    {
        var writtenBytes = CodeBytes(ActorContactProgram.SizeProgram(written));
        var queryBytes = CodeBytes(ActorContactProgram.SizeProgram(query));
        Assert.True(queryBytes <= writtenBytes, $"The query takes {queryBytes} bytes of code, over the {writtenBytes} of the statement written by hand.");
    }

    private static int CodeBytes(string source) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source)
            .Report.Segments.Sum(segment => segment.Length);
}
