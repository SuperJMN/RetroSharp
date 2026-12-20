namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Camera follow under a policy the build cannot decide, the same on every target: the policy is kept in fields and
/// applied when its call runs, and the camera moves as under the policy written in <c>Start</c>
/// (<see cref="CameraFollowTests"/>). Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class CameraFollowDynamicPolicyTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Configuration_after_setup_keeps_the_same_profile_behavior()
    {
        using var fixture = new CameraFollowFixture();
        var build = Target.Build(CameraFollowFixture.GeneralFollowProfile(), fixture.DirectoryPath);
        CameraFollowTests.AssertCentersXAndWaitsForTheYReversal(Target, Target.Run(build));
        var staticBuild = Target.Build(CameraFollowFixture.FollowProfileRegression(CameraFollowFixture.CompactFollowSetup), fixture.DirectoryPath);
        Assert.True(
            build.Variables.Sum(variable => variable.Size) > staticBuild.Variables.Sum(variable => variable.Size),
            "A profile configured before the first frame needs as much RAM as one configured later.");
    }

    // An argument known only when the call runs keeps the policy in fields, which the call sets: the camera moves as
    // with the value written as a constant.
    [Fact]
    public void A_policy_argument_known_at_run_time_applies_its_value_when_the_call_runs()
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.FollowProfileRegression(
            "Camera.SetFollowProfile(0, lead, 1, lead, true, false);",
            beforeRegistration: "i16 lead = Viewport.Height == 144 ? 36 : 40;"), fixture.DirectoryPath);
        CameraFollowTests.AssertCentersXAndWaitsForTheYReversal(Target, run);
    }

    // A policy call in a function that Start calls, as a library's, is not a statement of Start, so the policy is kept in
    // fields and applied when the call runs: the camera moves as with the call written in Start.
    [Fact]
    public void A_policy_call_in_a_function_Start_calls_applies_when_it_runs()
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.FollowProfileRegression(
            "Configure();",
            declarations: "void Configure() { " + CameraFollowFixture.CompactFollowSetup + " }"), fixture.DirectoryPath);
        CameraFollowTests.AssertCentersXAndWaitsForTheYReversal(Target, run);
    }
}
