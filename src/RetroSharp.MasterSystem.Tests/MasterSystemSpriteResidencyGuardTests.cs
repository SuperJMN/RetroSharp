namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>Safe draw guards for scene-resident sprites on the Master System (<see cref="SpriteResidencyGuardTests"/>).</summary>
public sealed class MasterSystemSpriteResidencyGuardTests : SpriteResidencyGuardTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>Safe draw guards for scene-resident sprites on the Game Gear (<see cref="SpriteResidencyGuardTests"/>).</summary>
public sealed class GameGearSpriteResidencyGuardTests : SpriteResidencyGuardTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
