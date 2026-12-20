namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class GameGearEmberwickAIFrameViewTests : EmberwickAIFrameViewTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    internal override string[] CameraFields => ["x", "y"];
}
