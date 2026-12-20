namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The box queries answer on the NES as on every other target (<see cref="AabbQueryConformanceCases"/>).
/// </summary>
public sealed class AabbQueryConformanceTests
{
    public static TheoryData<string> Cases => AabbQueryConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_box_query_program_has_its_conformant_outcome(string name) =>
        AabbQueryConformanceCases.Named(name).Assert("NES", (source, worlds) => worlds is null
            ? NesCodegenRun.Run(source)
            : NesCodegenRun.Run(
                ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, worlds, sdkLibraryImports: [Portable2DTestLibrary.Import]),
                maxInstructions: 50_000_000));
}
