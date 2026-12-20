namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class GameGearAIRuntimeTests : AIRuntimeTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
