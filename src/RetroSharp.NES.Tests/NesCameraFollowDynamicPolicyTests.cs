namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

public sealed class NesCameraFollowDynamicPolicyTests : CameraFollowDynamicPolicyTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
