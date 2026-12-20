namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>Emberwick's save on the Master System: the cases every target shares come from <see cref="EmberwickSaveTests"/>.</summary>
public sealed class MasterSystemEmberwickSaveTests : EmberwickSaveTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>Emberwick's save on the Game Gear: the cases every target shares come from <see cref="EmberwickSaveTests"/>.</summary>
public sealed class GameGearEmberwickSaveTests : EmberwickSaveTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
