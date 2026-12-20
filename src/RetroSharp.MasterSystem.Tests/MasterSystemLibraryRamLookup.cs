namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;

/// <summary>The library RAM of a finished <see cref="MasterSystemCompileResult"/> (<see cref="LibraryRamLookup"/>).</summary>
internal static class MasterSystemLibraryRamLookup
{
    internal static ushort RamAddress(this MasterSystemCompileResult build, string symbolName) =>
        LibraryRamLookup.Address(build.LibraryRamSymbols, symbolName);

    internal static bool TryRamAddress(this MasterSystemCompileResult build, string symbolName, out ushort address) =>
        LibraryRamLookup.TryAddress(build.LibraryRamSymbols, symbolName, out address);

    internal static ReservedRamBlock RamBlock(this MasterSystemCompileResult build, string blockName) =>
        LibraryRamLookup.Block(build.LibraryRam, blockName);
}
