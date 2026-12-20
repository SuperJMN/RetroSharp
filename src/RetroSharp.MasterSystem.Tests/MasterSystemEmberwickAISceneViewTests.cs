namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class MasterSystemEmberwickAISceneViewTests : EmberwickAISceneViewTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    internal override string WorldArt => "world.sms.png";
}
