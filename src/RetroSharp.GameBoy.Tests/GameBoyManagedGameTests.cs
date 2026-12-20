namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestFixtures;

/// <summary>
/// Managed games on the Game Boy: the cases every target shares come from <see cref="ManagedGameTests"/>; the shades
/// its sprites show are <see cref="GameBoySpritePaletteTests"/>'.
/// </summary>
public sealed class GameBoyManagedGameTests : ManagedGameTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
