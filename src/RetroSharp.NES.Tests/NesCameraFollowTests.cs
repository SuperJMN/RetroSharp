namespace RetroSharp.NES.Tests;

public sealed class NesCameraFollowTests : CameraFollowTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override (int Left, int Right, int Top, int Bottom) FollowWindow => (112, 128, 48, 88);

    internal override int LookaheadJitter => 56;

    internal override int LeftLookahead => 148;
}
