namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

public sealed class GameBoyEmberwickAISceneViewTests : EmberwickAISceneViewTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override string WorldArt => "world.png";
}
