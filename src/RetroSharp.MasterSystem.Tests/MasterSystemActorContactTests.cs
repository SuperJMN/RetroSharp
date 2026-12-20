namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Portable2D contact queries on ActorSlots answer as the overlap rule does: boxes that overlap
/// by a pixel touch and boxes that meet at an edge do not, on both axes, at signed positions, through
/// constant and run-time slots, for a pool against a box, against another pool and within itself; an
/// inactive slot touches nothing, and the hit box counts, not the drawing origin.
/// </summary>
public sealed class MasterSystemActorContactTests
{
    [Fact]
    public void Contact_queries_answer_as_the_overlap_rule()
    {
        var compiled = Compile(ActorContactProgram.Source());
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom);

        machine.RunFrames(10);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.True(
            machine.Peek(variables["failures"]) == 0,
            $"{machine.Peek(variables["failures"])} checks failed; the last was check {machine.Peek(variables["lastFailure"])}.");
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

    // The Master System build reports no code segments: the program is what the ROM holds before its padding.
    private static int CodeBytes(string source) =>
        MasterSystemCodegenRun.FlatProgramBytes(Compile(source).Rom) ?? throw new InvalidOperationException("The ROM does not tell the program's size.");

    private static MasterSystemCompileResult Compile(string source) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
