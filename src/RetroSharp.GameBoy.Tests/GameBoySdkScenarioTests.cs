namespace RetroSharp.GameBoy.Tests;

// The Game Boy runs these shared SDK scenarios as they are; a scenario this target shows its own way
// keeps a file of its own.

public sealed class GameBoyOneWayPlatformFunctionalAcceptanceTests : OneWayPlatformFunctionalAcceptanceTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoySdkImportAndCallTests : SdkImportAndCallTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyCompileTimeOperandTests : CompileTimeOperandTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
