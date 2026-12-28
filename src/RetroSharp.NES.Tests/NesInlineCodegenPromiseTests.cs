namespace RetroSharp.NES.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// Cross-checks the NES helper-placement decisions behind the accepted
/// <c>inline</c> code-generation promise.
/// </summary>
public sealed class NesInlineCodegenPromiseTests
{
    [Fact]
    public void Mutating_receiver_is_substituted_when_inline_and_one_body_for_its_variable_otherwise()
    {
        const string source = """
                              struct Counter {
                                  u8 value;
                              }

                              INLINE void Bump(this Counter counter) {
                                  counter.value += 2;
                              }

                              void Main() {
                                  Counter counter;
                                  counter.value = 1;
                                  counter.Bump();
                                  counter.Bump();
                              }
                              """;

        var explicitlyInline = Compile(WithInline(source, isInline: true));
        var targetSelected = Compile(WithInline(source, isInline: false));

        Assert.Empty(explicitlyInline.Report.SharedUserBodies);
        Assert.Equal(2, Assert.Single(targetSelected.Report.SharedUserBodies, function => function.Function == "Bump@counter").CallSites);
        AssertSubstitutedAtTwoCallSites(explicitlyInline, "Bump");
        Assert.Equal(StorageShapes(targetSelected.Report), StorageShapes(explicitlyInline.Report));
        AssertRuntimeValue(explicitlyInline, "counter.value", 5);
        AssertRuntimeValue(targetSelected, "counter.value", 5);
    }

    [Fact]
    public void Value_helper_is_substituted_with_or_without_inline()
    {
        const string source = """
                              INLINE u8 Next(u8 value) {
                                  return value + 1;
                              }

                              void Main() {
                                  u8 two = 2;
                                  u8 result = Next(two);
                                  result += Next(two + 1);
                              }
                              """;

        var explicitlyInline = Compile(WithInline(source, isInline: true));
        var targetSelected = Compile(WithInline(source, isInline: false));

        Assert.DoesNotContain(explicitlyInline.Report.SharedUserBodies, function => function.Function == "Next");
        Assert.DoesNotContain(targetSelected.Report.SharedUserBodies, function => function.Function == "Next");
        AssertSubstitutedAtTwoCallSites(explicitlyInline, "Next");
        AssertSubstitutedAtTwoCallSites(targetSelected, "Next");
        Assert.Equal(StorageShapes(targetSelected.Report), StorageShapes(explicitlyInline.Report));
        AssertRuntimeValue(explicitlyInline, "result", 7);
        AssertRuntimeValue(targetSelected, "result", 7);
    }

    [Fact]
    public void Void_helper_worth_sharing_honors_inline_while_unmarked_twin_shares_one_body()
    {
        const string source = """
                              static class Tally { static u8 total; }

                              INLINE void ColdWork(u8 amount) {
                                  Tally.total += amount;
                                  Tally.total += amount;
                                  Tally.total += amount;
                                  Tally.total -= amount;
                              }

                              void Main() {
                                  ColdWork(1);
                                  ColdWork(2);
                                  u8 total = Tally.total;
                              }
                              """;

        var explicitlyInline = Compile(WithInline(source, isInline: true));
        var targetSelected = Compile(WithInline(source, isInline: false));

        Assert.DoesNotContain(explicitlyInline.Report.SharedUserBodies, function => function.Function == "ColdWork");
        Assert.Equal(2, Assert.Single(targetSelected.Report.SharedUserBodies, function => function.Function == "ColdWork").CallSites);
        AssertSubstitutedAtTwoCallSites(explicitlyInline, "ColdWork");
        Assert.DoesNotContain(explicitlyInline.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("ColdWork", "amount"));
        Assert.Contains(targetSelected.Report.UserVariables, variable => variable.Name == SharedBody.SlotName("ColdWork", "amount"));
        AssertRuntimeValue(explicitlyInline, "total", 6);
        AssertRuntimeValue(targetSelected, "total", 6);
    }

    private static NesRomBuildResult Compile(string source) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            null,
            null,
            null,
            null);

    private static string WithInline(string source, bool isInline) =>
        source.Replace("INLINE ", isInline ? "inline " : string.Empty, StringComparison.Ordinal);

    private static void AssertSubstitutedAtTwoCallSites(NesRomBuildResult build, string functionName)
    {
        var function = Assert.Single(
            build.Report.UserFunctionCalls.Functions,
            function => function.Name == functionName);

        Assert.Equal(2, function.Calls);
        Assert.Equal(2, function.EmittedCopies);
    }

    private static string[] StorageShapes(NesRomBuildReport report) =>
        report.UserVariables
            .Select(variable => $"{variable.Name}:{variable.Type}:{variable.Size}")
            .OrderBy(shape => shape, StringComparer.Ordinal)
            .ToArray();

    private static void AssertRuntimeValue(NesRomBuildResult build, string variableName, byte expected)
    {
        var variable = Assert.Single(build.Report.UserVariables, variable => variable.Name == variableName);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(4);

        Assert.Equal(expected, cpu.Ram(variable.Address));
    }
}
