namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Compiler = RetroSharp.TestSupport.ExplicitPortable2DTestHost.Nes;

/// <summary>
/// Constrained generics on the NES, whose build report also places runtime regions and counts each
/// helper's calls and emitted copies.
/// </summary>
public sealed class NesConstrainedGenericTests : ConstrainedGenericTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void Closed_generic_helpers_reserve_the_runtime_regions_of_their_handwritten_forms()
    {
        var generic = Compiler.CompileSourceWithReport(GenericSource);
        var handwritten = Compiler.CompileSourceWithReport(HandwrittenSource);

        Assert.Equal(
            handwritten.Report.RuntimeRegions.Select(region => (region.Start, region.Length)),
            generic.Report.RuntimeRegions.Select(region => (region.Start, region.Length)));
        Assert.DoesNotContain(generic.Report.RuntimeRegions, region =>
            region.Name.Contains("generic", StringComparison.OrdinalIgnoreCase)
            || region.Owner.Contains("generic", StringComparison.OrdinalIgnoreCase)
            || region.Name.Contains("interface", StringComparison.OrdinalIgnoreCase)
            || region.Owner.Contains("interface", StringComparison.OrdinalIgnoreCase));
    }

    private protected override void AssertSamePlacement(string genericSource, string genericHelper, string handwrittenSource, string handwrittenHelper) =>
        Assert.Equal(Placement(handwrittenSource, handwrittenHelper), Placement(genericSource, genericHelper));

    // Whether the helper shares one body, for the one storage its calls give it, and its calls and emitted copies.
    private static (bool Shared, int Calls, int EmittedCopies) Placement(string source, string function)
    {
        var report = Compiler.CompileSourceWithReport(source).Report;
        bool Names(string name) => name == function || name.StartsWith(function + "@", StringComparison.Ordinal);
        var calls = Assert.Single(report.UserFunctionCalls.Functions, candidate => Names(candidate.Name));
        return (report.SharedUserBodies.Any(body => Names(body.Function)), calls.Calls, calls.EmittedCopies);
    }
}
