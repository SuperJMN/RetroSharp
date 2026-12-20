namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

public sealed class GameBoyEmberwickAIBeachTests : EmberwickAIBeachTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
