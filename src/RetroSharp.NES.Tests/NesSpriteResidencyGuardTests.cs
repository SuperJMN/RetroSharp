namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

/// <summary>Safe draw guards for scene-resident sprites on the NES (<see cref="SpriteResidencyGuardTests"/>).</summary>
public sealed class NesSpriteResidencyGuardTests : SpriteResidencyGuardTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
