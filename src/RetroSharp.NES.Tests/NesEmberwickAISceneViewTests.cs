namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

public sealed class NesEmberwickAISceneViewTests : EmberwickAISceneViewTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override string WorldArt => "world.png";
}
