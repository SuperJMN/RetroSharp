namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

/// <summary>Emberwick's save on the Game Boy: the cases every target shares come from <see cref="EmberwickSaveTests"/>.</summary>
public sealed class GameBoyEmberwickSaveTests : EmberwickSaveTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
