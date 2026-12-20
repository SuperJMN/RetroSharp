namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class MasterSystemEmberwickAIBeachTests : EmberwickAIBeachTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearEmberwickAIBeachTests : EmberwickAIBeachTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
