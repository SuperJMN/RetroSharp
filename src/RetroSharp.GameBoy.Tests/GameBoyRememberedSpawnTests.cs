namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

/// <summary>Remembered Tiled spawns on the Game Boy: the cases every target shares come from <see cref="RememberedSpawnTests"/>.</summary>
public sealed class GameBoyRememberedSpawnTests : RememberedSpawnTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
