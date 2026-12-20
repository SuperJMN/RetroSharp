namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

public sealed class GameBoyEmberwickAIHouseTests : EmberwickAIHouseTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
