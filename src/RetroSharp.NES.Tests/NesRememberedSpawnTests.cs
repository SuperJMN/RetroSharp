namespace RetroSharp.NES.Tests;

/// <summary>Remembered Tiled spawns on the NES: the cases every target shares come from <see cref="RememberedSpawnTests"/>.</summary>
public sealed class NesRememberedSpawnTests : RememberedSpawnTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
