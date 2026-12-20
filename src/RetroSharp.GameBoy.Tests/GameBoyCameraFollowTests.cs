namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

public sealed class GameBoyCameraFollowTests : CameraFollowTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override (int Left, int Right, int Top, int Bottom) FollowWindow => (70, 80, 29, 53);

    internal override int LookaheadJitter => 24;

    internal override int LeftLookahead => 100;
}
