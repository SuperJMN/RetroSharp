namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

public sealed class NesAIRuntimeTests : AIRuntimeTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
