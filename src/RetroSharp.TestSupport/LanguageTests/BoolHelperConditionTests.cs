namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A bool helper branches like C# in every condition shape and costs what its returned condition
/// costs, on every target. Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class BoolHelperConditionTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Bool_helpers_branch_like_csharp_in_every_condition_shape()
    {
        var source = $$"""
            {{BoolHelperConditionProgram.Helpers}}

            void Main() {
                {{BoolHelperConditionProgram.Locals}}
                {{BoolHelperConditionProgram.Checks()}}
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).AssertChecksPassed();
    }

    public static TheoryData<string, string> SizeComparisons => BoolHelperConditionProgram.SizeComparisons;

    [Theory]
    [MemberData(nameof(SizeComparisons))]
    public void A_bool_helper_condition_costs_what_its_returned_condition_costs(string helperCondition, string inlineCondition)
    {
        Assert.Equal(
            Target.Build(BoolHelperConditionProgram.SizeProgram(inlineCondition)).CodeBytes,
            Target.Build(BoolHelperConditionProgram.SizeProgram(helperCondition)).CodeBytes);
    }

    public static TheoryData<string, string> CameraComparisons => CameraAabbOverlapProgram.Comparisons;

    [Theory]
    [MemberData(nameof(CameraComparisons))]
    public void Camera_aabb_overlap_predicates_stay_within_the_byte_budget_of_comparing_the_tile_query_with_zero(string predicate, string query)
    {
        var predicateBytes = Target.Build(CameraAabbOverlapProgram.Source(predicate)).CodeBytes;
        var queryBytes = Target.Build(CameraAabbOverlapProgram.Source(query)).CodeBytes;

        var allowance = Target.Id switch { "nes" => 25, "gb" => 15, _ => 18 };
        Assert.True(predicateBytes <= queryBytes + allowance, $"The predicate took {predicateBytes} bytes; the query compared with zero took {queryBytes}.");
    }
}
