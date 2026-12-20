namespace RetroSharp.NES.Tests;

using RetroSharp.AI.Host;
using RetroSharp.TestSupport;

public sealed class NesEmberwickAIBeachTests : EmberwickAIBeachTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override AIFrame CaptureFrame(EmberwickAIHeadlessGame game)
    {
        NesUnderTest.Cpu(game.Run).RunUntilScanline(240);
        return game.Frame();
    }
}
