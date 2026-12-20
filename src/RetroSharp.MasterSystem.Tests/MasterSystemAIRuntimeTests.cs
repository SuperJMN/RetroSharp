namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

public sealed class MasterSystemAIRuntimeTests : AIRuntimeTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}
