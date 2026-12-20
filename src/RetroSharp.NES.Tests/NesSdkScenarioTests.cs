namespace RetroSharp.NES.Tests;

// The NES runs these shared SDK scenarios as they are; a scenario this target shows its own way
// keeps a file of its own.

public sealed class NesOneWayPlatformFunctionalAcceptanceTests : OneWayPlatformFunctionalAcceptanceTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesSdkImportAndCallTests : SdkImportAndCallTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesCompileTimeOperandTests : CompileTimeOperandTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
