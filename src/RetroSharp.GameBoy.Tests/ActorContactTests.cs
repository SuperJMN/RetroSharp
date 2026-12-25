namespace RetroSharp.GameBoy.Tests;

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
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorContactProgram.Source());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.True(
            cpu.Wram(variables["failures"]) == 0,
            $"{cpu.Wram(variables["failures"])} checks failed; the last was check {cpu.Wram(variables["lastFailure"])}.");
    }

    public static TheoryData<string, string> SizeComparisons => ActorContactProgram.SizeComparisons;

    // Integration allowance for the query and its argument bindings. #213 restores zero extra bytes.
    [Theory]
    [MemberData(nameof(SizeComparisons))]
    public void A_contact_query_stays_within_19_bytes_of_its_written_statement(string query, string written)
    {
        var writtenBytes = CodeBytes(ActorContactProgram.SizeProgram(written));
        var queryBytes = CodeBytes(ActorContactProgram.SizeProgram(query));
        Assert.True(queryBytes <= writtenBytes + 19, $"The query takes {queryBytes} bytes of code versus {writtenBytes} written by hand.");
    }

    private static int CodeBytes(string source) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source)
            .Report.Segments.Sum(segment => segment.Length);
}
