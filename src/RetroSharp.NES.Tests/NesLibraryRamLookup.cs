namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;

/// <summary>The library RAM of a finished <see cref="NesRomBuildResult"/> (<see cref="LibraryRamLookup"/>).</summary>
internal static class NesLibraryRamLookup
{
    internal static ushort RamAddress(this NesRomBuildResult build, string symbolName) => build.Report.RamAddress(symbolName);

    internal static ushort RamAddress(this NesRomBuildReport report, string symbolName) =>
        LibraryRamLookup.Address(report.Libraries.RamSymbols, symbolName);

    internal static ReservedRamBlock RamBlock(this NesRomBuildResult build, string blockName) =>
        LibraryRamLookup.Block(build.Report.Libraries.Ram, blockName);
}
