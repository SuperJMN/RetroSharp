namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The camera calls' named arguments, in a class of its own because a class's tests run one after another and its
/// four builds, two of them with the dynamic follow policy, are slow.
/// </summary>
[LongRunning]
public sealed class GameBoyCameraFollowNamedArgumentTests
{
    private static ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // The camera calls' named arguments bind as any call's do, in any order: they build the program the positional ones
    // build.
    [Fact]
    public void Named_follow_arguments_in_any_order_build_the_positional_program()
    {
        using var fixture = new CameraFollowFixture();
        Assert.All(CameraFollowFixture.NamedFollowArgumentPrograms(),
            pair => Assert.Equal(Target.Compile(pair.Positional, fixture.DirectoryPath), Target.Compile(pair.Named, fixture.DirectoryPath)));
    }
}
