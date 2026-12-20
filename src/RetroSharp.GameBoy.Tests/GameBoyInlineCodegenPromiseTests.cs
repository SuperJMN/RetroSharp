namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// Cross-checks the current Game Boy helper-placement decisions behind the proposed
/// <c>inline</c> code-generation promise investigated in issue #608.
/// </summary>
public sealed class GameBoyInlineCodegenPromiseTests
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

        Assert.Empty(explicitlyInline.Program.SharedBodyPlan.Bodies);
        Assert.Equal(["Bump@counter"], targetSelected.Program.SharedBodyPlan.Bodies.Select(body => body.Name));
        Assert.Equal(StorageShapes(targetSelected.Build.Report), StorageShapes(explicitlyInline.Build.Report));
        AssertRuntimeValue(explicitlyInline.Build, "counter.value", 5);
        AssertRuntimeValue(targetSelected.Build, "counter.value", 5);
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

        Assert.DoesNotContain("Next", explicitlyInline.Program.SharedBodyPlan.Bodies.Select(body => body.Name));
        Assert.DoesNotContain("Next", targetSelected.Program.SharedBodyPlan.Bodies.Select(body => body.Name));
        Assert.Equal(StorageShapes(targetSelected.Build.Report), StorageShapes(explicitlyInline.Build.Report));
        AssertRuntimeValue(explicitlyInline.Build, "result", 7);
        AssertRuntimeValue(targetSelected.Build, "result", 7);
    }

    [Fact]
    public void Inline_prevents_a_cold_void_helper_from_becoming_a_subroutine()
    {
        const string source = """
                              INLINE void ColdWork(u8 amount) {
                                  u8 scratch = amount;
                                  scratch += 2;
                                  scratch += 3;
                                  scratch += 4;
                              }

                              void Main() {
                                  ColdWork(1);
                                  ColdWork(1);
                              }
                              """;

        var explicitlyInline = Compile(WithInline(source, isInline: true));
        var targetSelected = Compile(WithInline(source, isInline: false));

        Assert.DoesNotContain("ColdWork", explicitlyInline.Program.SharedBodyPlan.Bodies.Select(body => body.Name));
        Assert.Contains("ColdWork", targetSelected.Program.SharedBodyPlan.Bodies.Select(body => body.Name));
        Assert.DoesNotContain(
            explicitlyInline.Build.Report.UserVariables,
            variable => variable.Name == SharedBody.SlotName("ColdWork", "amount"));
        Assert.Contains(
            targetSelected.Build.Report.UserVariables,
            variable => variable.Name == SharedBody.SlotName("ColdWork", "amount"));
    }

    private static GameBoyCanaryBuild Compile(string source)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            null,
            null,
            null,
            null);
        return new GameBoyCanaryBuild(program, GameBoyRomBuilder.BuildWithReport(program));
    }

    private static string WithInline(string source, bool isInline) =>
        source.Replace("INLINE ", isInline ? "inline " : string.Empty, StringComparison.Ordinal);

    private static string[] StorageShapes(GameBoyRomBuildReport report) =>
        report.UserVariables
            .Select(variable => $"{variable.Name}:{variable.Type}:{variable.Size}")
            .OrderBy(shape => shape, StringComparer.Ordinal)
            .ToArray();

    private static void AssertRuntimeValue(GameBoyRomBuildResult build, string variableName, byte expected)
    {
        var variable = Assert.Single(build.Report.UserVariables, variable => variable.Name == variableName);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunFrames(2);

        Assert.Equal(expected, cpu.Wram(variable.Address));
    }

    private sealed record GameBoyCanaryBuild(GameBoyVideoProgram Program, GameBoyRomBuildResult Build);
}
