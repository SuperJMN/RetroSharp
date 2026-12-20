namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class MasterSystemEmberwickAIHouseTests : EmberwickAIHouseTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearEmberwickAIHouseTests : EmberwickAIHouseTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
