namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

// The Game Boy runs these shared language scenarios as they are; a scenario this target shows its own way
// keeps a file of its own.

public sealed class GameBoyBoolHelperConditionTests : BoolHelperConditionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyConstantBranchPruningTests : ConstantBranchPruningTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // A helper called twice is one subroutine, whose Scene.Collect an argument cannot remove: the program collects Coin.
    [Xunit.Fact]
    public void A_collect_in_an_arm_a_subroutine_argument_decides_builds() => AssertBuilds(
        "void Pick(bool on) { u8 got = 0; if (on) { got = (u8)Scene.Collect(0, 0, 8, 8, TileKind.Coin); } }", "Pick(false); Pick(false);");
}

public sealed class GameBoyElementCallSelectionTests : ElementCallSelectionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyElementReceiverCallTests : ElementReceiverCallTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyLanguageCoreTests : LanguageCoreTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyLanguageFunctionTests : LanguageFunctionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyRelationalConditionTests : RelationalConditionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyRuntimeIndexedArrayTests : RuntimeIndexedArrayTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyRuntimeIndexedFieldTests : RuntimeIndexedFieldTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoySdkStorageIdentityTests : SdkStorageIdentityTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoySignedWordStateTests : SignedWordStateTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyStaticInterfaceTests : StaticInterfaceTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyTrivialAccessorCostTests : TrivialAccessorCostTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyWordAssignmentSelfReadTests : WordAssignmentSelfReadTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyWordHelperComparisonTests : WordHelperComparisonTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyWordScratchArithmeticTests : WordScratchArithmeticTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyRefLocalTests : RefLocalTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyRefReturnTests : RefReturnTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyStaticFieldTests : StaticFieldTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoySetupCallPositionTests : SetupCallPositionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}

public sealed class GameBoyTextSinkTests : TextSinkTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;
}
