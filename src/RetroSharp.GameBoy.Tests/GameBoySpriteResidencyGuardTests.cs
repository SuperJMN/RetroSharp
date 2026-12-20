namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

/// <summary>Safe draw guards for scene-resident sprites on the Game Boy (<see cref="SpriteResidencyGuardTests"/>).</summary>
public sealed class GameBoySpriteResidencyGuardTests : SpriteResidencyGuardTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
