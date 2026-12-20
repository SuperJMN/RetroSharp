namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

/// <summary>
/// Test capacities that make a NES program overflow fixed PRG, or span several R6 program banks,
/// whatever the size of its generated code, and the checks that it did (#1298). A test that needs
/// banked code compiles with one of these instead of a filler program sized to today's code, and
/// asserts its own precondition, so that a change can never make it pass without crossing.
/// </summary>
internal static class NesBankCrossing
{
    /// <summary>The program bytes each R6 bank holds in <see cref="SmallR6Banks"/>.</summary>
    internal const int SmallR6BankBytes = 64;

    /// <summary>Fixed PRG holds none of the main program, so the automatic selector banks it in R6.</summary>
    internal static NesProgramCapacity ProgramOutgrowsFixedPrg { get; } = new() { FixedPrgProgramBytes = 0 };

    /// <summary>The program bytes each R6 bank holds in <see cref="TinyR6Banks"/>.</summary>
    internal const int TinyR6BankBytes = 16;

    /// <summary>R6 banks of <see cref="SmallR6BankBytes"/> program bytes, so that a modest program spans several.</summary>
    internal static NesProgramCapacity SmallR6Banks { get; } = new() { R6BankProgramBytes = SmallR6BankBytes };

    /// <summary>R6 banks of <see cref="TinyR6BankBytes"/> program bytes, so that a few statements outgrow any board's pool.</summary>
    internal static NesProgramCapacity TinyR6Banks { get; } = new() { R6BankProgramBytes = TinyR6BankBytes };

    /// <summary>The automatic selector banked the program in R6.</summary>
    internal static void AssertCodeBanked(NesRomBuildResult build) =>
        Assert.True(
            build.Report.SelectedProfile == NesPhysicalFrameScheduler.CodeBankedProfileName,
            $"The build selected {build.Report.SelectedProfile}: the test no longer banks its program in R6.");

    /// <summary>The R6 program segments of a build, in physical order.</summary>
    internal static NesRomBuildSegment[] ProgramSegments(NesRomBuildResult build) =>
        build.Report.Segments
            .Where(segment => segment.Owner.StartsWith("program:r6:", StringComparison.Ordinal))
            .ToArray();

    /// <summary>The program spans at least <paramref name="banks"/> R6 program banks.</summary>
    internal static NesRomBuildSegment[] AssertProgramBanks(NesRomBuildResult build, int banks)
    {
        var segments = ProgramSegments(build);
        Assert.True(
            segments.Length >= banks,
            $"The program spans {segments.Length} R6 bank(s), fewer than {banks}: the test no longer crosses the program banks it is about.");
        return segments;
    }

    /// <summary>The R6 banks of the MMC3 board this ROM was built for.</summary>
    internal static IReadOnlyList<int> R6PoolBanks(byte[] rom) =>
        NesCartridgeLayout.Create(NesCartridgeProfile.Mmc3Tvrom, useFourScreenNametables: false, mmc3PrgBankCount: rom[4] * 2)
            .R6PoolBanks;
}
