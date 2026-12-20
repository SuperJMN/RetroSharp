namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class GameGearEmberwickAISceneViewTests : EmberwickAISceneViewTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    internal override string WorldArt => "world.sms.png";
}
