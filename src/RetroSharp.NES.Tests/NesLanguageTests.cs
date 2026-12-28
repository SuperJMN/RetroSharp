namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

// The NES runs these shared language scenarios as they are; a scenario this target shows its own way
// keeps a file of its own.

public sealed class NesBoolHelperConditionTests : BoolHelperConditionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesConstantBranchPruningTests : ConstantBranchPruningTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesElementCallSelectionTests : ElementCallSelectionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesElementReceiverCallTests : ElementReceiverCallTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesFixedUnionTests : FixedUnionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void The_build_accounts_for_index_storage_across_nested_switches()
    {
        var report = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(EvaluationAndInlineSource).Report;
        var captures = report.CompilerStorage.Where(slot => slot.Construct == "captured value").ToArray();

        Assert.All(captures, slot => Assert.Equal(1, slot.Bytes));
        Assert.True(captures.Select(slot => slot.Address).Distinct().Count() >= 2);
    }
}

public sealed class NesInPlaceOperandTests : InPlaceOperandTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesLanguageCoreTests : LanguageCoreTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesLanguageFunctionTests : LanguageFunctionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesRelationalConditionTests : RelationalConditionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesRuntimeIndexedArrayTests : RuntimeIndexedArrayTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesRuntimeIndexedFieldTests : RuntimeIndexedFieldTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesSdkStorageIdentityTests : SdkStorageIdentityTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesSignedWordStateTests : SignedWordStateTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesStaticInterfaceTests : StaticInterfaceTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesTrivialAccessorCostTests : TrivialAccessorCostTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesWordAssignmentSelfReadTests : WordAssignmentSelfReadTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesWordHelperComparisonTests : WordHelperComparisonTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesWordScratchArithmeticTests : WordScratchArithmeticTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesRefLocalTests : RefLocalTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesRefReturnTests : RefReturnTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesStaticFieldTests : StaticFieldTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // A static field of a built-in type no variable can have is named as a static field, not as the local that holds
    // it. The message is the one every target shares, so one target checks it. The program names the field, so the
    // target reserves it.
    [Fact]
    public void A_static_field_of_a_type_the_target_cannot_store_is_named_as_a_static_field()
    {
        var error = DiagnosticAssert.ThrowsCode(
            () => Target.Compile("static class A { static ptr<u8> f; } void Main() { A.f = 1; while (true) { } }"),
            DiagnosticCodes.TargetConstructUnsupported);

        Assert.Contains("cannot store static field 'ptr<u8> A.f':", error.Diagnostics.Single().Message);
    }
}

public sealed class NesSetupCallPositionTests : SetupCallPositionTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}

public sealed class NesTextSinkTests : TextSinkTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
