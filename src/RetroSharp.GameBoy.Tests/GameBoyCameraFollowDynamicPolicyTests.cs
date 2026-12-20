namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

public sealed class GameBoyCameraFollowDynamicPolicyTests : CameraFollowDynamicPolicyTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
