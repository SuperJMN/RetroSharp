namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// Boolean values are exactly 0 or 1 like C#, reads that cannot be trusted still negate to 0 or 1,
/// and values not known to be bool do not reach a bool, on every target. Each target project
/// derives a sealed class that names its <see cref="ITargetUnderTest"/> and keeps the cost budgets
/// of its own CPU.
/// </summary>
public abstract class BoolValueTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string> Groups => new(BoolValueProgram.Groups);

    [Theory]
    [MemberData(nameof(Groups))]
    public void Boolean_values_are_exactly_0_or_1_like_csharp(string group)
    {
        var source = $$"""
            {{BoolValueProgram.Declarations}}

            void Main() {
                {{BoolValueProgram.Locals}}
                {{BoolValueProgram.Checks(group)}}
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).AssertChecksPassed();
    }

    public static TheoryData<string> ZeroResultSources => BoolValueProgram.ZeroResultSources;

    [Theory]
    [MemberData(nameof(ZeroResultSources))]
    public void Bool_reads_that_cannot_be_trusted_still_negate_to_0_or_1(string source)
    {
        var run = Target.RunToDone(source);

        Assert.Equal(0, run.Byte("r"));
    }

    public static TheoryData<string> RejectedSources => BoolValueProgram.RejectedSources;

    [Theory]
    [MemberData(nameof(RejectedSources))]
    public void Values_not_known_to_be_bool_do_not_reach_a_bool(string source)
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Build(source), DiagnosticCodes.BoolConversion);

        Assert.Contains("bool", exception.Message, StringComparison.Ordinal);
    }
}
