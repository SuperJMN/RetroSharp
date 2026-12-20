namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The RAM blocks the libraries of one build reserved from a target, in reservation order, with the names each
/// publishes. A target's allocator decides where a block goes and records it here, so every target refuses the same
/// requests and publishes a block the same way.
/// </summary>
internal sealed class LibraryRamReservations
{
    private readonly List<(string Library, string Name, ushort Start, IReadOnlyList<RamBlockSymbol> Symbols)> blocks = [];

    /// <summary>Refuses a request no target can serve: one without a name or a size, a wrong alignment, or a symbol outside the block.</summary>
    internal static void RequireValid(string library, string name, int length, int alignment, IReadOnlyList<RamBlockSymbol>? symbols)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "RAM allocation length must be positive.");
        }

        if (alignment <= 0 || (alignment & (alignment - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), alignment, "RAM allocation alignment must be a positive power of two.");
        }

        RequireValidSymbols(name, length, symbols ?? []);
    }

    internal static ArgumentException AlreadyReserved(string library, string name) =>
        new($"RAM block '{name}' is already reserved for library '{library}'.", nameof(name));

    /// <summary>The first address from <paramref name="address"/> on that <paramref name="alignment"/>, a power of two, divides.</summary>
    internal static int AlignUp(int address, int alignment) =>
        (address + alignment - 1) & ~(alignment - 1);

    internal void RequireNew(string library, string name)
    {
        if (blocks.Any(block => block.Library == library && block.Name == name))
        {
            throw AlreadyReserved(library, name);
        }
    }

    internal void Add(string library, string name, ushort start, IReadOnlyList<RamBlockSymbol>? symbols) =>
        blocks.Add((library, name, start, [.. symbols ?? []]));

    /// <summary>
    /// Where each block starts, under its library's name, which no variable of the program can take, and its symbols.
    /// </summary>
    internal IEnumerable<(string Name, ushort Address)> Symbols()
    {
        foreach (var block in blocks)
        {
            yield return (QualifiedName(block.Library, block.Name), block.Start);
            foreach (var symbol in block.Symbols)
            {
                yield return (symbol.Name, checked((ushort)(block.Start + symbol.Offset)));
            }
        }
    }

    internal IEnumerable<RuntimeAbiAddress> AbiAddresses() =>
        from block in blocks
        from symbol in block.Symbols
        select new RuntimeAbiAddress(block.Library, symbol.Name, checked((ushort)(block.Start + symbol.Offset)), QualifiedName(block.Library, block.Name));

    private static string QualifiedName(string library, string name) => $"{library}.{name}";

    private static void RequireValidSymbols(string blockName, int length, IReadOnlyList<RamBlockSymbol> symbols)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (string.IsNullOrWhiteSpace(symbol.Name))
            {
                throw new ArgumentException($"RAM block '{blockName}' contains an empty symbol name.", nameof(symbols));
            }

            if (symbol.Offset < 0 || symbol.Offset >= length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(symbols),
                    symbol.Offset,
                    $"Symbol '{symbol.Name}' offset {symbol.Offset} lies outside RAM block '{blockName}' ({length} bytes).");
            }

            if (!seen.Add(symbol.Name))
            {
                throw new ArgumentException($"RAM block '{blockName}' defines duplicate symbol '{symbol.Name}'.", nameof(symbols));
            }
        }
    }
}
