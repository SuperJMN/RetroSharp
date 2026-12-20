namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class MasterSystemEmberwickAIFrameViewTests : EmberwickAIFrameViewTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // The VDP blanks the screen's left column under a camera that scrolls.
    internal override string[] CameraFields => ["x", "y", "hiddenLeft=8"];
}
