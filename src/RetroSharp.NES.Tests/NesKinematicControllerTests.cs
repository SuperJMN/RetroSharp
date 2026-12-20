namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit.Abstractions;

public sealed class NesKinematicControllerTests(ITestOutputHelper output) : KinematicControllerTests(output)
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
