using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.TestSupport;

/// <summary>
/// Finds a library's RAM symbols and blocks in a build's lists, so a target's tests read the addresses a library
/// reserved rather than the target's layout constants.
/// </summary>
internal static class LibraryRamLookup
{
    internal static bool TryAddress(IEnumerable<(string Name, ushort Address)> symbols, string symbolName, out ushort address)
    {
        foreach (var (name, value) in symbols)
        {
            if (string.Equals(name, symbolName, StringComparison.Ordinal))
            {
                address = value;
                return true;
            }
        }

        address = 0;
        return false;
    }

    internal static ushort Address(IEnumerable<(string Name, ushort Address)> symbols, string symbolName) =>
        TryAddress(symbols, symbolName, out var address)
            ? address
            : throw new InvalidOperationException($"Library RAM symbol '{symbolName}' was not reserved in this build.");

    internal static ReservedRamBlock Block(IEnumerable<ReservedRamBlock> blocks, string blockName) =>
        blocks.Single(block => string.Equals(block.Name, blockName, StringComparison.Ordinal));
}
