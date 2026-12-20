namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>Remembered Tiled spawns on the Master System: the cases every target shares come from <see cref="RememberedSpawnTests"/>.</summary>
public sealed class MasterSystemRememberedSpawnTests : RememberedSpawnTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>Remembered Tiled spawns on the Game Gear: the cases every target shares come from <see cref="RememberedSpawnTests"/>.</summary>
public sealed class GameGearRememberedSpawnTests : RememberedSpawnTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
