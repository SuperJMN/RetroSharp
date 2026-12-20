namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The box queries answer on the Game Boy as on every other target (<see cref="AabbQueryConformanceCases"/>).
/// </summary>
public sealed class AabbQueryConformanceTests
{
    public static TheoryData<string> Cases => AabbQueryConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_box_query_program_has_its_conformant_outcome(string name) =>
        AabbQueryConformanceCases.Named(name).Assert("Game Boy", (source, worlds) => worlds is null
            ? GameBoyCodegenRun.Run(source)
            : GameBoyCodegenRun.Run(
                ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, worlds, sdkLibraryImports: [Portable2DTestLibrary.Import]),
                maxInstructions: 50_000_000,
                displayTimed: true));
}
